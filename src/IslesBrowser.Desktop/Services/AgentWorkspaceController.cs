using System.Collections.Concurrent;
using System.Threading.Channels;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Infrastructure.Agent;

namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 桌面端内置 Agent 工作台无 UI 应用控制器：
/// 编排 AI 模型 Provider（DPAPI 凭据隔离）、技能持久化、受控浏览器会话启动（绑定真实 Relay Kill Switch）、
/// 有界背压流式事件节流分发（50ms 批处理）以及高危审批代次校验、暂停接管与优雅取消。
/// </summary>
public sealed class AgentWorkspaceController : IDisposable
{
    private const int EventChannelCapacity = 256;
    private static readonly TimeSpan UiFlushInterval = TimeSpan.FromMilliseconds(50);

    private readonly WorkspaceController _workspace;
    private readonly IAgentRepository _repository;
    private readonly IAgentSecretStore _secretStore;
    private readonly ILlmProvider _llmProvider;
    private readonly IProfileActionLeaseCoordinator _leaseCoordinator;
    private readonly IApprovalGrantStore _approvalStore;
    private readonly RiskPolicyTable _riskPolicy;
    private readonly IAgentAuditSink _auditSink;
    private readonly IAgentArtifactStore _artifactStore;
    private readonly AgentRelayKillSwitchRegistry _killSwitchRegistry;
    private readonly ISidePanelHostRegistrar? _sidePanelRegistrar;
    private readonly Func<AgentRelayKillSwitch, ICdpSessionHub> _hubFactory;
    private readonly AgentHostSecurityContext _hostContext;
    private readonly bool _ownsHostContext;
    private readonly BrowserToolRuntime _toolRuntime;
    private readonly IAgentOrchestrator _orchestrator;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _activeRunCts = new();
    private readonly ConcurrentDictionary<Guid, AgentUiEvent> _activeRunStates = new();
    private readonly ConcurrentDictionary<Guid, Task> _inFlightRuns = new();
    private readonly CancellationTokenSource _shutdownCts = new();
    private int _disposed;

