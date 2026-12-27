using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 全系统唯一的浏览器工具安全执行总闸实现：
/// 串联执行工具清单检验、进程级 HMAC Capability Token 核验、受控会话准入检验、单环境串行租约校验、
/// Relay Kill Switch 在线事实核验、静态与后置两阶段 SSRF/风险策略评估、一次性审批授权消费以及不可绕过脱敏审计。
/// </summary>
public sealed class BrowserToolRuntime : IBrowserToolRuntime
{
    /// <summary>浏览器在时限内没有回应：动作可能已经生效，也可能稍后才生效。</summary>
    internal const string TimedOutErrorCode = "tool_timed_out";

    private readonly IAgentCapabilityAuthority _capabilityAuthority;
    private readonly IProfileActionLeaseCoordinator _leaseCoordinator;
    private readonly IApprovalGrantStore _approvalStore;
    private readonly RiskPolicyTable _riskPolicy;
    private readonly IAgentAuditSink _auditSink;
    private readonly AgentRelayKillSwitchRegistry? _killSwitchRegistry;
    private readonly ConcurrentDictionary<string, AgentRelayKillSwitch> _killSwitches = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _clock;

    /// <summary>
    /// 初始化唯一浏览器工具执行总闸。
    /// </summary>
    /// <param name="capabilityAuthority">进程级能力令牌签发与校验权威。</param>
    /// <param name="leaseCoordinator">单环境串行动作租约协调器。</param>
    /// <param name="approvalStore">两阶段一次性审批授权存储。</param>
    /// <param name="riskPolicy">声明式风险策略表。</param>
    /// <param name="auditSink">脱敏审计接收器。</param>
    /// <param name="clock">可选时间提供委托（供单元测试注入）。</param>
    /// <param name="killSwitchRegistry">可选宿主共享的真实 Relay Kill Switch 注册表（自动联动 <see cref="AgentEgressRelay"/> 事实源）。</param>
    public BrowserToolRuntime(
        IAgentCapabilityAuthority capabilityAuthority,
        IProfileActionLeaseCoordinator leaseCoordinator,
        IApprovalGrantStore approvalStore,
        RiskPolicyTable riskPolicy,
        IAgentAuditSink auditSink,
        Func<DateTimeOffset>? clock = null,
        AgentRelayKillSwitchRegistry? killSwitchRegistry = null)
    {
        _capabilityAuthority = capabilityAuthority ?? throw new ArgumentNullException(nameof(capabilityAuthority));
        _leaseCoordinator = leaseCoordinator ?? throw new ArgumentNullException(nameof(leaseCoordinator));
        _approvalStore = approvalStore ?? throw new ArgumentNullException(nameof(approvalStore));
        _riskPolicy = riskPolicy ?? throw new ArgumentNullException(nameof(riskPolicy));
        _auditSink = auditSink ?? throw new ArgumentNullException(nameof(auditSink));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _killSwitchRegistry = killSwitchRegistry;
    }

    /// <summary>
    /// 登记某受控中继身份对应的独立 <see cref="AgentRelayKillSwitch"/>，供总闸执行前核验出网闸门状态。
    /// </summary>
    /// <param name="killSwitch">中继 Kill Switch 实例。</param>
    public void RegisterKillSwitch(AgentRelayKillSwitch killSwitch)
    {
        ArgumentNullException.ThrowIfNull(killSwitch);
        AgentRelayKillSwitchRegistry.ReplaceForProfile(_killSwitches, killSwitch);
    }

    /// <summary>
    /// 基于规范化工具名称与参数 JSON 计算确定性 SHA-256 动作哈希（用于阶段 A <see cref="PreActionGrant"/> 强绑定）。
    /// </summary>
    /// <param name="toolName">规范工具名。</param>
    /// <param name="canonicalArgsJson">规范化工具参数 JSON。</param>
    /// <returns>小写十六进制 SHA-256 哈希。</returns>
    public static string ComputeActionHash(string toolName, string? canonicalArgsJson)
    {
        var input = $"{toolName.Trim().ToLowerInvariant()}|{canonicalArgsJson ?? string.Empty}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
    }

