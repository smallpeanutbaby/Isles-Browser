using System.Globalization;
using AwA.Arc;
using AwAUI.Platform;
using AwAUI.UI;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Desktop.Localization;
using IslesBrowser.Desktop.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ArcAlert = AwA.Arc.Alert;
using ArcButton = AwA.Arc.Button;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 基于 AwAUI 与 AwA.Arc 构建的轻量级桌面主壳子视图，负责响应式状态绑定、快捷键与托盘生命周期协调、
/// 子页面/弹窗装配，并将所有业务操作与优雅停机委托给无 UI 依赖的 <see cref="WorkspaceController"/>。
/// </summary>
public sealed partial class MainShellView : Component, IDisposable
{
    private readonly WorkspaceController _controller;
    private readonly ILogger<MainShellView> _logger;
    private readonly DesktopTrayManager _trayManager;

    private readonly State<NavSection> _activeSection = new(NavSection.Profiles);
    private readonly State<IReadOnlyList<BrowserProfile>> _profileItems = new([]);
    private readonly State<IReadOnlyList<ProxyServer>> _proxyItems = new([]);
    private readonly State<IReadOnlyList<ProfileTemplate>> _templateItems = new([]);
    private readonly State<IReadOnlyList<AutomationSchedule>> _automationSchedules = new([]);
    private readonly State<IReadOnlyList<AutomationRunRecord>> _automationRuns = new([]);
    private readonly State<IReadOnlyDictionary<Guid, ProfileSessionInfo>> _runningSessions = new(new Dictionary<Guid, ProfileSessionInfo>());
    private readonly State<IReadOnlySet<Guid>> _launchingIds = new(new HashSet<Guid>());
    private readonly State<IReadOnlySet<Guid>> _selectedProfileIds = new(new HashSet<Guid>());
    private readonly State<string> _selectedProfileGroup = new(ProfileGroupFilter.AllGroupKey);
    private readonly State<string> _bulkProxySelection = new(CreateProfileDialogView.DirectProxyOptionValue);
    private readonly State<string> _bulkGroupInput = new(string.Empty);
    private readonly State<bool> _bulkBusy = new(false);
    private readonly State<IReadOnlySet<Guid>> _checkingProxyIds = new(new HashSet<Guid>());
    private readonly State<bool> _checkingAllProxies = new(false);
    private readonly State<WindowSyncStatus> _windowSyncStatus = new(new WindowSyncStatus(false, null, [], 0, 20, 120, null));
    private readonly State<bool> _showWindowSyncDialog = new(false);
    private readonly State<string> _syncMasterId = new(string.Empty);
    private readonly State<IReadOnlySet<Guid>> _syncFollowerIds = new(new HashSet<Guid>());
    private readonly State<string> _syncJitterMin = new("20");
    private readonly State<string> _syncJitterMax = new("120");
    private readonly State<string?> _syncDialogError = new((string?)null);
    private readonly State<bool> _syncDialogBusy = new(false);
    private readonly State<string> _profileSearch = new(string.Empty);
    private readonly State<string> _proxySearch = new(string.Empty);
    private readonly Ref<Element> _profileSearchRef = new();
    private readonly Ref<Element> _proxySearchRef = new();

    private readonly State<bool> _showCreateScheduleForm = new(false);
    private readonly State<string> _newScheduleName = new(string.Empty);
    private readonly State<string> _newScheduleScript = new(string.Empty);
    private readonly State<string> _newScheduleProfileId = new(AutomationPageView.NoTargetProfileOptionValue);
    private readonly State<string> _newScheduleGroup = new(string.Empty);
    private readonly State<string> _newScheduleInterval = new("60");
    private readonly State<bool> _newScheduleHeadless = new(true);
    private readonly State<string?> _scheduleFormError = new((string?)null);
    private readonly State<bool> _automationBusy = new(false);

    // 正在执行的脚本：键与页面上的行对应，取消令牌源只在 UI 线程上读写。
    private readonly Dictionary<string, CancellationTokenSource> _automationRunCancellations = new(StringComparer.Ordinal);
    private readonly State<IReadOnlySet<string>> _runningAutomationKeys = new(new HashSet<string>());

    private readonly State<bool> _showCreateProfileDialog = new(false);
    private readonly State<string> _newProfileName = new(string.Empty);
    private readonly State<string> _newProfileGroup = new(string.Empty);
    private readonly State<string> _newProfileProxyId = new(CreateProfileDialogView.DirectProxyOptionValue);
    private readonly State<string> _newProfileTemplateId = new(CreateProfileDialogView.NoTemplateOptionValue);
    private readonly State<string> _newProfileNotes = new(string.Empty);
    private readonly State<string?> _profileDialogError = new((string?)null);
    private readonly State<bool> _createProfileBusy = new(false);

    private readonly State<bool> _showCreateProxyDialog = new(false);
    private readonly State<string> _newProxyRaw = new(string.Empty);
    private readonly State<string> _newProxyName = new(string.Empty);
    private readonly State<string?> _proxyDialogError = new((string?)null);
    private readonly State<bool> _createProxyBusy = new(false);
    private bool _returnToCreateProfileAfterProxy;