    /// <summary>
    /// 初始化桌面端 Agent 工作台控制器。
    /// </summary>
    /// <param name="workspace">基础桌面工作区控制器。</param>
    /// <param name="repository">SQLite v5 Agent 仓储。</param>
    /// <param name="secretStore">DPAPI 独立密钥存储。</param>
    /// <param name="llmProvider">流式模型客户端。</param>
    /// <param name="leaseCoordinator">单环境串行动作租约协调器。</param>
    /// <param name="approvalStore">一次性高危审批授权存储。</param>
    /// <param name="riskPolicy">风险策略表。</param>
    /// <param name="auditSink">脱敏审计接收器。</param>
    /// <param name="artifactStore">沙箱产物存储。</param>
    /// <param name="killSwitchRegistry">进程内活跃 Relay Kill Switch 注册表。</param>
    /// <param name="hostContext">可选共享宿主安全上下文（确保桌面端与 Side Panel 扩展共享同一 HMAC 验签根）。</param>
    /// <param name="sidePanelRegistrar">可选形态 2 Native Messaging 宿主显式 Opt-In 注册与清理器。</param>
    /// <param name="hubFactory">可选 CDP 会话中心工厂（供测试注入受控模拟实现）。</param>
    /// <param name="orchestratorOverride">可选编排器覆盖（供 UI 单元测试注入确定性编排器）。</param>
    /// <param name="sharedToolRuntime">可选宿主共享的唯一浏览器工具执行总闸（与本地 API 与 Side Panel 共享同一套安全事实源）。</param>
    public AgentWorkspaceController(
        WorkspaceController workspace,
        IAgentRepository repository,
        IAgentSecretStore secretStore,
        ILlmProvider llmProvider,
        IProfileActionLeaseCoordinator leaseCoordinator,
        IApprovalGrantStore approvalStore,
        RiskPolicyTable riskPolicy,
        IAgentAuditSink auditSink,
        IAgentArtifactStore artifactStore,
        AgentRelayKillSwitchRegistry killSwitchRegistry,
        AgentHostSecurityContext? hostContext = null,
        ISidePanelHostRegistrar? sidePanelRegistrar = null,
        Func<AgentRelayKillSwitch, ICdpSessionHub>? hubFactory = null,
        IAgentOrchestrator? orchestratorOverride = null,
        BrowserToolRuntime? sharedToolRuntime = null)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _secretStore = secretStore ?? throw new ArgumentNullException(nameof(secretStore));
        _llmProvider = llmProvider ?? throw new ArgumentNullException(nameof(llmProvider));
        _leaseCoordinator = leaseCoordinator ?? throw new ArgumentNullException(nameof(leaseCoordinator));
        _approvalStore = approvalStore ?? throw new ArgumentNullException(nameof(approvalStore));
        _riskPolicy = riskPolicy ?? throw new ArgumentNullException(nameof(riskPolicy));
        _auditSink = auditSink ?? throw new ArgumentNullException(nameof(auditSink));
        _artifactStore = artifactStore ?? throw new ArgumentNullException(nameof(artifactStore));
        _killSwitchRegistry = killSwitchRegistry ?? throw new ArgumentNullException(nameof(killSwitchRegistry));
        _sidePanelRegistrar = sidePanelRegistrar;
        _hubFactory = hubFactory ?? (ks => new CdpSessionHub(ks));
        _ownsHostContext = hostContext is null;
        _hostContext = hostContext ?? new AgentHostSecurityContext("desktop");
        _toolRuntime = sharedToolRuntime ?? new BrowserToolRuntime(
            _hostContext.CapabilityAuthority,
            _leaseCoordinator,
            _approvalStore,
            _riskPolicy,
            _auditSink,
            killSwitchRegistry: _killSwitchRegistry);
        _orchestrator = orchestratorOverride ?? new AgentOrchestrator(
            _llmProvider,
            _toolRuntime,
            _leaseCoordinator,
            _approvalStore,
            _repository,
            _artifactStore);
    }

    /// <summary>
    /// 桌面端 AwAUI 工作台与浏览器内 Side Panel 共享的双向 Agent 实时事件总线
    /// （任何一端发起任务、审批、暂停、恢复或完成均同步广播至两端）。
    /// </summary>
    public event Action<IReadOnlyList<AgentUiEvent>>? GlobalAgentEventsPublished;

    /// <summary>在用户显式开启形态 2 浏览器内置 Side Panel 时执行 Native Messaging 宿主注册（失败 Fail-Closed）。</summary>
    /// <param name="error">失败原因说明。</param>
    /// <returns>注册成功返回 <see langword="true"/>。</returns>
    public bool TryEnableSidePanelOptIn(out string? error)
    {
        if (_sidePanelRegistrar is null)
        {
            error = "Side Panel native host registrar is not configured.";
            return false;
        }

        return _sidePanelRegistrar.TryEnsureRegistered(out error);
    }

    /// <summary>
    /// 启动时恢复用户上次的形态 2 开关：注册项仍在时重新生成宿主清单（软件更新或换过安装位置后，旧清单会指向不存在的程序）。
    /// </summary>
    /// <returns>之前已开启且宿主仍可用返回 <see langword="true"/>。</returns>
    public bool TryRestoreSidePanelOptIn() =>
        _sidePanelRegistrar?.IsRegistered() == true && _sidePanelRegistrar.TryEnsureRegistered(out _);

    /// <summary>用户关闭形态 2 Opt-In 时同步清理当前用户 Native Messaging 宿主注册项。</summary>
    public void DisableSidePanelOptIn() => _sidePanelRegistrar?.Unregister();

    /// <summary>
    /// 启动时整理任务记录：把上次异常退出时没结束的任务标为失败，并清理过期的历史与截图。
    /// 只能由持有宿主锁的进程在任何任务开始之前调用，否则会把正在进行的任务误标为失败。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>整理完成后的异步任务。</returns>
    public Task RunStartupMaintenanceAsync(CancellationToken cancellationToken = default) =>
        AgentRunMaintenance.RunAsync(_repository, _artifactStore, cancellationToken);

    /// <summary>清除全部已结束任务的记录与截图；正在进行的任务保留。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>删除的任务条数。</returns>
    public Task<int> ClearFinishedRunsAsync(CancellationToken cancellationToken = default) =>
        _repository.PurgeExpiredRunsAsync(DateTimeOffset.UtcNow, _artifactStore, cancellationToken);

    /// <summary>退出前取消全部进行中的任务，并限时等待它们写完最终状态。</summary>
    /// <param name="timeout">最长等待时间。</param>
    /// <returns>全部任务结束或等待超时后的异步任务。</returns>
    public async Task CancelAllRunsAsync(TimeSpan timeout)
    {
        await _shutdownCts.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(_inFlightRuns.Values).WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 个别任务卡住时不再等待：后面停止浏览器会话会让它们一并结束。
        }
    }

    /// <summary>加载 Agent 工作台所需全部基础数据快照。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>聚合快照。</returns>
    public async Task<AgentWorkspaceSnapshot> LoadSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var providers = await _repository.ListProvidersAsync(cancellationToken).ConfigureAwait(false);
        var skills = await _repository.ListSkillsAsync(cancellationToken).ConfigureAwait(false);
        var runs = await _repository.ListRunsAsync(50, cancellationToken).ConfigureAwait(false);
        var operators = await _repository.ListOperatorsAsync(cancellationToken).ConfigureAwait(false);
        return new AgentWorkspaceSnapshot(providers, skills, runs, operators);
    }

    /// <summary>按任务 ID 加载步骤审计明细列表。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>步骤列表。</returns>
    public Task<IReadOnlyList<AgentRunStep>> LoadRunStepsAsync(Guid runId, CancellationToken cancellationToken = default) =>
        _repository.ListStepsAsync(runId, cancellationToken);

    /// <summary>
    /// 新增或更新 AI 供应商：API Key 只加密写入独立 DPAPI 存储，SQLite 仅保存不透明 <c>secret_ref</c>；
    /// 更新时名称、接口地址与密钥引用会同步到该供应商下的全部模型。
    /// </summary>
    /// <param name="operatorId">要更新的供应商 ID；为 <see langword="null"/> 时新增。</param>
    /// <param name="name">显示名称。</param>
    /// <param name="baseUrl">OpenAI 兼容接口地址。</param>
    /// <param name="rawApiKey">可选明文 API Key；更新时留空表示沿用已保存的密钥。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已保存的供应商及刷新后的聚合快照。</returns>
    public async Task<(AgentOperatorConfig Saved, AgentWorkspaceSnapshot Snapshot)> SaveOperatorAsync(
        Guid? operatorId,
        string name,
        string baseUrl,
        string? rawApiKey,
        CancellationToken cancellationToken = default)
    {
        AgentOperatorConfig? existing = null;
        if (operatorId is Guid id)
        {
            existing = await _repository.GetOperatorAsync(id, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Operator '{id:D}' was not found.");
        }

        var now = DateTimeOffset.UtcNow;
        var draft = new AgentOperatorConfig(
            existing?.Id ?? Guid.NewGuid(),
            name,
            baseUrl,
            existing?.SecretRef,
            existing?.CreatedAtUtc ?? now,
            now).NormalizeAndValidate();

        string? newSecretRef = null;
        if (!string.IsNullOrWhiteSpace(rawApiKey))
        {
            newSecretRef = await _secretStore.StoreAsync(rawApiKey.Trim(), cancellationToken).ConfigureAwait(false);
        }

        AgentOperatorConfig saved;
        try
        {
            saved = await _repository.UpsertOperatorAsync(
                newSecretRef is null ? draft : draft with { SecretRef = newSecretRef },
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (newSecretRef is not null)
            {
                await _secretStore.RevokeAsync(newSecretRef, CancellationToken.None).ConfigureAwait(false);
            }

            throw;
        }

        // 新密钥引用已落盘并同步到全部模型后，才吊销旧密钥。
        if (newSecretRef is not null && existing?.SecretRef is { Length: > 0 } oldSecretRef)
        {
            await _secretStore.RevokeAsync(oldSecretRef, CancellationToken.None).ConfigureAwait(false);
        }

        return (saved, await LoadSnapshotAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>删除指定 AI 供应商及其下全部模型，成功后再吊销不再使用的 DPAPI 密钥引用。</summary>
    /// <param name="operatorId">供应商 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>刷新后的聚合快照。</returns>
    public async Task<AgentWorkspaceSnapshot> DeleteOperatorAsync(
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        var existing = await _repository.GetOperatorAsync(operatorId, cancellationToken).ConfigureAwait(false);
        await _repository.DeleteOperatorAsync(operatorId, cancellationToken).ConfigureAwait(false);
        await RevokeUnusedSecretAsync(existing?.SecretRef).ConfigureAwait(false);
        return await LoadSnapshotAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 在记录删除之后吊销其密钥引用；仍有别的供应商或模型使用同一引用时保留。
    /// 先删记录再吊销，删除失败时不会留下一条没有密钥的记录。
    /// </summary>
    /// <param name="secretRef">已删除记录的密钥引用。</param>
    /// <returns>吊销完成后的异步任务。</returns>
    private async Task RevokeUnusedSecretAsync(string? secretRef)
    {
        if (string.IsNullOrWhiteSpace(secretRef))
        {
            return;
        }

        var operators = await _repository.ListOperatorsAsync(CancellationToken.None).ConfigureAwait(false);
        var models = await _repository.ListProvidersAsync(CancellationToken.None).ConfigureAwait(false);
        if (operators.All(o => !string.Equals(o.SecretRef, secretRef, StringComparison.Ordinal)) &&
            models.All(m => !string.Equals(m.SecretRef, secretRef, StringComparison.Ordinal)))
        {
            await _secretStore.RevokeAsync(secretRef, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>在指定供应商下添加一个模型，直接沿用供应商的接口地址与密钥引用；模型已存在时原样返回，不重复创建。</summary>
    /// <param name="operatorId">所属供应商 ID。</param>
    /// <param name="model">模型标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>模型配置及刷新后的模型列表。</returns>
    public async Task<(AgentProviderConfig Model, IReadOnlyList<AgentProviderConfig> All)> AddOperatorModelAsync(
        Guid operatorId,
        string model,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var owner = await _repository.GetOperatorAsync(operatorId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Operator '{operatorId:D}' was not found.");

        var modelId = model.Trim();
        var current = await _repository.ListProvidersAsync(cancellationToken).ConfigureAwait(false);
        var duplicate = current.FirstOrDefault(p => p.OperatorId == operatorId && string.Equals(p.Model, modelId, StringComparison.Ordinal));
        if (duplicate is not null)
        {
            return (duplicate, current);
        }

        var created = await _repository.CreateProviderAsync(
            new AgentProviderDraft(owner.Name, "openai-compatible", owner.BaseUrl, modelId, owner.SecretRef, OperatorId: owner.Id),
            cancellationToken).ConfigureAwait(false);
        return (created, await _repository.ListProvidersAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>删除指定模型；供应商的密钥由其下模型共用，因此仅独立模型会同步吊销自己的 DPAPI 密钥引用。</summary>
    /// <param name="providerId">模型 Provider ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>刷新后的模型列表。</returns>
    public async Task<IReadOnlyList<AgentProviderConfig>> DeleteProviderAsync(
        Guid providerId,
        CancellationToken cancellationToken = default)
    {
        var existing = await _repository.GetProviderAsync(providerId, cancellationToken).ConfigureAwait(false);
        await _repository.DeleteProviderAsync(providerId, cancellationToken).ConfigureAwait(false);
        if (existing is { OperatorId: null })
        {
            await RevokeUnusedSecretAsync(existing.SecretRef).ConfigureAwait(false);
        }

        return await _repository.ListProvidersAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>向指定 AI 模型 Provider 发送最小连通性测试请求。</summary>
    /// <param name="providerId">Provider ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>连通结果与摘要消息。</returns>
    public async Task<(bool Succeeded, string Message)> TestProviderConnectionAsync(
        Guid providerId,
        CancellationToken cancellationToken = default)
    {
        var provider = await _repository.GetProviderAsync(providerId, cancellationToken).ConfigureAwait(false);
        if (provider is null)
        {
            return (false, "Provider not found.");
        }

        return await _llmProvider.TestConnectionAsync(provider, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>将当前自然语言目标与域名策略保存为可复用技能。</summary>
    /// <param name="name">技能名称。</param>
    /// <param name="promptTemplate">目标提示词模板。</param>
    /// <param name="allowedDomains">允许域名列表。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>保存后的技能与刷新列表。</returns>
    public async Task<(AgentSkill Saved, IReadOnlyList<AgentSkill> All)> SaveSkillAsync(
        string name,
        string promptTemplate,
        IReadOnlyList<string> allowedDomains,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(promptTemplate);
        var now = DateTimeOffset.UtcNow;
        var domains = allowedDomains ?? [];
        var trimmedName = name.Trim();
        var trimmedPrompt = promptTemplate.Trim();
        var hash = AgentSkill.ComputeContentSha256(trimmedName, "1.0.0", "local-user", "local", trimmedPrompt, domains, "standard");
        var skill = new AgentSkill(
            Guid.NewGuid(),
            trimmedName,
            "1.0.0",
            "local-user",
            "local",
            trimmedPrompt,
            domains,
            "standard",
            hash,
            null,
            null,
            now,
            now);
        var saved = await _repository.UpsertSkillAsync(skill, cancellationToken).ConfigureAwait(false);
        var all = await _repository.ListSkillsAsync(cancellationToken).ConfigureAwait(false);
        return (saved, all);
    }

    /// <summary>删除指定技能并返回刷新后的技能列表。</summary>
    /// <param name="skillId">技能 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>刷新后的技能列表。</returns>
    public async Task<IReadOnlyList<AgentSkill>> DeleteSkillAsync(Guid skillId, CancellationToken cancellationToken = default)
    {
        await _repository.DeleteSkillAsync(skillId, cancellationToken).ConfigureAwait(false);
        return await _repository.ListSkillsAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 启动单环境内置 Agent 任务：
    /// 自动校验或以 <c>AgentControlled=true</c>（含真实 <see cref="AgentEgressRelay"/> Kill Switch 与可选浏览器内侧边栏）拉起浏览器，
    /// 经由有界 <see cref="Channel{T}"/>（50ms 批节流）向 UI 派发流式状态与审批事件。
    /// </summary>
    /// <param name="profile">目标浏览器环境。</param>
    /// <param name="kernel">已定位的 Chromium 内核信息。</param>
    /// <param name="provider">所选 AI 模型 Provider。</param>
    /// <param name="goal">用户自然语言目标。</param>
    /// <param name="allowedDomains">已解析的出网域名策略。</param>
    /// <param name="enableSidePanel">是否同时为该环境挂载零侵入浏览器内置 Agent 侧边栏（形态 2）。</param>
    /// <param name="onBatchEvents">50ms 节流合并后的 UI 事件批处理回调。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>最终结束的任务运行记录。</returns>
    public async Task<AgentRun> StartAgentRunAsync(
        BrowserProfile profile,
        KernelInfo kernel,
        AgentProviderConfig provider,
        string goal,
        AllowedDomainSet allowedDomains,
        bool enableSidePanel,
        Action<IReadOnlyList<AgentUiEvent>> onBatchEvents,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(goal);
        ArgumentNullException.ThrowIfNull(allowedDomains);
        ArgumentNullException.ThrowIfNull(onBatchEvents);

        if (enableSidePanel && _sidePanelRegistrar is not null && !_sidePanelRegistrar.TryEnsureRegistered(out var regError))
        {
            throw new InvalidOperationException(regError ?? "Failed to register Side Panel native messaging host.");
        }

        var launchOptions = new ProfileLaunchOptions(
            EnableRemoteDebugging: true,
            AgentControlled: true,
            AgentAllowedDomains: allowedDomains,
            EnableAgentSidePanel: enableSidePanel);

        using var launchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdownCts.Token);
        var launchResult = await _workspace.LaunchProfileWithOptionsAsync(
            profile,
            kernel,
            launchOptions,
            launchCts.Token).ConfigureAwait(false);

        if (!launchResult.Succeeded || launchResult.Session is null)
        {
            throw new InvalidOperationException(launchResult.ErrorMessage ?? "Failed to launch Agent-controlled browser session.");
        }

        return await RunOnActiveAgentSessionAsync(
            launchResult.Session,
            provider,
            goal,
            allowedDomains,
            windowId: null,
            onBatchEvents,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 供已通过三重鉴权的浏览器内 Side Panel（形态 2）通过 <c>start_run</c> 命令直接在其唯一绑定的受控会话上启动 Agent 任务，
    /// 完整复用宿主 <see cref="BrowserToolRuntime"/>、真实 <see cref="AgentRelayKillSwitch"/> 与双向事件总线。
    /// </summary>
    /// <param name="sidePanelSession">已核验归属的 Side Panel 会话记录。</param>
    /// <param name="goal">用户自然语言目标。</param>
    /// <param name="providerIdOrName">可选指定的模型 ID、供应商名称或模型名称（留空使用默认模型）。</param>
    /// <param name="allowedDomainsRaw">可选允许域名列表（为空时沿用这个浏览器当前的允许域名）。</param>
    /// <param name="allowAnyPublic">是否显式允许任意公网域名。</param>
    /// <param name="windowId">可选侧边栏所在的浏览器窗口编号；任务在该窗口正在看的标签页上执行。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务结束时的运行记录。</returns>
    public async Task<AgentRun> StartAgentRunFromSidePanelAsync(
        SidePanelSessionRecord sidePanelSession,
        string goal,
        string? providerIdOrName = null,
        IReadOnlyList<string>? allowedDomainsRaw = null,
        bool allowAnyPublic = false,
        int? windowId = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(sidePanelSession);
        ArgumentException.ThrowIfNullOrWhiteSpace(goal);

        var profile = await _workspace.GetProfileByIdAsync(sidePanelSession.ProfileId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Profile '{sidePanelSession.ProfileId:D}' was not found.");

        var provider = ResolveModel(
            await _repository.ListProvidersAsync(cancellationToken).ConfigureAwait(false),
            await _workspace.GetDefaultAgentModelIdAsync(cancellationToken).ConfigureAwait(false),
            providerIdOrName);

        var allowedDomains = ResolveSidePanelDomains(sidePanelSession.RelayIdentity, allowedDomainsRaw, allowAnyPublic);

        var runningSessions = _workspace.GetRunningSessions();
        if (runningSessions.TryGetValue(profile.Id, out var runningSession))
        {
            if (!runningSession.IsAgentControlled || !runningSession.SidePanelEnabled)
            {
                throw new InvalidOperationException("Bound profile session is not an Agent-controlled Side Panel session (fail-closed).");
            }

            return await RunOnActiveAgentSessionAsync(
                runningSession,
                provider,
                goal,
                allowedDomains,
                windowId,
                onBatchEvents: null,
                cancellationToken).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(sidePanelSession.CdpWebSocketUrl) &&
            !string.IsNullOrWhiteSpace(sidePanelSession.RelayIdentity) &&
            _killSwitchRegistry.TryGetByRelayIdentity(sidePanelSession.RelayIdentity) is not null)
        {
            var syntheticSession = new ProfileSessionInfo(
                profile.Id,
                sidePanelSession.BrowserProcessId,
                "159.0",
                LocalRelayPort: null,
                PublicIp: string.Empty,
                Timezone: "UTC",
                Locale: "en-US",
                StartedAt: DateTimeOffset.UtcNow,
                CdpWebSocketUrl: sidePanelSession.CdpWebSocketUrl,
                SessionId: sidePanelSession.SessionId,
                IsAgentControlled: true,
                RelayIdentity: sidePanelSession.RelayIdentity,
                SidePanelEnabled: true,
                SessionGeneration: sidePanelSession.SessionGeneration);

            return await RunOnActiveAgentSessionAsync(
                syntheticSession,
                provider,
                goal,
                allowedDomains,
                windowId,
                onBatchEvents: null,
                cancellationToken).ConfigureAwait(false);
        }

        var kernel = await _workspace.LocateConfiguredKernelAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Chromium kernel is not configured.");

        return await StartAgentRunAsync(
            profile,
            kernel,
            provider,
            goal,
            allowedDomains,
            enableSidePanel: true,
            onBatchEvents: static _ => { },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 确定任务使用的模型：未指定时用默认模型（没设置过则取列表首个，与桌面端一致）；
    /// 按名称指定而有多个模型符合时优先默认模型，仍无法确定就报错并列出候选，不替用户猜。
    /// </summary>
    /// <param name="models">已配置的模型列表。</param>
    /// <param name="defaultModelId">用户设为默认的模型 ID。</param>
    /// <param name="idOrName">可选指定的模型 ID、供应商名称或模型名称。</param>
    /// <returns>选定的模型。</returns>
    /// <exception cref="InvalidOperationException">没有配置模型、找不到指定的模型，或名称对应多个模型。</exception>
    internal static AgentProviderConfig ResolveModel(
        IReadOnlyList<AgentProviderConfig> models,
        Guid? defaultModelId,
        string? idOrName)
    {
        if (models.Count == 0)
        {
            throw new InvalidOperationException("No AI model provider is configured. Add a provider and a model in Isles Browser first.");
        }

        if (string.IsNullOrWhiteSpace(idOrName))
        {
            return models.FirstOrDefault(m => m.Id == defaultModelId) ?? models[0];
        }

        var wanted = idOrName.Trim();
        if (Guid.TryParse(wanted, out var id))
        {
            return models.FirstOrDefault(m => m.Id == id)
                ?? throw new InvalidOperationException($"AI model '{id:D}' was not found.");
        }

        var candidates = models
            .Where(m => string.Equals(m.Name, wanted, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(m.Model, wanted, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return candidates switch
        {
            [] => throw new InvalidOperationException($"No configured AI model matches '{wanted}'."),
            [var only] => only,
            _ => candidates.FirstOrDefault(m => m.Id == defaultModelId)
                ?? throw new InvalidOperationException(
                    $"'{wanted}' matches several AI models. Specify one by ID: " +
                    string.Join(", ", candidates.Select(static m => $"{m.Name} / {m.Model} ({m.Id:D})"))),
        };
    }

    /// <summary>确定侧边栏任务的允许域名。侧边栏没有域名输入框，未指定时沿用这个浏览器当前的范围（启动时或上一个任务所设），不会放宽。</summary>
    /// <param name="relayIdentity">侧边栏所属浏览器会话的中继身份标识。</param>
    /// <param name="requestedDomains">任务自带的允许域名列表。</param>
    /// <param name="allowAnyPublic">是否显式允许任意公网域名。</param>
    /// <returns>允许域名集合。</returns>
    /// <exception cref="InvalidOperationException">未指定域名，而这个浏览器目前也不允许访问任何网站。</exception>
    internal AllowedDomainSet ResolveSidePanelDomains(string? relayIdentity, IReadOnlyList<string>? requestedDomains, bool allowAnyPublic)
    {
        if (allowAnyPublic)
        {
            return AllowedDomainSet.AllowAnyPublicDomain;
        }

        if (requestedDomains is { Count: > 0 })
        {
            return AllowedDomainSet.ParseStrict(requestedDomains);
        }

        // 什么网站都不允许时任务注定失败：直接说明怎么处理，而不是让模型反复尝试。
        return _killSwitchRegistry.TryGetByRelayIdentity(relayIdentity)?.AllowedDomains is { } current &&
               (current.IsAllowAnyPublicDomain || current.Rules.Count > 0)
            ? current
            : throw new InvalidOperationException(
                "This browser is not allowed to visit any website yet. Run a task with allowed domains from the Isles Browser desktop app first, then try again here.");
    }

    /// <summary>在已核验的 Agent 受控会话上运行编排器并通过有界通道同时推送给调用方与共享双向事件总线。</summary>
    /// <param name="session">已核验的受控会话快照。</param>
    /// <param name="provider">AI 模型 Provider。</param>
    /// <param name="goal">自然语言目标。</param>
    /// <param name="allowedDomains">出网域名策略。</param>
    /// <param name="windowId">任务从哪个浏览器窗口发起；不是从浏览器里发起时为 <see langword="null"/>。</param>
    /// <param name="onBatchEvents">可选直接回调。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务最终运行记录。</returns>
    private async Task<AgentRun> RunOnActiveAgentSessionAsync(
        ProfileSessionInfo session,
        AgentProviderConfig provider,
        string goal,
        AllowedDomainSet allowedDomains,
        int? windowId,
        Action<IReadOnlyList<AgentUiEvent>>? onBatchEvents,
        CancellationToken cancellationToken)
    {
        if (!session.IsAgentControlled || string.IsNullOrWhiteSpace(session.RelayIdentity) || string.IsNullOrWhiteSpace(session.CdpWebSocketUrl))
        {
            throw new InvalidOperationException("Session is not a valid Agent-controlled session with local CDP and Relay Kill Switch.");
        }

        var killSwitch = _killSwitchRegistry.TryGetByRelayIdentity(session.RelayIdentity);
        if (killSwitch is null)
        {
            throw new InvalidOperationException($"Active AgentRelayKillSwitch '{session.RelayIdentity}' was not found in host registry.");
        }

        _toolRuntime.RegisterKillSwitch(killSwitch);
        if (_orchestrator is AgentOrchestrator concreteOrchestrator)
        {
            concreteOrchestrator.RegisterKillSwitch(killSwitch);
        }

        using var capability = new AgentRunCapability(_hostContext.CapabilityAuthority, session);
        var channel = Channel.CreateBounded<AgentUiEvent>(new BoundedChannelOptions(EventChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdownCts.Token);
        var pumpTask = PumpThrottledEventsAsync(
            channel.Reader,
            batch =>
            {
                onBatchEvents?.Invoke(batch);
                GlobalAgentEventsPublished?.Invoke(batch);
            });
        Guid? trackedRunId = null;
        var inFlightId = Guid.NewGuid();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _inFlightRuns[inFlightId] = finished.Task;

        try
        {
            await using var hub = _hubFactory(killSwitch);
            if (windowId is { } preferredWindowId)
            {
                hub.PreferWindow(preferredWindowId);
            }

            await hub.ConnectAsync(session.CdpWebSocketUrl, runCts.Token).ConfigureAwait(false);

            var request = new AgentRunRequest(
                session.ProfileId,
                session.SessionId.ToString("D"),
                session.SessionGeneration,
                session.RelayIdentity,
                IsAgentControlledSession: true,
                provider,
                goal.Trim(),
                allowedDomains,
                capability.Token,
                AgentCapabilityAudience.AgentRuntime,
                capability.ConnectionNonce,
                MaxSteps: provider.DefaultMaxSteps,
                OwnerId: _hostContext.OwnerId);

            return await _orchestrator.RunAsync(
                request,
                hub,
                evt =>
                {
                    if (trackedRunId is null && evt.RunId != Guid.Empty)
                    {
                        trackedRunId = evt.RunId;
                        _activeRunCts[evt.RunId] = runCts;
                        _activeRunStates[evt.RunId] = evt;
                    }
                    else if (evt.Kind is not ("delta" or "step"))
                    {
                        // 流式文本与步骤明细不改变任务所处的状态；任务结束后才到的事件不能把它重新登记为进行中，所以只更新、不新增。
                        while (_activeRunStates.TryGetValue(evt.RunId, out var previous) &&
                               !_activeRunStates.TryUpdate(evt.RunId, evt, previous))
                        {
                            // 恰好有另一个事件同时更新：重试，不丢掉这一个。
                        }
                    }

                    channel.Writer.TryWrite(evt);
                },
                runCts.Token).ConfigureAwait(false);
        }
        finally
        {
            if (trackedRunId is Guid id)
            {
                _activeRunCts.TryRemove(id, out _);
                _activeRunStates.TryRemove(id, out _);
            }

            channel.Writer.TryComplete();
            try
            {
                await pumpTask.ConfigureAwait(false);
            }
            finally
            {
                _inFlightRuns.TryRemove(inFlightId, out _);
                finished.TrySetResult();
            }
        }
    }

    /// <summary>校验指定活跃任务是否归属于给定隔离环境（用于阻断 Side Panel 跨 Profile 猜解 <c>runId</c> 控制他人任务）。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="expectedProfileId">已认证的期望环境 ID。</param>
    /// <returns>任务活跃且归属该环境返回 <see langword="true"/>。</returns>
    public bool DoesRunBelongToProfile(Guid runId, Guid expectedProfileId) =>
        runId != Guid.Empty &&
        expectedProfileId != Guid.Empty &&
        _activeRunStates.TryGetValue(runId, out var state) &&
        state.ProfileId == expectedProfileId;

    /// <summary>判断指定任务是否正在本进程中执行（含等待审批与暂停）。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <returns>仍在执行返回 <see langword="true"/>。</returns>
    public bool IsRunActive(Guid runId) => _activeRunStates.ContainsKey(runId);

    /// <summary>判断指定审批是否仍在等待用户决定（可能已在另一端处理，或任务已经结束）。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="approvalGeneration">审批代次。</param>
    /// <returns>仍在等待返回 <see langword="true"/>。</returns>
    public bool IsApprovalPending(Guid runId, long approvalGeneration) =>
        _orchestrator.GetPendingApproval(runId)?.ApprovalGeneration == approvalGeneration;

    /// <summary>取回某个环境的任务现状，供侧边栏打开或重连后补上错过的进度：有任务在进行时返回其最新状态或待审批项，否则返回上次任务的结果。</summary>
    /// <param name="profileId">已认证的环境 ID。</param>
    /// <param name="lastRunId">可选侧边栏断开前显示的任务 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>描述现状的事件；没有任务可显示时返回 <see langword="null"/>。</returns>
    public async Task<AgentUiEvent?> GetRunStateAsync(Guid profileId, Guid? lastRunId, CancellationToken cancellationToken = default)
    {
        foreach (var (runId, state) in _activeRunStates)
        {
            if (state.ProfileId != profileId)
            {
                continue;
            }

            // 审批刚有结果、新状态还没发出时，不能把已经处理过的审批再交给用户。
            return state.PendingApproval is { } shown &&
                   _orchestrator.GetPendingApproval(runId)?.ApprovalGeneration != shown.ApprovalGeneration
                ? new AgentUiEvent(runId, profileId, "status", AgentRunStatus.Running, state.StepIndex)
                : state;
        }

        if (lastRunId is not { } id ||
            await _repository.GetRunAsync(id, cancellationToken).ConfigureAwait(false) is not { FinishedAtUtc: not null } run ||
            run.ProfileId != profileId)
        {
            return null;
        }

        return new AgentUiEvent(
            run.Id,
            profileId,
            run.Status == AgentRunStatus.Completed ? "completed" : "error",
            run.Status,
            run.CurrentStep,
            Summary: run.FinalSummary ?? run.LastError);
    }

    /// <summary>请求暂停指定运行中任务以供用户人工接管浏览器（提供 <paramref name="expectedProfileId"/> 时严格校验归属）。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="expectedProfileId">可选期望归属的环境 ID（Side Panel 通道必传）。</param>
    /// <returns>成功置位返回 <see langword="true"/>。</returns>
    public bool TryPauseRun(Guid runId, Guid? expectedProfileId = null) =>
        (!expectedProfileId.HasValue || DoesRunBelongToProfile(runId, expectedProfileId.Value)) &&
        _orchestrator.TryPause(runId);

    /// <summary>用户完成人工操作后恢复指定任务（内部将通过 CAS 重获租约并强制重新观察页面；提供 <paramref name="expectedProfileId"/> 时严格校验归属）。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="expectedProfileId">可选期望归属的环境 ID（Side Panel 通道必传）。</param>
    /// <returns>成功恢复返回 <see langword="true"/>。</returns>
    public bool TryResumeRun(Guid runId, Guid? expectedProfileId = null) =>
        (!expectedProfileId.HasValue || DoesRunBelongToProfile(runId, expectedProfileId.Value)) &&
        _orchestrator.TryResume(runId);

    /// <summary>请求取消指定运行中的任务（提供 <paramref name="expectedProfileId"/> 时严格校验归属）。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="expectedProfileId">可选期望归属的环境 ID（Side Panel 通道必传）。</param>
    /// <returns>已触发取消返回 <see langword="true"/>。</returns>
    public bool TryCancelRun(Guid runId, Guid? expectedProfileId = null)
    {
        if (expectedProfileId.HasValue && !DoesRunBelongToProfile(runId, expectedProfileId.Value))
        {
            return false;
        }

        var signaled = _orchestrator.TryCancel(runId);
        if (_activeRunCts.TryGetValue(runId, out var cts))
        {
            try
            {
                cts.Cancel();
                signaled = true;
            }
            catch (ObjectDisposedException)
            {
            }
        }

        return signaled;
    }

    /// <summary>提交针对指定代次高危审批的明确人工决策（陈旧代次将被编排器自动拒绝；提供 <paramref name="expectedProfileId"/> 时严格校验归属）。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="expectedGeneration">UI 弹窗渲染时绑定的审批代次。</param>
    /// <param name="approved">是否批准执行。</param>
    /// <param name="expectedProfileId">可选期望归属的环境 ID（Side Panel 通道必传）。</param>
    /// <returns>成功匹配并消费返回 <see langword="true"/>。</returns>
    public bool TrySubmitApproval(Guid runId, long expectedGeneration, bool approved, Guid? expectedProfileId = null)
    {
        if (expectedProfileId.HasValue && !DoesRunBelongToProfile(runId, expectedProfileId.Value))
        {
            return false;
        }

        return approved
            ? _orchestrator.TryApprove(runId, expectedGeneration)
            : _orchestrator.TryRejectAndPause(runId, expectedGeneration);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _shutdownCts.Cancel();
        _shutdownCts.Dispose();
        _activeRunCts.Clear();
        if (_ownsHostContext)
        {
            _hostContext.Dispose();
        }
    }

    /// <summary>
    /// 从有界通道按 50ms 时间片合并流式事件，避免高频 Token 输出阻塞 AwAUI 主线程；
    /// 一直读到通道写完为止，不随任务取消而提前停止，这样“已取消”等最终状态也能送达。
    /// </summary>
    /// <param name="reader">通道读取器。</param>
    /// <param name="onBatchEvents">批量回调。</param>
    /// <returns>泵任务。</returns>
    private static async Task PumpThrottledEventsAsync(
        ChannelReader<AgentUiEvent> reader,
        Action<IReadOnlyList<AgentUiEvent>> onBatchEvents)
    {
        var batch = new List<AgentUiEvent>(32);
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (reader.TryRead(out var item))
            {
                batch.Add(item);
            }

            onBatchEvents(batch.ToArray());
            batch.Clear();
            await Task.Delay(UiFlushInterval).ConfigureAwait(false);
        }
    }
}
