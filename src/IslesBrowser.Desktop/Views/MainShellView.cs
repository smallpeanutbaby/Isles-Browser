using System.Globalization;
using System.Security.Cryptography;
using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Desktop.Localization;
using IslesBrowser.Desktop.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ArcAlert = AwA.Arc.Alert;
using ArcButton = AwA.Arc.Button;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 基于 AwAUI 与 AwA.Arc 构建的轻量级桌面主壳子视图，负责响应式状态绑定、子页面/弹窗装配，
/// 并将所有业务操作与优雅停机委托给无 UI 依赖的 <see cref="WorkspaceController"/>。
/// </summary>
public sealed class MainShellView : Component, IDisposable
{
    private readonly WorkspaceController _controller;
    private readonly ILogger<MainShellView> _logger;

    private readonly State<NavSection> _activeSection = new(NavSection.Profiles);
    private readonly State<IReadOnlyList<BrowserProfile>> _profileItems = new([]);
    private readonly State<IReadOnlyList<ProxyServer>> _proxyItems = new([]);
    private readonly State<IReadOnlyList<ProfileTemplate>> _templateItems = new([]);
    private readonly State<IReadOnlyDictionary<Guid, ProfileSessionInfo>> _runningSessions = new(new Dictionary<Guid, ProfileSessionInfo>());
    private readonly State<IReadOnlySet<Guid>> _launchingIds = new(new HashSet<Guid>());
    private readonly State<IReadOnlySet<Guid>> _selectedProfileIds = new(new HashSet<Guid>());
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
    private readonly State<string?> _backupDialogError = new((string?)null);
    private readonly State<bool> _backupBusy = new(false);
    private readonly State<(Guid Id, string Name)?> _pendingDeleteProfile = new(((Guid Id, string Name)?)null);
    private readonly State<(Guid Id, string Name, IReadOnlyList<Guid> BoundProfileIds, string? Notice, long Generation)?> _pendingDeleteProxy = new(((Guid Id, string Name, IReadOnlyList<Guid> BoundProfileIds, string? Notice, long Generation)?)null);
    private readonly State<bool> _deleteProxyBusy = new(false);
    private readonly Ref<Element> _deleteProxyCancelRef = new();
    private readonly State<(Guid Id, string Name)?> _pendingDiskCleanup = new(((Guid Id, string Name)?)null);
    private readonly State<BrowserProfile?> _editingFingerprintProfile = new((BrowserProfile?)null);
    private readonly State<FingerprintFormState> _fingerprintForm = new(new FingerprintFormState());
    private readonly State<string?> _fingerprintDialogError = new((string?)null);
    private readonly State<bool> _fingerprintDialogBusy = new(false);

    private readonly State<string> _kernelPathInput = new(string.Empty);
    private readonly State<string> _ipLookupInput = new(AppSettings.DefaultIpLookupUrl);
    private readonly State<bool> _enableRemoteDebugging = new(false);
    private readonly State<bool> _enableAutomationApi = new(false);
    private readonly State<string> _automationApiPortInput = new("0");
    private readonly State<string?> _automationApiBaseUrl = new((string?)null);
    private readonly State<bool> _savingKernelSettings = new(false);
    private readonly State<bool> _savingAutomationSettings = new(false);
    private readonly State<KernelInfo?> _kernelInfo = new((KernelInfo?)null);
    private readonly State<bool> _darkTheme;
    private readonly State<bool> _isMaximized = new(false);
    private readonly State<string> _languagePreference;
    private readonly State<string?> _statusMessage = new((string?)null);
    private readonly State<AlertTone> _statusTone = new(AlertTone.Info);
    private CancellationTokenSource? _lifecycleCts;
    private UIHost? _observedHost;
    private int _closing;
    private long _createProfileOpSeq;
    private long _createProxyOpSeq;
    private long _deleteProxyOpSeq;
    private long _deleteProxyConfirmGen;
    private long _batchProxyOpSeq;
    private long _backupOpSeq;
    private long _fingerprintOpSeq;

