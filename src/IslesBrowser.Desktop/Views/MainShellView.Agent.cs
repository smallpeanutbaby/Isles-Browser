using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Agent;
using IslesBrowser.Desktop.Services;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// <see cref="MainShellView"/> 的内置 AI Agent 工作台、流式事件背压消费、高危默认拒绝审批弹窗
/// 与 AI 供应商、模型配置分部实现。
/// </summary>
public sealed partial class MainShellView
{
    // 一项审批显示多久之后才接受“批准”。
    private const long MinApprovalReadMilliseconds = 500;

    private readonly State<IReadOnlyList<AgentProviderConfig>> _agentProviders = new([]);
    private readonly State<IReadOnlyList<AgentOperatorConfig>> _agentOperators = new([]);
    private readonly State<IReadOnlyList<AgentSkill>> _agentSkills = new([]);
    private readonly State<IReadOnlyList<AgentRun>> _agentRuns = new([]);
    private readonly State<string> _agentSelectedProfileId = new(string.Empty);
    private readonly State<string> _agentSelectedProviderId = new(string.Empty);
    private readonly State<Guid?> _defaultAgentModelId = new((Guid?)null);
    private readonly State<string> _agentGoalInput = new(string.Empty);
    private readonly State<string> _agentAllowedDomainsInput = new(string.Empty);
    private readonly State<bool> _agentAllowAnyPublic = new(false);
    private readonly State<bool> _agentEnableSidePanel = new(false);
    private readonly State<bool> _agentDomainsExpanded = new(false);
    private readonly State<string?> _expandedPluginKey = new((string?)"mcp");
    private readonly State<Guid?> _agentActiveRunId = new((Guid?)null);
    private readonly State<AgentRunStatus?> _agentActiveRunStatus = new((AgentRunStatus?)null);
    private readonly State<string> _agentLiveThought = new(string.Empty);
    private readonly State<IReadOnlyList<AgentRunStep>> _agentTimelineSteps = new([]);
    private readonly State<string?> _agentSelectedRunSummary = new((string?)null);
    private readonly State<bool> _agentIsRunning = new(false);
    private readonly State<bool> _agentPausing = new(false);
    private readonly State<bool> _aiMenuExpanded = new(true);
    private readonly State<bool> _showAllAgentRuns = new(false);
    private readonly State<IReadOnlyList<AgentPendingApproval>> _pendingAgentApprovals = new([]);
    private readonly Ref<Element> _agentRejectButtonRef = new();

    private readonly State<string> _selectedOperatorPresetId = new(AgentProviderPreset.BuiltIn[0].Id);
    private readonly State<string> _newProviderName = new(AgentProviderPreset.BuiltIn[0].DisplayName);
    private readonly State<string> _newProviderBaseUrl = new(AgentProviderPreset.BuiltIn[0].BaseUrl);
    private readonly State<string> _newProviderApiKey = new(string.Empty);
    private readonly State<Guid?> _editingOperatorId = new((Guid?)null);
    private readonly State<bool> _savingAgentOperator = new(false);
    private readonly State<Guid?> _modelOperatorId = new((Guid?)null);
    private readonly State<string> _newProviderModel = new(string.Empty);
    private readonly State<bool> _savingAgentProvider = new(false);
    private readonly State<Guid?> _testingProviderId = new((Guid?)null);

    private readonly State<string> _newSkillName = new(string.Empty);
    private readonly State<string> _newSkillPrompt = new(string.Empty);
    private readonly State<string> _newSkillDomains = new(string.Empty);
    private readonly State<bool> _savingAgentSkill = new(false);

    // 不再自动占用画布的任务：用户已离开它的画面，或它与桌面端任务同时进行。在侧栏选中后恢复显示。只在 UI 线程访问。
    private readonly HashSet<Guid> _agentUnfollowedRunIds = [];

    private readonly object _agentRunGate = new();
    private AgentWorkspaceController? _agentController;
    private CancellationTokenSource? _agentLocalRunCts;
    private Guid _agentForegroundRunId;
    private long _agentLocalRunSeq;
    private long _agentEventAppliedCount;
    private long _agentRefreshSeq;
    private long _agentApprovalShownAt;
    private long _agentApprovalResolutionCount;
    private bool? _lastApprovalDecision;
    private long _lastApprovalGeneration;

    /// <summary>供单元测试读取当前已应用到 UI 的 Agent 事件数（验证卸载后事件丢弃）。</summary>
    internal long AgentEventAppliedCountForTest => Volatile.Read(ref _agentEventAppliedCount);

    /// <summary>供单元测试读取供应商配置页 API Key 输入状态（验证切离/快捷键/提交后自动清空）。</summary>
    internal string NewProviderApiKeyForTest => _newProviderApiKey.Peek();

    /// <summary>供单元测试写入合成 API Key 输入以验证离开页面与快捷键切换时的自动擦除逻辑。</summary>
    /// <param name="value">合成测试输入。</param>
    internal void SetNewProviderApiKeyForTest(string value) => _newProviderApiKey.Value = value;

    /// <summary>供单元测试读取当前 Agent 画布是否放开任意公网域名（验证空白技能不越权放开默认拒绝策略）。</summary>
    internal bool AgentAllowAnyPublicForTest => _agentAllowAnyPublic.Peek();

    /// <summary>供单元测试读取当前默认选中的 Agent 目标环境 ID（验证启动异步加载竞态收敛）。</summary>
    internal string AgentSelectedProfileIdForTest => _agentSelectedProfileId.Peek();

    /// <summary>在环境列表加载或刷新后同步默认 Agent 目标环境选择，消除与 <see cref="RefreshAgentDataAsync"/> 的并发启动竞态。</summary>
    /// <param name="profiles">最新环境列表。</param>
    private void SyncDefaultAgentProfileSelection(IReadOnlyList<Core.Environments.BrowserProfile> profiles)
    {
        if (profiles.Count == 0)
        {
            _agentSelectedProfileId.Value = string.Empty;
            return;
        }

        var current = _agentSelectedProfileId.Peek();
        var exists = Guid.TryParse(current, out var currentId) && profiles.Any(p => p.Id == currentId);
        if (!exists)
        {
            _agentSelectedProfileId.Value = profiles[0].Id.ToString("D");
        }
    }

    /// <summary>供单元测试读取最近一次审批弹窗的决策结果与代次。</summary>
    internal (long Count, bool? Decision, long Generation) LastApprovalResolutionForTest =>
        (Volatile.Read(ref _agentApprovalResolutionCount), _lastApprovalDecision, _lastApprovalGeneration);

    /// <summary>供单元测试直接注入待审批快照，验证默认拒绝焦点与代次校验行为。</summary>
    /// <param name="pending">待审批动作。</param>
    internal void InjectPendingApprovalForTest(AgentPendingApproval pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        RunOnUi(() =>
        {
            if (!IsMounted)
            {
                return;
            }

            ApplyPendingApprovals([.. _pendingAgentApprovals.Peek().Where(p => p.RunId != pending.RunId), pending]);
        });
    }

    /// <summary>供单元测试直接向视图投递一批流式事件（验证卸载后丢弃与状态刷新）。</summary>
    /// <param name="events">事件批次。</param>
    internal void ApplyAgentEventsForTest(IReadOnlyList<AgentUiEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        ApplyThrottledAgentEvents(events);
    }