    private readonly State<bool> _showBatchProxyDialog = new(false);
    private readonly State<string> _batchProxyRaw = new(string.Empty);
    private readonly State<string?> _batchProxyError = new((string?)null);
    private readonly State<bool> _batchProxyBusy = new(false);

    private readonly State<bool> _showBackupDialog = new(false);
    private readonly State<bool> _backupImportMode = new(false);
    private readonly State<string> _backupFilePath = new(string.Empty);
    private readonly State<string> _backupPassphrase = new(string.Empty);
    private readonly State<bool> _backupIncludePasswords = new(true);
    private readonly State<bool> _backupConfirmOverwrite = new(false);
    private readonly State<string?> _backupDialogError = new((string?)null);
    private readonly State<bool> _backupBusy = new(false);
    private readonly State<(Guid Id, string Name)?> _pendingDeleteProfile = new(((Guid Id, string Name)?)null);
    private readonly State<bool> _deleteProfileBusy = new(false);
    private readonly State<IReadOnlyList<(Guid Id, string Name)>?> _pendingBulkDeleteProfiles = new((IReadOnlyList<(Guid Id, string Name)>?)null);
    private readonly State<(Guid Id, string Name, IReadOnlyList<Guid> BoundProfileIds, string? Notice, long Generation)?> _pendingDeleteProxy = new(((Guid Id, string Name, IReadOnlyList<Guid> BoundProfileIds, string? Notice, long Generation)?)null);
    private readonly State<bool> _deleteProxyBusy = new(false);
    private readonly Ref<Element> _deleteProxyCancelRef = new();
    private readonly State<IReadOnlyList<(Guid Id, string Name)>> _pendingDiskCleanups = new([]);
    private readonly State<bool> _diskCleanupBusy = new(false);
    private readonly State<ConfirmRequest?> _confirmRequest = new((ConfirmRequest?)null);
    private readonly State<BrowserProfile?> _editingFingerprintProfile = new((BrowserProfile?)null);
    private readonly State<FingerprintFormState> _fingerprintForm = new(new FingerprintFormState());
    private readonly State<string?> _fingerprintDialogError = new((string?)null);
    private readonly State<bool> _fingerprintDialogBusy = new(false);
    private readonly State<bool> _fingerprintConflict = new(false);

    private readonly State<string> _kernelPathInput = new(string.Empty);
    private readonly State<string> _ipLookupInput = new(AppSettings.DefaultIpLookupUrl);
    private readonly State<bool> _enableRemoteDebugging = new(false);

    // 「插件配置」页显示的是已保存的设置，不受设置页尚未保存的修改影响。
    private readonly State<bool> _savedRemoteDebugging = new(false);
    private readonly State<bool> _enableAutomationApi = new(false);
    private readonly State<string> _automationApiPortInput = new("0");
    private readonly State<string?> _automationApiBaseUrl = new((string?)null);
    private readonly State<bool> _minimizeToTrayOnClose = new(false);
    private readonly State<bool> _savingKernelSettings = new(false);
    private readonly State<bool> _savingAutomationSettings = new(false);
    private readonly State<KernelInfo?> _kernelInfo = new((KernelInfo?)null);
    private readonly State<bool> _darkTheme;
    private readonly State<bool> _isMaximized = new(false);
    private readonly State<string> _languagePreference;
    private readonly State<string> _activeSettingsTab = new(SettingsPageView.TabAppearance);
    private readonly State<string?> _statusMessage = new((string?)null);
    private readonly State<AlertTone> _statusTone = new(AlertTone.Info);

    private CancellationTokenSource? _lifecycleCts;
    private UIHost? _observedHost;
    private UIRoot? _observedRoot;
    private AwAUI.UI.Window? _observedTopLevel;
    private int _closing;
    private long _createProfileOpSeq;
    private long _createProxyOpSeq;
    private long _deleteProxyOpSeq;
    private long _deleteProxyConfirmGen;
    private long _fingerprintOpSeq;

    // 设置读取成功之前不允许保存，否则会用输入框里的默认值盖掉用户原来的设置。
    private bool _settingsLoaded;

    // 用户在初始加载完成前已切换过外观偏好时，不再用加载到的旧值覆盖。
    private bool _appearanceChangedByUser;

    /// <summary>
    /// 初始化桌面端主壳子视图。
    /// </summary>
    /// <param name="controller">工作区应用服务控制器。</param>
    /// <param name="initialDarkTheme">启动时的初始深色主题状态。</param>
    /// <param name="initialLanguage">启动时的初始界面语言偏好（如 <c>auto</c>、<c>zh-CN</c>、<c>en-US</c>）。</param>
    /// <param name="logger">可选诊断日志记录器。</param>
    /// <param name="agentController">可选内置 AI Agent 工作台应用控制器。</param>
    public MainShellView(
        WorkspaceController controller,
        bool initialDarkTheme = false,
        string? initialLanguage = null,
        ILogger<MainShellView>? logger = null,
        AgentWorkspaceController? agentController = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _logger = logger ?? NullLogger<MainShellView>.Instance;
        _agentController = agentController;
        _darkTheme = new State<bool>(initialDarkTheme);
        _languagePreference = new State<string>(AppLocalizer.NormalizePreference(initialLanguage));
        _trayManager = new DesktopTrayManager(OnRestoreFromTray, ForceQuitApplication);
    }