    /// <summary>
    /// 初始化桌面端主壳子视图。
    /// </summary>
    /// <param name="controller">
    /// 工作区应用服务控制器。
    /// </param>
    /// <param name="initialDarkTheme">
    /// 启动时的初始深色主题状态。
    /// </param>
    /// <param name="initialLanguage">
    /// 启动时的初始界面语言偏好（如 <c>auto</c>、<c>zh-CN</c>、<c>en-US</c>）。
    /// </param>
    /// <param name="logger">
    /// 可选诊断日志记录器。
    /// </param>
    public MainShellView(
        WorkspaceController controller,
        bool initialDarkTheme = false,
        string? initialLanguage = null,
        ILogger<MainShellView>? logger = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _logger = logger ?? NullLogger<MainShellView>.Instance;
        _darkTheme = new State<bool>(initialDarkTheme);
        _languagePreference = new State<string>(AppLocalizer.NormalizePreference(initialLanguage));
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
    /// 取消未完成的异步加载任务、解除运行时事件订阅并释放生命周期取消令牌源。
    /// </summary>
    public void Dispose()
    {
        _controller.SessionsChanged -= OnLauncherSessionsChanged;
        var host = Interlocked.Exchange(ref _observedHost, null);
        if (host is not null)
        {
            host.WindowStateChanged -= OnHostWindowStateChanged;
        }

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
    /// 组件挂载时绑定 Arc 主题、订阅会话与窗口状态事件并异步加载工作区初始数据。
    /// </summary>
    protected override void OnMount()
    {
        base.OnMount();
        var freshCts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _lifecycleCts, freshCts);
        previous?.Dispose();

        if (Root is not null)
        {
            ArcTheme.Attach(Root);
        }

        var host = Root?.Host;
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

        _controller.SessionsChanged -= OnLauncherSessionsChanged;
        _controller.SessionsChanged += OnLauncherSessionsChanged;
        _runningSessions.Value = _controller.GetRunningSessions();
        _ = LoadInitialDataAsync(freshCts.Token);
    }

    /// <summary>
    /// 组件卸载时取消进行中的异步读取并释放生命周期令牌源。
    /// </summary>
    protected override void OnUnmount()
    {
        Dispose();
        base.OnUnmount();
    }

    /// <summary>
    /// 构建主壳子（左侧导航栏 + 顶部控制条 + 主工作区 + 四个模态对话框）的声明式节点树。
    /// </summary>
    /// <returns>
    /// 根节点。
    /// </returns>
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

        var mainChildren = new List<Node>();
        var pendingCleanup = _pendingDiskCleanup.Value;
        if (!string.IsNullOrWhiteSpace(message))
        {
            mainChildren.Add(new ArcAlert
            {
                Tone = tone,
                Title = tone == AlertTone.Danger ? ShellLocalization.T(locale, "alert.error") : ShellLocalization.T(locale, "alert.info"),
                Description = message,
                Dismissible = true,
                OnDismiss = () => _statusMessage.Value = null,
            });
        }

        if (pendingCleanup is { } cleanupTarget)
        {
            mainChildren.Add(new Div
            {
                Class = "isles-toolbar",
                Children =
                [
                    new ArcButton
                    {
                        Variant = ButtonVariant.Secondary,
                        Size = ControlSize.Small,
                        OnClick = _ => StartRetryDiskCleanup(cleanupTarget.Id, cleanupTarget.Name),
                        Children = [new Text(ShellLocalization.Tf(locale, "profiles.retryDiskCleanup", cleanupTarget.Name))],
                    },
                    new ArcButton
                    {
                        Variant = ButtonVariant.Secondary,
                        Size = ControlSize.Small,
                        OnClick = _ => _pendingDiskCleanup.Value = null,
                        Children = [new Text(ShellLocalization.T(locale, "common.cancel"))],
                    },
                ],
            });
        }

        var profilesSnapshot = _profileItems.Value;
        var proxiesSnapshot = _proxyItems.Value;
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
                _selectedProfileIds.Value,
                _bulkProxySelection.Value,
                _bulkGroupInput.Value,
                _bulkBusy.Value,
                _windowSyncStatus.Value,
                kernel is not null,
                _profileSearch.Value,
                v => _profileSearch.Value = v,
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
                () => { _ = BulkDeleteSelectedAsync(); },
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
                v => _proxySearch.Value = v,
                () => { _ = RefreshListsAsync(); },
                () => { _ = CheckAllProxiesHealthAsync(); },
                (id, name) => { _ = CheckSingleProxyHealthAsync(id, name); },
                OpenBatchProxyDialog,
                OpenCreateProxyDialog,
                RequestDeleteProxy),
            NavSection.Settings => SettingsPageView.Build(
                locale,
                _languagePreference.Value,
                _darkTheme.Value,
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
                v => _kernelPathInput.Value = v,
                v => _ipLookupInput.Value = v,
                () => { _ = SaveSettingsAsync(); },
                v => _enableRemoteDebugging.Value = v,
                v => _enableAutomationApi.Value = v,
                v => _automationApiPortInput.Value = v,
                () => { _ = SaveAutomationSettingsAsync(); }),
            _ => new Div(),
        });

        mainChildren.Add(CreateProfileDialogView.Build(
            locale,
            _showCreateProfileDialog.Value,
            proxiesSnapshot,
            _templateItems.Value,
            _newProfileName.Value,
            _newProfileGroup.Value,
            _newProfileProxyId.Value,
            _newProfileTemplateId.Value,
            _newProfileNotes.Value,
            _profileDialogError.Value,
            _createProfileBusy.Value,
            open =>
            {
                if (!open)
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
                else
                {
                    _showCreateProfileDialog.Value = true;
                }
            },
            v =>
            {
                Reactive.Batch(() =>
                {
                    _newProfileName.Value = v;
                    _profileDialogError.Value = null;
                });
            },
            v =>
            {
                Reactive.Batch(() =>
                {
                    _newProfileGroup.Value = v;
                    _profileDialogError.Value = null;
                });
            },
            v =>
            {
                Reactive.Batch(() =>
                {
                    _newProfileProxyId.Value = v;
                    _profileDialogError.Value = null;
                });
            },
            v =>
            {
                Reactive.Batch(() =>
                {
                    _newProfileTemplateId.Value = v;
                    _profileDialogError.Value = null;
                });
            },
            OpenQuickCreateProxyFromProfile,
            v =>
            {
                Reactive.Batch(() =>
                {
                    _newProfileNotes.Value = v;
                    _profileDialogError.Value = null;
                });
            },
            () => { _ = CreateProfileAsync(); }));

        mainChildren.Add(CreateProxyDialogView.Build(
            locale,
            _showCreateProxyDialog.Value,
            _newProxyRaw.Value,
            _newProxyName.Value,
            _proxyDialogError.Value,
            _createProxyBusy.Value,
            open =>
            {
                if (!open)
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
                }
                else
                {
                    _showCreateProxyDialog.Value = true;
                }
            },
            v =>
            {
                Reactive.Batch(() =>
                {
                    _newProxyRaw.Value = v;
                    _proxyDialogError.Value = null;
                });
            },
            v =>
            {
                Reactive.Batch(() =>
                {
                    _newProxyName.Value = v;
                    _proxyDialogError.Value = null;
                });
            },
            () => { _ = CreateProxyAsync(); }));

        mainChildren.Add(BatchProxyImportDialogView.Build(
            locale,
            _showBatchProxyDialog.Value,
            _batchProxyRaw.Value,
            _batchProxyError.Value,
            _batchProxyBusy.Value,
            open =>
            {
                if (!open)
                {
                    Interlocked.Increment(ref _batchProxyOpSeq);
                    Reactive.Batch(() =>
                    {
                        _showBatchProxyDialog.Value = false;
                        _batchProxyBusy.Value = false;
                        _batchProxyRaw.Value = string.Empty;
                        _batchProxyError.Value = null;
                    });
                }
                else
                {
                    _showBatchProxyDialog.Value = true;
                }
            },
            v =>
            {
                Reactive.Batch(() =>
                {
                    _batchProxyRaw.Value = v;
                    _batchProxyError.Value = null;
                });
            },
            () => { _ = ImportBatchProxiesAsync(); }));

        mainChildren.Add(WorkspaceBackupDialogView.Build(
            locale,
            _showBackupDialog.Value,
            _backupImportMode.Value,
            _backupFilePath.Value,
            _backupPassphrase.Value,
            _backupIncludePasswords.Value,
            _backupDialogError.Value,
            _backupBusy.Value,
            open =>
            {
                if (!open)
                {
                    Interlocked.Increment(ref _backupOpSeq);
                    Reactive.Batch(() =>
                    {
                        _showBackupDialog.Value = false;
                        _backupBusy.Value = false;
                        _backupPassphrase.Value = string.Empty;
                        _backupDialogError.Value = null;
                    });
                }
                else
                {
                    _showBackupDialog.Value = true;
                }
            },
            importMode =>
            {
                _backupImportMode.Value = importMode;
                _backupDialogError.Value = null;
            },
            v =>
            {
                Reactive.Batch(() =>
                {
                    _backupFilePath.Value = v;
                    _backupDialogError.Value = null;
                });
            },
            v =>
            {
                Reactive.Batch(() =>
                {
                    _backupPassphrase.Value = v;
                    _backupDialogError.Value = null;
                });
            },
            v => _backupIncludePasswords.Value = v,
            () => { _ = ExecuteBackupActionAsync(); }));

        var editingProfile = _editingFingerprintProfile.Value;
        mainChildren.Add(FingerprintEditorDialogView.Build(
            locale,
            editingProfile,
            _fingerprintForm.Value,
            proxiesSnapshot,
            kernel?.Version,
            editingProfile is not null && _runningSessions.Value.ContainsKey(editingProfile.Id),
            _fingerprintDialogError.Value,
            _fingerprintDialogBusy.Value,
            open =>
            {
                if (!open)
                {
                    Interlocked.Increment(ref _fingerprintOpSeq);
                    Reactive.Batch(() =>
                    {
                        _editingFingerprintProfile.Value = null;
                        _fingerprintDialogError.Value = null;
                        _fingerprintDialogBusy.Value = false;
                    });
                }
            },
            updatedForm =>
            {
                Reactive.Batch(() =>
                {
                    _fingerprintForm.Value = updatedForm;
                    _fingerprintDialogError.Value = null;
                });
            },
            () => { _ = SaveCurrentFingerprintAsTemplateAsync(); },
            () => { _ = SaveFingerprintEditorAsync(); }));

        mainChildren.Add(WindowSyncDialogView.Build(
            locale,
            _showWindowSyncDialog.Value,
            profilesSnapshot,
            _runningSessions.Value,
            _windowSyncStatus.Value,
            _syncMasterId.Value,
            _syncFollowerIds.Value,
            _syncJitterMin.Value,
            _syncJitterMax.Value,
            _syncDialogError.Value,
            _syncDialogBusy.Value,
            open =>
            {
                if (!open)
                {
                    Reactive.Batch(() =>
                    {
                        _showWindowSyncDialog.Value = false;
                        _syncDialogError.Value = null;
                    });
                }
                else
                {
                    _showWindowSyncDialog.Value = true;
                }
            },
            masterId =>
            {
                Reactive.Batch(() =>
                {
                    _syncMasterId.Value = masterId;
                    if (Guid.TryParse(masterId, out var parsedMaster))
                    {
                        var nextFollowers = new HashSet<Guid>(_syncFollowerIds.Peek());
                        nextFollowers.Remove(parsedMaster);
                        _syncFollowerIds.Value = nextFollowers;
                    }

                    _syncDialogError.Value = null;
                });
            },
            ToggleSyncFollower,
            v => _syncJitterMin.Value = v,
            v => _syncJitterMax.Value = v,
            () => { _ = StartWindowSyncAsync(); },
            () => { _ = StopWindowSyncAsync(); }));

        var pendingDelete = _pendingDeleteProfile.Value;
        mainChildren.Add(DeleteProfileDialogView.Build(
            locale,
            pendingDelete.HasValue,
            pendingDelete?.Name ?? string.Empty,
            open =>
            {
                if (!open)
                {
                    _pendingDeleteProfile.Value = null;
                }
            },
            () =>
            {
                if (_pendingDeleteProfile.Peek() is { } target)
                {
                    _pendingDeleteProfile.Value = null;
                    _ = DeleteProfileAsync(target.Id, target.Name);
                }
            }));

        var pendingProxyDelete = _pendingDeleteProxy.Value;
        var renderedProxyDelete = pendingProxyDelete;
        mainChildren.Add(DeleteProxyDialogView.Build(
            locale,
            renderedProxyDelete.HasValue,
            renderedProxyDelete?.Name ?? string.Empty,
            renderedProxyDelete?.BoundProfileIds.Count ?? 0,
            renderedProxyDelete?.Notice,
            _deleteProxyBusy.Value,
            renderedProxyDelete?.Generation ?? 0,
            _deleteProxyCancelRef,
            open =>
            {
                if (!open)
                {
                    Interlocked.Increment(ref _deleteProxyOpSeq);
                    Interlocked.Increment(ref _deleteProxyConfirmGen);
                    Reactive.Batch(() =>
                    {
                        _pendingDeleteProxy.Value = null;
                        _deleteProxyBusy.Value = false;
                    });
                }
            },
            () =>
            {
                // 严格按当前已渲染快照代次提交确认，拒绝陈旧按钮回调或同帧未重绘的重复触发冒用新快照。
                if (renderedProxyDelete is { } snapshot)
                {
                    _ = ConfirmDeleteProxyAsync(snapshot.Id, snapshot.Name, snapshot.BoundProfileIds, snapshot.Generation);
                }
            }));

        return new Div
        {
            Class = "isles-shell",
            Children =
            [
                ShellSidebar.Build(
                    locale,
                    section,
                    _darkTheme.Value,
                    _profileItems.Value.Count,
                    _proxyItems.Value.Count,
                    kernel,
                    target => _activeSection.Value = target,
                    OnLanguageChanged,
                    OnThemeToggled),
                new Div
                {
                    Class = "isles-right-col",
                    Children =
                    [
                        ShellWindowTitleBar.Build(maximized, OnMinimizeWindow, OnToggleMaximizeWindow, OnCloseWindow),
                        new Div
                        {
                            Class = "isles-main",
                            Children = [.. mainChildren],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 安全读取当前生命周期取消令牌（若组件已卸载则返回已取消令牌，避免访问已释放的 <see cref="CancellationTokenSource"/>）。
    /// </summary>
    /// <returns>
    /// 当前有效的取消令牌。
    /// </returns>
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
    /// 重置创建环境表单并打开模态对话框。
    /// </summary>
    private void OpenCreateProfileDialog()
    {
        Interlocked.Increment(ref _createProfileOpSeq);
        _returnToCreateProfileAfterProxy = false;
        Reactive.Batch(() =>
        {
            _newProfileName.Value = string.Empty;
            _newProfileGroup.Value = string.Empty;
            _newProfileProxyId.Value = CreateProfileDialogView.DirectProxyOptionValue;
            _newProfileTemplateId.Value = CreateProfileDialogView.NoTemplateOptionValue;
            _newProfileNotes.Value = string.Empty;
            _profileDialogError.Value = null;
            _createProfileBusy.Value = false;
            _showCreateProfileDialog.Value = true;
        });
    }

    /// <summary>
    /// 重置添加代理表单并打开模态对话框。
    /// </summary>
    private void OpenCreateProxyDialog()
    {
        Interlocked.Increment(ref _createProxyOpSeq);
        _returnToCreateProfileAfterProxy = false;
        Reactive.Batch(() =>
        {
            _newProxyRaw.Value = string.Empty;
            _newProxyName.Value = string.Empty;
            _proxyDialogError.Value = null;
            _createProxyBusy.Value = false;
            _showCreateProxyDialog.Value = true;
        });
    }

    /// <summary>
    /// 从“创建浏览器环境”弹窗内快捷唤起“添加上游代理”弹窗，保留当前草稿并在保存后自动选中新建代理。
    /// </summary>
    private void OpenQuickCreateProxyFromProfile()
    {
        Interlocked.Increment(ref _createProxyOpSeq);
        _returnToCreateProfileAfterProxy = true;
        Reactive.Batch(() =>
        {
            _showCreateProfileDialog.Value = false;
            _newProxyRaw.Value = string.Empty;
            _newProxyName.Value = string.Empty;
            _proxyDialogError.Value = null;
            _createProxyBusy.Value = false;
            _showCreateProxyDialog.Value = true;
        });
    }

    /// <summary>
    /// 重置批量代理导入表单并打开模态对话框。
    /// </summary>
    private void OpenBatchProxyDialog()
    {
        Interlocked.Increment(ref _batchProxyOpSeq);
        Reactive.Batch(() =>
        {
            _batchProxyRaw.Value = string.Empty;
            _batchProxyError.Value = null;
            _batchProxyBusy.Value = false;
            _showBatchProxyDialog.Value = true;
        });
    }

    /// <summary>
    /// 初始化默认备份路径并打开加密备份/恢复模态对话框。
    /// </summary>
    private void OpenBackupDialog()
    {
        Interlocked.Increment(ref _backupOpSeq);
        Reactive.Batch(() =>
        {
            _backupImportMode.Value = false;
            _backupFilePath.Value = _controller.GetDefaultBackupFilePath();
            _backupPassphrase.Value = string.Empty;
            _backupIncludePasswords.Value = true;
            _backupDialogError.Value = null;
            _backupBusy.Value = false;
            _showBackupDialog.Value = true;
        });
    }

    /// <summary>
    /// 异步加载初始设置、环境列表、代理池和本机内核信息并刷新状态。
    /// </summary>
    /// <param name="cancellationToken">
    /// 组件生命周期取消令牌。
    /// </param>
    /// <returns>
    /// 加载完成后的异步任务。
    /// </returns>
    private async Task LoadInitialDataAsync(CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await _controller.LoadInitialSnapshotAsync(cancellationToken).ConfigureAwait(false);
            var templates = await _controller.ListTemplatesAsync(cancellationToken).ConfigureAwait(false);
            var syncStatus = _controller.GetWindowSyncStatus();
            RunOnUi(() =>
            {
                if (cancellationToken.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _kernelPathInput.Value = snapshot.Settings.KernelPath ?? string.Empty;
                    _ipLookupInput.Value = snapshot.Settings.IpLookupUrl;
                    _enableRemoteDebugging.Value = snapshot.Settings.EnableRemoteDebugging;
                    _enableAutomationApi.Value = snapshot.Settings.EnableAutomationApi;
                    _automationApiPortInput.Value = snapshot.Settings.AutomationApiPort.ToString(CultureInfo.InvariantCulture);
                    _automationApiBaseUrl.Value = _controller.AutomationApiBaseUrl;
                    _darkTheme.Value = snapshot.Settings.PreferDarkTheme;
                    _languagePreference.Value = AppLocalizer.NormalizePreference(snapshot.Settings.Language);
                    _profileItems.Value = snapshot.Profiles;
                    _proxyItems.Value = snapshot.Proxies;
                    _templateItems.Value = templates;
                    _windowSyncStatus.Value = syncStatus;
                    _kernelInfo.Value = snapshot.Kernel;
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.LoadInitialFailed(_logger, ex);
            Notify(AlertTone.Danger, ShellLocalization.Tf(ActiveLocale, "error.loadFailed", ex.Message));
        }
    }

    /// <summary>
    /// 刷新环境与代理列表。
    /// </summary>
    /// <returns>
    /// 刷新完成后的异步任务。
    /// </returns>
    private async Task RefreshListsAsync()
    {
        var ct = GetLifecycleToken();
        try
        {
            var (profiles, proxies) = await _controller.RefreshListsAsync(ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _profileItems.Value = profiles;
                    _proxyItems.Value = proxies;
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.RefreshListsFailed(_logger, ex);
            Notify(AlertTone.Danger, ShellLocalization.Tf(ActiveLocale, "error.refreshFailed", ex.Message));
        }
    }

    /// <summary>
    /// 打开指定环境的“自定义指纹细粒度微调”弹窗并载入当前配置。
    /// </summary>
    /// <param name="profile">目标浏览器环境。</param>
    private void OpenFingerprintEditor(BrowserProfile profile)
    {
        Interlocked.Increment(ref _fingerprintOpSeq);
        Reactive.Batch(() =>
        {
            _editingFingerprintProfile.Value = profile;
            _fingerprintForm.Value = FingerprintFormState.FromProfile(profile);
            _fingerprintDialogError.Value = null;
            _fingerprintDialogBusy.Value = false;
        });
    }

    /// <summary>
    /// 校验并持久化自定义指纹细粒度微调结果，刷新环境列表并通知用户。
    /// </summary>
    /// <returns>保存完成后的异步任务。</returns>
    private async Task SaveFingerprintEditorAsync()
    {
        var target = _editingFingerprintProfile.Peek();
        if (target is null || _fingerprintDialogBusy.Peek())
        {
            return;
        }

        ProfileDraft draft;
        try
        {
            draft = _fingerprintForm.Peek().BuildDraft();
        }
        catch (ArgumentException ex)
        {
            _fingerprintDialogError.Value = ex.Message;
            return;
        }

        var opSeq = Interlocked.Increment(ref _fingerprintOpSeq);
        _fingerprintDialogBusy.Value = true;
        _fingerprintDialogError.Value = null;
        var ct = GetLifecycleToken();
        try
        {
            var kernelVersion = _kernelInfo.Peek()?.Version;
            var (saved, updatedList) = await _controller.UpdateProfileAsync(
                target.Id,
                draft,
                kernelVersion,
                expectedUpdatedAt: target.UpdatedAt,
                cancellationToken: ct).ConfigureAwait(false);
            var isRunning = _runningSessions.Peek().ContainsKey(saved.Id);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                if (Volatile.Read(ref _fingerprintOpSeq) != opSeq)
                {
                    _profileItems.Value = updatedList;
                    return;
                }

                Reactive.Batch(() =>
                {
                    _editingFingerprintProfile.Value = null;
                    _fingerprintDialogBusy.Value = false;
                    _fingerprintDialogError.Value = null;
                    _profileItems.Value = updatedList;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = isRunning
                        ? ShellLocalization.Tf(ActiveLocale, "profiles.fingerprintSavedRunning", saved.Name)
                        : ShellLocalization.Tf(ActiveLocale, "profiles.fingerprintSaved", saved.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is ProfileConcurrencyException or KeyNotFoundException)
        {
            try
            {
                var (latestProfiles, latestProxies) = await _controller.RefreshListsAsync(ct).ConfigureAwait(false);
                var reloaded = latestProfiles.FirstOrDefault(p => p.Id == target.Id);
                RunOnUi(() =>
                {
                    if (!IsMounted || Volatile.Read(ref _fingerprintOpSeq) != opSeq)
                    {
                        return;
                    }

                    Reactive.Batch(() =>
                    {
                        _profileItems.Value = latestProfiles;
                        _proxyItems.Value = latestProxies;
                        _fingerprintDialogBusy.Value = false;
                        if (reloaded is not null)
                        {
                            _editingFingerprintProfile.Value = reloaded;
                            _fingerprintForm.Value = FingerprintFormState.FromProfile(reloaded);
                            _fingerprintDialogError.Value = ShellLocalization.T(ActiveLocale, "dialog.fp.concurrencyConflict");
                        }
                        else
                        {
                            _editingFingerprintProfile.Value = null;
                            _fingerprintDialogError.Value = null;
                            _statusTone.Value = AlertTone.Warning;
                            _statusMessage.Value = ShellLocalization.T(ActiveLocale, "dialog.fp.deletedConcurrently");
                        }
                    });
                });
            }
            catch (Exception reloadEx) when (IsRecoverableUiException(reloadEx))
            {
                DesktopLog.UpdateProfileUiFailed(_logger, reloadEx, target.Id);
                RunOnUi(() =>
                {
                    if (IsMounted && Volatile.Read(ref _fingerprintOpSeq) == opSeq)
                    {
                        Reactive.Batch(() =>
                        {
                            _fingerprintDialogBusy.Value = false;
                            _fingerprintDialogError.Value = ShellLocalization.T(ActiveLocale, "dialog.fp.concurrencyReloadFailed");
                        });
                    }
                });
            }
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.UpdateProfileUiFailed(_logger, ex, target.Id);
            RunOnUi(() =>
            {
                if (IsMounted && Volatile.Read(ref _fingerprintOpSeq) == opSeq)
                {
                    Reactive.Batch(() =>
                    {
                        _fingerprintDialogBusy.Value = false;
                        _fingerprintDialogError.Value = ex.Message;
                    });
                }
            });
        }
    }

    /// <summary>
    /// 创建新浏览器环境并更新界面。
    /// </summary>
    /// <returns>
    /// 创建完成后的异步任务。
    /// </returns>
    private async Task CreateProfileAsync()
    {
        if (_createProfileBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        var rawName = _newProfileName.Peek();
        if (string.IsNullOrWhiteSpace(rawName))
        {
            _profileDialogError.Value = ShellLocalization.T(ActiveLocale, "dialog.profile.errNameRequired");
            return;
        }

        var opSeq = Interlocked.Increment(ref _createProfileOpSeq);
        _createProfileBusy.Value = true;
        _profileDialogError.Value = null;
        try
        {
            var selectedProxy = _newProfileProxyId.Peek();
            Guid? proxyId = Guid.TryParse(selectedProxy, out var parsedId) ? parsedId : null;
            var groupInput = _newProfileGroup.Peek();
            var templateSelection = _newProfileTemplateId.Peek();
            FingerprintOverrides? overrides = null;
            IReadOnlyList<string>? startupUrls = null;
            IReadOnlyList<ProfileBookmark>? bookmarks = null;

            if (string.Equals(templateSelection, CreateProfileDialogView.RandomHardwareOptionValue, StringComparison.Ordinal))
            {
                overrides = HardwareProfileCorpus.ToOverrides(
                    HardwareProfileCorpus.SampleWeightedRandom(),
                    rerollNoiseSeeds: true);
            }
            else if (Guid.TryParse(templateSelection, out var tplId))
            {
                var matchedTemplate = _templateItems.Peek().FirstOrDefault(t => t.Id == tplId);
                if (matchedTemplate is not null)
                {
                    if (string.IsNullOrWhiteSpace(groupInput) && !string.IsNullOrWhiteSpace(matchedTemplate.DefaultGroupName))
                    {
                        groupInput = matchedTemplate.DefaultGroupName;
                    }

                    overrides = matchedTemplate.FingerprintOverrides;
                    startupUrls = matchedTemplate.StartupUrls;
                    bookmarks = matchedTemplate.Bookmarks;
                }
            }

            var draft = new ProfileDraft(rawName, groupInput, proxyId, _newProfileNotes.Peek(), overrides, startupUrls, bookmarks);
            var (created, updated) = await _controller.CreateProfileAsync(draft, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                if (Volatile.Read(ref _createProfileOpSeq) != opSeq)
                {
                    _profileItems.Value = updated;
                    return;
                }

                Reactive.Batch(() =>
                {
                    _createProfileBusy.Value = false;
                    _showCreateProfileDialog.Value = false;
                    _newProfileName.Value = string.Empty;
                    _newProfileGroup.Value = string.Empty;
                    _newProfileProxyId.Value = CreateProfileDialogView.DirectProxyOptionValue;
                    _newProfileTemplateId.Value = CreateProfileDialogView.NoTemplateOptionValue;
                    _newProfileNotes.Value = string.Empty;
                    _profileDialogError.Value = null;
                    _profileItems.Value = updated;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.created", created.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.CreateProfileUiFailed(_logger, ex);
            RunOnUi(() =>
            {
                if (IsMounted && Volatile.Read(ref _createProfileOpSeq) == opSeq)
                {
                    Reactive.Batch(() =>
                    {
                        _createProfileBusy.Value = false;
                        _profileDialogError.Value = ex.Message;
                    });
                }
            });
        }
    }

    /// <summary>
    /// 打开“永久删除浏览器环境”二次确认对话框；若环境正在运行或启动中则直接提示拦截。
    /// </summary>
    /// <param name="id">环境唯一标识。</param>
    /// <param name="name">环境名称。</param>
    private void RequestDeleteProfile(Guid id, string name)
    {
        if (_runningSessions.Peek().ContainsKey(id))
        {
            Notify(AlertTone.Warning, ShellLocalization.Tf(ActiveLocale, "profiles.deleteWhileRunning", name));
            return;
        }

        if (_launchingIds.Peek().Contains(id))
        {
            Notify(AlertTone.Warning, ShellLocalization.Tf(ActiveLocale, "profiles.deleteWhileLaunching", name));
            return;
        }

        _pendingDeleteProfile.Value = (id, name);
    }

    /// <summary>
    /// 删除指定浏览器环境（拦截运行中或启动中状态并同步清理磁盘隔离目录）。
    /// </summary>
    /// <param name="id">环境唯一标识。</param>
    /// <param name="name">环境名称。</param>
    /// <returns>删除完成后的异步任务。</returns>
    private async Task DeleteProfileAsync(Guid id, string name)
    {
        var ct = GetLifecycleToken();
        try
        {
            var result = await _controller.DeleteProfileAsync(id, ct).ConfigureAwait(false);
            if (result.Status == ProfileDeleteStatus.Running)
            {
                Notify(AlertTone.Warning, ShellLocalization.Tf(ActiveLocale, "profiles.deleteWhileRunning", name));
                return;
            }

            if (result.Status == ProfileDeleteStatus.Launching)
            {
                Notify(AlertTone.Warning, ShellLocalization.Tf(ActiveLocale, "profiles.deleteWhileLaunching", name));
                return;
            }

            if (result.Status != ProfileDeleteStatus.Deleted || result.UpdatedProfiles is null)
            {
                return;
            }

            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _profileItems.Value = result.UpdatedProfiles;
                    if (string.IsNullOrWhiteSpace(result.DiskCleanupError))
                    {
                        if (_pendingDiskCleanup.Peek()?.Id == id)
                        {
                            _pendingDiskCleanup.Value = null;
                        }

                        _statusTone.Value = AlertTone.Info;
                        _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.deleted", name);
                    }
                    else
                    {
                        _pendingDiskCleanup.Value = (id, name);
                        _statusTone.Value = AlertTone.Warning;
                        _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.deletedDiskWarning", name, result.DiskCleanupError);
                    }
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.DeleteProfileUiFailed(_logger, ex, id);
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>
    /// 触发异步重试清理残留环境磁盘目录（供 UI 点击回调使用）。
    /// </summary>
    /// <param name="id">环境唯一标识。</param>
    /// <param name="name">环境名称。</param>
    private void StartRetryDiskCleanup(Guid id, string name) => _ = RetryDiskCleanupAsync(id, name);

    /// <summary>
    /// 针对数据库已删但磁盘目录占用失败的环境单独重试清理本地隔离目录。
    /// </summary>
    /// <param name="id">环境唯一标识。</param>
    /// <param name="name">环境名称。</param>
    /// <returns>重试完成后的异步任务。</returns>
    private async Task RetryDiskCleanupAsync(Guid id, string name)
    {
        var ct = GetLifecycleToken();
        try
        {
            var error = await Task.Run(() => _controller.RetryProfileDiskCleanup(id), ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    if (string.IsNullOrWhiteSpace(error))
                    {
                        if (_pendingDiskCleanup.Peek()?.Id == id)
                        {
                            _pendingDiskCleanup.Value = null;
                        }

                        _statusTone.Value = AlertTone.Success;
                        _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.diskCleanupRetried", name);
                    }
                    else
                    {
                        _statusTone.Value = AlertTone.Warning;
                        _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.diskCleanupRetryFailed", name, error);
                    }
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.DeleteProfileUiFailed(_logger, ex, id);
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>
    /// 解析并新增单条上游代理（防双击重复提交，且支持从创建环境弹窗快捷返回并自动选中）。
    /// </summary>
    /// <returns>添加完成后的异步任务。</returns>
    private async Task CreateProxyAsync()
    {
        if (_createProxyBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        if (!ProxyParser.TryParse(_newProxyRaw.Peek(), out var draft, out var error) || draft is null)
        {
            var locale = ActiveLocale;
            _proxyDialogError.Value = locale.Equals(AppLocalizer.EnUsCode, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(error)
                ? error
                : ShellLocalization.T(locale, "dialog.proxy.errInvalid");
            return;
        }

        var customName = _newProxyName.Peek().Trim();
        if (!string.IsNullOrEmpty(customName))
        {
            draft = draft with { Name = customName };
        }

        var opSeq = Interlocked.Increment(ref _createProxyOpSeq);
        _createProxyBusy.Value = true;
        _proxyDialogError.Value = null;
        try
        {
            var (created, updated) = await _controller.CreateProxyAsync(draft, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                if (Volatile.Read(ref _createProxyOpSeq) != opSeq)
                {
                    _proxyItems.Value = updated;
                    return;
                }

                var shouldReturn = _returnToCreateProfileAfterProxy;
                _returnToCreateProfileAfterProxy = false;

                Reactive.Batch(() =>
                {
                    _createProxyBusy.Value = false;
                    _showCreateProxyDialog.Value = false;
                    _newProxyRaw.Value = string.Empty;
                    _newProxyName.Value = string.Empty;
                    _proxyDialogError.Value = null;
                    _proxyItems.Value = updated;
                    if (shouldReturn)
                    {
                        _newProfileProxyId.Value = created.Id.ToString("D");
                        _showCreateProfileDialog.Value = true;
                    }

                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "proxies.created", created.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.CreateProxyUiFailed(_logger, ex);
            RunOnUi(() =>
            {
                if (IsMounted && Volatile.Read(ref _createProxyOpSeq) == opSeq)
                {
                    Reactive.Batch(() =>
                    {
                        _createProxyBusy.Value = false;
                        _proxyDialogError.Value = ex.Message;
                    });
                }
            });
        }
    }

    /// <summary>
    /// 触发“删除上游代理”前的最新绑定查询并打开二次确认对话框。
    /// </summary>
    /// <param name="id">代理唯一标识。</param>
    /// <param name="name">代理显示名称。</param>
    /// <param name="cachedBoundCount">列表缓存中的绑定计数（仅作占位，打开前以数据库实时查询为准）。</param>
    private void RequestDeleteProxy(Guid id, string name, int cachedBoundCount)
    {
        _ = cachedBoundCount;
        _ = OpenDeleteProxyDialogAsync(id, name);
    }

    /// <summary>
    /// 从本地 SQLite 读取该代理的最新绑定环境集合后打开删除确认弹窗，杜绝使用过期界面缓存。
    /// </summary>
    /// <param name="id">代理唯一标识。</param>
    /// <param name="name">代理显示名称。</param>
    /// <returns>弹窗准备完成后的异步任务。</returns>
    private async Task OpenDeleteProxyDialogAsync(Guid id, string name)
    {
        var ct = GetLifecycleToken();
        var opSeq = Interlocked.Increment(ref _deleteProxyOpSeq);
        try
        {
            var boundIds = await _controller.GetBoundProfileIdsAsync(id, ct).ConfigureAwait(false);
            var (profiles, proxies) = await _controller.RefreshListsAsync(ct).ConfigureAwait(false);
            var existing = proxies.FirstOrDefault(p => p.Id == id);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted || Volatile.Read(ref _deleteProxyOpSeq) != opSeq)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _profileItems.Value = profiles;
                    _proxyItems.Value = proxies;
                    _deleteProxyBusy.Value = false;
                    if (existing is null)
                    {
                        _pendingDeleteProxy.Value = null;
                        _statusTone.Value = AlertTone.Info;
                        _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "proxies.alreadyDeleted", name);
                    }
                    else
                    {
                        var confirmGen = Interlocked.Increment(ref _deleteProxyConfirmGen);
                        _pendingDeleteProxy.Value = (id, existing.Name, boundIds, null, confirmGen);
                    }
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.DeleteProxyUiFailed(_logger, ex, id);
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>
    /// 在单个写事务内校验代理绑定集合与确认快照完全一致后再执行删除；若并发期间绑定已变则推进确认代次、
    /// 将键盘焦点移回安全的取消按钮并刷新最新绑定提示，要求用户执行一次新的明确确认。
    /// </summary>
    /// <param name="id">代理唯一标识。</param>
    /// <param name="name">代理显示名称。</param>
    /// <param name="expectedBoundProfileIds">用户确认时看到的绑定环境标识快照。</param>
    /// <param name="expectedGeneration">触发按钮所属的已渲染确认快照代次。</param>
    /// <returns>删除校验或提交完成后的异步任务。</returns>
    private async Task ConfirmDeleteProxyAsync(
        Guid id,
        string name,
        IReadOnlyList<Guid> expectedBoundProfileIds,
        long expectedGeneration)
    {
        if (_deleteProxyBusy.Peek())
        {
            return;
        }

        if (_pendingDeleteProxy.Peek() is not { } activeTarget ||
            activeTarget.Id != id ||
            activeTarget.Generation != expectedGeneration)
        {
            return;
        }

        var ct = GetLifecycleToken();
        var opSeq = Interlocked.Increment(ref _deleteProxyOpSeq);
        _deleteProxyBusy.Value = true;
        try
        {
            var result = await _controller.DeleteProxyIfBindingsMatchAsync(id, expectedBoundProfileIds, ct).ConfigureAwait(false);
            var deletedIdText = id.ToString("D");
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                if (Volatile.Read(ref _deleteProxyOpSeq) != opSeq)
                {
                    if (result.UpdatedProxies is not null)
                    {
                        _proxyItems.Value = result.UpdatedProxies;
                    }

                    if (result.UpdatedProfiles is not null)
                    {
                        _profileItems.Value = result.UpdatedProfiles;
                    }

                    return;
                }

                long? conflictNextGen = null;
                Reactive.Batch(() =>
                {
                    _deleteProxyBusy.Value = false;
                    if (result.UpdatedProxies is not null)
                    {
                        _proxyItems.Value = result.UpdatedProxies;
                    }

                    if (result.UpdatedProfiles is not null)
                    {
                        _profileItems.Value = result.UpdatedProfiles;
                    }

                    if (result.Status == ProxyDeleteStatus.BindingsChanged)
                    {
                        var nextGen = Interlocked.Increment(ref _deleteProxyConfirmGen);
                        conflictNextGen = nextGen;
                        var notice = ShellLocalization.Tf(ActiveLocale, "dialog.deleteProxy.bindingsChanged", result.CurrentBoundProfileIds.Count);
                        _pendingDeleteProxy.Value = (id, name, result.CurrentBoundProfileIds, notice, nextGen);
                        return;
                    }

                    _pendingDeleteProxy.Value = null;
                    if (string.Equals(_newProfileProxyId.Peek(), deletedIdText, StringComparison.OrdinalIgnoreCase))
                    {
                        _newProfileProxyId.Value = CreateProfileDialogView.DirectProxyOptionValue;
                    }

                    _statusTone.Value = AlertTone.Info;
                    _statusMessage.Value = result.Status == ProxyDeleteStatus.Deleted
                        ? ShellLocalization.Tf(ActiveLocale, "proxies.deleted", name)
                        : ShellLocalization.Tf(ActiveLocale, "proxies.alreadyDeleted", name);
                });

                if (conflictNextGen is { } expectedConflictGen)
                {
                    // 立即将焦点移至安全的“取消”按钮并在布局完成后复核，防止长按 Enter 自动重复或残留焦点误删新绑定集合。
                    _deleteProxyCancelRef.Current?.Focus();
                    Root?.RequestAfterLayout(() =>
                    {
                        if (IsMounted && _pendingDeleteProxy.Peek() is { } current && current.Generation == expectedConflictGen)
                        {
                            _deleteProxyCancelRef.Current?.Focus();
                        }
                    });
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.DeleteProxyUiFailed(_logger, ex, id);
            RunOnUi(() =>
            {
                if (IsMounted && Volatile.Read(ref _deleteProxyOpSeq) == opSeq)
                {
                    _deleteProxyBusy.Value = false;
                }
            });
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>
    /// 原子保存内核路径与出口 IP 查询接口并重新探测可用内核。
    /// </summary>
    /// <returns>保存与检测完成后的异步任务。</returns>
    private async Task SaveSettingsAsync()
    {
        if (_savingKernelSettings.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        _savingKernelSettings.Value = true;
        try
        {
            var detected = await _controller.SaveKernelAndLookupSettingsAsync(
                _kernelPathInput.Peek(),
                _ipLookupInput.Peek(),
                ct).ConfigureAwait(false);

            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                var locale = ActiveLocale;
                Reactive.Batch(() =>
                {
                    _kernelInfo.Value = detected;
                    _statusTone.Value = detected is not null ? AlertTone.Success : AlertTone.Warning;
                    _statusMessage.Value = detected is not null
                        ? ShellLocalization.Tf(locale, "settings.kernel.savedFound", detected.Version, ShellLocalization.LocalizeKernelSource(locale, detected.Source))
                        : ShellLocalization.T(locale, "settings.kernel.savedMissing");
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.SaveSettingsFailed(_logger, ex);
            Notify(AlertTone.Danger, ShellLocalization.Tf(ActiveLocale, "error.saveSettingsFailed", ex.Message));
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _savingKernelSettings.Value = false;
                }
            });
        }
    }

    /// <summary>
    /// 原子保存本地 CDP 与自动化控制 HTTP API 设置并动态启停本机回环服务端。
    /// </summary>
    /// <returns>保存与应用完成后的异步任务。</returns>
    private async Task SaveAutomationSettingsAsync()
    {
        if (_savingAutomationSettings.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        var rawPort = _automationApiPortInput.Peek().Trim();
        var parsedPort = 0;
        if (!string.IsNullOrEmpty(rawPort) &&
            (!int.TryParse(rawPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedPort) ||
             parsedPort is < 0 or > 65535))
        {
            Notify(AlertTone.Danger, ShellLocalization.T(ActiveLocale, "settings.automation.errInvalidPort"));
            return;
        }

        _savingAutomationSettings.Value = true;
        try
        {
            var enableCdp = _enableRemoteDebugging.Peek();
            var enableApi = _enableAutomationApi.Peek();
            var baseUrl = await _controller.SaveAutomationSettingsAsync(enableCdp, enableApi, parsedPort, ct)
                .ConfigureAwait(false);

            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                var locale = ActiveLocale;
                Reactive.Batch(() =>
                {
                    _automationApiPortInput.Value = parsedPort.ToString(CultureInfo.InvariantCulture);
                    _automationApiBaseUrl.Value = baseUrl;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = !string.IsNullOrWhiteSpace(baseUrl)
                        ? ShellLocalization.Tf(locale, "settings.automation.savedApiOn", baseUrl)
                        : ShellLocalization.T(locale, "settings.automation.saved");
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.AutomationApiFailed(_logger, ex);
            var actualBaseUrl = _controller.AutomationApiBaseUrl;
            RunOnUi(() =>
            {
                if (!IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _automationApiBaseUrl.Value = actualBaseUrl;
                    _statusTone.Value = AlertTone.Danger;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "error.saveSettingsFailed", ex.Message);
                });
            });
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _savingAutomationSettings.Value = false;
                }
            });
        }
    }

    /// <summary>
    /// 响应浅/深色主题切换并异步落盘。
    /// </summary>
    /// <param name="isDark">切换后的深色主题标记。</param>
    private void OnThemeToggled(bool isDark)
    {
        if (_darkTheme.Peek() == isDark)
        {
            return;
        }

        _darkTheme.Value = isDark;
        ArcTheme.Apply(t => AppTheme.Configure(t, isDark));
        Root?.Host?.Window?.SetTheme(isDark ? AwAUI.Platform.WindowTheme.Dark : AwAUI.Platform.WindowTheme.Light);
        _ = _controller.PersistThemeAsync(isDark, GetLifecycleToken());
    }

    /// <summary>
    /// 响应界面语言切换并异步落盘。
    /// </summary>
    /// <param name="preference">目标语言偏好值。</param>
    private void OnLanguageChanged(string preference)
    {
        var normalized = AppLocalizer.NormalizePreference(preference);
        if (_languagePreference.Peek().Equals(normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _languagePreference.Value = normalized;
        _ = _controller.PersistLanguageAsync(normalized, GetLifecycleToken());
    }

    /// <summary>
    /// 执行多行代理批量导入并刷新代理池列表（通过操作代次令牌防止已关闭弹窗的旧异步回调污染新开弹窗状态）。
    /// </summary>
    /// <returns>批量导入完成后的异步任务。</returns>
    private async Task ImportBatchProxiesAsync()
    {
        if (_batchProxyBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        var raw = _batchProxyRaw.Peek();
        var preview = BatchProxyParser.ParseLines(raw);
        if (preview.ValidDrafts.Count == 0)
        {
            _batchProxyError.Value = ShellLocalization.T(ActiveLocale, "dialog.batchProxy.errEmpty");
            return;
        }

        var opSeq = Interlocked.Increment(ref _batchProxyOpSeq);
        _batchProxyBusy.Value = true;
        _batchProxyError.Value = null;
        try
        {
            var (outcome, updatedProxies) = await _controller.ImportBatchProxiesAsync(raw, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                var isCurrentOp = Volatile.Read(ref _batchProxyOpSeq) == opSeq;
                if (!isCurrentOp)
                {
                    // 旧弹窗已关闭或重开，避免迟到的旧回调污染当前界面全局状态与新弹窗。
                    return;
                }

                var locale = ActiveLocale;
                Reactive.Batch(() =>
                {
                    _batchProxyBusy.Value = false;
                    _showBatchProxyDialog.Value = false;
                    _batchProxyRaw.Value = string.Empty;
                    _batchProxyError.Value = null;
                    _proxyItems.Value = updatedProxies;
                    _statusTone.Value = outcome.Errors.Count == 0 ? AlertTone.Success : AlertTone.Warning;
                    _statusMessage.Value = outcome.Errors.Count == 0
                        ? ShellLocalization.Tf(locale, "proxies.batchImported", outcome.ImportedCount)
                        : ShellLocalization.Tf(locale, "proxies.batchImportedPartial", outcome.ImportedCount, outcome.Errors.Count);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BatchProxyUiFailed(_logger, ex);
            RunOnUi(() =>
            {
                if (IsMounted && Volatile.Read(ref _batchProxyOpSeq) == opSeq)
                {
                    _batchProxyBusy.Value = false;
                    _batchProxyError.Value = ex.Message;
                }
            });
        }
    }

    /// <summary>
    /// 执行工作区加密导出或从加密备份文件原子恢复（通过操作代次令牌防止旧异步回调影响新开弹窗）。
    /// </summary>
    /// <returns>导出或恢复完成后的异步任务。</returns>
    private async Task ExecuteBackupActionAsync()
    {
        if (_backupBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        var locale = ActiveLocale;
        var importMode = _backupImportMode.Peek();
        var filePath = _backupFilePath.Peek().Trim();
        var passphrase = _backupPassphrase.Peek();

        if (string.IsNullOrWhiteSpace(filePath))
        {
            _backupDialogError.Value = ShellLocalization.T(locale, "dialog.backup.errPathRequired");
            return;
        }

        if (string.IsNullOrEmpty(passphrase) || (!importMode && passphrase.Length < BackupArchiveCrypto.MinimumPassphraseLength))
        {
            _backupDialogError.Value = ShellLocalization.T(locale, "dialog.backup.errPassphraseShort");
            return;
        }

        var opSeq = Interlocked.Increment(ref _backupOpSeq);
        _backupBusy.Value = true;
        _backupDialogError.Value = null;
        try
        {
            if (!importMode)
            {
                var includePasswords = _backupIncludePasswords.Peek();
                var (profileCount, proxyCount) = await _controller.ExportBackupToFileAsync(filePath, passphrase, includePasswords, ct).ConfigureAwait(false);
                RunOnUi(() =>
                {
                    if (ct.IsCancellationRequested || !IsMounted)
                    {
                        return;
                    }

                    var isCurrentOp = Volatile.Read(ref _backupOpSeq) == opSeq;
                    if (!isCurrentOp)
                    {
                        return;
                    }

                    Reactive.Batch(() =>
                    {
                        _backupBusy.Value = false;
                        _backupPassphrase.Value = string.Empty;
                        _showBackupDialog.Value = false;
                        _statusTone.Value = AlertTone.Success;
                        _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "backup.exported", profileCount, proxyCount, filePath);
                    });
                });
            }
            else
            {
                if (!File.Exists(filePath))
                {
                    RunOnUi(() =>
                    {
                        if (IsMounted && Volatile.Read(ref _backupOpSeq) == opSeq)
                        {
                            _backupBusy.Value = false;
                            _backupDialogError.Value = ShellLocalization.T(ActiveLocale, "dialog.backup.errFileNotFound");
                        }
                    });
                    return;
                }

                var outcome = await _controller.ImportBackupFromFileAsync(filePath, passphrase, ct).ConfigureAwait(false);
                RunOnUi(() =>
                {
                    if (ct.IsCancellationRequested || !IsMounted)
                    {
                        return;
                    }

                    var isCurrentOp = Volatile.Read(ref _backupOpSeq) == opSeq;
                    if (!isCurrentOp)
                    {
                        return;
                    }

                    Reactive.Batch(() =>
                    {
                        _backupBusy.Value = false;
                        _backupPassphrase.Value = string.Empty;
                        _showBackupDialog.Value = false;
                        if (outcome.UpdatedProfiles is not null)
                        {
                            _profileItems.Value = outcome.UpdatedProfiles;
                        }

                        if (outcome.UpdatedProxies is not null)
                        {
                            _proxyItems.Value = outcome.UpdatedProxies;
                        }

                        if (string.IsNullOrWhiteSpace(outcome.RefreshWarning))
                        {
                            _statusTone.Value = AlertTone.Success;
                            _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "backup.imported", outcome.Result.ImportedProfiles, outcome.Result.ImportedProxies);
                        }
                        else
                        {
                            _statusTone.Value = AlertTone.Warning;
                            _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "backup.importedRefreshWarning", outcome.Result.ImportedProfiles, outcome.Result.ImportedProxies);
                        }
                    });
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            DesktopLog.BackupDecryptFailed(_logger, ex);
            RunOnUi(() =>
            {
                if (IsMounted && Volatile.Read(ref _backupOpSeq) == opSeq)
                {
                    _backupBusy.Value = false;
                    _backupDialogError.Value = ShellLocalization.T(ActiveLocale, "dialog.backup.errDecryptFailed");
                }
            });
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BackupActionFailed(_logger, ex);
            RunOnUi(() =>
            {
                if (IsMounted && Volatile.Read(ref _backupOpSeq) == opSeq)
                {
                    _backupBusy.Value = false;
                    _backupDialogError.Value = ex.Message;
                }
            });
        }
    }

    /// <summary>
    /// 启动指定环境并打开离线指纹自检页（若已在运行则提示自检回环地址）。
    /// </summary>
    /// <param name="profile">目标浏览器环境。</param>
    /// <returns>启动流程完成后的异步任务。</returns>
    private async Task LaunchProfileCheckupAsync(BrowserProfile profile)
    {
        var locale = ActiveLocale;
        var checkupUrl = _controller.GetCheckupUrl(locale, profile.Name, _darkTheme.Peek());
        if (_controller.IsProfileRunning(profile.Id))
        {
            Notify(AlertTone.Info, ShellLocalization.Tf(locale, "profiles.checkupAlreadyRunning", profile.Name, checkupUrl));
            return;
        }

        await LaunchProfileAsync(profile, checkupUrl).ConfigureAwait(false);
    }

    /// <summary>
    /// 启动指定浏览器环境并展示状态反馈。
    /// </summary>
    /// <param name="profile">目标浏览器环境。</param>
    /// <param name="initialUrl">可选初始打开 URL。</param>
    /// <returns>启动完成后的异步任务。</returns>
    private async Task LaunchProfileAsync(BrowserProfile profile, string? initialUrl = null)
    {
        var kernel = _kernelInfo.Peek();
        if (kernel is null)
        {
            Notify(AlertTone.Warning, ShellLocalization.T(ActiveLocale, "profiles.launch.noKernel"));
            return;
        }

        var ct = GetLifecycleToken();
        SetLaunchingState(profile.Id, true);
        try
        {
            var result = await _controller.LaunchProfileAsync(profile, kernel, initialUrl, ct).ConfigureAwait(false);
            var locale = ActiveLocale;
            if (result.Succeeded && result.Session is not null)
            {
                string successMsg;
                if (!string.IsNullOrWhiteSpace(initialUrl))
                {
                    successMsg = ShellLocalization.Tf(locale, "profiles.checkupLaunched", profile.Name, result.Session.ProcessId);
                }
                else if (!string.IsNullOrWhiteSpace(result.Session.CdpHttpUrl))
                {
                    successMsg = ShellLocalization.Tf(
                        locale,
                        "profiles.launchedWithCdp",
                        profile.Name,
                        result.Session.ProcessId,
                        result.Session.Timezone,
                        result.Session.CdpHttpUrl);
                }
                else
                {
                    successMsg = ShellLocalization.Tf(locale, "profiles.launched", profile.Name, result.Session.ProcessId, result.Session.Timezone);
                }

                Notify(AlertTone.Success, successMsg);
            }
            else if (result.ExitCode == KernelSwitches.ConfigRejectedExitCode)
            {
                Notify(AlertTone.Danger, ShellLocalization.T(locale, "profiles.launch.configRejected"));
            }
            else
            {
                Notify(AlertTone.Danger, ShellLocalization.Tf(locale, "profiles.launch.failed", profile.Name, result.ErrorMessage ?? "Unknown error"));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.LaunchUiFailed(_logger, ex, profile.Id);
            Notify(AlertTone.Danger, ShellLocalization.Tf(ActiveLocale, "profiles.launch.failed", profile.Name, ex.Message));
        }
        finally
        {
            SetLaunchingState(profile.Id, false);
        }
    }

    /// <summary>
    /// 停止运行中的指定浏览器环境，并对停机成功、已停止与停机失败分别给出明确界面提示。
    /// </summary>
    /// <param name="profileId">环境唯一标识。</param>
    /// <param name="profileName">环境显示名称。</param>
    /// <returns>停止完成后的异步任务。</returns>
    private async Task StopProfileAsync(Guid profileId, string profileName)
    {
        var ct = GetLifecycleToken();
        try
        {
            var outcome = await _controller.StopProfileWithOutcomeAsync(profileId, ct).ConfigureAwait(false);
            switch (outcome)
            {
                case ProfileStopOutcome.Stopped:
                    Notify(AlertTone.Info, ShellLocalization.Tf(ActiveLocale, "profiles.stopped", profileName));
                    break;
                case ProfileStopOutcome.NotRunning:
                    OnLauncherSessionsChanged(this, EventArgs.Empty);
                    Notify(AlertTone.Info, ShellLocalization.Tf(ActiveLocale, "profiles.alreadyStopped", profileName));
                    break;
                default:
                    OnLauncherSessionsChanged(this, EventArgs.Empty);
                    Notify(AlertTone.Danger, ShellLocalization.Tf(ActiveLocale, "profiles.stopFailed", profileName));
                    break;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.StopUiFailed(_logger, ex, profileId);
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>
    /// 一键克隆指定浏览器环境（生成独立新 ID 并重摇噪声种子）。
    /// </summary>
    /// <param name="profile">源环境对象。</param>
    /// <returns>克隆完成后的异步任务。</returns>
    private async Task CloneProfileAsync(BrowserProfile profile)
    {
        var ct = GetLifecycleToken();
        try
        {
            var (cloned, updated) = await _controller.CloneProfileAsync(profile.Id, cancellationToken: ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _profileItems.Value = updated;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.cloned", cloned.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.CreateProfileUiFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>
    /// 将当前指纹编辑器表单中的指纹覆写、启动页与预置书签另存为可复用环境模板。
    /// </summary>
    /// <returns>保存完成后的异步任务。</returns>
    private async Task SaveCurrentFingerprintAsTemplateAsync()
    {
        var form = _fingerprintForm.Peek();
        ProfileDraft draft;
        try
        {
            draft = form.BuildDraft();
        }
        catch (ArgumentException ex)
        {
            _fingerprintDialogError.Value = ex.Message;
            return;
        }

        var ct = GetLifecycleToken();
        try
        {
            var templateName = $"{draft.Name} Template";
            var tplDraft = new ProfileTemplateDraft(
                templateName,
                draft.Notes,
                draft.GroupName,
                draft.FingerprintOverrides,
                draft.StartupUrls,
                draft.Bookmarks);
            var (created, updatedTemplates) = await _controller.CreateTemplateAsync(tplDraft, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _templateItems.Value = updatedTemplates;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "dialog.fp.templateSaved", created.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            _fingerprintDialogError.Value = ex.Message;
        }
    }

    /// <summary>切换单个环境行的多选勾选状态。</summary>
    /// <param name="profileId">环境标识。</param>
    private void ToggleSelectProfile(Guid profileId)
    {
        var next = new HashSet<Guid>(_selectedProfileIds.Peek());
        if (!next.Add(profileId))
        {
            next.Remove(profileId);
        }

        _selectedProfileIds.Value = next;
    }

    /// <summary>全选或取消全选当前筛选结果中的所有环境行。</summary>
    /// <param name="filteredIds">当前筛选视图的环境标识列表。</param>
    private void ToggleSelectAllProfiles(IReadOnlyList<Guid> filteredIds)
    {
        var current = _selectedProfileIds.Peek();
        var allSelected = filteredIds.Count > 0 && filteredIds.All(current.Contains);
        var next = new HashSet<Guid>(current);
        if (allSelected)
        {
            foreach (var id in filteredIds)
            {
                next.Remove(id);
            }
        }
        else
        {
            foreach (var id in filteredIds)
            {
                next.Add(id);
            }
        }

        _selectedProfileIds.Value = next;
    }

    /// <summary>清空当前全部多选勾选状态。</summary>
    private void ClearProfileSelection() => _selectedProfileIds.Value = new HashSet<Guid>();

    /// <summary>批量错峰启动已选中的全部未运行浏览器环境。</summary>
    /// <returns>批量启动完成后的异步任务。</returns>
    private async Task BulkLaunchSelectedAsync()
    {
        if (_bulkBusy.Peek())
        {
            return;
        }

        var kernel = _kernelInfo.Peek();
        if (kernel is null)
        {
            Notify(AlertTone.Warning, ShellLocalization.T(ActiveLocale, "profiles.launch.noKernel"));
            return;
        }

        var selectedSet = _selectedProfileIds.Peek();
        var targets = _profileItems.Peek().Where(p => selectedSet.Contains(p.Id)).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        var ct = GetLifecycleToken();
        _bulkBusy.Value = true;
        try
        {
            var (succeeded, failed, skipped) = await _controller.BulkLaunchProfilesAsync(targets, kernel, 400, ct).ConfigureAwait(false);
            Notify(
                failed == 0 ? AlertTone.Success : AlertTone.Warning,
                ShellLocalization.Tf(ActiveLocale, "profiles.bulk.launched", succeeded, failed, skipped));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BulkOperationFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _bulkBusy.Value = false;
                }
            });
        }
    }

    /// <summary>批量停止已选中的全部运行中浏览器环境。</summary>
    /// <returns>批量停止完成后的异步任务。</returns>
    private async Task BulkStopSelectedAsync()
    {
        if (_bulkBusy.Peek())
        {
            return;
        }

        var ids = _selectedProfileIds.Peek().ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var ct = GetLifecycleToken();
        _bulkBusy.Value = true;
        try
        {
            var (stopped, failed) = await _controller.BulkStopProfilesAsync(ids, ct).ConfigureAwait(false);
            Notify(
                failed == 0 ? AlertTone.Info : AlertTone.Warning,
                ShellLocalization.Tf(ActiveLocale, "profiles.bulk.stopped", stopped, failed));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BulkOperationFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _bulkBusy.Value = false;
                }
            });
        }
    }

    /// <summary>批量将已选中的环境原子换绑为指定上游代理（或切回直连）。</summary>
    /// <returns>更新完成后的异步任务。</returns>
    private async Task BulkApplyProxySelectedAsync()
    {
        if (_bulkBusy.Peek())
        {
            return;
        }

        var ids = _selectedProfileIds.Peek().ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var selectedProxy = _bulkProxySelection.Peek();
        Guid? proxyId = Guid.TryParse(selectedProxy, out var parsed) ? parsed : null;
        var ct = GetLifecycleToken();
        _bulkBusy.Value = true;
        try
        {
            var (count, updated) = await _controller.BulkUpdateProxyAsync(ids, proxyId, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _profileItems.Value = updated;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.bulk.proxyUpdated", count);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BulkOperationFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _bulkBusy.Value = false;
                }
            });
        }
    }

    /// <summary>批量更新已选环境的分组名。</summary>
    /// <returns>更新完成后的异步任务。</returns>
    private async Task BulkApplyGroupSelectedAsync()
    {
        if (_bulkBusy.Peek())
        {
            return;
        }

        var ids = _selectedProfileIds.Peek().ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var group = _bulkGroupInput.Peek();
        var ct = GetLifecycleToken();
        _bulkBusy.Value = true;
        try
        {
            var (count, updated) = await _controller.BulkUpdateGroupAsync(ids, group, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _profileItems.Value = updated;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.bulk.groupUpdated", count);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BulkOperationFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _bulkBusy.Value = false;
                }
            });
        }
    }

    /// <summary>批量安全删除选中的已停止环境。</summary>
    /// <returns>批量删除完成后的异步任务。</returns>
    private async Task BulkDeleteSelectedAsync()
    {
        if (_bulkBusy.Peek())
        {
            return;
        }

        var ids = _selectedProfileIds.Peek().ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var ct = GetLifecycleToken();
        _bulkBusy.Value = true;
        try
        {
            var (deleted, skipped, _, updated) = await _controller.BulkDeleteProfilesAsync(ids, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _profileItems.Value = updated;
                    _selectedProfileIds.Value = new HashSet<Guid>();
                    _statusTone.Value = skipped == 0 ? AlertTone.Info : AlertTone.Warning;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.bulk.deleted", deleted, skipped);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BulkOperationFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _bulkBusy.Value = false;
                }
            });
        }
    }

    /// <summary>检测单条代理连通性与出口延迟并刷新列表。</summary>
    /// <param name="proxyId">代理唯一标识。</param>
    /// <param name="proxyName">代理显示名称。</param>
    /// <returns>检测完成后的异步任务。</returns>
    private async Task CheckSingleProxyHealthAsync(Guid proxyId, string proxyName)
    {
        if (_checkingProxyIds.Peek().Contains(proxyId))
        {
            return;
        }

        var nextSet = new HashSet<Guid>(_checkingProxyIds.Peek()) { proxyId };
        _checkingProxyIds.Value = nextSet;
        var ct = GetLifecycleToken();
        try
        {
            var (result, updated) = await _controller.CheckProxyHealthAsync(proxyId, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _proxyItems.Value = updated;
                    _statusTone.Value = result.Ok ? AlertTone.Success : AlertTone.Warning;
                    _statusMessage.Value = result.Ok
                        ? ShellLocalization.Tf(ActiveLocale, "proxies.checkedOk", proxyName, result.LatencyMs ?? 0)
                        : ShellLocalization.Tf(ActiveLocale, "proxies.checkedFail", proxyName, result.ErrorMessage ?? "Error");
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.ProxyHealthCheckFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    var reduced = new HashSet<Guid>(_checkingProxyIds.Peek());
                    reduced.Remove(proxyId);
                    _checkingProxyIds.Value = reduced;
                }
            });
        }
    }

    /// <summary>并发批量检测全部上游代理的连通性与出口延迟。</summary>
    /// <returns>批量检测完成后的异步任务。</returns>
    private async Task CheckAllProxiesHealthAsync()
    {
        if (_checkingAllProxies.Peek())
        {
            return;
        }

        _checkingAllProxies.Value = true;
        var ct = GetLifecycleToken();
        try
        {
            var (results, updated) = await _controller.CheckAllProxiesHealthAsync(4, ct).ConfigureAwait(false);
            var okCount = results.Count(r => r.Ok);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _proxyItems.Value = updated;
                    _statusTone.Value = okCount == results.Count ? AlertTone.Success : AlertTone.Warning;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "proxies.checkedAll", okCount, results.Count);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.ProxyHealthCheckFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _checkingAllProxies.Value = false;
                }
            });
        }
    }

    /// <summary>按网格模式一键排布当前运行中的受管浏览器窗口。</summary>
    private void TileRunningWindows()
    {
        var result = _controller.ArrangeRunningWindows(WindowLayoutMode.Grid);
        if (result.ArrangedCount > 0)
        {
            Notify(AlertTone.Success, ShellLocalization.Tf(ActiveLocale, "profiles.tiled", result.Mode.ToString(), result.ArrangedCount));
        }
        else
        {
            Notify(AlertTone.Info, ShellLocalization.T(ActiveLocale, "profiles.tileNone"));
        }
    }

    /// <summary>打开受控 CDP 多窗口同步配置弹窗并初始化可选运行中会话。</summary>
    private void OpenWindowSyncDialog()
    {
        var status = _controller.GetWindowSyncStatus();
        var cdpIds = _runningSessions.Peek().Values
            .Where(s => s.CdpPort.HasValue)
            .Select(s => s.ProfileId)
            .ToList();

        var masterId = status.Active && status.MasterProfileId.HasValue
            ? status.MasterProfileId.Value
            : (cdpIds.Count > 0 ? cdpIds[0] : Guid.Empty);
        var followers = status.Active
            ? new HashSet<Guid>(status.FollowerProfileIds)
            : new HashSet<Guid>(cdpIds.Where(id => id != masterId));

        Reactive.Batch(() =>
        {
            _windowSyncStatus.Value = status;
            _syncMasterId.Value = masterId == Guid.Empty ? string.Empty : masterId.ToString("D");
            _syncFollowerIds.Value = followers;
            _syncJitterMin.Value = status.JitterMinMs.ToString(CultureInfo.InvariantCulture);
            _syncJitterMax.Value = status.JitterMaxMs.ToString(CultureInfo.InvariantCulture);
            _syncDialogError.Value = null;
            _syncDialogBusy.Value = false;
            _showWindowSyncDialog.Value = true;
        });
    }

    /// <summary>切换受控 CDP 同步弹窗中单个从属环境的勾选状态。</summary>
    /// <param name="followerId">从属环境标识。</param>
    private void ToggleSyncFollower(Guid followerId)
    {
        var next = new HashSet<Guid>(_syncFollowerIds.Peek());
        if (!next.Add(followerId))
        {
            next.Remove(followerId);
        }

        _syncFollowerIds.Value = next;
    }

    /// <summary>启动受控 CDP 多窗口同步。</summary>
    /// <returns>启动完成后的异步任务。</returns>
    private async Task StartWindowSyncAsync()
    {
        if (_syncDialogBusy.Peek())
        {
            return;
        }

        if (!Guid.TryParse(_syncMasterId.Peek(), out var masterId))
        {
            return;
        }

        if (!int.TryParse(_syncJitterMin.Peek().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jMin) ||
            !int.TryParse(_syncJitterMax.Peek().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jMax) ||
            jMin < 0 || jMax > 5000 || jMax < jMin)
        {
            _syncDialogError.Value = ShellLocalization.T(ActiveLocale, "dialog.sync.errInvalidJitter");
            return;
        }

        var followers = _syncFollowerIds.Peek().Where(id => id != masterId).ToList();
        var ct = GetLifecycleToken();
        _syncDialogBusy.Value = true;
        _syncDialogError.Value = null;
        try
        {
            var status = await _controller.StartWindowSyncAsync(masterId, followers, jMin, jMax, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _windowSyncStatus.Value = status;
                    _syncDialogBusy.Value = false;
                    _showWindowSyncDialog.Value = false;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "dialog.sync.started", status.FollowerProfileIds.Count);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.WindowSyncFailed(_logger, ex);
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    Reactive.Batch(() =>
                    {
                        _syncDialogBusy.Value = false;
                        _syncDialogError.Value = ex.Message;
                    });
                }
            });
        }
    }

    /// <summary>停止受控 CDP 多窗口同步。</summary>
    /// <returns>停止完成后的异步任务。</returns>
    private async Task StopWindowSyncAsync()
    {
        if (_syncDialogBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        _syncDialogBusy.Value = true;
        try
        {
            var status = await _controller.StopWindowSyncAsync().ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _windowSyncStatus.Value = status;
                    _syncDialogBusy.Value = false;
                    _showWindowSyncDialog.Value = false;
                    _statusTone.Value = AlertTone.Info;
                    _statusMessage.Value = ShellLocalization.T(ActiveLocale, "dialog.sync.stopped");
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.WindowSyncFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _syncDialogBusy.Value = false;
                }
            });
        }
    }

    /// <summary>
    /// 响应宿主窗口状态变化（含双击标题栏与系统快捷键贴靠），同步标题栏最大化/还原图标。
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
    /// 响应后台启动器会话变化事件，在 UI 线程同步运行态字典。
    /// </summary>
    /// <param name="sender">事件源。</param>
    /// <param name="e">事件参数。</param>
    private void OnLauncherSessionsChanged(object? sender, EventArgs e)
    {
        var snapshot = _controller.GetRunningSessions();
        RunOnUi(() =>
        {
            if (IsMounted)
            {
                _runningSessions.Value = snapshot;
            }
        });
    }

    /// <summary>
    /// 更新“正在启动中”防重入按钮状态集合。
    /// </summary>
    /// <param name="profileId">环境唯一标识。</param>
    /// <param name="isLaunching">是否正在启动。</param>
    private void SetLaunchingState(Guid profileId, bool isLaunching)
    {
        RunOnUi(() =>
        {
            if (!IsMounted)
            {
                return;
            }

            var next = new HashSet<Guid>(_launchingIds.Peek());
            if (isLaunching)
            {
                next.Add(profileId);
            }
            else
            {
                next.Remove(profileId);
            }

            _launchingIds.Value = next;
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
    /// 优雅关闭全部受管浏览器窗口及本地代理中继后关闭主窗口。
    /// </summary>
    private void OnCloseWindow()
    {
        if (Interlocked.Exchange(ref _closing, 1) != 0)
        {
            return;
        }

        _ = CloseWindowGracefullyAsync();
    }

    /// <summary>
    /// 在后台线程执行全部受管浏览器会话停机并切回 UI 线程关闭主窗口。
    /// </summary>
    /// <returns>关闭完成后的异步任务。</returns>
    private async Task CloseWindowGracefullyAsync()
    {
        try
        {
            await _controller.ShutdownAllSessionsAsync().ConfigureAwait(false);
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
    /// 判断异常是否属于可向用户展示并恢复的运行时/输入/存储异常（避免 UI 直接依赖底层数据库驱动异常类型）。
    /// </summary>
    /// <param name="ex">捕获的异常对象。</param>
    /// <returns>可恢复返回 <see langword="true"/>，致命系统异常返回 <see langword="false"/>。</returns>
    private static bool IsRecoverableUiException(Exception ex) =>
        ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException;
}