    /// <summary>订阅或取消订阅共享 Agent 事件总线，实现桌面工作台与浏览器内 Side Panel 双向实时同步。</summary>
    private void SubscribeAgentEventBus()
    {
        if (_agentController is null)
        {
            return;
        }

        _agentController.GlobalAgentEventsPublished -= ApplyThrottledAgentEvents;
        _agentController.GlobalAgentEventsPublished += ApplyThrottledAgentEvents;
    }

    /// <summary>清理所有 Agent 页面敏感输入与待审批状态（组件卸载时调用）。</summary>
    private void ClearAgentSensitiveStateOnDispose()
    {
        if (_agentController is not null)
        {
            _agentController.GlobalAgentEventsPublished -= ApplyThrottledAgentEvents;
        }

        _newProviderApiKey.Value = string.Empty;
        _pendingAgentApprovals.Value = [];
    }

    /// <summary>刷新 Agent 模型 Provider、技能与近期任务列表。</summary>
    /// <returns>异步任务。</returns>
    private async Task RefreshAgentDataAsync()
    {
        if (_agentController is null)
        {
            return;
        }

        var refreshSeq = Interlocked.Increment(ref _agentRefreshSeq);
        try
        {
            var ct = GetLifecycleToken();

            // 数据库读取是同步执行的，放到后台线程，避免任务状态频繁变化时卡住界面。
            var snapshot = await Task.Run(() => _agentController.LoadSnapshotAsync(ct), ct).ConfigureAwait(false);
            var defaultModelId = await _controller.GetDefaultAgentModelIdAsync(ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                // 期间又开始了新的刷新时丢弃这次结果，避免旧数据盖掉新数据。
                if (!IsMounted || Interlocked.Read(ref _agentRefreshSeq) != refreshSeq)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _defaultAgentModelId.Value = defaultModelId;
                    ApplyOperatorsAndModels(snapshot);
                    _agentSkills.Value = snapshot.Skills;
                    _agentRuns.Value = snapshot.Runs;
                    SyncFinishedCanvasRun(snapshot.Runs);
                    if (string.IsNullOrWhiteSpace(_agentSelectedProfileId.Peek()) && _profileItems.Peek().Count > 0)
                    {
                        _agentSelectedProfileId.Value = _profileItems.Peek()[0].Id.ToString("D");
                    }
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            Notify(AlertTone.Danger, ShellLocalization.Tf(ActiveLocale, "error.refreshFailed", ex.Message));
        }
    }

    /// <summary>画布上的任务可能没有送来结束事件就停了：以任务记录为准，避免一直显示“运行中”（须在 <c>Reactive.Batch</c> 内调用）。</summary>
    /// <param name="runs">最新任务列表。</param>
    private void SyncFinishedCanvasRun(IReadOnlyList<AgentRun> runs)
    {
        if (_agentIsRunning.Peek() ||
            _agentActiveRunId.Peek() is not Guid id ||
            runs.FirstOrDefault(r => r.Id == id) is not { FinishedAtUtc: not null } record)
        {
            return;
        }

        _agentPausing.Value = false;
        _agentActiveRunStatus.Value = record.Status;
        _agentSelectedRunSummary.Value = record.FinalSummary ?? record.LastError;
    }

    /// <summary>判断指定任务是否仍在执行：显示的状态未结束，且控制器仍登记着它。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="status">当前显示的任务状态。</param>
    /// <returns>仍在执行返回 <see langword="true"/>。</returns>
    private bool IsLiveAgentRun(Guid? runId, AgentRunStatus? status) =>
        runId is Guid id &&
        status is AgentRunStatus.Queued or AgentRunStatus.Running or AgentRunStatus.WaitingApproval or AgentRunStatus.Paused &&
        _agentController?.IsRunActive(id) == true;

    /// <summary>判断画布上显示的任务是否正在执行，侧边栏发起的任务也算，这样桌面端同样能暂停、恢复和取消它。</summary>
    /// <returns>正在执行返回 <see langword="true"/>。</returns>
    private bool IsCanvasRunActive() =>
        _agentIsRunning.Value || IsLiveAgentRun(_agentActiveRunId.Value, _agentActiveRunStatus.Value);

    /// <summary>把画布清空为新任务；正在显示的侧边栏任务继续执行，但不再自动占用画布。桌面端任务运行中不清空。</summary>
    private void ResetAgentCanvas()
    {
        if (_agentIsRunning.Peek())
        {
            return;
        }

        UnfollowCanvasRun();
        Reactive.Batch(() =>
        {
            _agentPausing.Value = false;
            _agentActiveRunId.Value = null;
            _agentActiveRunStatus.Value = null;
            _agentLiveThought.Value = string.Empty;
            _agentTimelineSteps.Value = [];
            _agentSelectedRunSummary.Value = null;
        });
    }

    /// <summary>用户离开正在显示的任务时调用：任务若仍在执行，之后不再自动切回它的画面。</summary>
    private void UnfollowCanvasRun()
    {
        if (_agentActiveRunId.Peek() is Guid id && IsLiveAgentRun(id, _agentActiveRunStatus.Peek()))
        {
            _agentUnfollowedRunIds.Add(id);
        }
    }

    /// <summary>构建内置 Agent 新增任务与对话主画布节点。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="profilesSnapshot">环境列表快照。</param>
    /// <param name="hasKernel">是否已配置可用内核。</param>
    /// <returns>页面节点。</returns>
    private Div BuildAgentPage(string locale, IReadOnlyList<Core.Environments.BrowserProfile> profilesSnapshot, bool hasKernel) =>
        AgentPageView.Build(
            locale,
            profilesSnapshot,
            _agentProviders.Value,
            _agentSkills.Value,
            _agentRuns.Value,
            _agentSelectedProfileId.Value,
            _agentSelectedProviderId.Value,
            _agentGoalInput.Value,
            _agentAllowedDomainsInput.Value,
            _agentAllowAnyPublic.Value,
            _agentEnableSidePanel.Value,
            _agentActiveRunId.Value,
            _agentActiveRunStatus.Value,
            _agentLiveThought.Value,
            _agentTimelineSteps.Value,
            _agentSelectedRunSummary.Value,
            IsCanvasRunActive(),
            hasKernel,
            v => _agentSelectedProfileId.Value = v,
            v => _agentSelectedProviderId.Value = v,
            v => _agentGoalInput.Value = v,
            v => _agentAllowedDomainsInput.Value = v,
            v => _agentAllowAnyPublic.Value = v,
            OnEnableSidePanelToggled,
            () => { _ = StartAgentRunAsync(); },
            PauseActiveAgentRun,
            ResumeActiveAgentRun,
            CancelActiveAgentRun,
            () => { _ = SaveCurrentGoalAsSkillAsync(); },
            skill => TryApplyAgentSkill(skill),
            () => OnNavigateSection(_agentOperators.Peek().Count == 0 ? NavSection.AgentOperators : NavSection.AgentModels),
            _darkTheme.Value,
            OpenNewAgentTask,
            _agentDomainsExpanded.Value,
            () => _agentDomainsExpanded.Value = !_agentDomainsExpanded.Peek(),
            () => OnNavigateSection(NavSection.Profiles),
            isPausing: _agentPausing.Value);

    /// <summary>构建独立的「供应商配置」页面（接口地址与 API Key）。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <returns>页面节点。</returns>
    private Div BuildAgentOperatorsPage(string locale) =>
        AgentOperatorsPageView.Build(
            locale,
            _agentOperators.Value,
            _agentProviders.Value,
            _editingOperatorId.Value,
            _selectedOperatorPresetId.Value,
            _newProviderName.Value,
            _newProviderBaseUrl.Value,
            _newProviderApiKey.Value,
            _savingAgentOperator.Value,
            SelectOperatorForEdit,
            ApplyProviderPreset,
            v => _newProviderName.Value = v,
            v => _newProviderBaseUrl.Value = v,
            v => _newProviderApiKey.Value = v,
            () => { _ = SaveAgentOperatorAsync(); },
            RequestDeleteOperator,
            op =>
            {
                SelectModelOperator(op);
                OnNavigateSection(NavSection.AgentModels);
            },
            () => { _ = RefreshAgentDataAsync(); });

    /// <summary>构建独立的「模型配置」页面（在已配置的供应商下添加与管理模型）。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <returns>页面节点。</returns>
    private Div BuildAgentModelsPage(string locale) =>
        AgentModelsPageView.Build(
            locale,
            _agentOperators.Value,
            _agentProviders.Value,
            ResolveModelOperator(_agentOperators.Value, _modelOperatorId.Value),
            ResolveDefaultModelId(_agentProviders.Value, _defaultAgentModelId.Value),
            _newProviderModel.Value,
            _savingAgentProvider.Value,
            _testingProviderId.Value,
            SelectModelOperator,
            ApplyCatalogModelToForm,
            v => _newProviderModel.Value = v,
            () => { _ = AddOperatorModelAsync(); },
            id => { _ = SetDefaultAgentModelAsync(id); },
            id => { _ = TestAgentProviderAsync(id); },
            RequestDeleteAgentModel,
            () => OnNavigateSection(NavSection.AgentOperators),
            () => { _ = RefreshAgentDataAsync(); });

    /// <summary>构建独立的「技能配置」页面。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <returns>页面节点。</returns>
    private Div BuildAgentSkillsPage(string locale) =>
        AgentSkillsPageView.Build(
            locale,
            _agentSkills.Value,
            _newSkillName.Value,
            _newSkillPrompt.Value,
            _newSkillDomains.Value,
            _savingAgentSkill.Value,
            v => _newSkillName.Value = v,
            v => _newSkillPrompt.Value = v,
            v => _newSkillDomains.Value = v,
            () => { _ = SaveDedicatedSkillAsync(); },
            ResetDedicatedSkillForm,
            UseSkillInNewTask,
            RequestDeleteAgentSkill,
            () => { _ = RefreshAgentDataAsync(); });

    /// <summary>构建独立的「插件配置」页面（形态 2 浏览器内置侧边栏、MCP Server 与本地 API 连接器）。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <returns>页面节点。</returns>
    private Div BuildAgentPluginsPage(string locale) =>
        AgentPluginsPageView.Build(
            locale,
            _agentEnableSidePanel.Value,
            _automationApiBaseUrl.Value,
            _savedRemoteDebugging.Value,
            _controller.AutomationDiscoveryPath,
            OnEnableSidePanelToggled,
            () =>
            {
                _activeSettingsTab.Value = SettingsPageView.TabAutomation;
                OnNavigateSection(NavSection.Settings);
            },
            _expandedPluginKey.Value,
            key => _expandedPluginKey.Value = string.Equals(_expandedPluginKey.Peek(), key, StringComparison.Ordinal) ? null : key);

    /// <summary>点击侧栏「+ 新增任务」或按 <c>Ctrl+N</c>：切至 Agent 主画布并在空闲时重置为空白新任务。</summary>
    private void OpenNewAgentTask()
    {
        Reactive.Batch(() =>
        {
            TransitionActiveSection(NavSection.Agent);
            if (!_agentIsRunning.Peek())
            {
                ResetAgentCanvas();
                _agentGoalInput.Value = string.Empty;
                _agentDomainsExpanded.Value = false;
            }
        });
        _ = RefreshAgentDataAsync();
    }

    /// <summary>点击侧栏「任务」列表中的历史任务：切至 Agent 主画布并加载对应步骤时间线。</summary>
    /// <param name="run">历史任务记录。</param>
    private void SelectSidebarAgentRun(AgentRun run)
    {
        OnNavigateSection(NavSection.Agent);
        _ = SelectAgentRunAsync(run);
    }

    /// <summary>将模型目录中的推荐模型 ID 填入「模型配置」表单。</summary>
    /// <param name="item">推荐模型元数据。</param>
    private void ApplyCatalogModelToForm(AgentModelCatalogItem item)
    {
        _newProviderModel.Value = item.ModelId;
    }

    /// <summary>将指定模型保存为默认模型，并在「新增任务」中选中它；侧边栏发起的任务也使用这个默认值。</summary>
    /// <param name="modelId">模型 ID。</param>
    /// <returns>保存成功返回 <see langword="true"/>；失败时已提示原因。</returns>
    private async Task<bool> SetDefaultAgentModelAsync(Guid modelId)
    {
        try
        {
            await _controller.SetDefaultAgentModelIdAsync(modelId, GetLifecycleToken()).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            Notify(AlertTone.Danger, ex.Message);
            return false;
        }

        RunOnUi(() =>
        {
            if (IsMounted)
            {
                Reactive.Batch(() =>
                {
                    _defaultAgentModelId.Value = modelId;
                    _agentSelectedProviderId.Value = modelId.ToString("D");
                });
            }
        });
        return true;
    }

    /// <summary>确定生效的默认模型：用户设置的优先；没有设置或已删除时取列表首个。</summary>
    /// <param name="models">已添加的模型列表。</param>
    /// <param name="defaultModelId">用户设为默认的模型 ID。</param>
    /// <returns>模型 ID 文本；还没有模型时为空字符串。</returns>
    private static string ResolveDefaultModelId(IReadOnlyList<AgentProviderConfig> models, Guid? defaultModelId) =>
        (models.FirstOrDefault(m => m.Id == defaultModelId) ?? (models.Count > 0 ? models[0] : null))?.Id.ToString("D") ?? string.Empty;

    /// <summary>清空独立「技能配置」页的新建表单。</summary>
    private void ResetDedicatedSkillForm()
    {
        Reactive.Batch(() =>
        {
            _newSkillName.Value = string.Empty;
            _newSkillPrompt.Value = string.Empty;
            _newSkillDomains.Value = string.Empty;
        });
    }

    /// <summary>从「技能配置」页保存新技能并刷新列表。</summary>
    /// <returns>异步任务。</returns>
    private async Task SaveDedicatedSkillAsync()
    {
        if (_agentController is null || _savingAgentSkill.Peek())
        {
            return;
        }

        var name = _newSkillName.Peek().Trim();
        var prompt = _newSkillPrompt.Peek().Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(prompt))
        {
            return;
        }

        var domains = _newSkillDomains.Peek()
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        _savingAgentSkill.Value = true;
        try
        {
            var (saved, all) = await _agentController.SaveSkillAsync(name, prompt, domains, GetLifecycleToken()).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (!IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _agentSkills.Value = all;
                    _newSkillName.Value = string.Empty;
                    _newSkillPrompt.Value = string.Empty;
                    _newSkillDomains.Value = string.Empty;
                    _savingAgentSkill.Value = false;
                });
            });
            Notify(AlertTone.Info, ShellLocalization.Tf(ActiveLocale, "agent.skillSaved", saved.Name));
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _savingAgentSkill.Value = false;
                }
            });
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>从「技能配置」页一键使用指定技能并跳转「新增任务」主画布。</summary>
    /// <param name="skill">目标技能。</param>
    private void UseSkillInNewTask(AgentSkill skill)
    {
        if (!TryApplyAgentSkill(skill))
        {
            return;
        }

        ResetAgentCanvas();
        OnNavigateSection(NavSection.Agent);
    }

    /// <summary>响应形态 2 浏览器内置侧边栏 Opt-In 开关：开启时执行真实 Native Messaging 宿主注册（失败保持 Fail-Closed），关闭时清理注册表项。</summary>
    /// <param name="enabled">目标开关状态。</param>
    private void OnEnableSidePanelToggled(bool enabled)
    {
        if (!enabled)
        {
            _agentEnableSidePanel.Value = false;
            _agentController?.DisableSidePanelOptIn();
            return;
        }

        if (_agentController is not null && !_agentController.TryEnableSidePanelOptIn(out var err))
        {
            _agentEnableSidePanel.Value = false;
            Notify(AlertTone.Danger, ShellLocalization.Tf(ActiveLocale, "plugins.sidepanel.enableFailed", err ?? "-"));
            return;
        }

        _agentEnableSidePanel.Value = true;
    }

    /// <summary>启动后在后台恢复用户上次的侧边栏开关，使界面与实际注册状态一致。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task RestoreSidePanelOptInAsync(CancellationToken cancellationToken)
    {
        if (_agentController is null)
        {
            return;
        }

        try
        {
            if (!await Task.Run(_agentController.TryRestoreSidePanelOptIn, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _agentEnableSidePanel.Value = true;
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>启动单环境 Agent 任务并将 50ms 节流后的流式事件投影到 UI 状态。</summary>
    /// <returns>异步任务。</returns>
    private async Task StartAgentRunAsync()
    {
        if (_agentController is null || _agentIsRunning.Peek())
        {
            return;
        }

        var locale = ActiveLocale;
        var kernel = _kernelInfo.Peek();
        if (kernel is null)
        {
            Notify(AlertTone.Danger, ShellLocalization.T(locale, "kernel.status.missing"));
            return;
        }

        if (!Guid.TryParse(_agentSelectedProfileId.Peek(), out var profileId))
        {
            Notify(AlertTone.Danger, ShellLocalization.T(locale, "agent.err.selectProfile"));
            return;
        }

        var profile = _profileItems.Peek().FirstOrDefault(p => p.Id == profileId);
        if (profile is null)
        {
            Notify(AlertTone.Danger, ShellLocalization.T(locale, "agent.err.selectProfile"));
            return;
        }

        if (!Guid.TryParse(_agentSelectedProviderId.Peek(), out var providerId))
        {
            Notify(AlertTone.Danger, ShellLocalization.T(locale, "agent.err.selectProvider"));
            return;
        }

        var provider = _agentProviders.Peek().FirstOrDefault(p => p.Id == providerId);
        if (provider is null)
        {
            Notify(AlertTone.Danger, ShellLocalization.T(locale, "agent.err.selectProvider"));
            return;
        }

        var goal = _agentGoalInput.Peek().Trim();
        if (string.IsNullOrWhiteSpace(goal))
        {
            return;
        }

        AllowedDomainSet allowedDomains;
        try
        {
            if (_agentAllowAnyPublic.Peek())
            {
                allowedDomains = AllowedDomainSet.AllowAnyPublicDomain;
            }
            else
            {
                var parts = _agentAllowedDomainsInput.Peek()
                    .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                allowedDomains = AllowedDomainSet.ParseStrict(parts);
            }
        }
        catch (ArgumentException ex)
        {
            _agentDomainsExpanded.Value = true;
            Notify(AlertTone.Danger, ex.Message);
            return;
        }

        var enableSidePanel = _agentEnableSidePanel.Peek();

        // 每个桌面端任务独立持有一个与生命周期联动的取消源：编排器发出首个事件（拿到 RunId）之前，
        // 拉起浏览器、连接 CDP、获取租约等阶段同样可以被“取消”按钮立即中断，不会卡在“运行中”。
        var localRunCts = CancellationTokenSource.CreateLinkedTokenSource(GetLifecycleToken());
        long localRunSeq;
        lock (_agentRunGate)
        {
            localRunSeq = ++_agentLocalRunSeq;
            _agentLocalRunCts = localRunCts;
            _agentForegroundRunId = Guid.Empty;
        }

        RunOnUi(() =>
        {
            if (!IsMounted)
            {
                return;
            }

            Reactive.Batch(() =>
            {
                _agentIsRunning.Value = true;
                _agentPausing.Value = false;
                _agentActiveRunId.Value = null;
                _agentActiveRunStatus.Value = AgentRunStatus.Running;
                _agentLiveThought.Value = string.Empty;
                _agentTimelineSteps.Value = [];
                _agentSelectedRunSummary.Value = null;
            });
        });

        try
        {
            var finished = await _agentController.StartAgentRunAsync(
                profile,
                kernel,
                provider,
                goal,
                allowedDomains,
                enableSidePanel,
                batch => BindForegroundAgentRun(localRunSeq, batch),
                localRunCts.Token).ConfigureAwait(false);

            RunOnUi(() =>
            {
                if (!IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _agentIsRunning.Value = false;
                    _agentActiveRunId.Value = finished.Id;
                    _agentActiveRunStatus.Value = finished.Status;
                    _agentSelectedRunSummary.Value = finished.FinalSummary ?? finished.LastError;
                    _agentPausing.Value = false;
                });
            });

            await RefreshAgentDataAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            RunOnUi(() =>
            {
                if (!IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _agentIsRunning.Value = false;
                    _agentActiveRunStatus.Value = AgentRunStatus.Cancelled;
                    _agentPausing.Value = false;
                });
            });
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            RunOnUi(() =>
            {
                if (!IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _agentIsRunning.Value = false;
                    _agentActiveRunStatus.Value = AgentRunStatus.Failed;
                    _agentSelectedRunSummary.Value = ex.Message;
                    _agentPausing.Value = false;
                });
            });
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            Guid endedRunId;
            lock (_agentRunGate)
            {
                endedRunId = _agentForegroundRunId;
                if (_agentLocalRunSeq == localRunSeq)
                {
                    _agentLocalRunCts = null;
                    _agentForegroundRunId = Guid.Empty;
                }
            }

            localRunCts.Dispose();

            // 只收起本任务的审批：其他任务的审批仍要等用户决定。
            RunOnUi(() =>
            {
                if (IsMounted && _pendingAgentApprovals.Peek().Any(p => p.RunId == endedRunId))
                {
                    ApplyPendingApprovals([.. _pendingAgentApprovals.Peek().Where(p => p.RunId != endedRunId)]);
                }
            });
        }
    }

    /// <summary>
    /// 在事件泵线程上记录本桌面端任务的 RunId（先于全局事件总线分发同一批次执行），
    /// 供后续事件按 RunId 归属过滤以及暂停/取消精准命中当前任务。
    /// </summary>
    /// <param name="localRunSeq">发起任务时分配的本地序号（用于丢弃已结束旧任务的迟到回调）。</param>
    /// <param name="batch">本任务的节流事件批次。</param>
    private void BindForegroundAgentRun(long localRunSeq, IReadOnlyList<AgentUiEvent> batch)
    {
        foreach (var evt in batch)
        {
            if (evt.RunId == Guid.Empty)
            {
                continue;
            }

            lock (_agentRunGate)
            {
                if (_agentLocalRunSeq == localRunSeq && _agentForegroundRunId == Guid.Empty)
                {
                    _agentForegroundRunId = evt.RunId;
                }
            }

            return;
        }
    }

    /// <summary>
    /// 在 UI 线程批量投影 50ms 节流后的流式 Agent 事件；组件已卸载后严格丢弃不写入状态。
    /// 事件按 RunId 归属过滤：桌面端有任务运行时，画布只接收该任务的事件，其他任务（如 Side Panel 发起）的事件
    /// 只用于弹出/收起审批；没有桌面端任务时镜像最新活跃任务，切换到新任务时先清空旧时间线，绝不把两个任务的步骤混在一起。
    /// 画布上的任务仍在执行、用户已离开该任务，或用户正在填写新任务时，不切换到其他任务。
    /// </summary>
    /// <param name="events">事件批次。</param>
    private void ApplyThrottledAgentEvents(IReadOnlyList<AgentUiEvent> events)
    {
        if (events.Count == 0 || !IsMounted)
        {
            return;
        }

        // 在分发线程上立即快照归属信息：本任务的 RunId 已由 BindForegroundAgentRun 先行登记，
        // 避免任务结束后 finally 清空登记与 UI 线程执行之间的竞态导致迟到事件被误判。
        bool localRunActive;
        Guid foregroundRunId;
        lock (_agentRunGate)
        {
            localRunActive = _agentLocalRunCts is not null;
            foregroundRunId = _agentForegroundRunId;
        }

        RunOnUi(() =>
        {
            if (!IsMounted)
            {
                return;
            }

            var ct = GetLifecycleToken();
            if (ct.IsCancellationRequested)
            {
                return;
            }

            var currentThought = _agentLiveThought.Peek();
            var steps = new List<AgentRunStep>(_agentTimelineSteps.Peek());
            var activeId = _agentActiveRunId.Peek();
            var activeStatus = _agentActiveRunStatus.Peek();
            var summary = _agentSelectedRunSummary.Peek();
            var pausing = _agentPausing.Peek();
            var refreshRuns = false;

            // 以编排器为准剔除已在别处处理或已失效的审批；本批新到的审批不在此列，它们可能还没来得及登记。
            var approvals = _pendingAgentApprovals.Peek()
                .Where(p => _agentController?.IsApprovalPending(p.RunId, p.ApprovalGeneration) == true)
                .ToList();

            foreach (var evt in events)
            {
                Interlocked.Increment(ref _agentEventAppliedCount);

                // 文本与步骤不改变任务状态；其余事件会，侧栏的任务列表要跟着更新。
                refreshRuns |= evt.Kind is not ("delta" or "step");

                // 审批是安全提示，任何任务（含 Side Panel 发起）的审批都要弹出，几个任务同时等待时逐个显示；终态只收起同一任务的审批。
                var isTerminal = evt.Kind is "completed" or "failed" or "error" or "cancelled" or "canceled";
                if (evt.Kind is "approval" or "approval_required" && evt.PendingApproval is { } incoming)
                {
                    approvals.RemoveAll(p => p.RunId == incoming.RunId);
                    approvals.Add(incoming);
                }
                else if (isTerminal)
                {
                    approvals.RemoveAll(p => p.RunId == evt.RunId);
                }

                if (evt.RunId != Guid.Empty)
                {
                    if (localRunActive)
                    {
                        // 桌面端任务运行中：只接收本任务事件；RunId 尚未登记时的事件必然来自其他任务。
                        if (evt.RunId != foregroundRunId)
                        {
                            _agentUnfollowedRunIds.Add(evt.RunId);
                            continue;
                        }
                    }
                    else if (activeId != evt.RunId)
                    {
                        var isComposing = activeId is null && !string.IsNullOrWhiteSpace(_agentGoalInput.Peek());
                        if (isComposing || _agentUnfollowedRunIds.Contains(evt.RunId) || IsLiveAgentRun(activeId, activeStatus))
                        {
                            continue;
                        }

                        // 镜像模式下切换到另一个任务：先清空旧任务的时间线、思考与摘要，避免步骤串台。
                        steps.Clear();
                        currentThought = string.Empty;
                        summary = null;
                        pausing = false;
                    }

                    activeId = evt.RunId;
                }

                activeStatus = evt.Status;

                // 暂停只在步骤之间生效：已暂停、已结束，或又完成了一步，都说明之前的“正在暂停”不再成立。
                if (isTerminal || evt.Kind == "step" || evt.Status == AgentRunStatus.Paused)
                {
                    pausing = false;
                }

                if (evt.Kind == "delta" && !string.IsNullOrEmpty(evt.TextDelta))
                {
                    currentThought += evt.TextDelta;
                    if (currentThought.Length > 2000)
                    {
                        currentThought = currentThought[^2000..];
                    }
                }
                else if (evt.Kind == "step" && evt.Step is { } step)
                {
                    // 从侧栏打开进行中的任务时，刚读出的步骤可能又随事件送来一次。
                    if (steps.TrueForAll(s => s.Id != step.Id))
                    {
                        steps.Add(step);
                    }

                    currentThought = string.Empty;
                }
                else if (isTerminal)
                {
                    summary = evt.Summary ?? summary;
                }
            }

            Reactive.Batch(() =>
            {
                _agentActiveRunId.Value = activeId;
                _agentActiveRunStatus.Value = activeStatus;
                _agentLiveThought.Value = currentThought;
                _agentTimelineSteps.Value = steps;
                _agentSelectedRunSummary.Value = summary;
                _agentPausing.Value = pausing;
            });

            ApplyPendingApprovals(approvals);
            if (refreshRuns)
            {
                _ = RefreshAgentDataAsync();
            }
        });
    }

    /// <summary>更新等待审批的队列，弹窗始终显示第一项；正在显示的审批若因别处处理或任务结束而消失，告诉用户原因。</summary>
    /// <param name="approvals">最新队列。</param>
    private void ApplyPendingApprovals(List<AgentPendingApproval> approvals)
    {
        var current = _pendingAgentApprovals.Peek();
        if (current.SequenceEqual(approvals))
        {
            return;
        }

        if (current is [var closed, ..] && !approvals.Contains(closed))
        {
            Notify(AlertTone.Info, ShellLocalization.T(ActiveLocale, "agent.approval.stale"));
        }

        ShowPendingApprovals(approvals);
    }

    /// <summary>写入审批队列；换成另一项审批时重新计时并把焦点放到“拒绝”。</summary>
    /// <param name="approvals">最新队列。</param>
    private void ShowPendingApprovals(List<AgentPendingApproval> approvals)
    {
        var shown = _pendingAgentApprovals.Peek() is [var first, ..] ? first : null;
        _pendingAgentApprovals.Value = approvals;
        if (approvals is [var next, ..] && next != shown)
        {
            _agentApprovalShownAt = Environment.TickCount64;
            FocusAgentRejectButton(next.ApprovalGeneration);
        }
    }

    /// <summary>将焦点强制定位到审批弹窗的默认“拒绝”安全按钮，防止长按 Enter 误批。</summary>
    /// <param name="expectedGeneration">当前待审批代次。</param>
    private void FocusAgentRejectButton(long expectedGeneration)
    {
        _agentRejectButtonRef.Current?.Focus();
        Root?.RequestAfterLayout(() =>
        {
            if (IsMounted && _pendingAgentApprovals.Peek() is [var shown, ..] && shown.ApprovalGeneration == expectedGeneration)
            {
                _agentRejectButtonRef.Current?.Focus();
            }
        });
    }

    /// <summary>拒绝指定代次的高危审批（默认拒绝路径，同时忽略陈旧代次回调）。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="expectedGeneration">按钮渲染时捕获的审批代次。</param>
    private void RejectPendingAgentApproval(Guid runId, long expectedGeneration) =>
        ResolvePendingAgentApproval(runId, expectedGeneration, approved: false);

    /// <summary>批准指定代次的高危审批（严格校验代次匹配，陈旧按钮回调直接丢弃）。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="expectedGeneration">按钮渲染时捕获的审批代次。</param>
    private void ApprovePendingAgentApproval(Guid runId, long expectedGeneration)
    {
        // 上一项审批刚处理完，下一项就出现在同一位置：忽略紧接着的点击，避免双击把没看过的操作也批准了。
        if (Environment.TickCount64 - _agentApprovalShownAt >= MinApprovalReadMilliseconds)
        {
            ResolvePendingAgentApproval(runId, expectedGeneration, approved: true);
        }
    }

    /// <summary>提交用户对当前审批的决定，并显示下一项；决定没有被接受（已失效）时告诉用户。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="expectedGeneration">按钮渲染时捕获的审批代次。</param>
    /// <param name="approved">是否批准。</param>
    private void ResolvePendingAgentApproval(Guid runId, long expectedGeneration, bool approved)
    {
        var approvals = _pendingAgentApprovals.Peek();
        if (approvals is not [var current, ..] || current.RunId != runId || current.ApprovalGeneration != expectedGeneration)
        {
            return;
        }

        var accepted = _agentController?.TrySubmitApproval(runId, expectedGeneration, approved) == true;
        _lastApprovalDecision = approved;
        _lastApprovalGeneration = expectedGeneration;
        Interlocked.Increment(ref _agentApprovalResolutionCount);
        ShowPendingApprovals([.. approvals.Skip(1)]);
        if (!accepted)
        {
            Notify(AlertTone.Info, ShellLocalization.T(ActiveLocale, "agent.approval.stale"));
        }
    }

    /// <summary>
    /// 返回暂停/恢复/取消应当作用的任务 ID：桌面端任务运行中时固定指向该任务（不受画布当前显示内容影响），
    /// 其 RunId 尚未登记时返回 <see langword="null"/>；否则回退为画布当前任务。
    /// </summary>
    /// <returns>可控制的任务 ID；暂不可控制时为 <see langword="null"/>。</returns>
    private Guid? GetControllableAgentRunId()
    {
        lock (_agentRunGate)
        {
            if (_agentLocalRunCts is not null)
            {
                return _agentForegroundRunId == Guid.Empty ? null : _agentForegroundRunId;
            }
        }

        return _agentActiveRunId.Peek();
    }

    /// <summary>请求暂停当前任务以供人工接管浏览器；当前步骤结束后才真正停下，收到“已暂停”事件前显示“正在暂停”。</summary>
    private void PauseActiveAgentRun()
    {
        if (_agentController is null || GetControllableAgentRunId() is not Guid id)
        {
            return;
        }

        if (_agentController.TryPauseRun(id))
        {
            _agentPausing.Value = true;
        }
        else
        {
            ReportAgentRunControlRefused();
        }
    }

    /// <summary>人工接管完成后恢复当前暂停的 Agent 任务。</summary>
    private void ResumeActiveAgentRun()
    {
        if (_agentController is null || GetControllableAgentRunId() is not Guid id)
        {
            return;
        }

        if (_agentController.TryResumeRun(id))
        {
            _agentPausing.Value = false;
            _agentActiveRunStatus.Value = AgentRunStatus.Running;
        }
        else
        {
            ReportAgentRunControlRefused();
        }
    }

    /// <summary>暂停、恢复或取消没有被接受时说明原因，并重新读取任务的真实状态。</summary>
    private void ReportAgentRunControlRefused()
    {
        Notify(AlertTone.Info, ShellLocalization.T(ActiveLocale, "agent.err.controlRefused"));
        _ = RefreshAgentDataAsync();
    }

    /// <summary>
    /// 取消当前运行中的 Agent 任务：已拿到 RunId 时先走编排器的正常取消，
    /// 同时触发本任务独立的取消源，保证启动早期（尚无 RunId）也能立即中断。
    /// </summary>
    private void CancelActiveAgentRun()
    {
        if (_agentController is null)
        {
            return;
        }

        CancellationTokenSource? localRunCts;
        Guid foregroundRunId;
        lock (_agentRunGate)
        {
            localRunCts = _agentLocalRunCts;
            foregroundRunId = _agentForegroundRunId;
        }

        if (localRunCts is null)
        {
            if (_agentActiveRunId.Peek() is Guid id && !_agentController.TryCancelRun(id))
            {
                ReportAgentRunControlRefused();
            }

            return;
        }

        if (foregroundRunId != Guid.Empty)
        {
            _agentController.TryCancelRun(foregroundRunId);
        }

        try
        {
            localRunCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 任务恰好在此刻结束并释放了取消源，无需再取消。
        }
    }

    /// <summary>将当前目标提示词保存为可复用技能。</summary>
    /// <returns>异步任务。</returns>
    private async Task SaveCurrentGoalAsSkillAsync()
    {
        if (_agentController is null)
        {
            return;
        }

        var goal = _agentGoalInput.Peek().Trim();
        if (string.IsNullOrWhiteSpace(goal))
        {
            return;
        }

        // 目标可能有很多行，技能名称只取第一行开头。
        var firstLine = goal.Split('\n', 2)[0].TrimEnd();
        var skillName = firstLine.Length > 32 ? firstLine[..32] : firstLine;
        var domains = _agentAllowedDomainsInput.Peek()
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        try
        {
            var (saved, all) = await _agentController.SaveSkillAsync(skillName, goal, domains, GetLifecycleToken()).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (!IsMounted)
                {
                    return;
                }

                _agentSkills.Value = all;
            });
            Notify(AlertTone.Info, ShellLocalization.Tf(ActiveLocale, "agent.skillSaved", saved.Name));
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>
    /// 将已有技能填充到指令输入框与允许域名白名单；严格遵守默认拒绝契约（空域名技能绝不自动升级为任意公网放行）。
    /// 内容与保存时不一致（在应用之外被改动过）的技能不使用。
    /// </summary>
    /// <param name="skill">所选技能。</param>
    /// <returns>已填入返回 <see langword="true"/>；技能不可用时提示原因并返回 <see langword="false"/>。</returns>
    private bool TryApplyAgentSkill(AgentSkill skill)
    {
        if (!skill.VerifyIntegrity())
        {
            Notify(AlertTone.Danger, ShellLocalization.Tf(ActiveLocale, "skills.integrityFailed", skill.Name));
            return false;
        }

        Reactive.Batch(() =>
        {
            _agentGoalInput.Value = skill.PromptTemplate;
            _agentAllowedDomainsInput.Value = string.Join(", ", skill.AllowedDomains);
            _agentAllowAnyPublic.Value = false;
        });
        return true;
    }

    /// <summary>删除技能前请用户确认。</summary>
    /// <param name="skillId">技能 ID。</param>
    private void RequestDeleteAgentSkill(Guid skillId)
    {
        if (_agentSkills.Peek().FirstOrDefault(s => s.Id == skillId) is not { } skill)
        {
            return;
        }

        var locale = ActiveLocale;
        _confirmRequest.Value = new ConfirmRequest(
            ShellLocalization.T(locale, "confirm.deleteSkill.title"),
            ShellLocalization.Tf(locale, "confirm.deleteSkill.body", skill.Name),
            ShellLocalization.T(locale, "common.delete"),
            () => { _ = DeleteAgentSkillAsync(skillId); });
    }

    /// <summary>删除指定技能并刷新列表。</summary>
    /// <param name="skillId">技能 ID。</param>
    /// <returns>异步任务。</returns>
    private async Task DeleteAgentSkillAsync(Guid skillId)
    {
        if (_agentController is null)
        {
            return;
        }

        try
        {
            var updated = await _agentController.DeleteSkillAsync(skillId, GetLifecycleToken()).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _agentSkills.Value = updated;
                }
            });
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>请求清除已结束的历史任务：先弹出确认框，确认后才删除。</summary>
    private void RequestClearFinishedRuns()
    {
        var locale = ActiveLocale;
        _confirmRequest.Value = new ConfirmRequest(
            ShellLocalization.T(locale, "confirm.clearTasks.title"),
            ShellLocalization.T(locale, "confirm.clearTasks.body"),
            ShellLocalization.T(locale, "confirm.clearTasks.action"),
            () => { _ = ClearFinishedRunsAsync(); });
    }

    /// <summary>删除全部已结束任务的记录与截图；画布正显示其中之一时一并清空。</summary>
    /// <returns>异步任务。</returns>
    private async Task ClearFinishedRunsAsync()
    {
        if (_agentController is null)
        {
            return;
        }

        try
        {
            var ct = GetLifecycleToken();
            var removed = await Task.Run(() => _agentController.ClearFinishedRunsAsync(ct), ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (IsMounted && !IsCanvasRunActive())
                {
                    ResetAgentCanvas();
                }
            });
            await RefreshAgentDataAsync().ConfigureAwait(false);
            Notify(AlertTone.Success, ShellLocalization.Tf(ActiveLocale, "sidebar.tasksCleared", removed));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>加载选中历史任务的执行步骤明细。</summary>
    /// <param name="run">历史任务记录。</param>
    /// <returns>异步任务。</returns>
    private async Task SelectAgentRunAsync(AgentRun run)
    {
        if (_agentController is null)
        {
            return;
        }

        // 桌面端任务运行中不允许把画布切到历史任务：否则实时步骤会被追加到历史任务后面，
        // 用户也会失去正在运行任务的进度视图。
        if (_agentIsRunning.Peek())
        {
            Notify(AlertTone.Info, ShellLocalization.T(ActiveLocale, "agent.err.runInProgress"));
            return;
        }

        try
        {
            var steps = await _agentController.LoadRunStepsAsync(run.Id, GetLifecycleToken()).ConfigureAwait(false);
            RunOnUi(() =>
            {
                // 加载期间用户可能已发起新任务：此时不得再用历史任务覆盖实时画布。
                if (!IsMounted || _agentIsRunning.Peek())
                {
                    return;
                }

                if (_agentActiveRunId.Peek() != run.Id)
                {
                    UnfollowCanvasRun();
                }

                _agentUnfollowedRunIds.Remove(run.Id);
                Reactive.Batch(() =>
                {
                    _agentPausing.Value = false;
                    _agentActiveRunId.Value = run.Id;
                    _agentActiveRunStatus.Value = run.Status;
                    _agentTimelineSteps.Value = steps;
                    _agentSelectedRunSummary.Value = run.FinalSummary ?? run.LastError;
                    _agentLiveThought.Value = string.Empty;
                });
            });
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>把最新供应商与模型列表写入 UI 状态，并修正失效的默认模型与供应商选中项（须在 <c>Reactive.Batch</c> 内调用）。</summary>
    /// <param name="snapshot">最新聚合快照。</param>
    private void ApplyOperatorsAndModels(AgentWorkspaceSnapshot snapshot)
    {
        _agentOperators.Value = snapshot.Operators;
        _agentProviders.Value = snapshot.Providers;

        var selectedModel = _agentSelectedProviderId.Peek();
        if (!snapshot.Providers.Any(p => p.Id.ToString("D") == selectedModel))
        {
            _agentSelectedProviderId.Value = ResolveDefaultModelId(snapshot.Providers, _defaultAgentModelId.Peek());
        }

        if (_editingOperatorId.Peek() is Guid editingId)
        {
            if (snapshot.Operators.Any(o => o.Id == editingId))
            {
                return;
            }

            ApplyProviderPreset(AgentProviderPreset.FindOrDefault(_selectedOperatorPresetId.Peek()));
        }

        // 左侧「可添加」不再列出已配置的内置供应商：若当前正选中它，则直接切到已保存的那一项。
        var saved = snapshot.Operators.FirstOrDefault(o => AgentProviderPreset.FindByBaseUrl(o.BaseUrl)?.Id == _selectedOperatorPresetId.Peek());
        if (saved is not null)
        {
            SelectOperatorForEdit(saved);
        }
    }

    /// <summary>按内置供应商预设填充新增表单（绝不填充任何密钥）。</summary>
    /// <param name="preset">供应商预设模板。</param>
    private void ApplyProviderPreset(AgentProviderPreset preset)
    {
        Reactive.Batch(() =>
        {
            _editingOperatorId.Value = null;
            _selectedOperatorPresetId.Value = preset.Id;
            _newProviderName.Value = preset.Id == "custom" ? string.Empty : preset.GetLocalizedName(ActiveLocale);
            _newProviderBaseUrl.Value = preset.BaseUrl;
            _newProviderApiKey.Value = string.Empty;
        });
    }

    /// <summary>选中已保存的供应商并载入编辑表单（密钥不回显，留空即沿用）。</summary>
    /// <param name="target">目标供应商。</param>
    private void SelectOperatorForEdit(AgentOperatorConfig target)
    {
        Reactive.Batch(() =>
        {
            _editingOperatorId.Value = target.Id;
            _newProviderName.Value = target.Name;
            _newProviderBaseUrl.Value = target.BaseUrl;
            _newProviderApiKey.Value = string.Empty;
        });
    }

    /// <summary>解析「模型配置」页当前生效的供应商：优先用户选中项，否则取列表首个。</summary>
    /// <param name="operators">供应商列表。</param>
    /// <param name="selectedId">用户选中的供应商 ID。</param>
    /// <returns>生效的供应商；列表为空时返回 <see langword="null"/>。</returns>
    private static AgentOperatorConfig? ResolveModelOperator(IReadOnlyList<AgentOperatorConfig> operators, Guid? selectedId) =>
        operators.FirstOrDefault(o => o.Id == selectedId) ?? (operators.Count > 0 ? operators[0] : null);

    /// <summary>在「模型配置」页切换供应商；该供应商还没有模型时预填其推荐模型。</summary>
    /// <param name="target">目标供应商。</param>
    private void SelectModelOperator(AgentOperatorConfig target)
    {
        var hasModels = _agentProviders.Peek().Any(p => p.OperatorId == target.Id);
        Reactive.Batch(() =>
        {
            _modelOperatorId.Value = target.Id;
            _newProviderModel.Value = hasModels ? string.Empty : AgentProviderPreset.FindByBaseUrl(target.BaseUrl)?.DefaultModel ?? string.Empty;
        });
    }

    /// <summary>保存供应商（新增或更新）；保存成功后清空界面里的 API Key 明文，没有保存成功则保留，用户改正后不必重新输入。</summary>
    /// <returns>异步任务。</returns>
    private async Task SaveAgentOperatorAsync()
    {
        if (_agentController is null || _savingAgentOperator.Peek())
        {
            return;
        }

        var name = _newProviderName.Peek().Trim();
        var baseUrl = _newProviderBaseUrl.Peek().Trim();
        var rawApiKey = _newProviderApiKey.Peek();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(baseUrl))
        {
            Notify(AlertTone.Danger, ShellLocalization.T(ActiveLocale, "operators.errRequired"));
            return;
        }

        _savingAgentOperator.Value = true;
        try
        {
            var (saved, snapshot) = await _agentController.SaveOperatorAsync(
                _editingOperatorId.Peek(),
                name,
                baseUrl,
                rawApiKey,
                GetLifecycleToken()).ConfigureAwait(false);

            RunOnUi(() =>
            {
                if (!IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    SelectOperatorForEdit(saved);
                    ApplyOperatorsAndModels(snapshot);
                    SelectModelOperator(saved);
                    _savingAgentOperator.Value = false;
                });
            });
            Notify(AlertTone.Info, ShellLocalization.Tf(ActiveLocale, "operators.saved", saved.Name));
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _savingAgentOperator.Value = false;
                }
            });
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>删除供应商前请用户确认：会连同其模型与密钥一起删除。</summary>
    /// <param name="target">目标供应商。</param>
    private void RequestDeleteOperator(AgentOperatorConfig target)
    {
        var locale = ActiveLocale;
        var modelCount = AgentOperatorsPageView.CountModels(_agentProviders.Peek(), target.Id);
        _confirmRequest.Value = new ConfirmRequest(
            ShellLocalization.T(locale, "confirm.deleteOperator.title"),
            ShellLocalization.Tf(locale, "confirm.deleteOperator.body", target.Name, modelCount),
            ShellLocalization.T(locale, "common.delete"),
            () => { _ = DeleteAgentOperatorAsync(target); });
    }

    /// <summary>删除指定供应商及其下全部模型，并删除本机保存的密钥。</summary>
    /// <param name="target">目标供应商。</param>
    /// <returns>异步任务。</returns>
    private async Task DeleteAgentOperatorAsync(AgentOperatorConfig target)
    {
        if (_agentController is null)
        {
            return;
        }

        try
        {
            var snapshot = await _agentController.DeleteOperatorAsync(target.Id, GetLifecycleToken()).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    Reactive.Batch(() => ApplyOperatorsAndModels(snapshot));
                }
            });
            Notify(AlertTone.Info, ShellLocalization.Tf(ActiveLocale, "operators.deleted", target.Name));
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            Notify(AlertTone.Danger, ex.Message);

            // 记录先删、密钥后删：密钥删除失败时记录已经没有了，重新读取列表才能显示真实情况。
            await RefreshAgentDataAsync().ConfigureAwait(false);
        }
    }

    /// <summary>在当前选中的供应商下添加模型，并设为「新增任务」默认模型。</summary>
    /// <returns>异步任务。</returns>
    private async Task AddOperatorModelAsync()
    {
        var owner = ResolveModelOperator(_agentOperators.Peek(), _modelOperatorId.Peek());
        var model = _newProviderModel.Peek().Trim();
        if (_agentController is null || owner is null || model.Length == 0 || _savingAgentProvider.Peek())
        {
            return;
        }

        _savingAgentProvider.Value = true;
        try
        {
            var (added, all) = await _agentController.AddOperatorModelAsync(owner.Id, model, GetLifecycleToken()).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (!IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _agentProviders.Value = all;
                    _newProviderModel.Value = string.Empty;
                    _savingAgentProvider.Value = false;
                });
            });
            if (await SetDefaultAgentModelAsync(added.Id).ConfigureAwait(false))
            {
                Notify(AlertTone.Info, ShellLocalization.Tf(ActiveLocale, "models.add.saved", $"{added.Name} · {added.Model}"));
            }
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _savingAgentProvider.Value = false;
                }
            });
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>测试指定 AI 模型 Provider 的网络与凭据连通性。</summary>
    /// <param name="providerId">Provider ID。</param>
    /// <returns>异步任务。</returns>
    private async Task TestAgentProviderAsync(Guid providerId)
    {
        if (_agentController is null)
        {
            return;
        }

        _testingProviderId.Value = providerId;
        try
        {
            var (ok, message) = await _agentController.TestProviderConnectionAsync(providerId, GetLifecycleToken()).ConfigureAwait(false);
            Notify(ok ? AlertTone.Info : AlertTone.Danger, ok ? ShellLocalization.T(ActiveLocale, "settings.agent.testOk") : message);
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _testingProviderId.Value = null;
                }
            });
        }
    }

    /// <summary>删除模型前请用户确认。</summary>
    /// <param name="modelId">模型 ID。</param>
    private void RequestDeleteAgentModel(Guid modelId)
    {
        if (_agentProviders.Peek().FirstOrDefault(p => p.Id == modelId) is not { } model)
        {
            return;
        }

        var locale = ActiveLocale;
        _confirmRequest.Value = new ConfirmRequest(
            ShellLocalization.T(locale, "confirm.deleteModel.title"),
            ShellLocalization.Tf(locale, "confirm.deleteModel.body", $"{model.Name} · {model.Model}"),
            ShellLocalization.T(locale, "common.delete"),
            () => { _ = DeleteAgentProviderAsync(modelId); });
    }

    /// <summary>删除指定模型（供应商及其密钥保留）。</summary>
    /// <param name="providerId">Provider ID。</param>
    /// <returns>异步任务。</returns>
    private async Task DeleteAgentProviderAsync(Guid providerId)
    {
        if (_agentController is null)
        {
            return;
        }

        try
        {
            var updated = await _agentController.DeleteProviderAsync(providerId, GetLifecycleToken()).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (!IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _agentProviders.Value = updated;
                    if (_agentSelectedProviderId.Peek() == providerId.ToString("D"))
                    {
                        _agentSelectedProviderId.Value = ResolveDefaultModelId(updated, _defaultAgentModelId.Peek());
                    }
                });
            });
            Notify(AlertTone.Info, ShellLocalization.T(ActiveLocale, "settings.agent.deleted"));
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            Notify(AlertTone.Danger, ex.Message);
            await RefreshAgentDataAsync().ConfigureAwait(false);
        }
    }
}