    /// <summary>
    /// 获取当前选中的侧边栏分区（不触发响应式订阅，供测试与外部查询）。
    /// </summary>
    public NavSection ActiveSection => _activeSection.Peek();

    /// <summary>
    /// 获取当前实际生效的界面语言代码（不触发响应式订阅，供测试与外部查询）。
    /// </summary>
    public string ActiveLocale => AppLocalizer.ResolveEffectiveCode(_languagePreference.Peek());

    /// <summary>
    /// 获取组件作用域外挂载的布局样式表。
    /// </summary>
    protected override string GlobalStyleSheet => ShellStyles.Css;

    /// <summary>
    /// 取消未完成的异步加载任务、解除运行时与输入事件订阅并释放托盘及取消令牌源。
    /// </summary>
    public void Dispose()
    {
        ClearAgentSensitiveStateOnDispose();
        _controller.SessionsChanged -= OnLauncherSessionsChanged;
        _controller.AutomationScheduleExecuted -= OnAutomationScheduleExecuted;

        var observedRoot = Interlocked.Exchange(ref _observedRoot, null);
        if (observedRoot is not null)
        {
            observedRoot.Input.PreviewKeyDown -= OnPreviewKeyDown;
        }

        var topLevel = Interlocked.Exchange(ref _observedTopLevel, null);
        if (topLevel is not null)
        {
            topLevel.ClosingRequested -= OnTopLevelClosingRequested;
        }

        var host = Interlocked.Exchange(ref _observedHost, null);
        if (host is not null)
        {
            host.WindowStateChanged -= OnHostWindowStateChanged;
        }

        _trayManager.Dispose();

        var cts = Interlocked.Exchange(ref _lifecycleCts, null);
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            cts.Dispose();
        }
    }

    /// <summary>
    /// 组件挂载时绑定 Arc 主题、订阅全局快捷键/会话/窗口关闭事件、启动轻量定时调度并异步加载初始数据。
    /// </summary>
    protected override void OnMount()
    {
        base.OnMount();
        var freshCts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _lifecycleCts, freshCts);
        previous?.Dispose();

        var root = Root;
        var prevRoot = Interlocked.Exchange(ref _observedRoot, root);
        if (prevRoot is not null)
        {
            prevRoot.Input.PreviewKeyDown -= OnPreviewKeyDown;
        }

        if (root is not null)
        {
            ArcTheme.Attach(root);
            root.Input.PreviewKeyDown += OnPreviewKeyDown;
        }

        var host = root?.Host;
        var prevHost = Interlocked.Exchange(ref _observedHost, host);
        if (prevHost is not null)
        {
            prevHost.WindowStateChanged -= OnHostWindowStateChanged;
        }

        if (host is not null)
        {
            host.WindowStateChanged += OnHostWindowStateChanged;
            _isMaximized.Value = host.Window.WindowState == AwAUI.Platform.WindowState.Maximized;
        }

        var topLevel = host?.TopLevel;
        var prevTopLevel = Interlocked.Exchange(ref _observedTopLevel, topLevel);
        if (prevTopLevel is not null)
        {
            prevTopLevel.ClosingRequested -= OnTopLevelClosingRequested;
        }

        if (topLevel is not null)
        {
            topLevel.ClosingRequested += OnTopLevelClosingRequested;
        }

        _controller.SessionsChanged -= OnLauncherSessionsChanged;
        _controller.SessionsChanged += OnLauncherSessionsChanged;
        _controller.AutomationScheduleExecuted -= OnAutomationScheduleExecuted;
        _controller.AutomationScheduleExecuted += OnAutomationScheduleExecuted;
        SubscribeAgentEventBus();
        _controller.StartAutomationScheduler();
        _runningSessions.Value = _controller.GetRunningSessions();
        _ = LoadInitialDataAsync(freshCts.Token);
        _ = RefreshAgentDataAsync();
        _ = RestoreSidePanelOptInAsync(freshCts.Token);
    }

    /// <summary>
    /// 组件卸载时取消进行中的异步读取并释放生命周期资源。
    /// </summary>
    protected override void OnUnmount()
    {
        Dispose();
        base.OnUnmount();
    }

    /// <summary>
    /// 构建主壳子（左侧导航栏 + 顶部控制条 + 四大工作区页面 + 模态对话框）的声明式节点树。
    /// </summary>
    /// <returns>根节点。</returns>
    protected override Node Build()
    {
        var locale = AppLocalizer.ResolveEffectiveCode(_languagePreference.Value);
        var section = _activeSection.Value;
        var kernel = _kernelInfo.Value;
        var message = _statusMessage.Value;
        var tone = _statusTone.Value;
        var window = Root?.Host?.Window;
        var maximized = window is not null
            ? window.WindowState == AwAUI.Platform.WindowState.Maximized
            : _isMaximized.Value;
        _ = _isMaximized.Value;

        var isFlushLayout = section is NavSection.Agent or NavSection.AgentOperators or NavSection.AgentModels or NavSection.AgentSkills or NavSection.Settings;
        var mainChildren = new List<Node>();
        var pendingCleanups = _pendingDiskCleanups.Value;
        if (!string.IsNullOrWhiteSpace(message))
        {
            var alertNode = new ArcAlert
            {
                Tone = tone,
                Title = tone == AlertTone.Danger ? ShellLocalization.T(locale, "alert.error") : ShellLocalization.T(locale, "alert.info"),
                Description = message,
                Dismissible = true,
                OnDismiss = () => _statusMessage.Value = null,
            };
            mainChildren.Add(isFlushLayout
                ? new Div { Class = "isles-main-agent-alert", Children = [alertNode] }
                : alertNode);
        }

        if (pendingCleanups.Count > 0)
        {
            var cleanupBusy = _diskCleanupBusy.Value;
            mainChildren.Add(new Div
            {
                Class = "isles-cleanup-banner",
                Children =
                [
                    .. pendingCleanups.Select(target => new ArcButton
                    {
                        Variant = ButtonVariant.Secondary,
                        Size = ControlSize.Small,
                        Disabled = cleanupBusy,
                        OnClick = _ => StartRetryDiskCleanup(target.Id, target.Name),
                        Children = [new Text(ShellLocalization.Tf(locale, "profiles.retryDiskCleanup", target.Name))],
                    }),
                    new ArcButton
                    {
                        Variant = ButtonVariant.Secondary,
                        Size = ControlSize.Small,
                        OnClick = _ => _pendingDiskCleanups.Value = [],
                        Children = [new Text(ShellLocalization.T(locale, "profiles.dismissDiskCleanup"))],
                    },
                ],
            });
        }

        var profilesSnapshot = _profileItems.Value;
        var proxiesSnapshot = _proxyItems.Value;
        var schedulesSnapshot = _automationSchedules.Value;
        var boundProfileCounts = new Dictionary<Guid, int>();
        foreach (var profile in profilesSnapshot)
        {
            if (profile.ProxyId is Guid boundProxyId)
            {
                boundProfileCounts[boundProxyId] = boundProfileCounts.GetValueOrDefault(boundProxyId) + 1;
            }
        }

        mainChildren.Add(section switch
        {
            NavSection.Profiles => ProfilesPageView.Build(
                locale,
                profilesSnapshot,
                proxiesSnapshot,
                _runningSessions.Value,
                _launchingIds.Value,
                ComputeVisibleProfileSelection(
                    profilesSnapshot,
                    proxiesSnapshot,
                    _selectedProfileGroup.Value,
                    _profileSearch.Value,
                    _selectedProfileIds.Value),
                _bulkProxySelection.Value,
                _bulkGroupInput.Value,
                _bulkBusy.Value,
                _windowSyncStatus.Value,
                kernel is not null,
                _profileSearch.Value,
                _selectedProfileGroup.Value,
                _profileSearchRef,
                v =>
                {
                    _profileSearch.Value = v;
                    PruneProfileSelectionToVisible();
                },
                groupKey =>
                {
                    _selectedProfileGroup.Value = groupKey;
                    PruneProfileSelectionToVisible();
                },
                () => { _ = RefreshListsAsync(); },
                TileRunningWindows,
                OpenWindowSyncDialog,
                OpenBackupDialog,
                OpenCreateProfileDialog,
                ToggleSelectProfile,
                ToggleSelectAllProfiles,
                ClearProfileSelection,
                v => _bulkProxySelection.Value = v,
                v => _bulkGroupInput.Value = v,
                () => { _ = BulkLaunchSelectedAsync(); },
                () => { _ = BulkStopSelectedAsync(); },
                () => { _ = BulkApplyProxySelectedAsync(); },
                () => { _ = BulkApplyGroupSelectedAsync(); },
                RequestBulkDeleteSelected,
                p => { _ = LaunchProfileAsync(p); },
                p => { _ = LaunchProfileCheckupAsync(p); },
                p => { _ = CloneProfileAsync(p); },
                OpenFingerprintEditor,
                (id, name) => { _ = StopProfileAsync(id, name); },
                RequestDeleteProfile),
            NavSection.Proxies => ProxiesPageView.Build(
                locale,
                proxiesSnapshot,
                boundProfileCounts,
                _checkingProxyIds.Value,
                _checkingAllProxies.Value,
                _proxySearch.Value,
                _proxySearchRef,
                v => _proxySearch.Value = v,
                () => { _ = RefreshListsAsync(); },
                () => { _ = CheckAllProxiesHealthAsync(); },
                (id, name) => { _ = CheckSingleProxyHealthAsync(id, name); },
                OpenBatchProxyDialog,
                OpenCreateProxyDialog,
                RequestDeleteProxy),
            NavSection.Automation => AutomationPageView.Build(
                locale,
                profilesSnapshot,
                schedulesSnapshot,
                _automationRuns.Value,
                _showCreateScheduleForm.Value,
                _newScheduleName.Value,
                _newScheduleScript.Value,
                _newScheduleProfileId.Value,
                _newScheduleGroup.Value,
                _newScheduleInterval.Value,
                _newScheduleHeadless.Value,
                _scheduleFormError.Value,
                _automationBusy.Value,
                _runningAutomationKeys.Value,
                () => { _ = RefreshAutomationDataAsync(); },
                open =>
                {
                    Reactive.Batch(() =>
                    {
                        _showCreateScheduleForm.Value = open;
                        _scheduleFormError.Value = null;
                    });
                },
                v => _newScheduleName.Value = v,
                v => _newScheduleScript.Value = v,
                v => _newScheduleProfileId.Value = v,
                v => _newScheduleGroup.Value = v,
                v => _newScheduleInterval.Value = v,
                v => _newScheduleHeadless.Value = v,
                () => { _ = CreateAutomationScheduleAsync(); },
                s => { _ = RunAutomationScheduleNowAsync(s); },
                (s, enabled) => { _ = ToggleAutomationScheduleAsync(s, enabled); },
                RequestDeleteAutomationSchedule,
                r => { _ = RerunAutomationReceiptAsync(r); },
                CancelAutomationRun),
            NavSection.Agent => BuildAgentPage(locale, profilesSnapshot, kernel is not null),
            NavSection.AgentOperators => BuildAgentOperatorsPage(locale),
            NavSection.AgentModels => BuildAgentModelsPage(locale),
            NavSection.AgentSkills => BuildAgentSkillsPage(locale),
            NavSection.AgentPlugins => BuildAgentPluginsPage(locale),
            NavSection.Settings => SettingsPageView.Build(
                locale,
                _languagePreference.Value,
                _darkTheme.Value,
                _minimizeToTrayOnClose.Value,
                kernel,
                _kernelPathInput.Value,
                _ipLookupInput.Value,
                _enableRemoteDebugging.Value,
                _enableAutomationApi.Value,
                _automationApiPortInput.Value,
                _automationApiBaseUrl.Value,
                _controller.AutomationDiscoveryPath,
                _controller.DataDirectory,
                _savingKernelSettings.Value,
                _savingAutomationSettings.Value,
                OnLanguageChanged,
                OnThemeToggled,
                OnMinimizeToTrayToggled,
                v => _kernelPathInput.Value = v,
                v => _ipLookupInput.Value = v,
                () => { _ = SaveSettingsAsync(); },
                v => _enableRemoteDebugging.Value = v,
                v => _enableAutomationApi.Value = v,
                v => _automationApiPortInput.Value = v,
                () => { _ = SaveAutomationSettingsAsync(); },
                _agentProviders.Value,
                onNavigateAiSection: OnNavigateSection,
                activeSettingsTab: _activeSettingsTab.Value,
                onSelectSettingsTab: tab => _activeSettingsTab.Value = tab),
            _ => new Div(),
        });

        AppendShellDialogs(mainChildren, locale, profilesSnapshot, proxiesSnapshot, kernel);

        var activeScheduleCount = schedulesSnapshot.Count(s => s.Enabled);
        var shownAgentRunId = _agentActiveRunId.Value;
        var activeAgentRunCount = (IsCanvasRunActive() ? 1 : 0) + _pendingAgentApprovals.Value.Count(p => p.RunId != shownAgentRunId);
        var mainClass = section switch
        {
            NavSection.Agent => "isles-main isles-main-agent",
            NavSection.AgentOperators or NavSection.AgentModels or NavSection.AgentSkills or NavSection.Settings => "isles-main isles-main-flush",
            _ => "isles-main",
        };
        return new Div
        {
            Class = "isles-shell",
            Children =
            [
                ShellSidebar.Build(
                    locale,
                    section,
                    _darkTheme.Value,
                    profilesSnapshot.Count,
                    proxiesSnapshot.Count,
                    activeScheduleCount,
                    activeAgentRunCount,
                    kernel,
                    OnNavigateSection,
                    OnLanguageChanged,
                    OnThemeToggled,
                    _agentProviders.Value.Count,
                    _agentSkills.Value.Count,
                    _aiMenuExpanded.Value,
                    _agentRuns.Value,
                    _agentActiveRunId.Value,
                    OpenNewAgentTask,
                    () => _aiMenuExpanded.Value = !_aiMenuExpanded.Peek(),
                    SelectSidebarAgentRun,
                    () =>
                    {
                        _activeSettingsTab.Value = SettingsPageView.TabKernel;
                        OnNavigateSection(NavSection.Settings);
                    },
                    _agentOperators.Value.Count,
                    _showAllAgentRuns.Value,
                    () => _showAllAgentRuns.Value = !_showAllAgentRuns.Peek(),
                    RequestClearFinishedRuns),
                new Div
                {
                    Class = "isles-right-col",
                    Children =
                    [
                        ShellWindowTitleBar.Build(maximized, OnMinimizeWindow, OnToggleMaximizeWindow, OnCloseWindow, locale),
                        new Div
                        {
                            Class = mainClass,
                            Children = [.. mainChildren],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 统一写入当前激活导航分区的唯一入口：只要离开「供应商配置」或「设置」页，
    /// 无论由侧栏点击还是全局快捷键（<c>Ctrl+K</c> / <c>Ctrl+N</c>）触发，均无条件清空明文 API Key 输入状态。
    /// </summary>
    /// <param name="target">目标导航分区。</param>
    private void TransitionActiveSection(NavSection target)
    {
        var previous = _activeSection.Peek();
        if (previous is NavSection.Settings or NavSection.AgentOperators && previous != target)
        {
            _newProviderApiKey.Value = string.Empty;
        }

        _activeSection.Value = target;
    }

    /// <summary>
    /// 切换侧边栏主导航分区；离开供应商/设置页时立即擦除未提交的明文 API Key 输入，并按需刷新对应工作区数据。
    /// </summary>
    /// <param name="target">目标导航分区。</param>
    private void OnNavigateSection(NavSection target)
    {
        TransitionActiveSection(target);
        if (target == NavSection.Automation)
        {
            _ = RefreshAutomationDataAsync();
        }
        else if (target is NavSection.Agent or NavSection.AgentOperators or NavSection.AgentModels or NavSection.AgentSkills or NavSection.AgentPlugins or NavSection.Settings)
        {
            _ = RefreshAgentDataAsync();
        }
    }

    /// <summary>
    /// 安全读取当前生命周期取消令牌（若组件已卸载则返回已取消令牌）。
    /// </summary>
    /// <returns>当前有效的取消令牌。</returns>
    private CancellationToken GetLifecycleToken()
    {
        var cts = Volatile.Read(ref _lifecycleCts);
        if (cts is null)
        {
            return CancellationToken.None;
        }

        try
        {
            return cts.Token;
        }
        catch (ObjectDisposedException)
        {
            return new CancellationToken(canceled: true);
        }
    }

    /// <summary>
    /// 判断当前是否存在任一已打开的模态对话框。
    /// </summary>
    /// <returns>存在打开弹窗返回 <see langword="true"/>。</returns>
    private bool HasAnyOpenModal() =>
        _pendingAgentApprovals.Peek().Count > 0 ||
        _confirmRequest.Peek() is not null ||
        _showCreateScheduleForm.Peek() ||
        _showCreateProfileDialog.Peek() ||
        _showCreateProxyDialog.Peek() ||
        _showBatchProxyDialog.Peek() ||
        _showBackupDialog.Peek() ||
        _showWindowSyncDialog.Peek() ||
        _editingFingerprintProfile.Peek() is not null ||
        _pendingDeleteProfile.Peek().HasValue ||
        _pendingBulkDeleteProfiles.Peek() is not null ||
        _pendingDeleteProxy.Peek().HasValue;

    /// <summary>
    /// 关闭当前最顶层打开的模态对话框（响应全局 <c>Escape</c> 快捷键）。
    /// </summary>
    private void CloseTopModal()
    {
        if (_pendingAgentApprovals.Peek() is [var pendingApproval, ..])
        {
            RejectPendingAgentApproval(pendingApproval.RunId, pendingApproval.ApprovalGeneration);
            return;
        }

        if (_confirmRequest.Peek() is not null)
        {
            CloseConfirmRequest();
            return;
        }

        if (_showCreateScheduleForm.Peek())
        {
            Reactive.Batch(() =>
            {
                _showCreateScheduleForm.Value = false;
                _scheduleFormError.Value = null;
            });
            return;
        }

        if (_pendingDeleteProxy.Peek().HasValue)
        {
            Interlocked.Increment(ref _deleteProxyOpSeq);
            Interlocked.Increment(ref _deleteProxyConfirmGen);
            Reactive.Batch(() =>
            {
                _pendingDeleteProxy.Value = null;
                _deleteProxyBusy.Value = false;
            });
            return;
        }

        if (_pendingDeleteProfile.Peek().HasValue)
        {
            _pendingDeleteProfile.Value = null;
            return;
        }

        if (_pendingBulkDeleteProfiles.Peek() is not null)
        {
            _pendingBulkDeleteProfiles.Value = null;
            return;
        }

        if (_showWindowSyncDialog.Peek())
        {
            Reactive.Batch(() =>
            {
                _showWindowSyncDialog.Value = false;
                _syncDialogError.Value = null;
            });
            return;
        }

        if (_editingFingerprintProfile.Peek() is not null)
        {
            CloseFingerprintEditor();
            return;
        }

        if (_showBackupDialog.Peek())
        {
            CloseBackupDialog();
            return;
        }

        if (_showBatchProxyDialog.Peek())
        {
            CloseBatchProxyDialog();
            return;
        }

        if (_showCreateProxyDialog.Peek())
        {
            Interlocked.Increment(ref _createProxyOpSeq);
            var shouldReturn = _returnToCreateProfileAfterProxy;
            _returnToCreateProfileAfterProxy = false;
            Reactive.Batch(() =>
            {
                _showCreateProxyDialog.Value = false;
                _createProxyBusy.Value = false;
                _newProxyRaw.Value = string.Empty;
                _newProxyName.Value = string.Empty;
                _proxyDialogError.Value = null;
                if (shouldReturn)
                {
                    _showCreateProfileDialog.Value = true;
                }
            });
            return;
        }

        if (_showCreateProfileDialog.Peek())
        {
            Interlocked.Increment(ref _createProfileOpSeq);
            Reactive.Batch(() =>
            {
                _showCreateProfileDialog.Value = false;
                _createProfileBusy.Value = false;
                _newProfileName.Value = string.Empty;
                _newProfileGroup.Value = string.Empty;
                _newProfileProxyId.Value = CreateProfileDialogView.DirectProxyOptionValue;
                _newProfileTemplateId.Value = CreateProfileDialogView.NoTemplateOptionValue;
                _newProfileNotes.Value = string.Empty;
                _profileDialogError.Value = null;
            });
        }
    }

    /// <summary>
    /// 响应窗口级键盘预处理事件，分发 <c>Ctrl+K</c>、<c>Ctrl+N</c>、<c>Ctrl+T</c>、<c>Ctrl+R</c>/<c>F5</c> 与 <c>Escape</c>。
    /// </summary>
    /// <param name="e">AwAUI 键盘事件。</param>
    private void OnPreviewKeyDown(KeyEvent e)
    {
        var hasAltOrShift = (e.Modifiers & (KeyModifiers.Alt | KeyModifiers.Shift)) != 0;
        var action = ShellShortcutDispatcher.Resolve(
            e.Key,
            e.HasPrimaryModifier,
            hasAltOrShift,
            e.IsComposing,
            e.IsRepeat,
            HasAnyOpenModal());

        if (action == ShellShortcutAction.None)
        {
            return;
        }

        e.PreventDefault();
        e.StopPropagation();

        switch (action)
        {
            case ShellShortcutAction.CloseTopModal:
                CloseTopModal();
                break;

            case ShellShortcutAction.FocusSearch:
                if (_activeSection.Peek() == NavSection.Proxies)
                {
                    _proxySearchRef.Current?.Focus();
                }
                else
                {
                    if (_activeSection.Peek() != NavSection.Profiles)
                    {
                        TransitionActiveSection(NavSection.Profiles);
                        Root?.RequestAfterLayout(() => _profileSearchRef.Current?.Focus());
                    }
                    else
                    {
                        _profileSearchRef.Current?.Focus();
                    }
                }

                break;

            case ShellShortcutAction.CreatePrimary:
                switch (_activeSection.Peek())
                {
                    case NavSection.Proxies:
                        OpenCreateProxyDialog();
                        break;
                    case NavSection.Automation:
                        _showCreateScheduleForm.Value = true;
                        break;
                    case NavSection.Agent:
                    case NavSection.AgentOperators:
                    case NavSection.AgentModels:
                    case NavSection.AgentSkills:
                    case NavSection.AgentPlugins:
                        OpenNewAgentTask();
                        break;
                    default:
                        TransitionActiveSection(NavSection.Profiles);
                        OpenCreateProfileDialog();
                        break;
                }

                break;

            case ShellShortcutAction.TileWindows:
                if (_runningSessions.Peek().Count > 0)
                {
                    TileRunningWindows();
                }

                break;

            case ShellShortcutAction.Refresh:
                if (_activeSection.Peek() == NavSection.Automation)
                {
                    _ = RefreshAutomationDataAsync();
                }
                else
                {
                    _ = RefreshListsAsync();
                }

                break;
        }
    }

    /// <summary>
    /// 响应宿主窗口状态变化，同步标题栏最大化/还原图标。
    /// </summary>
    /// <param name="state">最新窗口状态。</param>
    private void OnHostWindowStateChanged(AwAUI.Platform.WindowState state)
    {
        var maximized = state == AwAUI.Platform.WindowState.Maximized;
        RunOnUi(() =>
        {
            if (IsMounted && _isMaximized.Peek() != maximized)
            {
                _isMaximized.Value = maximized;
            }
        });
    }

    /// <summary>
    /// 响应系统关闭请求（如 Alt+F4 或任务栏关闭），按托盘设置隐藏至托盘或触发优雅停机退出。
    /// </summary>
    /// <param name="args">窗口关闭请求参数。</param>
    private void OnTopLevelClosingRequested(WindowClosingEventArgs args)
    {
        if (args.IsProgrammatic || Volatile.Read(ref _closing) != 0)
        {
            return;
        }

        if (TryMinimizeToTrayIfEnabled())
        {
            args.Cancel = true;
            return;
        }

        args.Cancel = true;
        ForceQuitApplication();
    }

    /// <summary>
    /// 响应后台启动器会话变化事件，在 UI 线程同步运行态字典。
    /// </summary>
    /// <param name="sender">事件源。</param>
    /// <param name="e">事件参数。</param>
    private void OnLauncherSessionsChanged(object? sender, EventArgs e)
    {
        RunOnUi(() =>
        {
            if (!IsMounted)
            {
                return;
            }

            // 在 UI 线程上取快照：几个事件先后排队时，最后写入的一定是最新状态。
            var sessions = _controller.GetRunningSessions();
            var syncStatus = _controller.GetWindowSyncStatus();
            if (syncStatus.Active && syncStatus.MasterProfileId is { } masterId && !sessions.ContainsKey(masterId))
            {
                // 主控浏览器已退出，同步随后会自行停止，按钮不应继续显示“同步中”。
                syncStatus = syncStatus with { Active = false };
            }

            Reactive.Batch(() =>
            {
                _runningSessions.Value = sessions;
                _windowSyncStatus.Value = syncStatus;
            });
        });
    }

    /// <summary>
    /// 最小化主窗口。
    /// </summary>
    private void OnMinimizeWindow()
    {
        Root?.Host?.Window?.SetWindowState(AwAUI.Platform.WindowState.Minimized);
    }

    /// <summary>
    /// 切换主窗口最大化/还原状态。
    /// </summary>
    private void OnToggleMaximizeWindow()
    {
        var window = Root?.Host?.Window;
        if (window is null)
        {
            return;
        }

        var nextMaximized = window.WindowState != AwAUI.Platform.WindowState.Maximized;
        window.SetWindowState(nextMaximized ? AwAUI.Platform.WindowState.Maximized : AwAUI.Platform.WindowState.Normal);
        _isMaximized.Value = nextMaximized;
    }

    /// <summary>
    /// 点击自定义标题栏关闭按钮：启用托盘偏好时隐藏至系统托盘，否则优雅停机退出。
    /// </summary>
    private void OnCloseWindow()
    {
        if (TryMinimizeToTrayIfEnabled())
        {
            return;
        }

        ForceQuitApplication();
    }

    /// <summary>
    /// 在启用“关闭时最小化至托盘”且平台支持托盘时将主窗口隐藏至托盘。
    /// </summary>
    /// <returns>已隐藏至托盘返回 <see langword="true"/>。</returns>
    private bool TryMinimizeToTrayIfEnabled()
    {
        if (!_minimizeToTrayOnClose.Peek())
        {
            return false;
        }

        var locale = ActiveLocale;
        return _trayManager.TryHideWindowToTray(
            Root?.Host,
            ShellLocalization.T(locale, "tray.showWindow"),
            ShellLocalization.T(locale, "tray.exitApp"));
    }

    /// <summary>
    /// 从系统托盘恢复并激活桌面主窗口。
    /// </summary>
    private void OnRestoreFromTray()
    {
        RunOnUi(() => DesktopTrayManager.RestoreWindow(Root?.Host));
    }

    /// <summary>
    /// 释放系统托盘并优雅关闭全部受管浏览器会话与后台调度后退出主窗口。
    /// </summary>
    private void ForceQuitApplication()
    {
        if (Interlocked.Exchange(ref _closing, 1) != 0)
        {
            return;
        }

        RunOnUi(() => _trayManager.Dispose());
        _ = CloseWindowGracefullyAsync();
    }

    /// <summary>
    /// 在后台线程取消进行中的 AI 任务，停止全部受管浏览器会话、自动化 API 与定时调度，再切回 UI 线程关闭主窗口。
    /// </summary>
    /// <returns>关闭完成后的异步任务。</returns>
    private async Task CloseWindowGracefullyAsync()
    {
        try
        {
            await Task.Run(async () =>
            {
                if (_agentController is not null)
                {
                    // 先让 AI 任务收尾并写入最终状态，再停止它们正在使用的浏览器。
                    await _agentController.CancelAllRunsAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                }

                await _controller.ShutdownAllSessionsAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        finally
        {
            RunOnUi(() => Root?.Host?.Window?.Close());
        }
    }

    /// <summary>
    /// 在工作区顶部展示一条可关闭的状态提示条。
    /// </summary>
    /// <param name="tone">提示级别。</param>
    /// <param name="message">提示正文。</param>
    private void Notify(AlertTone tone, string message)
    {
        RunOnUi(() =>
        {
            if (!IsMounted)
            {
                return;
            }

            Reactive.Batch(() =>
            {
                _statusTone.Value = tone;
                _statusMessage.Value = message;
            });
        });
    }

    /// <summary>
    /// 确保状态写入在 AwAUI 宿主 UI 线程上执行。
    /// </summary>
    /// <param name="action">待执行的 UI 回调。</param>
    private void RunOnUi(Action action)
    {
        var dispatcher = Root?.Host?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.Post(action);
        }
    }

    /// <summary>
    /// 判断异常是否属于可向用户展示并恢复的运行时/输入/存储异常。
    /// </summary>
    /// <param name="ex">捕获的异常对象。</param>
    /// <returns>可恢复返回 <see langword="true"/>。</returns>
    private static bool IsRecoverableUiException(Exception ex) =>
        ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException;
}