    /// <inheritdoc />
    public async Task<AgentToolExecutionResult> ExecuteAsync(
        AgentToolExecutionRequest request,
        Func<CancellationToken, Task<string>> executor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(executor);

        // 1. 工具清单白名单与 Agent/Admin 模式物理隔离校验
        if (!AgentToolManifest.TryGet(request.ToolName, out var tool) || tool is null)
        {
            return Deny(request, AgentToolTier.Tier3AdminOnly, "tool_not_in_manifest", $"Tool '{request.ToolName}' is not registered in ToolManifest {AgentToolManifest.CurrentVersion}.", []);
        }

        if (request.AgentMode && (!tool.IsAgentExposed || tool.Tier >= AgentToolTier.Tier3AdminOnly))
        {
            return Deny(request, tool.Tier, "tier3_forbidden_in_agent_mode", $"Tool '{tool.Name}' is a Tier 3 admin-only primitive and cannot be called in agent mode.", ["manifest.tier3.blocked"]);
        }

        if (tool.Tier == AgentToolTier.Tier3AdminOnly && !request.RequireEntryPointAdminCheck)
        {
            return Deny(request, tool.Tier, "tier3_entry_check_missing", $"Tier 3 tool '{tool.Name}' requires explicit entry-point admin capability verification.", ["manifest.tier3.entry_missing"]);
        }

        // 2. 进程级 HMAC Capability Token 核验（绑定宿主实例、归属、受众、连接防转交标识、清单版本、环境、代次与中继身份）
        var capResult = _capabilityAuthority.Verify(
            request.CapabilityToken,
            new AgentCapabilityVerificationRequest(
                ExpectedAudience: request.Audience,
                ExpectedHostInstanceNonce: _capabilityAuthority.HostInstanceNonce,
                ExpectedOwnerId: _capabilityAuthority.OwnerId,
                ExpectedConnectionNonce: request.ConnectionNonce,
                RequiredTier: tool.Tier,
                ExpectedManifestVersion: AgentToolManifest.CurrentVersion,
                ExpectedProfileId: request.ProfileId,
                ExpectedSessionGeneration: request.SessionGeneration,
                ExpectedRelayIdentity: request.RelayIdentity,
                RequireInteractiveAuthorization: tool.Tier == AgentToolTier.Tier3AdminOnly,
                NowUtc: _clock()));

        if (!capResult.IsValid)
        {
            return Deny(request, tool.Tier, capResult.ErrorCode ?? "capability_denied", capResult.ErrorMessage ?? "Capability token verification failed.", ["capability.denied"]);
        }

        // 3. 禁止热接管非 Agent 受控模式启动的既有普通浏览器会话（必须自启动起即具备 Relay Kill Switch 与禁 QUIC/PAC）
        if (request.AgentMode && !request.IsAgentControlledSession)
        {
            return Deny(
                request,
                tool.Tier,
                "unmanaged_session_takeover_forbidden",
                "Cannot attach agent tools to an existing non-agent browser session without verified Relay Kill Switch isolation.",
                ["session.must_be_agent_controlled"]);
        }

        // 4. 单环境串行 Action Lease 与恢复后强制重新 observe 校验；只读工具可以不带租约直接调用，Agent 任务自始至终必须持有
        if (tool.RequiresActionLease || request.AgentMode || request.ActionLease is not null)
        {
            var lease = request.ActionLease;
            if (lease is null ||
                !_leaseCoordinator.IsLeaseActive(lease) ||
                lease.ProfileId != request.ProfileId ||
                !string.Equals(lease.SessionId, request.SessionId, StringComparison.Ordinal))
            {
                return Deny(request, tool.Tier, "action_lease_invalid", "A valid active ProfileActionLease for the current session is required.", ["lease.invalid"]);
            }

            if (lease.RequiresReObserve && !string.Equals(tool.Name, "observe_page", StringComparison.OrdinalIgnoreCase))
            {
                return Deny(
                    request,
                    tool.Tier,
                    "reobserve_required_after_resume",
                    "Lease was resumed after pause/approval; caller must invoke 'observe_page' to refresh documentEpoch before interacting.",
                    ["lease.requires_reobserve"]);
            }
        }

        // 5. 独立 Relay Kill Switch 在线事实核验（凡 Agent 模式或目标为 Agent 受控会话，Kill Switch 未就绪或 Heartbeat 过期一律 fail-closed）
        if (request.AgentMode || request.IsAgentControlledSession)
        {
            AgentRelayKillSwitch? killSwitch = null;
            if (!string.IsNullOrWhiteSpace(request.RelayIdentity))
            {
                if (!_killSwitches.TryGetValue(request.RelayIdentity, out killSwitch))
                {
                    killSwitch = _killSwitchRegistry?.TryGetByRelayIdentity(request.RelayIdentity);
                }
            }

            if (killSwitch is null || !killSwitch.IsAllowedNow())
            {
                return Deny(
                    request,
                    tool.Tier,
                    "relay_killswitch_not_armed",
                    "Relay Kill Switch capability heartbeat is expired, revoked, or unbound (fail-closed).",
                    ["relay.killswitch.closed"]);
            }
        }

        // 6. 静态 URL/SSRF 预检（navigate / new_tab）
        if (string.Equals(tool.Name, "navigate", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(tool.Name, "new_tab", StringComparison.OrdinalIgnoreCase))
        {
            var allowBlank = string.Equals(tool.Name, "new_tab", StringComparison.OrdinalIgnoreCase);
            var requiresPublicEgress = request.AgentMode ||
                request.IsAgentControlledSession ||
                request.EnforcePublicEgress ||
                request.Audience == AgentCapabilityAudience.Mcp;
            var allowed = requiresPublicEgress
                ? UrlEgressPolicy.TryValidateNavigationUrl(
                    request.NavigationUrl,
                    request.AllowedDomains,
                    allowBlank,
                    out _,
                    out _,
                    out var navError)
                : IsWebPageAddress(request.NavigationUrl, allowBlank, out navError);
            if (!allowed)
            {
                return Deny(request, tool.Tier, "egress_navigation_blocked", navError ?? "Navigation URL blocked by egress policy.", ["egress.navigation.blocked"]);
            }
        }

        // 7. Agent 指定了元素引用却无法在当前快照中解析出语义时，风险规则无从评估，一律拒绝而不是放行。
        if (request.AgentMode &&
            AgentToolActivation.UsesElementRef(tool.Name) &&
            !string.IsNullOrWhiteSpace(request.RefId) &&
            request.TargetAccessibleName is null &&
            request.TargetRole is null)
        {
            return Deny(
                request,
                tool.Tier,
                "stale_element_ref",
                $"Element ref '{request.RefId}' is not part of the current page snapshot; invoke 'observe_page' and use a fresh ref.",
                ["ref.unresolved"]);
        }

        // 7b. 阶段 A 声明式风险策略表评估 + 一次性 PreActionGrant 消费校验（不含未知 FinalUrl）
        var equivalentToolName = AgentToolActivation.ResolveEquivalentToolName(
            tool.Name,
            request.CanonicalArgsJson,
            request.TargetTag,
            request.TargetRole,
            request.TargetInputType);
        var riskEval = _riskPolicy.EvaluatePreAction(
            tool,
            request.InitialUrl,
            equivalentToolName is null || string.IsNullOrWhiteSpace(request.ImplicitSubmitLabel)
                ? request.TargetAccessibleName
                : $"{request.TargetAccessibleName} {request.ImplicitSubmitLabel}",
            request.TargetRole,
            request.FormActionUrl,
            equivalentToolName);

        if (request.FocusUnidentified && riskEval.EffectiveTier < AgentToolTier.Tier2ApprovalRequired)
        {
            riskEval = new RiskPolicyEvaluation(
                AgentToolTier.Tier2ApprovalRequired,
                RequiresPreActionApproval: true,
                MatchedRuleIds: [.. riskEval.MatchedRuleIds, "focus.unidentified"],
                Reason: "The key press would activate a focused element that is not part of the page snapshot, so its effect cannot be checked.");
        }

        var actionHash = ComputeActionHash(tool.Name, request.CanonicalArgsJson);

        if (riskEval.RequiresPreActionApproval)
        {
            var initialOrigin = ExtractCanonicalOriginOrEmpty(request.InitialUrl);
            var expectedGrant = new PreActionGrant(
                GrantId: request.PreActionGrantId ?? string.Empty,
                RunId: request.RunId,
                StepIndex: request.StepIndex,
                ActionHash: actionHash,
                InitialCanonicalOrigin: initialOrigin,
                InitialUrl: request.InitialUrl ?? string.Empty,
                ProfileId: request.ProfileId,
                SessionId: request.SessionId,
                TargetId: request.TargetId,
                LeaseGeneration: request.ActionLease?.LeaseGeneration ?? 0,
                RefId: request.RefId,
                DocumentEpoch: request.DocumentEpoch,
                ExpectedActionKind: tool.Name,
                RiskTier: riskEval.EffectiveTier,
                IssuedAtUtc: _clock(),
                ExpiresAtUtc: _clock());

            var consumption = _approvalStore.TryConsumePreActionGrant(request.PreActionGrantId, expectedGrant, _clock());
            if (!consumption.Consumed)
            {
                _auditSink.Record(new AgentAuditRecord(
                    _clock(),
                    request.RunId,
                    request.StepIndex,
                    request.ProfileId,
                    request.Audience,
                    _capabilityAuthority.OwnerId,
                    tool.Name,
                    riskEval.EffectiveTier,
                    "approval_required",
                    consumption.ErrorCode,
                    riskEval.MatchedRuleIds,
                    $"{riskEval.Reason} ({consumption.ErrorMessage})"));

                return new AgentToolExecutionResult(
                    Succeeded: false,
                    ApprovalRequired: true,
                    PostNavigationHold: false,
                    EffectiveTier: riskEval.EffectiveTier,
                    ErrorCode: consumption.ErrorCode ?? "approval_required",
                    ErrorMessage: riskEval.Reason ?? consumption.ErrorMessage,
                    ActionHash: actionHash,
                    MatchedRuleIds: riskEval.MatchedRuleIds);
            }
        }

        // 8. 执行底层浏览器动作并强制脱敏输出与记录审计
        try
        {
            var rawOutput = await executor(cancellationToken).ConfigureAwait(false);
            var sanitizedOutput = AgentObservationSanitizer.RedactSecrets(rawOutput);

            if (!request.SkipRoutineAudit)
            {
                _auditSink.Record(new AgentAuditRecord(
                    _clock(),
                    request.RunId,
                    request.StepIndex,
                    request.ProfileId,
                    request.Audience,
                    _capabilityAuthority.OwnerId,
                    tool.Name,
                    riskEval.EffectiveTier,
                    "allowed",
                    null,
                    riskEval.MatchedRuleIds,
                    $"Executed '{tool.Name}' on target '{request.TargetId}' (epoch={request.DocumentEpoch})."));
            }

            return new AgentToolExecutionResult(
                Succeeded: true,
                ApprovalRequired: false,
                PostNavigationHold: false,
                EffectiveTier: riskEval.EffectiveTier,
                ErrorCode: null,
                ErrorMessage: null,
                ActionHash: actionHash,
                MatchedRuleIds: riskEval.MatchedRuleIds,
                SanitizedOutput: sanitizedOutput);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var redactedErr = AgentObservationSanitizer.RedactSecrets(ex.Message);
            var errorCode = ex is TimeoutException or { InnerException: TimeoutException } ? TimedOutErrorCode : "tool_execution_failed";
            if (!request.SkipRoutineAudit)
            {
                _auditSink.Record(new AgentAuditRecord(
                    _clock(),
                    request.RunId,
                    request.StepIndex,
                    request.ProfileId,
                    request.Audience,
                    _capabilityAuthority.OwnerId,
                    tool.Name,
                    riskEval.EffectiveTier,
                    "error",
                    errorCode,
                    riskEval.MatchedRuleIds,
                    redactedErr));
            }

            return new AgentToolExecutionResult(
                Succeeded: false,
                ApprovalRequired: false,
                PostNavigationHold: false,
                EffectiveTier: riskEval.EffectiveTier,
                ErrorCode: errorCode,
                ErrorMessage: redactedErr,
                ActionHash: actionHash,
                MatchedRuleIds: riskEval.MatchedRuleIds);
        }
    }

    /// <inheritdoc />
    public AgentToolExecutionResult EvaluatePostNavigationRecheck(
        AgentToolExecutionRequest request,
        PostNavigationCheckRequest navRequest,
        string? networkReleaseGrantId = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(navRequest);

        var check = _riskPolicy.EvaluatePostNavigation(navRequest);
        if (check.HardBlocked)
        {
            return Deny(
                request,
                AgentToolTier.Tier2ApprovalRequired,
                "post_nav_hard_blocked",
                check.Reason ?? "Post-navigation destination is hard-blocked by egress policy.",
                check.MatchedRuleIds);
        }

        if (check.AllowedWithoutRecheck)
        {
            // 一个网页会加载上百个资源：只记录页面跳转与提交，否则审计里全是无关的图片和脚本。
            if (navRequest is { RequestCheckedSeparately: false } &&
                (navRequest.IsMainFrameNavigation || !IsReadOnlyMethod(navRequest.HttpMethod)))
            {
                _auditSink.Record(new AgentAuditRecord(
                    _clock(),
                    request.RunId,
                    request.StepIndex,
                    request.ProfileId,
                    request.Audience,
                    _capabilityAuthority.OwnerId,
                    request.ToolName,
                    AgentToolTier.Tier1Interaction,
                    "allowed",
                    null,
                    [],
                    $"Post-navigation allowed to '{check.DestinationCanonicalOrigin}'."));
            }

            return new AgentToolExecutionResult(
                Succeeded: true,
                ApprovalRequired: false,
                PostNavigationHold: false,
                EffectiveTier: AgentToolTier.Tier1Interaction,
                ErrorCode: null,
                ErrorMessage: null,
                ActionHash: null,
                MatchedRuleIds: []);
        }

        var expectedNetworkGrant = new NetworkReleaseGrant(
            GrantId: networkReleaseGrantId ?? string.Empty,
            RunId: request.RunId,
            StepIndex: request.StepIndex,
            ProfileId: request.ProfileId,
            SessionId: request.SessionId,
            TargetId: request.TargetId,
            LeaseGeneration: request.ActionLease?.LeaseGeneration ?? 0,
            HttpMethod: navRequest.HttpMethod,
            DestinationCanonicalOrigin: check.DestinationCanonicalOrigin ?? string.Empty,
            DestinationUrl: navRequest.DestinationUrl,
            IssuedAtUtc: _clock(),
            ExpiresAtUtc: _clock());

        var consumed = _approvalStore.TryConsumeNetworkReleaseGrant(networkReleaseGrantId, expectedNetworkGrant, _clock());
        if (consumed.Consumed)
        {
            _auditSink.Record(new AgentAuditRecord(
                _clock(),
                request.RunId,
                request.StepIndex,
                request.ProfileId,
                request.Audience,
                _capabilityAuthority.OwnerId,
                request.ToolName,
                AgentToolTier.Tier2ApprovalRequired,
                "allowed",
                null,
                check.MatchedRuleIds,
                $"Post-navigation released by explicit NetworkReleaseGrant to '{check.DestinationCanonicalOrigin}'."));

            return new AgentToolExecutionResult(
                Succeeded: true,
                ApprovalRequired: false,
                PostNavigationHold: false,
                EffectiveTier: AgentToolTier.Tier2ApprovalRequired,
                ErrorCode: null,
                ErrorMessage: null,
                ActionHash: null,
                MatchedRuleIds: check.MatchedRuleIds);
        }

        _auditSink.Record(new AgentAuditRecord(
            _clock(),
            request.RunId,
            request.StepIndex,
            request.ProfileId,
            request.Audience,
            _capabilityAuthority.OwnerId,
            request.ToolName,
            AgentToolTier.Tier2ApprovalRequired,
            "post_nav_hold",
            consumed.ErrorCode ?? "post_nav_approval_required",
            check.MatchedRuleIds,
            check.Reason));

        return new AgentToolExecutionResult(
            Succeeded: false,
            ApprovalRequired: true,
            PostNavigationHold: true,
            EffectiveTier: AgentToolTier.Tier2ApprovalRequired,
            ErrorCode: consumed.ErrorCode ?? "post_nav_approval_required",
            ErrorMessage: check.Reason ?? consumed.ErrorMessage,
            ActionHash: null,
            MatchedRuleIds: check.MatchedRuleIds);
    }

    /// <summary>
    /// 统一记录拒绝审计并构造拒绝结果。
    /// </summary>
    /// <param name="request">原执行请求。</param>
    /// <param name="tier">工具分级。</param>
    /// <param name="errorCode">错误码。</param>
    /// <param name="errorMessage">脱敏原因。</param>
    /// <param name="matchedRules">命中规则。</param>
    /// <returns>拒绝结果。</returns>
    private AgentToolExecutionResult Deny(
        AgentToolExecutionRequest request,
        AgentToolTier tier,
        string errorCode,
        string errorMessage,
        IReadOnlyList<string> matchedRules)
    {
        var sanitizedMsg = AgentObservationSanitizer.RedactSecrets(errorMessage);
        _auditSink.Record(new AgentAuditRecord(
            _clock(),
            request.RunId,
            request.StepIndex,
            request.ProfileId,
            request.Audience,
            _capabilityAuthority.OwnerId,
            request.ToolName,
            tier,
            "denied",
            errorCode,
            matchedRules,
            sanitizedMsg));

        return new AgentToolExecutionResult(
            Succeeded: false,
            ApprovalRequired: false,
            PostNavigationHold: false,
            EffectiveTier: tier,
            ErrorCode: errorCode,
            ErrorMessage: sanitizedMsg,
            ActionHash: null,
            MatchedRuleIds: matchedRules);
    }

    /// <summary>
    /// 判断 HTTP 方法是否只读取内容。
    /// </summary>
    /// <param name="method">HTTP 方法。</param>
    /// <returns>不会改动服务器数据时返回 <see langword="true"/>。</returns>
    internal static bool IsReadOnlyMethod(string? method) =>
        string.IsNullOrWhiteSpace(method) || method.Trim().ToUpperInvariant() is "GET" or "HEAD" or "OPTIONS";

    /// <summary>
    /// 校验普通用户环境打开的地址是否为合法 HTTP(S) 网页地址（禁止 <c>file://</c>、<c>javascript:</c> 等非网页协议）。
    /// </summary>
    /// <param name="rawUrl">待检验地址。</param>
    /// <param name="allowAboutBlank">是否允许 <c>about:blank</c>。</param>
    /// <param name="error">失败原因。</param>
    /// <returns>合法网页地址时返回 <see langword="true"/>。</returns>
    private static bool IsWebPageAddress(string? rawUrl, bool allowAboutBlank, out string? error)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            if (allowAboutBlank)
            {
                error = null;
                return true;
            }

            error = "Navigation URL is required.";
            return false;
        }

        var trimmed = rawUrl.Trim();
        if (allowAboutBlank && string.Equals(trimmed, "about:blank", StringComparison.OrdinalIgnoreCase))
        {
            error = null;
            return true;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            error = "Only http:// and https:// web page URLs are allowed.";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// 安全提取初始 URL 的规范来源字符串（解析失败或 <c>about:blank</c> 返回空串）。
    /// </summary>
    /// <param name="rawUrl">初始页面 URL。</param>
    /// <returns>规范来源字符串。</returns>
    private static string ExtractCanonicalOriginOrEmpty(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl) ||
            !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri) ||
            (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            return string.Empty;
        }

        return RiskPolicyTable.FormatCanonicalOrigin(uri);
    }
}
