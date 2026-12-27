using System.Collections.Concurrent;
using System.Globalization;

namespace IslesBrowser.Core.Agent;

/// <summary>
/// 版本化声明式风险策略表：负责阶段 A 执行前语义/表单评估、阶段 B 执行后导航/非幂等网络副作用复核，
/// 并内置线程安全的策略命中、误报（用户显式放行）与漏报（后置拦截）脱敏指标统计。
/// </summary>
public sealed class RiskPolicyTable
{
    /// <summary>
    /// 默认风险策略表版本号。
    /// </summary>
    public const string DefaultVersion = "1.0";

    /// <summary>
    /// 支付、结账与转账类规则的标识；命中它的动作在批准后还须核对整页金额。
    /// </summary>
    public const string PaymentRuleId = "risk.payment.action";

    private readonly IReadOnlyList<RiskPolicyRule> _rules;
    private readonly ConcurrentDictionary<string, long> _ruleHitCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _falsePositiveOverrides = new(StringComparer.OrdinalIgnoreCase);
    private long _postNavigationCatches;

    /// <summary>
    /// 使用指定版本与规则集初始化声明式风险策略表。
    /// </summary>
    /// <param name="version">策略表版本号。</param>
    /// <param name="rules">规则列表。</param>
    public RiskPolicyTable(string version, IReadOnlyList<RiskPolicyRule> rules)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(rules);
        Version = version.Trim();
        _rules = rules;
    }

    /// <summary>
    /// 获取策略表版本号。
    /// </summary>
    public string Version { get; }

    /// <summary>
    /// 获取规则列表。
    /// </summary>
    public IReadOnlyList<RiskPolicyRule> Rules => _rules;

    /// <summary>
    /// 获取阶段 B 后置网络复核截获到的高危跳转/副作用累计次数（用于度量阶段 A 漏报率）。
    /// </summary>
    public long PostNavigationCatchCount => Volatile.Read(ref _postNavigationCatches);

    /// <summary>
    /// 创建内置默认风险策略表（覆盖支付、删除/注销、表单提交、外部发布、凭据/权限变更及原生弹窗与上传）。
    /// </summary>
    /// <returns>默认 <see cref="RiskPolicyTable"/> 实例。</returns>
    public static RiskPolicyTable CreateDefault() =>
        new(
            DefaultVersion,
            [
                new RiskPolicyRule(
                    PaymentRuleId,
                    "payment",
                    AgentToolTier.Tier2ApprovalRequired,
                    ["click", "double_click", "submit_form", "press_key"],
                    ["pay", "checkout", "purchase", "buy now", "place order", "transfer", "wire", "withdraw", "支付", "付款", "结账", "下单", "转账", "提现", "充值"],
                    ["/checkout", "/pay", "/payment", "/paynow", "/paypal", "/payout", "/billing", "/transfer", "/withdraw"],
                    "Action targets a payment, checkout, or fund transfer operation."),
                new RiskPolicyRule(
                    "risk.destructive.action",
                    "destructive",
                    AgentToolTier.Tier2ApprovalRequired,
                    ["click", "double_click", "submit_form", "press_key"],
                    ["delete", "remove", "destroy", "revoke", "terminate", "deactivate", "close account", "unsubscribe", "删除", "移除", "注销", "销毁", "清空", "解绑", "吊销"],
                    ["/delete", "/remove", "/revoke", "/destroy", "/close-account"],
                    "Action targets a destructive deletion, revocation, or account removal operation."),
                new RiskPolicyRule(
                    "risk.publish.submit",
                    "submit",
                    AgentToolTier.Tier2ApprovalRequired,
                    ["click", "double_click", "submit_form"],
                    ["publish", "post", "send", "broadcast", "confirm order", "approve", "发布", "发送", "提交订单", "确认提交", "群发", "审批通过"],
                    ["/publish", "/submit", "/approve"],
                    "Action publishes external content or submits an irreversible business operation."),
                new RiskPolicyRule(
                    "risk.auth.credential",
                    "auth",
                    AgentToolTier.Tier2ApprovalRequired,
                    ["click", "double_click", "submit_form", "type"],
                    ["change password", "reset password", "api key", "secret key", "2fa", "mfa", "totp", "修改密码", "重置密码", "验证码", "双重验证", "安全密钥"],
                    ["/security", "/password", "/tokens", "/api-keys", "/mfa", "/2fa"],
                    "Action touches authentication credentials, API keys, or security settings."),
            ]);

    /// <summary>
    /// 阶段 A：结合工具固有安全等级与元素语义、目标角色、表单 <c>action</c> 及初始页面 URL 评估动作风险。
    /// </summary>
    /// <param name="tool">工具清单定义。</param>
    /// <param name="initialUrl">当前页面初始 URL。</param>
    /// <param name="targetAccessibleName">目标元素无障碍名称/可见文本。</param>
    /// <param name="targetRole">目标元素角色（如 <c>button</c>、<c>submit</c>）。</param>
    /// <param name="formActionUrl">可选表单提交目标 URL。</param>
    /// <param name="equivalentToolName">
    /// 可选等效工具名（见 <see cref="AgentToolActivation"/>）；提供时，适用于该工具的规则同样生效。
    /// </param>
    /// <returns>评估结果。</returns>
    public RiskPolicyEvaluation EvaluatePreAction(
        AgentToolDefinition tool,
        string? initialUrl,
        string? targetAccessibleName,
        string? targetRole,
        string? formActionUrl,
        string? equivalentToolName = null)
    {
        ArgumentNullException.ThrowIfNull(tool);

        if (tool.Tier == AgentToolTier.Tier3AdminOnly)
        {
            return new RiskPolicyEvaluation(
                AgentToolTier.Tier3AdminOnly,
                RequiresPreActionApproval: false,
                MatchedRuleIds: ["manifest.tier3.admin"],
                Reason: "Tool is restricted to Tier 3 admin capability.");
        }

        var matched = new List<string>();
        var reasons = new List<string>();
        var effectiveTier = tool.Tier;

        if (tool.Tier == AgentToolTier.Tier2ApprovalRequired)
        {
            matched.Add("manifest.tier2.default");
            reasons.Add($"Tool '{tool.Name}' requires explicit pre-action approval by manifest policy.");
        }

        var combinedSemantic = $"{targetAccessibleName ?? string.Empty} {targetRole ?? string.Empty}".Trim();
        var combinedPath = $"{initialUrl ?? string.Empty} {formActionUrl ?? string.Empty}".Trim();

        for (var i = 0; i < _rules.Count; i++)
        {
            var rule = _rules[i];
            if (rule.ToolNames.Count > 0 &&
                !rule.ToolNames.Any(t =>
                    string.Equals(t, tool.Name, StringComparison.OrdinalIgnoreCase) ||
                    (equivalentToolName is not null && string.Equals(t, equivalentToolName, StringComparison.OrdinalIgnoreCase))))
            {
                continue;
            }

            var semanticHit = !string.IsNullOrEmpty(combinedSemantic) &&
                              rule.SemanticKeywords.Any(k => combinedSemantic.Contains(k, StringComparison.OrdinalIgnoreCase));
            var pathHit = !string.IsNullOrEmpty(combinedPath) &&
                          rule.UrlPathKeywords.Any(k => ContainsPathKeyword(combinedPath, k));

            // 表单 action 显式命中敏感路径或按钮语义命中敏感关键词时升级至目标级别。
            if (semanticHit || (!string.IsNullOrWhiteSpace(formActionUrl) && pathHit))
            {
                matched.Add(rule.RuleId);
                reasons.Add(rule.Reason);
                _ruleHitCounts.AddOrUpdate(rule.RuleId, 1, static (_, c) => c + 1);
                if (rule.TargetTier > effectiveTier)
                {
                    effectiveTier = rule.TargetTier;
                }
            }
        }

        var requiresApproval = effectiveTier == AgentToolTier.Tier2ApprovalRequired;
        return new RiskPolicyEvaluation(
            effectiveTier,
            requiresApproval,
            matched,
            reasons.Count > 0 ? string.Join(" ", reasons.Distinct(StringComparer.Ordinal)) : null);
    }

    /// <summary>
    /// 阶段 B：复核动作执行后实际触发的导航跳转、重定向落点或非幂等网络请求。
    /// 违反硬 SSRF/协议规则时直接 <c>HardBlocked</c>；跨敏感域、超出初始来源且具副作用、或命中敏感端点时强制 Hold 并转人工二次审批。
    /// </summary>
    /// <param name="request">后置导航/网络复核请求。</param>
    /// <returns>复核决策。</returns>
    public PostNavigationCheckResult EvaluatePostNavigation(PostNavigationCheckRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!UrlEgressPolicy.TryValidateNavigationUrl(
                request.DestinationUrl,
                request.AllowedDomains,
                allowAboutBlank: false,
                out var destUri,
                out _,
                out var egressError) || destUri is null)
        {
            return new PostNavigationCheckResult(
                AllowedWithoutRecheck: false,
                HardBlocked: true,
                RequiresHoldAndApproval: false,
                DestinationCanonicalOrigin: null,
                MatchedRuleIds: ["egress.ssrf.or.domain.blocked"],
                Reason: egressError ?? "Destination URL blocked by egress policy.");
        }

        var destOrigin = FormatCanonicalOrigin(destUri);
        var matched = new List<string>();
        var reasons = new List<string>();
        var method = string.IsNullOrWhiteSpace(request.HttpMethod)
            ? "GET"
            : request.HttpMethod.Trim().ToUpperInvariant();

        var originChanged = !string.IsNullOrWhiteSpace(request.InitialCanonicalOrigin) &&
                            !string.Equals(NormalizeInitialOrigin(request.InitialCanonicalOrigin), destOrigin, StringComparison.OrdinalIgnoreCase);

        var isNonIdempotent = method is "POST" or "PUT" or "DELETE" or "PATCH";

        // 只是打开页面时不看查询参数：“登录?next=/checkout”并不是在付款。
        var sensitivePart = isNonIdempotent ? destUri.PathAndQuery : destUri.AbsolutePath;

        if (request is { RequestCheckedSeparately: false, IsPageAsset: false })
        {
            for (var i = 0; i < _rules.Count; i++)
            {
                var rule = _rules[i];
                if (rule.UrlPathKeywords.Any(k => ContainsPathKeyword(sensitivePart, k)))
                {
                    matched.Add($"post.{rule.RuleId}");
                    reasons.Add($"Post-action destination hit sensitive endpoint ({rule.Category}): {destOrigin}{destUri.AbsolutePath}.");
                }
            }

            if (isNonIdempotent && originChanged)
            {
                matched.Add("post.cross_origin.non_idempotent");
                reasons.Add($"Cross-origin non-idempotent {method} request to '{destOrigin}' requires post-action approval.");
            }
            else if (isNonIdempotent && matched.Count > 0)
            {
                matched.Add("post.sensitive.non_idempotent");
                reasons.Add($"Non-idempotent {method} request targeting sensitive endpoint requires approval.");
            }
        }

        if (request.IsDownload)
        {
            matched.Add("post.unexpected_download");
            reasons.Add($"Action triggered a file download from '{destOrigin}'.");
        }

        if (matched.Count > 0)
        {
            Interlocked.Increment(ref _postNavigationCatches);
            return new PostNavigationCheckResult(
                AllowedWithoutRecheck: false,
                HardBlocked: false,
                RequiresHoldAndApproval: true,
                DestinationCanonicalOrigin: destOrigin,
                MatchedRuleIds: matched,
                Reason: string.Join(" ", reasons.Distinct(StringComparer.Ordinal)));
        }

        return new PostNavigationCheckResult(
            AllowedWithoutRecheck: true,
            HardBlocked: false,
            RequiresHoldAndApproval: false,
            DestinationCanonicalOrigin: destOrigin,
            MatchedRuleIds: [],
            Reason: null);
    }

    /// <summary>
    /// 记录一次人工审批将某规则显式放行的脱敏误报指标（用于持续校准策略表）。
    /// </summary>
    /// <param name="ruleId">被人工放行的规则 ID。</param>
    public void RecordUserOverrideFalsePositive(string ruleId)
    {
        if (!string.IsNullOrWhiteSpace(ruleId))
        {
            _falsePositiveOverrides.AddOrUpdate(ruleId.Trim(), 1, static (_, c) => c + 1);
        }
    }

    /// <summary>
    /// 获取各规则累计命中次数快照。
    /// </summary>
    /// <returns>规则 ID 到命中次数的只读字典。</returns>
    public IReadOnlyDictionary<string, long> GetRuleHitSnapshot() =>
        new Dictionary<string, long>(_ruleHitCounts, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 获取各规则累计用户放行（误报校准）次数快照。
    /// </summary>
    /// <returns>规则 ID 到放行次数的只读字典。</returns>
    public IReadOnlyDictionary<string, long> GetFalsePositiveOverrideSnapshot() =>
        new Dictionary<string, long>(_falsePositiveOverrides, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 将绝对 HTTP(S) URI 格式化为统一的小写规范来源字符串（<c>scheme://host:port</c>）。
    /// </summary>
    /// <param name="uri">已校验的绝对 URI。</param>
    /// <returns>规范来源字符串。</returns>
    public static string FormatCanonicalOrigin(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return $"{uri.Scheme.ToLowerInvariant()}://{uri.IdnHost.ToLowerInvariant()}:{uri.Port.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// 判断地址中是否出现完整的敏感路径词：<c>/pay</c> 匹配 <c>/pay</c>、<c>/pay-now</c>、<c>/payOrder</c>，不匹配 <c>/payload.js</c>。
    /// </summary>
    /// <param name="url">地址，或地址的路径部分。</param>
    /// <param name="keyword">以斜杠开头的路径词。</param>
    /// <returns>出现完整路径词（或其复数形式）时返回 <see langword="true"/>。</returns>
    private static bool ContainsPathKeyword(string url, string keyword)
    {
        for (var at = url.IndexOf(keyword, StringComparison.OrdinalIgnoreCase);
             at >= 0;
             at = url.IndexOf(keyword, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            var rest = url.AsSpan(at + keyword.Length);
            if (rest.Length > 0 && rest[0] is 's' or 'S')
            {
                rest = rest[1..];
            }

            if (rest.Length == 0 || !char.IsAsciiLetterLower(rest[0]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 将初始来源统一为 <see cref="FormatCanonicalOrigin"/> 的写法，使省略默认端口的 <c>https://host</c> 与 <c>https://host:443</c> 视为同源；
    /// 无法解析时原样返回，后续比较必然不等，仍按跨域处理。
    /// </summary>
    /// <param name="origin">调用方提供的初始来源。</param>
    /// <returns>规范来源字符串或去除首尾空白的原文。</returns>
    private static string NormalizeInitialOrigin(string origin)
    {
        var trimmed = origin.Trim();
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
               (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            ? FormatCanonicalOrigin(uri)
            : trimmed;
    }
}
