using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using IslesBrowser.Core;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Kernel;
using IslesBrowser.Infrastructure.Logging;
using IslesBrowser.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 轻量级、零外部框架依赖的本地回环自动化控制 HTTP/1.1 API 服务端。
/// 严格仅绑定 <c>127.0.0.1</c>，强制 <c>Host</c> 白名单防 DNS Rebinding、拒绝任何跨源 <c>Origin</c> 请求，
/// 并要求全部端点携带经恒定时间比对的 <c>Authorization: Bearer &lt;token&gt;</c> 鉴权令牌。
/// </summary>
public sealed class LocalAutomationApiServer : IAutomationApiHost
{
    private const int MaxHeaderBytes = 8 * 1024;
    private const int DefaultMaxBodyBytes = 256 * 1024;
    private const int ProxyImportMaxBodyBytes = 512 * 1024;
    private const int CookieImportMaxBodyBytes = 4 * 1024 * 1024;
    private const int MaxConcurrentConnections = 32;
    private const int MaxRejectDrainBytes = 2 * CookieImportMaxBodyBytes;
    private static readonly TimeSpan ErrorWriteTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan BusyDrainTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan RejectDrainTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan AcceptRetryDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ActionLeaseWait = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ReadOnlyLeaseWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShutdownDrainTimeout = TimeSpan.FromSeconds(3);

    private readonly IProfileRepository _profiles;
    private readonly IProxyRepository _proxies;
    private readonly ISettingsStore _settingsStore;
    private readonly IKernelLocator _kernelLocator;
    private readonly IProfileLauncher _launcher;
    private readonly IProfileDataStore _profileDataStore;
    private readonly IWorkspaceTransferService _transferService;
    private readonly IAppStoragePaths _paths;
    private readonly ProfileOperationGate _operationGate;
    private readonly IProfileLeaseManager _leaseManager;
    private readonly IProfileTemplateRepository? _templates;
    private readonly IProxyHealthChecker? _proxyHealthChecker;
    private readonly IWindowLayoutService _windowLayout;
    private readonly IWindowSynchronizer _windowSynchronizer;
    private readonly bool _ownsSynchronizer;
    private readonly IAgentAuditSink _auditSink;
    private readonly AgentRelayKillSwitchRegistry _killSwitchRegistry;
    private readonly IProfileActionLeaseCoordinator _leaseCoordinator;
    private readonly IApprovalGrantStore _approvalStore;
    private readonly RiskPolicyTable _riskPolicy;
    private readonly IAgentRepository? _agentRepository;
    private readonly IAgentArtifactStore? _agentArtifactStore;
    private readonly ILlmProvider? _llmProvider;
    private readonly Func<AgentRelayKillSwitch, ICdpSessionHub> _hubFactory;
    private readonly BrowserToolRuntime? _sharedToolRuntime;
    private readonly ISidePanelHostRegistrar? _sidePanelRegistrar;
    private readonly WorkspaceHostLockHandle? _preAcquiredHostLock;
    private readonly AgentHostSecurityContext? _sharedHostContext;
    private readonly TimeSpan _requestTimeout;
    private readonly ILogger<LocalAutomationApiServer> _logger;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _concurrencyGate = new(MaxConcurrentConnections, MaxConcurrentConnections);
    private readonly ConcurrentDictionary<long, Task> _activeClients = new();
    private long _nextClientId;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private int _listeningPort;
    private string? _token;
    private byte[]? _tokenBytes;
    private string? _adminToken;
    private byte[]? _adminTokenBytes;
    private string _mode = "desktop";
    private string _hostInstanceNonce = string.Empty;
    private string _ownerId = "desktop";
    private long _hostStartTicks;
    private HmacAgentCapabilityAuthority? _capabilityAuthority;
    private BrowserToolRuntime? _toolRuntime;
    private bool _discoveryFileWritten;
    private WorkspaceHostLockHandle? _hostLock;
    private bool _ownsHostLock;
    private bool _ownsCapabilityAuthority;
    private bool _disposed;

    /// <summary>
    /// 初始化本地回环自动化控制 HTTP API 服务端。
    /// </summary>
    /// <param name="profiles">环境仓储。</param>
    /// <param name="proxies">代理池仓储。</param>
    /// <param name="settingsStore">应用设置存储器。</param>
    /// <param name="kernelLocator">本地内核定位器。</param>
    /// <param name="launcher">运行时会话启动器。</param>
    /// <param name="profileDataStore">环境磁盘隔离目录清理器。</param>
    /// <param name="transferService">批量代理导入与迁移服务。</param>
    /// <param name="paths">本机存储路径接口。</param>
    /// <param name="operationGate">可选跨入口环境操作互斥门。</param>
    /// <param name="logger">可选日志记录器。</param>
    /// <param name="leaseManager">可选跨进程环境独占租约管理器。</param>
    /// <param name="requestTimeout">可选单次请求服务端处理超时（默认 25 秒，严格短于客户端 40 秒超时以留出 504 写回窗口）。</param>
    /// <param name="templates">可选环境与指纹预设模板仓储。</param>
    /// <param name="proxyHealthChecker">可选上游代理连通性测速服务。</param>
    /// <param name="windowLayout">可选多窗口一键平铺排布服务。</param>
    /// <param name="windowSynchronizer">可选受控 CDP 多窗口同步器。</param>
    /// <param name="auditSink">可选不可绕过脱敏审计接收器。</param>
    /// <param name="preAcquiredHostLock">可选进程启动阶段已持有的单宿主独占锁（如 Desktop 进程全局持有）；传入时复用该锁且停机 API 不释放外层宿主锁。</param>
    /// <param name="sharedHostContext">可选共享宿主安全上下文（传入时复用同一 HMAC 能力验签机构）。</param>
    /// <param name="killSwitchRegistry">可选宿主共享的真实 Relay Kill Switch 注册表。</param>
    /// <param name="leaseCoordinator">可选宿主共享的单环境串行动作租约协调器。</param>
    /// <param name="approvalStore">可选宿主共享的两阶段审批授权存储。</param>
    /// <param name="riskPolicy">可选宿主共享的声明式风险策略表。</param>
    /// <param name="agentRepository">可选 SQLite v5 Agent 仓储（启用宿主端 <c>/api/v1/agent/*</c> 路由）。</param>
    /// <param name="agentArtifactStore">可选沙箱产物存储。</param>
    /// <param name="llmProvider">可选流式模型客户端。</param>
    /// <param name="sharedToolRuntime">可选宿主共享的唯一浏览器工具执行总闸。</param>
    /// <param name="hubFactory">可选 CDP 会话中心工厂（供测试注入受控模拟实现）。</param>
    /// <param name="sidePanelRegistrar">侧边栏本机通信组件的注册器；为空表示这个宿主不提供 Agent 侧边栏。</param>
    public LocalAutomationApiServer(
        IProfileRepository profiles,
        IProxyRepository proxies,
        ISettingsStore settingsStore,
        IKernelLocator kernelLocator,
        IProfileLauncher launcher,
        IProfileDataStore profileDataStore,
        IWorkspaceTransferService transferService,
        IAppStoragePaths paths,
        ProfileOperationGate? operationGate = null,
        ILogger<LocalAutomationApiServer>? logger = null,
        IProfileLeaseManager? leaseManager = null,
        TimeSpan? requestTimeout = null,
        IProfileTemplateRepository? templates = null,
        IProxyHealthChecker? proxyHealthChecker = null,
        IWindowLayoutService? windowLayout = null,
        IWindowSynchronizer? windowSynchronizer = null,
        IAgentAuditSink? auditSink = null,
        WorkspaceHostLockHandle? preAcquiredHostLock = null,
        AgentHostSecurityContext? sharedHostContext = null,
        AgentRelayKillSwitchRegistry? killSwitchRegistry = null,
        IProfileActionLeaseCoordinator? leaseCoordinator = null,
        IApprovalGrantStore? approvalStore = null,
        RiskPolicyTable? riskPolicy = null,
        IAgentRepository? agentRepository = null,
        IAgentArtifactStore? agentArtifactStore = null,
        ILlmProvider? llmProvider = null,
        BrowserToolRuntime? sharedToolRuntime = null,
        Func<AgentRelayKillSwitch, ICdpSessionHub>? hubFactory = null,
        ISidePanelHostRegistrar? sidePanelRegistrar = null)
    {
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _proxies = proxies ?? throw new ArgumentNullException(nameof(proxies));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _kernelLocator = kernelLocator ?? throw new ArgumentNullException(nameof(kernelLocator));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _profileDataStore = profileDataStore ?? throw new ArgumentNullException(nameof(profileDataStore));
        _transferService = transferService ?? throw new ArgumentNullException(nameof(transferService));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _operationGate = operationGate ?? new ProfileOperationGate();
        _leaseManager = leaseManager ?? new FileProfileLeaseManager(paths);
        _requestTimeout = requestTimeout ?? AutomationApiTimeLimits.ServerRequest;
        _templates = templates;
        _proxyHealthChecker = proxyHealthChecker;
        _windowLayout = windowLayout ?? new Win32WindowLayoutService(launcher);
        if (windowSynchronizer is not null)
        {
            _windowSynchronizer = windowSynchronizer;
            _ownsSynchronizer = false;
        }
        else
        {
            _windowSynchronizer = new CdpWindowSynchronizer(launcher);
            _ownsSynchronizer = true;
        }

        _auditSink = auditSink ?? new InMemoryAgentAuditSink();
        _killSwitchRegistry = killSwitchRegistry ?? new AgentRelayKillSwitchRegistry();
        _leaseCoordinator = leaseCoordinator ?? new InMemoryProfileActionLeaseCoordinator();
        _approvalStore = approvalStore ?? new InMemoryApprovalGrantStore();
        _riskPolicy = riskPolicy ?? RiskPolicyTable.CreateDefault();
        _agentRepository = agentRepository;
        _agentArtifactStore = agentArtifactStore;
        _llmProvider = llmProvider;
        _sharedToolRuntime = sharedToolRuntime;
        _hubFactory = hubFactory ?? (ks => new CdpSessionHub(ks));
        _sidePanelRegistrar = sidePanelRegistrar;
        _preAcquiredHostLock = preAcquiredHostLock;
        _sharedHostContext = sharedHostContext;
        _logger = logger ?? NullLogger<LocalAutomationApiServer>.Instance;
    }

    /// <summary>
    /// 获取当前活跃宿主实例的能力令牌签发与核验权威（运行中非空）。
    /// </summary>
    public IAgentCapabilityAuthority? CapabilityAuthority
    {
        get
        {
            lock (_gate)
            {
                return _capabilityAuthority;
            }
        }
    }

    /// <summary>
    /// 获取当前活跃宿主实例的唯一浏览器工具执行总闸（运行中非空）。
    /// </summary>
    public BrowserToolRuntime? ToolRuntime
    {
        get
        {
            lock (_gate)
            {
                return _toolRuntime;
            }
        }
    }

    /// <summary>
    /// 获取宿主共享的真实 Relay Kill Switch 注册表。
    /// </summary>
    public AgentRelayKillSwitchRegistry KillSwitchRegistry => _killSwitchRegistry;

    /// <summary>
    /// 获取宿主共享的单环境串行动作租约协调器。
    /// </summary>
    public IProfileActionLeaseCoordinator LeaseCoordinator => _leaseCoordinator;

    /// <summary>
    /// 获取本服务端绑定的脱敏审计接收器。
    /// </summary>
    public IAgentAuditSink AuditSink => _auditSink;

    /// <inheritdoc />
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return !_disposed && _listener is not null && _listeningPort > 0;
            }
        }
    }

    /// <inheritdoc />
    public int? ListeningPort
    {
        get
        {
            lock (_gate)
            {
                return !_disposed && _listener is not null && _listeningPort > 0 ? _listeningPort : null;
            }
        }
    }

    /// <inheritdoc />
    public string? BaseUrl
    {
        get
        {
            var port = ListeningPort;
            return port.HasValue ? $"http://127.0.0.1:{port.Value.ToString(CultureInfo.InvariantCulture)}" : null;
        }
    }

    /// <inheritdoc />
    public string DiscoveryFilePath => _paths.AutomationDiscoveryPath;

    /// <summary>
    /// 获取当前实例内存中的 Bearer 鉴权令牌（仅限同进程受控调用与单元测试，切勿写入日志）。
    /// </summary>
    public string? CurrentToken
    {
        get
        {
            lock (_gate)
            {
                return _token;
            }
        }
    }

    /// <inheritdoc />
    public async Task<AutomationDiscoveryInfo> StartAsync(
        int port = 0,
        string mode = "desktop",
        bool writeDiscoveryFile = true,
        CancellationToken cancellationToken = default)
    {
        if (port is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "Automation API port must be between 0 and 65535.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        AutomationDiscoveryInfo discovery;
        TcpListener? newListener = null;
        CancellationTokenSource? newCts = null;
        WorkspaceHostLockHandle? acquiredHostLock = null;
        HmacAgentCapabilityAuthority? newAuthority = null;
        var startedNew = false;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_listener is not null && _listeningPort > 0 && !string.IsNullOrEmpty(_token))
            {
                return new AutomationDiscoveryInfo
                {
                    ProcessId = Environment.ProcessId,
                    Port = _listeningPort,
                    BaseUrl = $"http://127.0.0.1:{_listeningPort.ToString(CultureInfo.InvariantCulture)}",
                    Token = _token,
                    AdminToken = _adminToken,
                    Mode = _mode,
                    HostStartTicks = _hostStartTicks,
                    InstanceNonce = _hostInstanceNonce,
                    OwnerId = _ownerId,
                    StartedAtUtc = DateTimeOffset.UtcNow,
                };
            }

            var normalizedMode = string.IsNullOrWhiteSpace(mode) ? "desktop" : mode.Trim();
            var hostMode = ResolveHostMode(normalizedMode, writeDiscoveryFile);
            var ownerId = _sharedHostContext?.OwnerId ?? normalizedMode.ToLowerInvariant();

            // 无论 writeDiscoveryFile 为 true 或 false，所有托管宿主均须先独占持有 workspace-host.lock；
            // 若外层宿主进程（如 Desktop Program.Main）已在启动时持有该锁，则复用之且停机 API 不释放外层锁；
            // 若传入共享 AgentHostSecurityContext，则把锁的 InstanceNonce 与其对齐，保证发现文件归属清理与能力验签完全一致。
            var ownsLock = false;
            Exception? lockFileError = null;
            if (_preAcquiredHostLock is not null)
            {
                acquiredHostLock = _preAcquiredHostLock;
            }
            else
            {
                acquiredHostLock = WorkspaceHostLockManager.TryAcquire(
                    _paths.LocksDirectory,
                    hostMode,
                    ownerId,
                    publishesDiscovery: writeDiscoveryFile,
                    out lockFileError,
                    instanceNonce: _sharedHostContext?.HostNonce);
                ownsLock = true;
            }

            if (lockFileError is not null)
            {
                throw new InvalidOperationException($"Unable to use the host lock file in '{_paths.LocksDirectory}': {lockFileError.Message}", lockFileError);
            }

            if (acquiredHostLock is null)
            {
                var existingLock = WorkspaceHostLockManager.TryReadActiveRecord(_paths.LocksDirectory);
                var existing = AutomationDiscoveryStore.TryReadLive(DiscoveryFilePath);
                var detail = existing is not null
                    ? $" ({existing.BaseUrl}, PID {existing.ProcessId})"
                    : existingLock is not null
                        ? $" (owner={existingLock.OwnerId}, mode={existingLock.Mode}, PID {existingLock.ProcessId})"
                        : string.Empty;
                throw new InvalidOperationException(
                    $"Another Isles Browser host is already running and owns workspace-host.lock for this data directory{detail}.");
            }

            try
            {
                newListener = new TcpListener(IPAddress.Loopback, port);
                newListener.Start();
            }
            catch
            {
                if (ownsLock)
                {
                    acquiredHostLock.Dispose();
                }

                throw;
            }

            var actualPort = ((IPEndPoint)newListener.LocalEndpoint).Port;
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var adminToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            newCts = new CancellationTokenSource();
            var ownsAuthority = false;
            if (_sharedHostContext is not null)
            {
                newAuthority = _sharedHostContext.CapabilityAuthority;
            }
            else
            {
                newAuthority = new HmacAgentCapabilityAuthority(acquiredHostLock.Record.InstanceNonce, acquiredHostLock.Record.OwnerId);
                ownsAuthority = true;
            }

            _listener = newListener;
            _listeningPort = actualPort;
            _token = token;
            _tokenBytes = Encoding.UTF8.GetBytes(token);
            _adminToken = adminToken;
            _adminTokenBytes = Encoding.UTF8.GetBytes(adminToken);
            _mode = normalizedMode;
            _hostInstanceNonce = newAuthority.HostInstanceNonce;
            _ownerId = newAuthority.OwnerId;
            _hostStartTicks = acquiredHostLock.Record.HostStartTicks;
            _capabilityAuthority = newAuthority;
            _toolRuntime = _sharedToolRuntime ?? new BrowserToolRuntime(
                newAuthority,
                _leaseCoordinator,
                _approvalStore,
                _riskPolicy,
                _auditSink,
                killSwitchRegistry: _killSwitchRegistry);
            _ownsCapabilityAuthority = ownsAuthority;
            _discoveryFileWritten = writeDiscoveryFile;
            _hostLock = acquiredHostLock;
            _ownsHostLock = ownsLock;
            _cts = newCts;
            _acceptLoop = Task.Run(() => ServeAsync(newListener, actualPort, _tokenBytes, ownsLock, newCts.Token), CancellationToken.None);
            startedNew = true;

            discovery = new AutomationDiscoveryInfo
            {
                ProcessId = Environment.ProcessId,
                Port = actualPort,
                BaseUrl = $"http://127.0.0.1:{actualPort.ToString(CultureInfo.InvariantCulture)}",
                Token = token,
                AdminToken = adminToken,
                Mode = normalizedMode,
                HostStartTicks = acquiredHostLock.Record.HostStartTicks,
                InstanceNonce = newAuthority.HostInstanceNonce,
                OwnerId = newAuthority.OwnerId,
                StartedAtUtc = DateTimeOffset.UtcNow,
            };
        }

        if (startedNew)
        {
            try
            {
                if (writeDiscoveryFile)
                {
                    await AutomationDiscoveryStore.WriteAsync(DiscoveryFilePath, discovery, cancellationToken).ConfigureAwait(false);
                }

                InfrastructureLog.AutomationApiStarted(_logger, discovery.Port);
            }
            catch
            {
                await StopAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }

        return discovery;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        TcpListener? listener;
        CancellationTokenSource? cts;
        Task? acceptLoop;
        int port;
        string? token;
        string instanceNonce;
        bool hadDiscoveryFile;
        WorkspaceHostLockHandle? hostLock;
        bool ownsHostLock;
        HmacAgentCapabilityAuthority? authority;
        bool ownsAuthority;

        lock (_gate)
        {
            listener = _listener;
            cts = _cts;
            acceptLoop = _acceptLoop;
            port = _listeningPort;
            token = _token;
            instanceNonce = _hostInstanceNonce;
            hadDiscoveryFile = _discoveryFileWritten;
            hostLock = _hostLock;
            ownsHostLock = _ownsHostLock;
            authority = _capabilityAuthority;
            ownsAuthority = _ownsCapabilityAuthority;

            _listener = null;
            _cts = null;
            _acceptLoop = null;
            _listeningPort = 0;
            _token = null;
            _tokenBytes = null;
            _adminToken = null;
            _adminTokenBytes = null;
            _hostInstanceNonce = string.Empty;
            _hostStartTicks = 0;
            _capabilityAuthority = null;
            _toolRuntime = null;
            _ownsCapabilityAuthority = false;
            _discoveryFileWritten = false;
            _hostLock = null;
            _ownsHostLock = false;
        }

        if (listener is null && cts is null && hostLock is null)
        {
            if (_ownsSynchronizer)
            {
                await AwaitShutdownStepAsync(_windowSynchronizer.StopAsync()).ConfigureAwait(false);
            }

            if (ownsAuthority)
            {
                authority?.Dispose();
            }

            return;
        }

        // 仅当本服务端自行持有宿主锁时推进 Draining 并最终释放；外层宿主（如 Desktop）持有的锁在其进程退出前持续有效。
        if (ownsHostLock)
        {
            hostLock?.TryBeginDrain();
        }

        if (_ownsSynchronizer)
        {
            await AwaitShutdownStepAsync(_windowSynchronizer.StopAsync()).ConfigureAwait(false);
        }

        try
        {
            if (cts is not null)
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            listener?.Stop();
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }

        using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        drainCts.CancelAfter(ShutdownDrainTimeout);

        if (acceptLoop is not null)
        {
            await AwaitShutdownStepAsync(acceptLoop.WaitAsync(drainCts.Token)).ConfigureAwait(false);
        }

        await AwaitShutdownStepAsync(Task.WhenAll(_activeClients.Values).WaitAsync(drainCts.Token)).ConfigureAwait(false);

        cts?.Dispose();

        try
        {
            if (hadDiscoveryFile && !string.IsNullOrEmpty(token))
            {
                try
                {
                    AutomationDiscoveryStore.TryRemoveIfOwned(DiscoveryFilePath, Environment.ProcessId, token, instanceNonce);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    InfrastructureLog.AutomationDiscoveryCleanupFailed(_logger, ex);
                }
            }
        }
        finally
        {
            if (ownsAuthority)
            {
                authority?.Dispose();
            }

            if (ownsHostLock)
            {
                hostLock?.Dispose();
            }
        }

        if (port > 0)
        {
            InfrastructureLog.AutomationApiStopped(_logger, port);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        try
        {
            StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        finally
        {
            _concurrencyGate.Dispose();
        }
    }

    /// <summary>
    /// 等待一个停机步骤；失败只记录日志，保证后面的发现文件清理与宿主锁释放一定会执行。
    /// </summary>
    /// <param name="step">正在执行的停机步骤。</param>
    /// <returns>步骤结束后的异步任务。</returns>
    private async Task AwaitShutdownStepAsync(Task step)
    {
        try
        {
            await step.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 超过停机等待时限，不再等。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AutomationApiLog.ShutdownStepFailed(_logger, ex);
        }
    }

    /// <summary>
    /// 开始处理请求。由本服务端自行持有宿主锁时（如 <c>isles serve</c>），先整理上次遗留的 Agent 任务，期间到达的连接由系统排队；
    /// 外层宿主（桌面端）持有锁时由它负责整理，此处不能再做，否则会把它正在进行的任务误标为失败。
    /// </summary>
    /// <param name="listener">回环 TCP 监听器。</param>
    /// <param name="expectedPort">当前监听端口。</param>
    /// <param name="expectedTokenBytes">当前实例 Bearer 令牌字节数组。</param>
    /// <param name="ownsHostLock">宿主锁是否由本服务端自行持有。</param>
    /// <param name="cancellationToken">停止监听取消令牌。</param>
    /// <returns>监听循环任务。</returns>
    private async Task ServeAsync(
        TcpListener listener,
        int expectedPort,
        byte[] expectedTokenBytes,
        bool ownsHostLock,
        CancellationToken cancellationToken)
    {
        if (ownsHostLock && _agentRepository is not null && _agentArtifactStore is not null)
        {
            try
            {
                await AgentRunMaintenance.RunAsync(_agentRepository, _agentArtifactStore, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AutomationApiLog.AgentMaintenanceFailed(_logger, ex);
            }
        }

        await AcceptLoopAsync(listener, expectedPort, expectedTokenBytes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 后台监听回环连接并分派至受并发信号量保护的请求处理器。
    /// </summary>
    /// <param name="listener">回环 TCP 监听器。</param>
    /// <param name="expectedPort">当前监听端口。</param>
    /// <param name="expectedTokenBytes">当前实例 Bearer 令牌字节数组。</param>
    /// <param name="cancellationToken">停止监听取消令牌。</param>
    /// <returns>监听循环任务。</returns>
    private async Task AcceptLoopAsync(
        TcpListener listener,
        int expectedPort,
        byte[] expectedTokenBytes,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
            {
                // 监听器已停止（ObjectDisposedException 也属于 InvalidOperationException）。
                break;
            }
            catch (SocketException ex)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                // 对端在握手中途断开、句柄暂时耗尽等都会走到这里；稍等再继续，否则 API 会一直没有响应。
                AutomationApiLog.AcceptFailed(_logger, ex);
                try
                {
                    await Task.Delay(AcceptRetryDelay, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }

            bool entered;
            try
            {
                entered = _concurrencyGate.Wait(0, CancellationToken.None);
            }
            catch (ObjectDisposedException)
            {
                client.Dispose();
                break;
            }

            if (!entered)
            {
                TrackClient(Task.Run(() => SendBusyAndCloseAsync(client, cancellationToken), CancellationToken.None));
                continue;
            }

            TrackClient(Task.Run(
                () => RunTrackedClientAsync(client, expectedPort, expectedTokenBytes, cancellationToken),
                CancellationToken.None));
        }
    }

    /// <summary>
    /// 登记正在处理的连接，停机时会等它结束；结束后自动移除。
    /// </summary>
    /// <param name="work">连接的处理任务。</param>
    private void TrackClient(Task work)
    {
        var clientId = Interlocked.Increment(ref _nextClientId);
        _activeClients[clientId] = work;

        // 登记之后才挂上移除动作，处理得再快也不会残留。
        _ = work.ContinueWith(
            _ => _activeClients.TryRemove(clientId, out Task? _),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// 在并发槽位满载时快速返回 <c>503 Service Unavailable</c>。
    /// </summary>
    /// <param name="client">待拒绝套接字。</param>
    /// <param name="shutdownToken">停止取消令牌。</param>
    /// <returns>异步任务。</returns>
    private static async Task SendBusyAndCloseAsync(TcpClient client, CancellationToken shutdownToken)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
                cts.CancelAfter(1000);
                using var stream = client.GetStream();
                await WriteJsonErrorAsync(stream, "503 Service Unavailable", "Server is temporarily busy.", null, cts.Token)
                    .ConfigureAwait(false);
                await GracefulCloseAfterRejectAsync(client, stream, BusyDrainTimeout, shutdownToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// 在读取请求正文之前拒绝请求：写回错误响应并限量排空正文，使客户端能读到响应而不是连接重置。
    /// </summary>
    /// <param name="client">客户端 TCP 连接。</param>
    /// <param name="stream">连接网络流。</param>
    /// <param name="statusLine">HTTP 状态行。</param>
    /// <param name="message">可读错误描述。</param>
    /// <param name="shutdownToken">服务停机令牌。</param>
    /// <returns>连接可以关闭时完成的异步任务。</returns>
    private static async Task RejectBeforeBodyAsync(
        TcpClient client,
        NetworkStream stream,
        string statusLine,
        string message,
        CancellationToken shutdownToken)
    {
        await WriteJsonErrorWithGraceAsync(stream, statusLine, message, null, shutdownToken).ConfigureAwait(false);
        await GracefulCloseAfterRejectAsync(client, stream, RejectDrainTimeout, shutdownToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 在提前拒绝连接并写回错误响应后先发送半关闭 <c>FIN</c> 并限时限量排空未读请求字节，
    /// 防止系统因接收缓冲区仍有未读数据而发出 <c>TCP RST</c> 冲毁客户端尚未读完的响应。
    /// </summary>
    /// <param name="client">客户端 TCP 连接。</param>
    /// <param name="stream">连接网络流。</param>
    /// <param name="timeout">排空时限；客户端读完响应并关闭连接后会提前结束。</param>
    /// <param name="shutdownToken">服务停机令牌。</param>
    /// <returns>半关闭与排空完成后的异步任务。</returns>
    private static async Task GracefulCloseAfterRejectAsync(
        TcpClient client,
        NetworkStream stream,
        TimeSpan timeout,
        CancellationToken shutdownToken)
    {
        try
        {
            client.Client.Shutdown(SocketShutdown.Send);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            return;
        }

        using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        drainCts.CancelAfter(timeout);
        var discard = new byte[16 * 1024];
        var drained = 0;
        try
        {
            while (drained < MaxRejectDrainBytes)
            {
                var read = await stream.ReadAsync(discard, drainCts.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                drained += read;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// 执行受并发信号量与停机收尾追踪的单条客户端 HTTP 请求。
    /// </summary>
    /// <param name="client">客户端套接字。</param>
    /// <param name="expectedPort">当前监听端口。</param>
    /// <param name="expectedTokenBytes">当前令牌字节数组。</param>
    /// <param name="shutdownToken">停止取消令牌。</param>
    /// <returns>处理任务。</returns>
    private async Task RunTrackedClientAsync(
        TcpClient client,
        int expectedPort,
        byte[] expectedTokenBytes,
        CancellationToken shutdownToken)
    {
        try
        {
            await HandleClientAsync(client, expectedPort, expectedTokenBytes, shutdownToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AutomationApiLog.RequestFailed(_logger, ex);
        }
        finally
        {
            try
            {
                _concurrencyGate.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>
    /// 解析并执行单条 HTTP/1.1 API 请求（执行 Host、Origin、Bearer 鉴权与请求体长度校验）。
    /// </summary>
    /// <param name="client">客户端连接。</param>
    /// <param name="expectedPort">当前监听端口。</param>
    /// <param name="expectedTokenBytes">期望 Bearer 令牌字节数组。</param>
    /// <param name="shutdownToken">停止取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleClientAsync(
        TcpClient client,
        int expectedPort,
        byte[] expectedTokenBytes,
        CancellationToken shutdownToken)
    {
        using (client)
        {
            using var handlerCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
            handlerCts.CancelAfter(_requestTimeout);
            var ct = handlerCts.Token;
            NetworkStream? stream = null;

            try
            {
                client.NoDelay = true;
                stream = client.GetStream();

                var head = await ReadHttpHeadAsync(stream, ct).ConfigureAwait(false);
                if (head.ErrorStatus is not null)
                {
                    if (head.ErrorStatus.Length > 0)
                    {
                        await RejectBeforeBodyAsync(client, stream, head.ErrorStatus, head.ErrorMessage ?? "Bad request.", shutdownToken)
                            .ConfigureAwait(false);
                    }

                    return;
                }

                // 1. 严格校验 Host 头，防御 DNS Rebinding（在读取请求体前即拦截）。
                if (!IsAllowedLoopbackHost(head.Host, expectedPort))
                {
                    await RejectBeforeBodyAsync(client, stream, "403 Forbidden", "Forbidden Host header.", shutdownToken)
                        .ConfigureAwait(false);
                    return;
                }

                // 2. 拒绝所有携带 Origin 头的浏览器跨源/同源网页脚本请求。
                if (head.HasOriginHeader)
                {
                    await RejectBeforeBodyAsync(client, stream, "403 Forbidden", "Browser Origin requests are not permitted.", shutdownToken)
                        .ConfigureAwait(false);
                    return;
                }

                // 3. 强制 Bearer Token 恒定时间鉴权（未授权绝不缓冲正文）。
                if (!VerifyBearerToken(head.Authorization, expectedTokenBytes))
                {
                    await RejectBeforeBodyAsync(client, stream, "401 Unauthorized", "Missing or invalid bearer token.", shutdownToken)
                        .ConfigureAwait(false);
                    return;
                }

                // 4. 校验长度并按需回应 Expect: 100-continue 后再读取定长请求正文。
                if (head.HasTransferEncoding)
                {
                    await RejectBeforeBodyAsync(client, stream, "411 Length Required", "Chunked transfer encoding is not supported; send Content-Length.", shutdownToken)
                        .ConfigureAwait(false);
                    return;
                }

                var maxBody = GetMaxBodyBytesForPath(head.Path);
                if (head.ContentLength < 0 || head.ContentLength > maxBody)
                {
                    await RejectBeforeBodyAsync(client, stream, "413 Content Too Large", $"Request body exceeds maximum size ({maxBody} bytes).", shutdownToken)
                        .ConfigureAwait(false);
                    return;
                }

                if (head.HasExpectContinue && head.ContentLength > 0)
                {
                    var contBytes = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    await stream.WriteAsync(contBytes, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                }

                var (bodyOk, body) = await ReadHttpBodyAsync(stream, head, ct).ConfigureAwait(false);
                if (!bodyOk)
                {
                    await WriteJsonErrorWithGraceAsync(stream, "400 Bad Request", "Unexpected EOF while reading request body.", null, shutdownToken)
                        .ConfigureAwait(false);
                    return;
                }

                var isAgentRoute = head.Path.StartsWith("/api/v1/agent/", StringComparison.Ordinal);
                var isWaitRoute = head.Path.StartsWith("/api/v1/sessions/", StringComparison.Ordinal) &&
                    head.Path.EndsWith("/wait", StringComparison.Ordinal);
                if (isAgentRoute || isWaitRoute || string.Equals(head.Path, "/api/v1/proxies/check-all", StringComparison.Ordinal))
                {
                    // 这几类请求该等多久取决于请求内容，由各自的处理器限时。
                    handlerCts.CancelAfter(Timeout.InfiniteTimeSpan);
                }

                if (isAgentRoute || isWaitRoute)
                {
                    // 调用方断开后没有人在等结果，立即停下，不再操作浏览器或消耗模型额度。
                    using var workCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    using var watchCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
                    var watchTask = CancelWhenClientLeavesAsync(stream, workCts, watchCts.Token);
                    try
                    {
                        await DispatchRouteAsync(stream, head, body, workCts.Token, shutdownToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        await watchCts.CancelAsync().ConfigureAwait(false);
                        await watchTask.ConfigureAwait(false);
                    }
                }
                else
                {
                    await DispatchRouteAsync(stream, head, body, ct, shutdownToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!shutdownToken.IsCancellationRequested)
            {
                if (stream is not null)
                {
                    try
                    {
                        await WriteJsonErrorWithGraceAsync(stream, "504 Gateway Timeout", "Request timed out.", null, shutdownToken)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
                    {
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
            finally
            {
                stream?.Dispose();
            }
        }
    }

    /// <summary>
    /// 按 REST 路径与方法分发至具体业务处理器，区分服务端关闭与请求超时并确保超时后仍可完整写回 <c>504 Gateway Timeout</c>。
    /// </summary>
    /// <param name="stream">响应写入流。</param>
    /// <param name="head">已解析的 HTTP 请求头结构（含可选能力令牌与连接防转交随机数）。</param>
    /// <param name="body">UTF-8 请求体文本。</param>
    /// <param name="ct">单次请求处理取消令牌。</param>
    /// <param name="shutdownToken">服务端停机取消令牌。</param>
    /// <returns>路由处理任务。</returns>
    private async Task DispatchRouteAsync(
        NetworkStream stream,
        ParsedHttpHead head,
        string body,
        CancellationToken ct,
        CancellationToken shutdownToken)
    {
        var method = head.Method;
        var path = head.Path;
        try
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 3 ||
                !string.Equals(segments[0], "api", StringComparison.Ordinal) ||
                !string.Equals(segments[1], "v1", StringComparison.Ordinal))
            {
                await WriteJsonErrorWithGraceAsync(stream, "404 Not Found", "Unknown API endpoint.", null, shutdownToken).ConfigureAwait(false);
                return;
            }

            var resource = segments[2];

            // /api/v1/health
            if (resource == "health" && segments.Length == 3)
            {
                if (!IsMethod(method, "GET"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                await HandleHealthAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            // /api/v1/profiles
            if (resource == "profiles")
            {
                await HandleProfilesRoutesAsync(stream, method, segments, body, ct).ConfigureAwait(false);
                return;
            }

            // /api/v1/proxies
            if (resource == "proxies")
            {
                await HandleProxiesRoutesAsync(stream, method, segments, body, ct).ConfigureAwait(false);
                return;
            }

            // /api/v1/sessions
            if (resource == "sessions")
            {
                await HandleSessionsRoutesAsync(stream, head, segments, body, ct).ConfigureAwait(false);
                return;
            }

            // /api/v1/templates
            if (resource == "templates")
            {
                await HandleTemplatesRoutesAsync(stream, method, segments, body, ct).ConfigureAwait(false);
                return;
            }

            // /api/v1/hardware-corpus
            if (resource == "hardware-corpus" && segments.Length == 3)
            {
                if (!IsMethod(method, "GET"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.HardwareCorpusResponse(
                        FingerprintPersonaGenerator.GpuPresets,
                        HardwareProfileCorpus.Archetypes),
                    AutomationApiJsonContext.Default.HardwareCorpusResponse,
                    ct).ConfigureAwait(false);
                return;
            }

            // /api/v1/capabilities
            if (resource == "capabilities")
            {
                await HandleCapabilitiesRoutesAsync(stream, head, segments, body, ct).ConfigureAwait(false);
                return;
            }

            // /api/v1/agent
            if (resource == "agent")
            {
                try
                {
                    await HandleAgentRoutesAsync(stream, head, segments, body, ct).ConfigureAwait(false);
                }
                catch (HttpRequestException ex)
                {
                    // 这些路由只通过 HTTP 访问模型服务，浏览器走 WebSocket，不能提示成浏览器调试接口出错。
                    await WriteJsonErrorWithGraceAsync(stream, "502 Bad Gateway", $"AI model provider request failed: {ex.Message}", null, shutdownToken)
                        .ConfigureAwait(false);
                }

                return;
            }

            // /api/v1/sync
            if (resource == "sync")
            {
                await HandleSyncRoutesAsync(stream, head, segments, body, ct).ConfigureAwait(false);
                return;
            }

            await WriteJsonErrorWithGraceAsync(stream, "404 Not Found", "Unknown API endpoint.", null, shutdownToken).ConfigureAwait(false);
        }
        catch (CdpCommandException ex)
        {
            await WriteJsonErrorWithGraceAsync(stream, "502 Bad Gateway", ex.Message, null, shutdownToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!shutdownToken.IsCancellationRequested)
        {
            await WriteJsonErrorWithGraceAsync(stream, "504 Gateway Timeout", "Request timed out waiting for local operation or CDP.", null, shutdownToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            await WriteJsonErrorWithGraceAsync(stream, "504 Gateway Timeout", ex.Message, null, shutdownToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            await WriteJsonErrorWithGraceAsync(stream, "502 Bad Gateway", $"Local CDP HTTP error: {ex.Message}", null, shutdownToken).ConfigureAwait(false);
        }
        catch (WebSocketException ex)
        {
            await WriteJsonErrorWithGraceAsync(stream, "502 Bad Gateway", $"Local CDP WebSocket error: {ex.Message}", null, shutdownToken).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            await WriteJsonErrorWithGraceAsync(stream, "400 Bad Request", ex.Message, null, shutdownToken).ConfigureAwait(false);
        }
        catch (KeyNotFoundException ex)
        {
            await WriteJsonErrorWithGraceAsync(stream, "404 Not Found", ex.Message, null, shutdownToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            await WriteJsonErrorWithGraceAsync(stream, "400 Bad Request", $"Invalid JSON request body: {ex.Message}", null, shutdownToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            await WriteJsonErrorWithGraceAsync(stream, "409 Conflict", ex.Message, null, shutdownToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException or SocketException or IOException { InnerException: SocketException }))
        {
            // 排除的几种异常表示连接已断开或正在停机，此时没有人能收到答复；其余异常的细节只写日志。
            AutomationApiLog.RequestFailed(_logger, ex);
            await WriteJsonErrorWithGraceAsync(
                stream,
                "500 Internal Server Error",
                "The automation API could not complete the request; see the application log for details.",
                null,
                shutdownToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 处理 <c>GET /api/v1/health</c> 健康与内核状态查询。
    /// </summary>
    /// <param name="stream">输出流。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleHealthAsync(NetworkStream stream, CancellationToken ct)
    {
        var settings = await _settingsStore.LoadAsync(ct).ConfigureAwait(false);
        var kernel = _kernelLocator.Locate(settings.KernelPath);
        var activeCount = _launcher.GetRunningSessions().Count;
        string mode;
        string hostNonce;
        string ownerId;
        lock (_gate)
        {
            mode = _mode;
            hostNonce = _hostInstanceNonce;
            ownerId = _ownerId;
        }

        var response = new AutomationApiModels.HealthResponse(
            Ok: true,
            Version: ProductVersion.Current,
            ProcessId: Environment.ProcessId,
            Mode: mode,
            DataDirectory: _paths.DataDirectory,
            KernelReady: kernel is not null,
            KernelVersion: kernel?.Version,
            KernelPath: kernel?.ExecutablePath,
            ActiveSessions: activeCount,
            HostInstanceNonce: string.IsNullOrEmpty(hostNonce) ? null : hostNonce,
            OwnerId: string.IsNullOrEmpty(ownerId) ? null : ownerId);

        await WriteJsonResponseAsync(stream, "200 OK", response, AutomationApiJsonContext.Default.HealthResponse, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 以当前内核版本为环境生成指纹，并按内核规则校验。
    /// </summary>
    /// <param name="profile">待保存的环境。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>校验通过返回 <see langword="null"/>，否则返回错误说明。</returns>
    private async Task<string?> FindFingerprintErrorAsync(BrowserProfile profile, CancellationToken ct)
    {
        var settings = await _settingsStore.LoadAsync(ct).ConfigureAwait(false);

        // 尚未安装内核时传空版本，由生成器使用它自己的默认版本。
        var kernelVersion = _kernelLocator.Locate(settings.KernelPath)?.Version ?? string.Empty;
        var kernelJson = FingerprintPersonaGenerator.ToKernelJson(FingerprintPersonaGenerator.Generate(profile, kernelVersion));
        return FingerprintPersonaGenerator.ValidateKernelJson(kernelJson, out var error)
            ? null
            : error ?? "Custom fingerprint failed kernel validation.";
    }

    /// <summary>
    /// 分发 <c>/api/v1/profiles</c> 下的列表、创建、删除、启动与停止路由。
    /// </summary>
    /// <param name="stream">输出流。</param>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="segments">路径段数组。</param>
    /// <param name="body">请求正文。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleProfilesRoutesAsync(
        NetworkStream stream,
        string method,
        string[] segments,
        string body,
        CancellationToken ct)
    {
        // /api/v1/profiles
        if (segments.Length == 3)
        {
            if (IsMethod(method, "GET"))
            {
                var profiles = await _profiles.ListAsync(ct).ConfigureAwait(false);
                var running = _launcher.GetRunningSessions();
                var items = profiles.Select(p =>
                {
                    var isRunning = running.TryGetValue(p.Id, out var session);
                    return new AutomationApiModels.ProfileItemResponse(p, isRunning, session);
                }).ToList();

                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.ProfilesListResponse(items),
                    AutomationApiJsonContext.Default.ProfilesListResponse,
                    ct).ConfigureAwait(false);
                return;
            }

            if (IsMethod(method, "POST"))
            {
                var req = DeserializeBody(body, AutomationApiJsonContext.Default.CreateProfileRequest);
                if (req is null || string.IsNullOrWhiteSpace(req.Name))
                {
                    await WriteJsonErrorAsync(stream, "400 Bad Request", "Profile 'name' is required.", null, ct)
                        .ConfigureAwait(false);
                    return;
                }

                var draft = new ProfileDraft(
                    req.Name,
                    req.GroupName,
                    req.ProxyId,
                    req.Notes,
                    req.FingerprintOverrides,
                    req.StartupUrls,
                    req.Bookmarks,
                    req.ExtensionPaths).NormalizeAndValidate();

                if (draft.FingerprintOverrides is { IsEmpty: false })
                {
                    var now = DateTimeOffset.UtcNow;
                    var previewProfile = new BrowserProfile(
                        Guid.NewGuid(),
                        draft.Name,
                        draft.GroupName,
                        draft.ProxyId,
                        draft.Notes,
                        now,
                        now,
                        draft.FingerprintOverrides,
                        draft.StartupUrls,
                        draft.Bookmarks,
                        draft.ExtensionPaths);
                    if (await FindFingerprintErrorAsync(previewProfile, ct).ConfigureAwait(false) is { } validationError)
                    {
                        await WriteJsonErrorAsync(stream, "400 Bad Request", validationError, null, ct).ConfigureAwait(false);
                        return;
                    }
                }

                // 代理外键存在性由 SqliteProfileRepository 在同一写事务内原子校验并映射为 ProxyReferenceNotFoundException（400）。
                var created = await _profiles.CreateAsync(draft, ct).ConfigureAwait(false);

                await WriteJsonResponseAsync(
                    stream,
                    "201 Created",
                    created,
                    AutomationApiJsonContext.Default.BrowserProfile,
                    ct).ConfigureAwait(false);
                return;
            }

            await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
            return;
        }

        // POST /api/v1/profiles/bulk-proxy or /api/v1/profiles/bulk-group
        if (segments.Length == 4 && segments[3] == "bulk-proxy")
        {
            if (!IsMethod(method, "POST"))
            {
                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            var req = DeserializeBody(body, AutomationApiJsonContext.Default.BulkAssignProxyRequest);
            if (req?.ProfileIds is not { Count: > 0 })
            {
                await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'profileIds' must contain at least one profile ID.", null, ct)
                    .ConfigureAwait(false);
                return;
            }

            using var bulkGuard = await _operationGate.AcquireManyAsync(req.ProfileIds, ct).ConfigureAwait(false);
            var updatedCount = await _profiles.BulkUpdateProxyAsync(req.ProfileIds, req.ProxyId, ct).ConfigureAwait(false);
            await WriteJsonResponseAsync(
                stream,
                "200 OK",
                new AutomationApiModels.BulkUpdateResponse(updatedCount),
                AutomationApiJsonContext.Default.BulkUpdateResponse,
                ct).ConfigureAwait(false);
            return;
        }

        if (segments.Length == 4 && segments[3] == "bulk-group")
        {
            if (!IsMethod(method, "POST"))
            {
                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            var req = DeserializeBody(body, AutomationApiJsonContext.Default.BulkAssignGroupRequest);
            if (req?.ProfileIds is not { Count: > 0 })
            {
                await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'profileIds' must contain at least one profile ID.", null, ct)
                    .ConfigureAwait(false);
                return;
            }

            using var bulkGuard = await _operationGate.AcquireManyAsync(req.ProfileIds, ct).ConfigureAwait(false);
            var updatedCount = await _profiles.BulkUpdateGroupAsync(req.ProfileIds, req.GroupName, ct).ConfigureAwait(false);
            await WriteJsonResponseAsync(
                stream,
                "200 OK",
                new AutomationApiModels.BulkUpdateResponse(updatedCount),
                AutomationApiJsonContext.Default.BulkUpdateResponse,
                ct).ConfigureAwait(false);
            return;
        }

        if (segments.Length == 4 && segments[3] == "bulk-extensions")
        {
            if (!IsMethod(method, "POST"))
            {
                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            var req = DeserializeBody(body, AutomationApiJsonContext.Default.BulkAssignExtensionsRequest);
            if (req?.ProfileIds is not { Count: > 0 })
            {
                await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'profileIds' must contain at least one profile ID.", null, ct)
                    .ConfigureAwait(false);
                return;
            }

            var normalizedExtensions = ProfileExtensionValidator.NormalizeExtensionPaths(req.ExtensionPaths);
            using var bulkGuard = await _operationGate.AcquireManyAsync(req.ProfileIds, ct).ConfigureAwait(false);
            var updatedCount = await _profiles.BulkUpdateExtensionsAsync(req.ProfileIds, normalizedExtensions, ct).ConfigureAwait(false);
            await WriteJsonResponseAsync(
                stream,
                "200 OK",
                new AutomationApiModels.BulkUpdateResponse(updatedCount),
                AutomationApiJsonContext.Default.BulkUpdateResponse,
                ct).ConfigureAwait(false);
            return;
        }

        if (!Guid.TryParse(segments[3], out var profileId))
        {
            await WriteJsonErrorAsync(stream, "400 Bad Request", "Invalid profile ID format.", null, ct).ConfigureAwait(false);
            return;
        }

        // GET / PUT / DELETE /api/v1/profiles/{id}
        if (segments.Length == 4)
        {
            if (IsMethod(method, "GET"))
            {
                var found = await _profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
                if (found is null)
                {
                    await WriteJsonErrorAsync(stream, "404 Not Found", "Profile not found.", null, ct).ConfigureAwait(false);
                    return;
                }

                var running = _launcher.GetRunningSessions();
                var hasSession = running.TryGetValue(found.Id, out var activeSession);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.ProfileItemResponse(found, hasSession, activeSession),
                    AutomationApiJsonContext.Default.ProfileItemResponse,
                    ct).ConfigureAwait(false);
                return;
            }

            if (IsMethod(method, "PUT"))
            {
                var req = DeserializeBody(body, AutomationApiJsonContext.Default.CreateProfileRequest);
                if (req is null || string.IsNullOrWhiteSpace(req.Name))
                {
                    await WriteJsonErrorAsync(stream, "400 Bad Request", "Profile 'name' is required.", null, ct)
                        .ConfigureAwait(false);
                    return;
                }

                var draft = new ProfileDraft(
                    req.Name,
                    req.GroupName,
                    req.ProxyId,
                    req.Notes,
                    req.FingerprintOverrides,
                    req.StartupUrls,
                    req.Bookmarks,
                    req.ExtensionPaths).NormalizeAndValidate();

                using var putGuard = await _operationGate.AcquireAsync(profileId, ct).ConfigureAwait(false);
                try
                {
                    var existing = await _profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
                    if (existing is null)
                    {
                        await WriteJsonErrorAsync(stream, "404 Not Found", "Profile not found.", null, ct).ConfigureAwait(false);
                        return;
                    }

                    var candidate = existing with
                    {
                        Name = draft.Name,
                        GroupName = draft.GroupName,
                        ProxyId = draft.ProxyId,
                        Notes = draft.Notes,
                        FingerprintOverrides = draft.FingerprintOverrides,
                    };
                    if (await FindFingerprintErrorAsync(candidate, ct).ConfigureAwait(false) is { } validationError)
                    {
                        await WriteJsonErrorAsync(stream, "400 Bad Request", validationError, null, ct).ConfigureAwait(false);
                        return;
                    }

                    // 乐观并发令牌与代理外键均在 SqliteProfileRepository 单写事务内原子校验（冲突->409，缺失代理->400，已删除->404）。
                    var updated = await _profiles.UpdateAsync(profileId, draft, req.ExpectedUpdatedAt, ct).ConfigureAwait(false);
                    await WriteJsonResponseAsync(
                        stream,
                        "200 OK",
                        updated,
                        AutomationApiJsonContext.Default.BrowserProfile,
                        ct).ConfigureAwait(false);
                    return;
                }
                catch (KeyNotFoundException)
                {
                    await WriteJsonErrorAsync(stream, "404 Not Found", "Profile not found.", null, ct).ConfigureAwait(false);
                    return;
                }
            }

            if (!IsMethod(method, "DELETE"))
            {
                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            using var deleteGuard = _operationGate.TryAcquire(profileId);
            if (deleteGuard is null)
            {
                await WriteJsonErrorAsync(stream, "409 Conflict", "Profile operation is currently in progress.", null, ct)
                    .ConfigureAwait(false);
                return;
            }

            if (_launcher.IsRunning(profileId) || _launcher.IsLaunching(profileId))
            {
                await WriteJsonErrorAsync(stream, "409 Conflict", "Profile is currently running or launching. Stop it before deleting.", null, ct)
                    .ConfigureAwait(false);
                return;
            }

            using var lease = _leaseManager.TryAcquire(profileId);
            if (lease is null)
            {
                await WriteJsonErrorAsync(stream, "409 Conflict", "Profile is currently active or locked by another Isles Browser process.", null, ct)
                    .ConfigureAwait(false);
                return;
            }

            var deleted = await _profiles.DeleteAsync(profileId, ct).ConfigureAwait(false);
            if (!deleted)
            {
                await WriteJsonErrorAsync(stream, "404 Not Found", "Profile not found.", null, ct).ConfigureAwait(false);
                return;
            }

            string? diskError = null;
            try
            {
                _profileDataStore.DeleteProfileData(profileId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                diskError = ex.Message;
            }

            await WriteJsonResponseAsync(
                stream,
                "200 OK",
                new AutomationApiModels.DeleteProfileResponse(true, diskError),
                AutomationApiJsonContext.Default.DeleteProfileResponse,
                ct).ConfigureAwait(false);
            return;
        }

        // POST /api/v1/profiles/{id}/launch or /stop
        if (segments.Length == 5)
        {
            if (!IsMethod(method, "POST"))
            {
                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            var action = segments[4];
            if (action == "launch")
            {
                var req = string.IsNullOrWhiteSpace(body)
                    ? new AutomationApiModels.LaunchProfileRequest()
                    : DeserializeBody(body, AutomationApiJsonContext.Default.LaunchProfileRequest)
                        ?? new AutomationApiModels.LaunchProfileRequest();

                var allowedAgentDomains = req.AgentControlled
                    ? ParseAllowedDomains(req.AllowAnyPublic, req.AgentAllowedDomains)
                    : null;

                var options = new ProfileLaunchOptions(
                    InitialUrl: req.InitialUrl,
                    EnableRemoteDebugging: req.EnableCdp ?? true,
                    RemoteDebuggingPort: req.CdpPort,
                    Headless: req.Headless,
                    AdditionalStartupUrls: req.StartupUrls,
                    AdditionalExtensionPaths: req.ExtensionPaths,
                    AgentControlled: req.AgentControlled,
                    AgentAllowedDomains: allowedAgentDomains,
                    EnableAgentSidePanel: req.EnableAgentSidePanel);
                options.Validate();

                if (req.EnableAgentSidePanel && !TryPrepareSidePanel(out var sidePanelError))
                {
                    await WriteJsonErrorAsync(stream, "503 Service Unavailable", sidePanelError, null, ct).ConfigureAwait(false);
                    return;
                }

                using var launchGuard = await _operationGate.AcquireAsync(profileId, ct).ConfigureAwait(false);
                var profile = await _profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
                if (profile is null)
                {
                    await WriteJsonErrorAsync(stream, "404 Not Found", "Profile not found.", null, ct).ConfigureAwait(false);
                    return;
                }

                var settings = await _settingsStore.LoadAsync(ct).ConfigureAwait(false);
                var kernel = _kernelLocator.Locate(settings.KernelPath);
                if (kernel is null)
                {
                    await WriteJsonErrorAsync(stream, "503 Service Unavailable", "No valid Chromium kernel detected.", null, ct)
                        .ConfigureAwait(false);
                    return;
                }

                // 加载设置后再复核一次记录，避免与跨进程删除交错；底层 ProfileSessionManager 拿锁后亦会再次原子复核。
                profile = await _profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
                if (profile is null)
                {
                    await WriteJsonErrorAsync(stream, "404 Not Found", "Profile not found.", null, ct).ConfigureAwait(false);
                    return;
                }

                var result = await _launcher.LaunchAsync(profile, kernel, settings, options, ct).ConfigureAwait(false);
                if (!result.Succeeded || result.Session is null)
                {
                    var status = result.ExitCode == KernelSwitches.ConfigRejectedExitCode
                        ? "422 Unprocessable Entity"
                        : result.ErrorMessage?.Contains("not found", StringComparison.OrdinalIgnoreCase) == true
                            ? "404 Not Found"
                            : "409 Conflict";
                    await WriteJsonErrorAsync(
                        stream,
                        status,
                        result.ErrorMessage ?? "Failed to launch profile.",
                        result.ExitCode,
                        ct).ConfigureAwait(false);
                    return;
                }

                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    result.Session,
                    AutomationApiJsonContext.Default.ProfileSessionInfo,
                    ct).ConfigureAwait(false);
                return;
            }

            if (action == "clone")
            {
                var cloneReq = string.IsNullOrWhiteSpace(body)
                    ? new AutomationApiModels.CloneProfileRequest()
                    : DeserializeBody(body, AutomationApiJsonContext.Default.CloneProfileRequest)
                        ?? new AutomationApiModels.CloneProfileRequest();

                using var cloneGuard = await _operationGate.AcquireAsync(profileId, ct).ConfigureAwait(false);
                var source = await _profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
                if (source is null)
                {
                    await WriteJsonErrorAsync(stream, "404 Not Found", "Profile not found.", null, ct).ConfigureAwait(false);
                    return;
                }

                var clonedOverrides = RerollCloneSeeds(source.FingerprintOverrides);
                var clonedName = !string.IsNullOrWhiteSpace(cloneReq.Name)
                    ? cloneReq.Name.Trim()
                    : BuildDefaultCloneName(source.Name);

                var cloneDraft = new ProfileDraft(
                    clonedName,
                    source.GroupName,
                    cloneReq.IncludeProxy ? source.ProxyId : null,
                    source.Notes,
                    clonedOverrides,
                    source.StartupUrls,
                    source.Bookmarks,
                    source.ExtensionPaths).NormalizeAndValidate();
                var cloned = await _profiles.CreateAsync(cloneDraft, ct).ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "201 Created",
                    cloned,
                    AutomationApiJsonContext.Default.BrowserProfile,
                    ct).ConfigureAwait(false);
                return;
            }

            if (action == "stop")
            {
                var stopReq = string.IsNullOrWhiteSpace(body)
                    ? null
                    : DeserializeBody(body, AutomationApiJsonContext.Default.StopProfileRequest);
                var outcome = await _launcher.StopWithOutcomeAsync(profileId, stopReq?.ExpectedSessionId, ct).ConfigureAwait(false);
                var stopResp = outcome switch
                {
                    ProfileStopOutcome.Stopped => new AutomationApiModels.StopSessionResponse(true, "stopped"),
                    ProfileStopOutcome.NotRunning => new AutomationApiModels.StopSessionResponse(false, "not_running"),
                    ProfileStopOutcome.SessionMismatch => new AutomationApiModels.StopSessionResponse(
                        false,
                        "session_mismatch",
                        "Active session ID did not match expectedSessionId."),
                    _ => new AutomationApiModels.StopSessionResponse(
                        false,
                        "failed",
                        "Failed to terminate the running browser profile."),
                };
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    stopResp,
                    AutomationApiJsonContext.Default.StopSessionResponse,
                    ct).ConfigureAwait(false);
                return;
            }
        }

        await WriteJsonErrorAsync(stream, "404 Not Found", "Unknown profiles endpoint.", null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 分发 <c>/api/v1/proxies</c> 下的列表与批量导入路由。
    /// </summary>
    /// <param name="stream">输出流。</param>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="segments">路径段数组。</param>
    /// <param name="body">请求正文。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleProxiesRoutesAsync(
        NetworkStream stream,
        string method,
        string[] segments,
        string body,
        CancellationToken ct)
    {
        if (segments.Length == 3)
        {
            if (!IsMethod(method, "GET"))
            {
                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            var proxies = await _proxies.ListAsync(ct).ConfigureAwait(false);
            await WriteJsonResponseAsync(
                stream,
                "200 OK",
                new AutomationApiModels.ProxiesListResponse(proxies),
                AutomationApiJsonContext.Default.ProxiesListResponse,
                ct).ConfigureAwait(false);
            return;
        }

        if (segments.Length == 4 && segments[3] == "import")
        {
            if (!IsMethod(method, "POST"))
            {
                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            var req = DeserializeBody(body, AutomationApiJsonContext.Default.BatchImportProxiesRequest);
            var outcome = await _transferService.ImportProxiesFromTextAsync(req?.Lines ?? string.Empty, ct).ConfigureAwait(false);
            await WriteJsonResponseAsync(
                stream,
                "200 OK",
                new AutomationApiModels.BatchImportProxiesResponse(outcome.ImportedCount, outcome.Errors.Count),
                AutomationApiJsonContext.Default.BatchImportProxiesResponse,
                ct).ConfigureAwait(false);
            return;
        }

        if (segments.Length == 4 && segments[3] == "check-all")
        {
            if (!IsMethod(method, "POST"))
            {
                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            if (_proxyHealthChecker is null)
            {
                await WriteJsonErrorAsync(stream, "503 Service Unavailable", "Proxy health checker service is not configured.", null, ct)
                    .ConfigureAwait(false);
                return;
            }

            var req = string.IsNullOrWhiteSpace(body)
                ? new AutomationApiModels.BatchCheckProxiesRequest()
                : DeserializeBody(body, AutomationApiJsonContext.Default.BatchCheckProxiesRequest)
                    ?? new AutomationApiModels.BatchCheckProxiesRequest();

            using var checkCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            checkCts.CancelAfter(_requestTimeout);
            var settings = await _settingsStore.LoadAsync(checkCts.Token).ConfigureAwait(false);
            var lookupUrl = req.LookupUrl ?? settings.IpLookupUrl;
            IReadOnlyList<Guid> targetIds = req.ProxyIds is { Count: > 0 }
                ? req.ProxyIds
                : (await _proxies.ListAsync(checkCts.Token).ConfigureAwait(false)).Select(p => p.Id).ToList();

            checkCts.CancelAfter(AutomationApiTimeLimits.ForProxyChecks(_requestTimeout, targetIds.Count, req.MaxConcurrency));
            var results = await _proxyHealthChecker.CheckManyAsync(targetIds, lookupUrl, req.MaxConcurrency, checkCts.Token)
                .ConfigureAwait(false);
            await WriteJsonResponseAsync(
                stream,
                "200 OK",
                new AutomationApiModels.BatchCheckProxiesResponse(results),
                AutomationApiJsonContext.Default.BatchCheckProxiesResponse,
                ct).ConfigureAwait(false);
            return;
        }

        if (segments.Length == 5 && segments[4] == "check" && Guid.TryParse(segments[3], out var checkProxyId))
        {
            if (!IsMethod(method, "POST"))
            {
                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            if (_proxyHealthChecker is null)
            {
                await WriteJsonErrorAsync(stream, "503 Service Unavailable", "Proxy health checker service is not configured.", null, ct)
                    .ConfigureAwait(false);
                return;
            }

            var req = string.IsNullOrWhiteSpace(body)
                ? new AutomationApiModels.CheckProxyRequest()
                : DeserializeBody(body, AutomationApiJsonContext.Default.CheckProxyRequest)
                    ?? new AutomationApiModels.CheckProxyRequest();
            var settings = await _settingsStore.LoadAsync(ct).ConfigureAwait(false);
            var lookupUrl = req.LookupUrl ?? settings.IpLookupUrl;
            var result = await _proxyHealthChecker.CheckAsync(checkProxyId, lookupUrl, ct).ConfigureAwait(false);
            await WriteJsonResponseAsync(
                stream,
                "200 OK",
                result,
                AutomationApiJsonContext.Default.ProxyHealthCheckResult,
                ct).ConfigureAwait(false);
            return;
        }

        await WriteJsonErrorAsync(stream, "404 Not Found", "Unknown proxies endpoint.", null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 分发 <c>/api/v1/sessions</c> 下的会话查询、全量停机与 CDP 交互（Cookie、导航、观测、JS 求值、截图、透传）路由。
    /// </summary>
    /// <param name="stream">输出流。</param>
    /// <param name="head">已解析的 HTTP 请求头结构。</param>
    /// <param name="segments">路径段数组。</param>
    /// <param name="body">请求正文。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleSessionsRoutesAsync(
        NetworkStream stream,
        ParsedHttpHead head,
        string[] segments,
        string body,
        CancellationToken ct)
    {
        var method = head.Method;
        // GET /api/v1/sessions
        if (segments.Length == 3)
        {
            if (!IsMethod(method, "GET"))
            {
                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            var sessions = _launcher.GetRunningSessions().Values.ToList();
            await WriteJsonResponseAsync(
                stream,
                "200 OK",
                new AutomationApiModels.SessionsListResponse(sessions),
                AutomationApiJsonContext.Default.SessionsListResponse,
                ct).ConfigureAwait(false);
            return;
        }

        // POST /api/v1/sessions/stop-all
        if (segments.Length == 4 && segments[3] == "stop-all")
        {
            if (!IsMethod(method, "POST"))
            {
                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            var allStopped = await _launcher.StopAllAsync(ct).ConfigureAwait(false);
            await WriteJsonResponseAsync(
                stream,
                "200 OK",
                new AutomationApiModels.StopSessionResponse(allStopped),
                AutomationApiJsonContext.Default.StopSessionResponse,
                ct).ConfigureAwait(false);
            return;
        }

        // POST /api/v1/sessions/arrange
        if (segments.Length == 4 && segments[3] == "arrange")
        {
            if (!IsMethod(method, "POST"))
            {
                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            var req = string.IsNullOrWhiteSpace(body)
                ? new AutomationApiModels.ArrangeWindowsRequest()
                : DeserializeBody(body, AutomationApiJsonContext.Default.ArrangeWindowsRequest)
                    ?? new AutomationApiModels.ArrangeWindowsRequest();
            var mode = ParseWindowLayoutMode(req.Mode);
            var arrangeResult = _windowLayout.ArrangeRunningWindows(mode, req.Columns, req.ProfileIds);
            await WriteJsonResponseAsync(
                stream,
                "200 OK",
                arrangeResult,
                AutomationApiJsonContext.Default.WindowArrangeResult,
                ct).ConfigureAwait(false);
            return;
        }

        if (segments.Length != 5 || !Guid.TryParse(segments[3], out var profileId))
        {
            await WriteJsonErrorAsync(stream, "404 Not Found", "Unknown sessions endpoint.", null, ct).ConfigureAwait(false);
            return;
        }

        var running = _launcher.GetRunningSessions();
        if (!running.TryGetValue(profileId, out var session))
        {
            await WriteJsonErrorAsync(stream, "404 Not Found", "Profile session is not running.", null, ct).ConfigureAwait(false);
            return;
        }

        if (session.CdpPort is not int cdpPort || string.IsNullOrWhiteSpace(session.CdpWebSocketUrl))
        {
            await WriteJsonErrorAsync(stream, "409 Conflict", "Running profile session does not have local CDP enabled.", null, ct)
                .ConfigureAwait(false);
            return;
        }

        var action = segments[4];
        switch (action)
        {
            case "targets":
                if (!IsMethod(method, "GET"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                {
                    var (ok, targets) = await ExecuteManagedSessionToolAsync(
                        stream,
                        head,
                        session,
                        "list_tabs",
                        "{}",
                        targetId: null,
                        navigationUrl: null,
                        isTier3: false,
                        async innerCt =>
                        {
                            var list = await CdpClient.ListTargetsAsync(cdpPort, innerCt).ConfigureAwait(false);
                            return (list, $"listed {list.Count} targets");
                        },
                        ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        return;
                    }

                    await WriteJsonResponseAsync(
                        stream,
                        "200 OK",
                        new AutomationApiModels.TargetsListResponse(targets!),
                        AutomationApiJsonContext.Default.TargetsListResponse,
                        ct).ConfigureAwait(false);
                    return;
                }

            case "cookies":
                if (IsMethod(method, "GET"))
                {
                    if (!await TryAuthorizeTier3EntryAsync(stream, head, session, "cookies_export", ct).ConfigureAwait(false))
                    {
                        return;
                    }

                    var (ok, cookies) = await ExecuteManagedSessionToolAsync(
                        stream,
                        head,
                        session,
                        "cookies_export",
                        "{}",
                        targetId: null,
                        navigationUrl: null,
                        isTier3: true,
                        async innerCt =>
                        {
                            var exported = await CdpClient.ExportCookiesAsync(session.CdpWebSocketUrl, innerCt).ConfigureAwait(false);
                            return (exported, $"exported {exported.Count} cookies");
                        },
                        ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        return;
                    }

                    var envelope = new CookieExportEnvelope
                    {
                        ProfileId = profileId,
                        ExportedAtUtc = DateTimeOffset.UtcNow,
                        Cookies = cookies!,
                    };
                    await WriteJsonResponseAsync(
                        stream,
                        "200 OK",
                        envelope,
                        AutomationApiJsonContext.Default.CookieExportEnvelope,
                        ct).ConfigureAwait(false);
                    return;
                }

                if (IsMethod(method, "POST"))
                {
                    if (!await TryAuthorizeTier3EntryAsync(stream, head, session, "cookies_import", ct).ConfigureAwait(false))
                    {
                        return;
                    }

                    var parsed = BrowserCookieParser.Parse(body);
                    if (parsed.Cookies.Count == 0 && parsed.Errors.Count > 0)
                    {
                        await WriteJsonErrorAsync(stream, "400 Bad Request", parsed.Errors[0].Message, null, ct)
                            .ConfigureAwait(false);
                        return;
                    }

                    var (ok, imported) = await ExecuteManagedSessionToolAsync(
                        stream,
                        head,
                        session,
                        "cookies_import",
                        $"{{\"count\":{parsed.Cookies.Count.ToString(CultureInfo.InvariantCulture)}}}",
                        targetId: null,
                        navigationUrl: null,
                        isTier3: true,
                        async innerCt =>
                        {
                            var count = await CdpClient.ImportCookiesAsync(session.CdpWebSocketUrl, parsed.Cookies, innerCt)
                                .ConfigureAwait(false);
                            return (count, $"imported {count} cookies");
                        },
                        ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        return;
                    }

                    await WriteJsonResponseAsync(
                        stream,
                        "200 OK",
                        new AutomationApiModels.CookieImportResponse(imported, parsed.Errors.Count, parsed.Errors),
                        AutomationApiJsonContext.Default.CookieImportResponse,
                        ct).ConfigureAwait(false);
                    return;
                }

                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;

            case "navigate":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                {
                    var navReq = DeserializeBody(body, AutomationApiJsonContext.Default.NavigateRequest);
                    if (navReq is null || string.IsNullOrWhiteSpace(navReq.Url))
                    {
                        await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'url' is required.", null, ct).ConfigureAwait(false);
                        return;
                    }

                    var (ok, navRes) = await ExecuteManagedSessionToolAsync(
                        stream,
                        head,
                        session,
                        "navigate",
                        body,
                        targetId: navReq.TargetId,
                        navigationUrl: navReq.Url,
                        isTier3: false,
                        async innerCt =>
                        {
                            var (navTargetId, frameId, navErr) = await CdpClient.NavigateAsync(cdpPort, navReq.Url, navReq.TargetId, innerCt)
                                .ConfigureAwait(false);
                            return (new AutomationApiModels.NavigateResponse(navTargetId, frameId, navErr), $"navigated target={navTargetId}");
                        },
                        ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        return;
                    }

                    await WriteJsonResponseAsync(
                        stream,
                        "200 OK",
                        navRes!,
                        AutomationApiJsonContext.Default.NavigateResponse,
                        ct).ConfigureAwait(false);
                    return;
                }

            case "observe":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                {
                    var obsReq = string.IsNullOrWhiteSpace(body)
                        ? new AutomationApiModels.ObserveRequest()
                        : DeserializeBody(body, AutomationApiJsonContext.Default.ObserveRequest)
                            ?? new AutomationApiModels.ObserveRequest();

                    var (ok, obs) = await ExecuteManagedSessionToolAsync(
                        stream,
                        head,
                        session,
                        "observe_page",
                        string.IsNullOrWhiteSpace(body) ? "{}" : body,
                        targetId: obsReq.TargetId,
                        navigationUrl: null,
                        isTier3: false,
                        async innerCt =>
                        {
                            var pageObs = await CdpClient.ObservePageAsync(cdpPort, obsReq.TargetId, obsReq.IncludeScreenshot, innerCt)
                                .ConfigureAwait(false);
                            return (pageObs, $"observed target={pageObs.TargetId}");
                        },
                        ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        return;
                    }

                    await WriteJsonResponseAsync(
                        stream,
                        "200 OK",
                        obs!,
                        AutomationApiJsonContext.Default.PageObservation,
                        ct).ConfigureAwait(false);
                    return;
                }

            case "eval":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                if (!await TryAuthorizeTier3EntryAsync(stream, head, session, "eval_js", ct).ConfigureAwait(false))
                {
                    return;
                }

                {
                    var evalReq = DeserializeBody(body, AutomationApiJsonContext.Default.EvalRequest);
                    if (evalReq is null || string.IsNullOrWhiteSpace(evalReq.Expression))
                    {
                        await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'expression' is required.", null, ct)
                            .ConfigureAwait(false);
                        return;
                    }

                    var (ok, evalRes) = await ExecuteManagedSessionToolAsync(
                        stream,
                        head,
                        session,
                        "eval_js",
                        "{}",
                        targetId: evalReq.TargetId,
                        navigationUrl: null,
                        isTier3: true,
                        async innerCt =>
                        {
                            var (evalTargetId, evalVal) = await CdpClient.EvaluateAsync(
                                cdpPort,
                                evalReq.Expression,
                                evalReq.TargetId,
                                evalReq.AwaitPromise,
                                innerCt).ConfigureAwait(false);
                            return (new AutomationApiModels.EvalResponse(evalTargetId, evalVal), $"evaluated target={evalTargetId}");
                        },
                        ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        return;
                    }

                    await WriteJsonResponseAsync(
                        stream,
                        "200 OK",
                        evalRes!,
                        AutomationApiJsonContext.Default.EvalResponse,
                        ct).ConfigureAwait(false);
                    return;
                }

            case "screenshot":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                {
                    var shotReq = string.IsNullOrWhiteSpace(body)
                        ? new AutomationApiModels.ScreenshotRequest()
                        : DeserializeBody(body, AutomationApiJsonContext.Default.ScreenshotRequest)
                            ?? new AutomationApiModels.ScreenshotRequest();

                    var (ok, shotRes) = await ExecuteManagedSessionToolAsync(
                        stream,
                        head,
                        session,
                        "capture_screenshot",
                        string.IsNullOrWhiteSpace(body) ? "{}" : body,
                        targetId: shotReq.TargetId,
                        navigationUrl: null,
                        isTier3: false,
                        async innerCt =>
                        {
                            var (shotTargetId, pngBase64) = await CdpClient.CaptureScreenshotAsync(
                                cdpPort,
                                shotReq.TargetId,
                                shotReq.FullPage,
                                innerCt).ConfigureAwait(false);
                            return (
                                new AutomationApiModels.ScreenshotResponse(shotTargetId, "png", pngBase64),
                                $"captured screenshot target={shotTargetId} bytes={pngBase64.Length.ToString(CultureInfo.InvariantCulture)}");
                        },
                        ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        return;
                    }

                    await WriteJsonResponseAsync(
                        stream,
                        "200 OK",
                        shotRes!,
                        AutomationApiJsonContext.Default.ScreenshotResponse,
                        ct).ConfigureAwait(false);
                    return;
                }

            case "click":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                {
                    var clickReq = DeserializeBody(body, AutomationApiJsonContext.Default.ClickRequest);
                    if (clickReq is null || string.IsNullOrWhiteSpace(clickReq.Selector))
                    {
                        await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'selector' is required.", null, ct).ConfigureAwait(false);
                        return;
                    }

                    var (ok, clickRes) = await ExecuteManagedSessionToolAsync(
                        stream,
                        head,
                        session,
                        "click",
                        body,
                        targetId: clickReq.TargetId,
                        navigationUrl: null,
                        isTier3: false,
                        async innerCt =>
                        {
                            var (clickTargetId, clickX, clickY) = await CdpClient.ClickAsync(cdpPort, clickReq.Selector, clickReq.TargetId, innerCt)
                                .ConfigureAwait(false);
                            return (new AutomationApiModels.ClickResponse(clickTargetId, clickX, clickY), $"clicked target={clickTargetId}");
                        },
                        ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        return;
                    }

                    await WriteJsonResponseAsync(
                        stream,
                        "200 OK",
                        clickRes!,
                        AutomationApiJsonContext.Default.ClickResponse,
                        ct).ConfigureAwait(false);
                    return;
                }

            case "type":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                {
                    var typeReq = DeserializeBody(body, AutomationApiJsonContext.Default.TypeTextRequest);
                    if (typeReq is null)
                    {
                        await WriteJsonErrorAsync(stream, "400 Bad Request", "Request body is required.", null, ct).ConfigureAwait(false);
                        return;
                    }

                    var (ok, typeTargetId) = await ExecuteManagedSessionToolAsync(
                        stream,
                        head,
                        session,
                        "type",
                        "{}",
                        targetId: typeReq.TargetId,
                        navigationUrl: null,
                        isTier3: false,
                        async innerCt =>
                        {
                            var tid = await CdpClient.TypeAsync(
                                cdpPort,
                                typeReq.Selector,
                                typeReq.Text,
                                typeReq.ClearFirst,
                                typeReq.PressEnter,
                                typeReq.TargetId,
                                innerCt).ConfigureAwait(false);
                            return (tid, $"typed target={tid}");
                        },
                        ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        return;
                    }

                    await WriteJsonResponseAsync(
                        stream,
                        "200 OK",
                        new AutomationApiModels.ActionTargetResponse(true, typeTargetId!),
                        AutomationApiJsonContext.Default.ActionTargetResponse,
                        ct).ConfigureAwait(false);
                    return;
                }

            case "wait":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                {
                    var waitReq = DeserializeBody(body, AutomationApiJsonContext.Default.WaitForSelectorRequest);
                    if (waitReq is null || string.IsNullOrWhiteSpace(waitReq.Selector))
                    {
                        await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'selector' is required.", null, ct).ConfigureAwait(false);
                        return;
                    }

                    using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    waitCts.CancelAfter(AutomationApiTimeLimits.ForSelectorWait(_requestTimeout, waitReq.TimeoutMs));
                    var (ok, waitRes) = await ExecuteManagedSessionToolAsync(
                        stream,
                        head,
                        session,
                        "wait_for",
                        body,
                        targetId: waitReq.TargetId,
                        navigationUrl: null,
                        isTier3: false,
                        async innerCt =>
                        {
                            var (found, waitTargetId, elapsedMs) = await CdpClient.WaitForSelectorAsync(
                                cdpPort,
                                waitReq.Selector,
                                waitReq.TimeoutMs,
                                waitReq.Visible,
                                waitReq.TargetId,
                                innerCt).ConfigureAwait(false);
                            return (new AutomationApiModels.WaitForSelectorResponse(found, waitTargetId, elapsedMs), $"wait_for found={found}");
                        },
                        waitCts.Token).ConfigureAwait(false);
                    if (!ok)
                    {
                        return;
                    }

                    await WriteJsonResponseAsync(
                        stream,
                        "200 OK",
                        waitRes!,
                        AutomationApiJsonContext.Default.WaitForSelectorResponse,
                        ct).ConfigureAwait(false);
                    return;
                }

            case "scroll":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                {
                    var scrollReq = string.IsNullOrWhiteSpace(body)
                        ? new AutomationApiModels.ScrollRequest()
                        : DeserializeBody(body, AutomationApiJsonContext.Default.ScrollRequest)
                            ?? new AutomationApiModels.ScrollRequest();

                    var (ok, scrollTargetId) = await ExecuteManagedSessionToolAsync(
                        stream,
                        head,
                        session,
                        "scroll",
                        string.IsNullOrWhiteSpace(body) ? "{}" : body,
                        targetId: scrollReq.TargetId,
                        navigationUrl: null,
                        isTier3: false,
                        async innerCt =>
                        {
                            var tid = await CdpClient.ScrollAsync(
                                cdpPort,
                                scrollReq.DeltaX,
                                scrollReq.DeltaY,
                                scrollReq.Selector,
                                scrollReq.TargetId,
                                innerCt).ConfigureAwait(false);
                            return (tid, $"scrolled target={tid}");
                        },
                        ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        return;
                    }

                    await WriteJsonResponseAsync(
                        stream,
                        "200 OK",
                        new AutomationApiModels.ActionTargetResponse(true, scrollTargetId!),
                        AutomationApiJsonContext.Default.ActionTargetResponse,
                        ct).ConfigureAwait(false);
                    return;
                }

            case "cdp":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                if (!await TryAuthorizeTier3EntryAsync(stream, head, session, "raw_cdp", ct).ConfigureAwait(false))
                {
                    return;
                }

                {
                    var cdpReq = DeserializeBody(body, AutomationApiJsonContext.Default.CdpCommandRequest);
                    if (cdpReq is null || string.IsNullOrWhiteSpace(cdpReq.Method))
                    {
                        await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'method' is required.", null, ct)
                            .ConfigureAwait(false);
                        return;
                    }

                    var (ok, cdpRes) = await ExecuteManagedSessionToolAsync(
                        stream,
                        head,
                        session,
                        "raw_cdp",
                        $"{{\"method\":\"{JsonEncodedText.Encode(cdpReq.Method)}\"}}",
                        targetId: cdpReq.TargetId,
                        navigationUrl: null,
                        isTier3: true,
                        async innerCt =>
                        {
                            string wsUrl;
                            if (!string.IsNullOrWhiteSpace(cdpReq.TargetId) ||
                                string.Equals(cdpReq.Scope, "page", StringComparison.OrdinalIgnoreCase))
                            {
                                var target = await CdpClient.ResolvePageTargetAsync(cdpPort, cdpReq.TargetId, innerCt).ConfigureAwait(false);
                                wsUrl = target.WebSocketDebuggerUrl!;
                            }
                            else
                            {
                                wsUrl = session.CdpWebSocketUrl;
                            }

                            var cdpResult = await CdpClient.SendCommandAsync(wsUrl, cdpReq.Method, cdpReq.Params, innerCt)
                                .ConfigureAwait(false);
                            return (new AutomationApiModels.CdpCommandResponse(cdpReq.Method, cdpResult), $"raw_cdp {cdpReq.Method}");
                        },
                        ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        return;
                    }

                    await WriteJsonResponseAsync(
                        stream,
                        "200 OK",
                        cdpRes!,
                        AutomationApiJsonContext.Default.CdpCommandResponse,
                        ct).ConfigureAwait(false);
                    return;
                }

            default:
                await WriteJsonErrorAsync(stream, "404 Not Found", "Unknown session action.", null, ct).ConfigureAwait(false);
                return;
        }
    }

    /// <summary>分发 <c>/api/v1/templates</c> 下的预设模板 CRUD 路由。</summary>
    /// <param name="stream">输出流。</param>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="segments">路径段数组。</param>
    /// <param name="body">请求正文。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleTemplatesRoutesAsync(
        NetworkStream stream,
        string method,
        string[] segments,
        string body,
        CancellationToken ct)
    {
        if (_templates is null)
        {
            await WriteJsonErrorAsync(stream, "503 Service Unavailable", "Profile template repository is not configured.", null, ct)
                .ConfigureAwait(false);
            return;
        }

        if (segments.Length == 3)
        {
            if (IsMethod(method, "GET"))
            {
                var list = await _templates.ListAsync(ct).ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.TemplatesListResponse(list),
                    AutomationApiJsonContext.Default.TemplatesListResponse,
                    ct).ConfigureAwait(false);
                return;
            }

            if (IsMethod(method, "POST"))
            {
                var req = DeserializeBody(body, AutomationApiJsonContext.Default.UpsertTemplateRequest);
                if (req is null || string.IsNullOrWhiteSpace(req.Name))
                {
                    await WriteJsonErrorAsync(stream, "400 Bad Request", "Template 'name' is required.", null, ct).ConfigureAwait(false);
                    return;
                }

                var draft = new ProfileTemplateDraft(
                    req.Name,
                    req.Description,
                    req.DefaultGroupName,
                    req.FingerprintOverrides,
                    req.StartupUrls,
                    req.Bookmarks,
                    req.ExtensionPaths).NormalizeAndValidate();
                var created = await _templates.CreateAsync(draft, ct).ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "201 Created",
                    created,
                    AutomationApiJsonContext.Default.ProfileTemplate,
                    ct).ConfigureAwait(false);
                return;
            }

            await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
            return;
        }

        if (segments.Length == 4 && Guid.TryParse(segments[3], out var templateId))
        {
            if (IsMethod(method, "PUT"))
            {
                var req = DeserializeBody(body, AutomationApiJsonContext.Default.UpsertTemplateRequest);
                if (req is null || string.IsNullOrWhiteSpace(req.Name))
                {
                    await WriteJsonErrorAsync(stream, "400 Bad Request", "Template 'name' is required.", null, ct).ConfigureAwait(false);
                    return;
                }

                var draft = new ProfileTemplateDraft(
                    req.Name,
                    req.Description,
                    req.DefaultGroupName,
                    req.FingerprintOverrides,
                    req.StartupUrls,
                    req.Bookmarks,
                    req.ExtensionPaths).NormalizeAndValidate();
                var updated = await _templates.UpdateAsync(templateId, draft, ct).ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    updated,
                    AutomationApiJsonContext.Default.ProfileTemplate,
                    ct).ConfigureAwait(false);
                return;
            }

            if (IsMethod(method, "DELETE"))
            {
                var deleted = await _templates.DeleteAsync(templateId, ct).ConfigureAwait(false);
                if (!deleted)
                {
                    await WriteJsonErrorAsync(stream, "404 Not Found", "Template not found.", null, ct).ConfigureAwait(false);
                    return;
                }

                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.DeleteTemplateResponse(true),
                    AutomationApiJsonContext.Default.DeleteTemplateResponse,
                    ct).ConfigureAwait(false);
                return;
            }

            await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
            return;
        }

        await WriteJsonErrorAsync(stream, "404 Not Found", "Unknown templates endpoint.", null, ct).ConfigureAwait(false);
    }

    /// <summary>分发 <c>/api/v1/sync</c> 下的受控 CDP 多窗口同步器路由。</summary>
    /// <param name="stream">输出流。</param>
    /// <param name="head">请求头。</param>
    /// <param name="segments">路径段数组。</param>
    /// <param name="body">请求正文。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleSyncRoutesAsync(
        NetworkStream stream,
        ParsedHttpHead head,
        string[] segments,
        string body,
        CancellationToken ct)
    {
        var method = head.Method;
        if (segments.Length == 3)
        {
            if (!IsMethod(method, "GET"))
            {
                await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                return;
            }

            await WriteJsonResponseAsync(
                stream,
                "200 OK",
                _windowSynchronizer.GetStatus(),
                AutomationApiJsonContext.Default.WindowSyncStatus,
                ct).ConfigureAwait(false);
            return;
        }

        if (segments.Length == 4)
        {
            if (segments[3] == "start")
            {
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                await HandleSyncStartAsync(stream, head, body, ct).ConfigureAwait(false);
                return;
            }

            if (segments[3] == "stop")
            {
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                await _windowSynchronizer.StopAsync().ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    _windowSynchronizer.GetStatus(),
                    AutomationApiJsonContext.Default.WindowSyncStatus,
                    ct).ConfigureAwait(false);
                return;
            }

            if (segments[3] == "action")
            {
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                await HandleSyncActionAsync(stream, head, body, ct).ConfigureAwait(false);
                return;
            }
        }

        await WriteJsonErrorAsync(stream, "404 Not Found", "Unknown sync endpoint.", null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 处理 <c>POST /api/v1/sync/start</c>：调用方必须持有绑定主控环境的能力令牌，
    /// 此后镜像到每个从属窗口的动作仍会逐一经过总闸。
    /// </summary>
    /// <param name="stream">输出流。</param>
    /// <param name="head">请求头。</param>
    /// <param name="body">请求正文。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleSyncStartAsync(NetworkStream stream, ParsedHttpHead head, string body, CancellationToken ct)
    {
        var req = DeserializeBody(body, AutomationApiJsonContext.Default.StartWindowSyncRequest);
        if (req is null || req.MasterProfileId == Guid.Empty)
        {
            await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'masterProfileId' is required.", null, ct).ConfigureAwait(false);
            return;
        }

        if (!_launcher.GetRunningSessions().TryGetValue(req.MasterProfileId, out var masterSession) || !masterSession.CdpPort.HasValue)
        {
            await WriteJsonErrorAsync(stream, "409 Conflict", $"Master profile '{req.MasterProfileId:D}' must be running with local CDP enabled.", null, ct).ConfigureAwait(false);
            return;
        }

        if (!await TryAuthorizeEntryAsync(stream, head, masterSession, "sync_start", AgentToolTier.Tier1Interaction, ct).ConfigureAwait(false))
        {
            return;
        }

        var status = await _windowSynchronizer.StartAsync(
            req.MasterProfileId,
            req.FollowerProfileIds,
            req.JitterMinMs,
            req.JitterMaxMs,
            CreateMirrorGate(),
            ct).ConfigureAwait(false);

        // 镜像动作不逐条审计，因此在启动时为每个从属窗口留下一条记录。
        string ownerId;
        lock (_gate)
        {
            ownerId = _ownerId;
        }

        foreach (var followerId in status.FollowerProfileIds)
        {
            _auditSink.Record(new AgentAuditRecord(
                DateTimeOffset.UtcNow,
                Guid.Empty,
                0,
                followerId,
                AgentCapabilityAudience.Api,
                ownerId,
                "sync_start",
                AgentToolTier.Tier1Interaction,
                "allowed",
                null,
                ["api.sync.mirror_started"],
                $"Live mirroring from master '{req.MasterProfileId:D}' started."));
        }

        await WriteJsonResponseAsync(
            stream,
            "200 OK",
            status,
            AutomationApiJsonContext.Default.WindowSyncStatus,
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 创建实时镜像使用的逐窗口闸门：每个动作都经过总闸（独占租约、Relay Kill Switch 与出网策略）；授权它的宿主实例停止后终止同步。
    /// </summary>
    /// <returns>逐窗口闸门。</returns>
    private WindowSyncGate CreateMirrorGate()
    {
        string hostNonce;
        lock (_gate)
        {
            hostNonce = _hostInstanceNonce;
        }

        var mirrorNonce = $"sync-mirror-{Guid.NewGuid():N}";
        var pausedUntil = new ConcurrentDictionary<Guid, long>();
        return async (session, action, execute, ct) =>
        {
            lock (_gate)
            {
                if (!string.Equals(_hostInstanceNonce, hostNonce, StringComparison.Ordinal))
                {
                    throw new UnauthorizedAccessException("The automation host that authorized this sync is no longer running.");
                }
            }

            // 被拒窗口（如正由 Agent 占用）暂停 1 秒再试，避免每个事件都等待租约而拖慢其他窗口、刷满审计；
            // 页面跳转不受暂停影响，否则该窗口会停在旧页面上接收后续点击。
            if (action.Kind != WindowSyncActionKind.Navigate &&
                pausedUntil.TryGetValue(session.ProfileId, out var until) && Environment.TickCount64 < until)
            {
                throw new InvalidOperationException("Mirroring to this window is briefly paused after a denied action.");
            }

            var (succeeded, _, error) = await RunSyncWindowActionAsync(
                session,
                action,
                IssueFollowerCapability(session, mirrorNonce, AgentToolTier.Tier1Interaction),
                mirrorNonce,
                isMirrored: true,
                execute,
                ct).ConfigureAwait(false);
            if (succeeded)
            {
                return;
            }

            if (action.Kind != WindowSyncActionKind.Navigate)
            {
                pausedUntil[session.ProfileId] = Environment.TickCount64 + 1000;
            }

            throw new InvalidOperationException(error);
        };
    }

    /// <summary>让一条同步动作在单个窗口上经过总闸后执行。</summary>
    /// <param name="session">目标窗口会话。</param>
    /// <param name="action">同步动作。</param>
    /// <param name="capabilityToken">绑定目标窗口的能力令牌。</param>
    /// <param name="connectionNonce">连接防转交随机数。</param>
    /// <param name="isMirrored">是否来自实时镜像（不逐条记录执行结果）。</param>
    /// <param name="execute">真正执行动作的委托。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>是否成功，以及被拒绝时应返回的 HTTP 状态与原因。</returns>
    private async Task<(bool Succeeded, string Status, string Error)> RunSyncWindowActionAsync(
        ProfileSessionInfo session,
        WindowSyncAction action,
        string? capabilityToken,
        string? connectionNonce,
        bool isMirrored,
        Func<CancellationToken, Task> execute,
        CancellationToken ct)
    {
        if (ResolveSyncActionTool(action.Kind) is not { } tool)
        {
            return (false, "400 Bad Request", "Field 'action.kind' is not a supported sync action.");
        }

        var (succeeded, _, status, error) = await RunManagedSessionToolAsync(
            capabilityToken,
            connectionNonce,
            session,
            tool.ToolName,
            "{}",
            targetId: null,
            navigationUrl: action.Kind == WindowSyncActionKind.Navigate ? action.Url : null,
            isTier3: tool.Tier == AgentToolTier.Tier3AdminOnly,
            async innerCt =>
            {
                await execute(innerCt).ConfigureAwait(false);
                return (true, $"sync action {action.Kind} executed");
            },
            ct,
            skipRoutineAudit: isMirrored,
            enforcePublicEgress: true).ConfigureAwait(false);
        return (succeeded, status, error);
    }

    /// <summary>
    /// 处理 <c>POST /api/v1/sync/action</c>：调用方必须持有绑定主控环境的能力令牌（脚本求值须为 Tier 3 管理员令牌），
    /// 随后主控与每个从属窗口都各自经过与 <c>/api/v1/sessions</c> 相同的总闸（独占租约、Relay Kill Switch、出网策略与审计）。
    /// 主控被拒时整次广播终止，从属被拒时仅计入该窗口的失败结果。
    /// </summary>
    /// <param name="stream">输出流。</param>
    /// <param name="head">请求头。</param>
    /// <param name="body">请求正文。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleSyncActionAsync(NetworkStream stream, ParsedHttpHead head, string body, CancellationToken ct)
    {
        var req = DeserializeBody(body, AutomationApiJsonContext.Default.BroadcastWindowSyncRequest);
        if (req?.Action is null)
        {
            await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'action' is required.", null, ct).ConfigureAwait(false);
            return;
        }

        var syncAction = req.Action;
        if (ResolveSyncActionTool(syncAction.Kind) is not { } tool)
        {
            await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'action.kind' is not a supported sync action.", null, ct).ConfigureAwait(false);
            return;
        }

        var (toolName, tier) = tool;

        var group = _windowSynchronizer.GetStatus();
        if (group.MasterProfileId is not Guid masterId)
        {
            await WriteJsonErrorAsync(stream, "409 Conflict", "Window synchronizer is not active. Start a sync group first.", null, ct).ConfigureAwait(false);
            return;
        }

        if (!_launcher.GetRunningSessions().TryGetValue(masterId, out var masterSession) || !masterSession.CdpPort.HasValue)
        {
            await WriteJsonErrorAsync(stream, "409 Conflict", $"Master profile '{masterId:D}' must be running with local CDP enabled.", null, ct).ConfigureAwait(false);
            return;
        }

        if (!await TryAuthorizeEntryAsync(stream, head, masterSession, toolName, tier, ct).ConfigureAwait(false))
        {
            return;
        }

        // 只对核验时已在同步组内的窗口执行，避免期间同步组被替换后误用本次授权。
        var authorizedIds = new HashSet<Guid>(group.FollowerProfileIds) { masterId };
        (string Status, string Error)? masterDenial = null;
        try
        {
            var result = await _windowSynchronizer.BroadcastAsync(
                syncAction,
                req.IncludeMaster,
                async (session, _, execute, gateCt) =>
                {
                    if (!authorizedIds.Contains(session.ProfileId))
                    {
                        throw new InvalidOperationException("Sync group changed while the action was being broadcast.");
                    }

                    var isMaster = session.ProfileId == masterId;
                    var (succeeded, status, error) = await RunSyncWindowActionAsync(
                        session,
                        syncAction,
                        isMaster ? head.CapabilityToken : IssueFollowerCapability(session, head.ConnectionNonce, tier),
                        head.ConnectionNonce,
                        isMirrored: false,
                        execute,
                        gateCt).ConfigureAwait(false);
                    if (succeeded)
                    {
                        return;
                    }

                    if (isMaster)
                    {
                        masterDenial = (status, error);
                        throw new UnauthorizedAccessException(error);
                    }

                    throw new InvalidOperationException(error);
                },
                ct).ConfigureAwait(false);

            await WriteJsonResponseAsync(
                stream,
                "200 OK",
                result,
                AutomationApiJsonContext.Default.WindowSyncBroadcastResult,
                ct).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException) when (masterDenial.HasValue)
        {
            await WriteJsonErrorAsync(stream, masterDenial.Value.Status, masterDenial.Value.Error, null, ct).ConfigureAwait(false);
        }
    }

    /// <summary>将同步动作映射为工具清单中的规范工具名与所需权限级别。</summary>
    /// <param name="kind">同步动作类型。</param>
    /// <returns>工具名与权限级别；不支持的类型返回 <see langword="null"/>。</returns>
    private static (string ToolName, AgentToolTier Tier)? ResolveSyncActionTool(WindowSyncActionKind kind) =>
        kind switch
        {
            WindowSyncActionKind.Navigate => ("navigate", AgentToolTier.Tier1Interaction),
            WindowSyncActionKind.ClickSelector or WindowSyncActionKind.ClickRatio => ("click", AgentToolTier.Tier1Interaction),
            WindowSyncActionKind.Type => ("type", AgentToolTier.Tier1Interaction),
            WindowSyncActionKind.Scroll => ("scroll", AgentToolTier.Tier1Interaction),
            WindowSyncActionKind.Evaluate => ("eval_js", AgentToolTier.Tier3AdminOnly),
            _ => null,
        };

    /// <summary>
    /// 主控令牌核验通过后，为单个从属窗口签发同级别、仅供本次动作使用的能力令牌，使其同样经过总闸核验（令牌不会离开本进程）。
    /// </summary>
    /// <param name="session">从属窗口会话。</param>
    /// <param name="connectionNonce">调用方连接防转交随机数。</param>
    /// <param name="tier">已核验的权限级别。</param>
    /// <returns>绑定该从属窗口的能力令牌；签发服务不可用时返回 <see langword="null"/>。</returns>
    private string? IssueFollowerCapability(ProfileSessionInfo session, string? connectionNonce, AgentToolTier tier)
    {
        HmacAgentCapabilityAuthority? authority;
        string hostNonce;
        string ownerId;
        lock (_gate)
        {
            authority = _capabilityAuthority;
            hostNonce = _hostInstanceNonce;
            ownerId = _ownerId;
        }

        if (authority is null || string.IsNullOrWhiteSpace(connectionNonce))
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        return authority.Issue(new AgentCapabilityClaims(
            TokenId: $"cap_sync_{Guid.NewGuid():N}",
            ManifestVersion: AgentToolManifest.CurrentVersion,
            MaxTier: tier,
            ProfileId: session.ProfileId,
            SessionGeneration: session.SessionGeneration,
            RelayIdentity: session.RelayIdentity,
            HostInstanceNonce: hostNonce,
            OwnerId: ownerId,
            Audience: AgentCapabilityAudience.Api,
            ConnectionNonce: connectionNonce.Trim(),
            InteractiveAuthorized: tier == AgentToolTier.Tier3AdminOnly,
            IssuedAtUtc: now.AddSeconds(-2),
            ExpiresAtUtc: now.AddSeconds(30)));
    }

    /// <summary>为克隆环境重摇三项确定性噪声种子（仅当源覆写包含任意显式种子或自定义覆写时）。</summary>
    /// <param name="source">源环境覆写配置。</param>
    /// <returns>种子已独立重摇的新覆写对象（空时仍返回 <see langword="null"/>，新环境将按自身 ID 派生全新默认指纹）。</returns>
    private static FingerprintOverrides? RerollCloneSeeds(FingerprintOverrides? source)
    {
        if (source is null || source.IsEmpty)
        {
            return null;
        }

        Span<byte> bytes = stackalloc byte[12];
        RandomNumberGenerator.Fill(bytes);
        return source with
        {
            CanvasSeed = BitConverter.ToInt32(bytes[..4]),
            ClientRectsSeed = BitConverter.ToInt32(bytes[4..8]),
            AudioSeed = BitConverter.ToInt32(bytes[8..12]),
        };
    }

    /// <summary>生成遵守最大长度限制的默认克隆环境名。</summary>
    /// <param name="sourceName">源环境名称。</param>
    /// <returns>合法新环境名。</returns>
    private static string BuildDefaultCloneName(string sourceName)
    {
        const string suffix = " (Copy)";
        var trimmed = (sourceName ?? "Profile").Trim();
        var maxBase = ProfileDraft.MaxNameLength - suffix.Length;
        return trimmed.Length > maxBase ? trimmed[..maxBase] + suffix : trimmed + suffix;
    }

    /// <summary>解析窗口排布模式字符串。</summary>
    /// <param name="rawMode">模式字符串。</param>
    /// <returns>强类型 <see cref="WindowLayoutMode"/>。</returns>
    private static WindowLayoutMode ParseWindowLayoutMode(string? rawMode) =>
        rawMode?.Trim().ToLowerInvariant() switch
        {
            null or "" or "grid" => WindowLayoutMode.Grid,
            "horizontal" or "h" => WindowLayoutMode.Horizontal,
            "vertical" or "v" => WindowLayoutMode.Vertical,
            "cascade" or "c" => WindowLayoutMode.Cascade,
            _ => throw new ArgumentException($"Unsupported window layout mode '{rawMode}'. Use grid, horizontal, vertical, or cascade."),
        };

    /// <summary>
    /// 仅读取并解析 HTTP/1.1 请求行与安全请求头（在鉴权和 Host/Origin 校验通过前绝不分配正文缓冲区）。
    /// </summary>
    /// <param name="stream">客户端网络流。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>解析后的请求头结构。</returns>
    private static async Task<ParsedHttpHead> ReadHttpHeadAsync(NetworkStream stream, CancellationToken ct)
    {
        var headerBuf = new byte[MaxHeaderBytes];
        var totalRead = 0;
        var headerEnd = -1;

        while (totalRead < headerBuf.Length)
        {
            var n = await stream.ReadAsync(headerBuf.AsMemory(totalRead, headerBuf.Length - totalRead), ct).ConfigureAwait(false);
            if (n == 0)
            {
                return totalRead == 0
                    ? ParsedHttpHead.EmptyClose()
                    : ParsedHttpHead.Error("400 Bad Request", "Incomplete HTTP request headers.");
            }

            totalRead += n;
            headerEnd = FindHeaderTerminator(headerBuf.AsSpan(0, totalRead));
            if (headerEnd >= 0)
            {
                break;
            }
        }

        if (headerEnd < 0)
        {
            return ParsedHttpHead.Error("431 Request Header Fields Too Large", "HTTP headers exceeded maximum allowed size.");
        }

        var headerText = Encoding.ASCII.GetString(headerBuf, 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0 || string.IsNullOrWhiteSpace(lines[0]))
        {
            return ParsedHttpHead.Error("400 Bad Request", "Empty HTTP request line.");
        }

        var parts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return ParsedHttpHead.Error("400 Bad Request", "Malformed HTTP request line.");
        }

        var method = parts[0].ToUpperInvariant();
        var rawTarget = parts[1];
        var queryIndex = rawTarget.IndexOf('?', StringComparison.Ordinal);
        var path = queryIndex >= 0 ? rawTarget[..queryIndex] : rawTarget;

        string? host = null;
        string? authorization = null;
        string? capabilityToken = null;
        string? connectionNonce = null;
        string? adminToken = null;
        var hasOrigin = false;
        long? contentLength = null;
        var hasTransferEncoding = false;
        var hasExpectContinue = false;

        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var headerName = line[..colon].Trim();
            var headerVal = line[(colon + 1)..].Trim();

            if (headerName.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                if (host is not null)
                {
                    return ParsedHttpHead.Error("400 Bad Request", "Duplicate Host header.");
                }

                host = headerVal;
            }
            else if (headerName.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            {
                if (authorization is not null)
                {
                    return ParsedHttpHead.Error("400 Bad Request", "Duplicate Authorization header.");
                }

                authorization = headerVal;
            }
            else if (headerName.Equals("X-Isles-Capability", StringComparison.OrdinalIgnoreCase))
            {
                if (capabilityToken is not null)
                {
                    return ParsedHttpHead.Error("400 Bad Request", "Duplicate X-Isles-Capability header.");
                }

                capabilityToken = headerVal;
            }
            else if (headerName.Equals("X-Isles-Connection-Nonce", StringComparison.OrdinalIgnoreCase))
            {
                if (connectionNonce is not null)
                {
                    return ParsedHttpHead.Error("400 Bad Request", "Duplicate X-Isles-Connection-Nonce header.");
                }

                connectionNonce = headerVal;
            }
            else if (headerName.Equals("X-Isles-Admin-Token", StringComparison.OrdinalIgnoreCase))
            {
                if (adminToken is not null)
                {
                    return ParsedHttpHead.Error("400 Bad Request", "Duplicate X-Isles-Admin-Token header.");
                }

                adminToken = headerVal;
            }
            else if (headerName.Equals("Origin", StringComparison.OrdinalIgnoreCase))
            {
                hasOrigin = true;
            }
            else if (headerName.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                hasTransferEncoding = true;
            }
            else if (headerName.Equals("Expect", StringComparison.OrdinalIgnoreCase) &&
                headerVal.Equals("100-continue", StringComparison.OrdinalIgnoreCase))
            {
                hasExpectContinue = true;
            }
            else if (headerName.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                if (contentLength.HasValue ||
                    !long.TryParse(headerVal, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedLen))
                {
                    return ParsedHttpHead.Error("400 Bad Request", "Invalid Content-Length header.");
                }

                contentLength = parsedLen;
            }
        }

        var bodyStart = headerEnd + 4;
        var alreadyBuffered = totalRead - bodyStart;
        var preReadBody = alreadyBuffered > 0
            ? headerBuf.AsSpan(bodyStart, alreadyBuffered).ToArray()
            : [];

        return new ParsedHttpHead(
            method,
            path,
            host,
            authorization,
            capabilityToken,
            connectionNonce,
            adminToken,
            hasOrigin,
            contentLength ?? 0,
            hasTransferEncoding,
            hasExpectContinue,
            preReadBody,
            null,
            null);
    }

    /// <summary>
    /// 在完成安全校验后按 <c>Content-Length</c> 读取完整 UTF-8 请求正文。
    /// </summary>
    /// <param name="stream">客户端网络流。</param>
    /// <param name="head">已解析的请求头结构。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>是否读取完整及正文文本。</returns>
    private static async Task<(bool Ok, string Body)> ReadHttpBodyAsync(
        NetworkStream stream,
        ParsedHttpHead head,
        CancellationToken ct)
    {
        if (head.ContentLength == 0)
        {
            return (true, string.Empty);
        }

        var bodyBytes = new byte[head.ContentLength];
        var copied = 0;
        if (head.PreReadBodyBytes.Length > 0)
        {
            copied = Math.Min(head.PreReadBodyBytes.Length, bodyBytes.Length);
            Buffer.BlockCopy(head.PreReadBodyBytes, 0, bodyBytes, 0, copied);
        }

        while (copied < bodyBytes.Length)
        {
            var n = await stream.ReadAsync(bodyBytes.AsMemory(copied, bodyBytes.Length - copied), ct).ConfigureAwait(false);
            if (n == 0)
            {
                return (false, string.Empty);
            }

            copied += n;
        }

        return (true, Encoding.UTF8.GetString(bodyBytes));
    }

    /// <summary>
    /// 按路径计算允许的最大请求正文体积上限。
    /// </summary>
    /// <param name="path">请求路径。</param>
    /// <returns>允许的最大字节数。</returns>
    private static int GetMaxBodyBytesForPath(string path)
    {
        if (path.EndsWith("/cookies", StringComparison.Ordinal))
        {
            return CookieImportMaxBodyBytes;
        }

        if (path.EndsWith("/proxies/import", StringComparison.Ordinal))
        {
            return ProxyImportMaxBodyBytes;
        }

        return DefaultMaxBodyBytes;
    }

    /// <summary>
    /// 在字节切片中查找 HTTP 头部结束分隔符 <c>\r\n\r\n</c> 的起始偏移。
    /// </summary>
    /// <param name="span">已读取字节视图。</param>
    /// <returns>找到则返回偏移，否则返回 <c>-1</c>。</returns>
    private static int FindHeaderTerminator(ReadOnlySpan<byte> span)
    {
        for (var i = 0; i <= span.Length - 4; i++)
        {
            if (span[i] == (byte)'\r' &&
                span[i + 1] == (byte)'\n' &&
                span[i + 2] == (byte)'\r' &&
                span[i + 3] == (byte)'\n')
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// 校验 <c>Host</c> 头是否为允许的本机回环地址与端口。
    /// </summary>
    /// <param name="hostHeader">原始 Host 头文本。</param>
    /// <param name="expectedPort">当前监听端口。</param>
    /// <returns>合法返回 <see langword="true"/>。</returns>
    private static bool IsAllowedLoopbackHost(string? hostHeader, int expectedPort)
    {
        if (string.IsNullOrWhiteSpace(hostHeader))
        {
            return false;
        }

        var portStr = expectedPort.ToString(CultureInfo.InvariantCulture);
        return string.Equals(hostHeader, $"127.0.0.1:{portStr}", StringComparison.Ordinal) ||
            string.Equals(hostHeader, $"localhost:{portStr}", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 使用恒定时间字节比对校验 <c>Authorization: Bearer &lt;token&gt;</c> 头。
    /// </summary>
    /// <param name="authorizationHeader">原始 Authorization 头。</param>
    /// <param name="expectedTokenBytes">期望令牌 ASCII 字节数组。</param>
    /// <returns>匹配返回 <see langword="true"/>。</returns>
    private static bool VerifyBearerToken(string? authorizationHeader, byte[] expectedTokenBytes)
    {
        const string prefix = "Bearer ";
        if (string.IsNullOrWhiteSpace(authorizationHeader) ||
            !authorizationHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var candidate = authorizationHeader[prefix.Length..].Trim();
        var candidateBytes = Encoding.UTF8.GetBytes(candidate);
        if (candidateBytes.Length != expectedTokenBytes.Length)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(candidateBytes, expectedTokenBytes);
    }

    /// <summary>
    /// 源生成反序列化 JSON 请求正文。
    /// </summary>
    /// <typeparam name="T">目标 DTO 类型。</typeparam>
    /// <param name="body">原始 JSON 文本。</param>
    /// <param name="typeInfo">源生成 JSON 类型元数据。</param>
    /// <returns>反序列化结果。</returns>
    private static T? DeserializeBody<T>(string body, JsonTypeInfo<T> typeInfo)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return default;
        }

        return JsonSerializer.Deserialize(body, typeInfo);
    }

    /// <summary>
    /// 向客户端写出标准 JSON 响应与安全头并关闭连接。
    /// </summary>
    /// <typeparam name="T">响应 DTO 类型。</typeparam>
    /// <param name="stream">输出网络流。</param>
    /// <param name="statusLine">HTTP 状态码及短语。</param>
    /// <param name="payload">响应对象。</param>
    /// <param name="typeInfo">源生成 JSON 类型元数据。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>写入完成任务。</returns>
    private static async Task WriteJsonResponseAsync<T>(
        NetworkStream stream,
        string statusLine,
        T payload,
        JsonTypeInfo<T> typeInfo,
        CancellationToken ct)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload, typeInfo);
        var headers = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {statusLine}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {jsonBytes.Length.ToString(CultureInfo.InvariantCulture)}\r\n" +
            "Cache-Control: no-store\r\n" +
            "X-Content-Type-Options: nosniff\r\n" +
            "Connection: close\r\n\r\n");

        await stream.WriteAsync(headers, ct).ConfigureAwait(false);
        await stream.WriteAsync(jsonBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 使用独立于请求超时的短写回超时窗口写出标准 JSON 错误响应（防止请求超时后无法发回 <c>504</c>）。
    /// </summary>
    /// <param name="stream">输出网络流。</param>
    /// <param name="statusLine">HTTP 状态行。</param>
    /// <param name="message">可读错误描述。</param>
    /// <param name="exitCode">可选内核退出码。</param>
    /// <param name="shutdownToken">服务端停机令牌。</param>
    /// <returns>写入完成任务。</returns>
    private static async Task WriteJsonErrorWithGraceAsync(
        NetworkStream stream,
        string statusLine,
        string message,
        int? exitCode,
        CancellationToken shutdownToken)
    {
        using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        writeCts.CancelAfter(ErrorWriteTimeout);
        await WriteJsonErrorAsync(stream, statusLine, message, exitCode, writeCts.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// 写出标准 JSON 错误响应。
    /// </summary>
    /// <param name="stream">输出网络流。</param>
    /// <param name="statusLine">HTTP 状态行。</param>
    /// <param name="message">可读错误描述。</param>
    /// <param name="exitCode">可选内核退出码。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>写入完成任务。</returns>
    private static Task WriteJsonErrorAsync(
        NetworkStream stream,
        string statusLine,
        string message,
        int? exitCode,
        CancellationToken ct) =>
        WriteJsonResponseAsync(
            stream,
            statusLine,
            new AutomationApiModels.ErrorResponse(message, exitCode),
            AutomationApiJsonContext.Default.ErrorResponse,
            ct);

    /// <summary>
    /// 写出 <c>405 Method Not Allowed</c> 响应。
    /// </summary>
    /// <param name="stream">输出网络流。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>写入完成任务。</returns>
    private static Task WriteMethodNotAllowedAsync(NetworkStream stream, CancellationToken ct) =>
        WriteJsonErrorAsync(stream, "405 Method Not Allowed", "HTTP method not allowed for this endpoint.", null, ct);

    /// <summary>
    /// 判断 HTTP 方法名是否与期望值一致。
    /// </summary>
    /// <param name="actual">实际方法名。</param>
    /// <param name="expected">期望方法名。</param>
    /// <returns>一致返回 <see langword="true"/>。</returns>
    private static bool IsMethod(string actual, string expected) =>
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 分发 <c>/api/v1/capabilities/issue</c> 短效能力令牌签发路由：
    /// 必须携带非空 <c>X-Isles-Connection-Nonce</c>，仅允许签发 <c>api</c>/<c>mcp</c> 受众；
    /// 凡申请 Tier 3 或交互式授权，必须额外通过恒定时间校验的独立本地管理员凭证（<c>X-Isles-Admin-Token</c>），绝不允许普通 Bearer 提权。
    /// </summary>
    /// <param name="stream">输出流。</param>
    /// <param name="head">请求头。</param>
    /// <param name="segments">路径段。</param>
    /// <param name="body">请求正文。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleCapabilitiesRoutesAsync(
        NetworkStream stream,
        ParsedHttpHead head,
        string[] segments,
        string body,
        CancellationToken ct)
    {
        if (segments.Length != 4 || !string.Equals(segments[3], "issue", StringComparison.Ordinal))
        {
            await WriteJsonErrorAsync(stream, "404 Not Found", "Unknown capabilities endpoint.", null, ct).ConfigureAwait(false);
            return;
        }

        if (!IsMethod(head.Method, "POST"))
        {
            await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(head.ConnectionNonce) || head.ConnectionNonce.Trim().Length < 8)
        {
            await WriteJsonErrorAsync(stream, "400 Bad Request", "Header 'X-Isles-Connection-Nonce' (>= 8 chars) is required to issue a bound capability token.", null, ct)
                .ConfigureAwait(false);
            return;
        }

        var req = DeserializeBody(body, AutomationApiJsonContext.Default.IssueCapabilityRequest);
        if (req is null)
        {
            await WriteJsonErrorAsync(stream, "400 Bad Request", "Capability issue payload is required.", null, ct).ConfigureAwait(false);
            return;
        }

        if (req.ProfileId is not Guid targetProfileId || targetProfileId == Guid.Empty)
        {
            await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'profileId' must be a non-empty profile GUID (wildcard tokens are forbidden).", null, ct)
                .ConfigureAwait(false);
            return;
        }

        AgentCapabilityAudience audience;
        switch (req.Audience?.Trim().ToLowerInvariant())
        {
            case "api":
                audience = AgentCapabilityAudience.Api;
                break;
            case "mcp":
                audience = AgentCapabilityAudience.Mcp;
                break;
            default:
                await WriteJsonErrorAsync(stream, "403 Forbidden", "HTTP capability issuance only supports 'api' or 'mcp' audiences.", null, ct)
                    .ConfigureAwait(false);
                return;
        }

        AgentToolTier maxTier;
        switch (req.MaxTier?.Trim().ToLowerInvariant())
        {
            case "tier0":
                maxTier = AgentToolTier.Tier0ReadOnly;
                break;
            case "tier1":
                maxTier = AgentToolTier.Tier1Interaction;
                break;
            case "tier2":
                maxTier = AgentToolTier.Tier2ApprovalRequired;
                break;
            case "tier3":
                maxTier = AgentToolTier.Tier3AdminOnly;
                break;
            default:
                await WriteJsonErrorAsync(stream, "400 Bad Request", $"Unsupported maxTier '{req.MaxTier}'.", null, ct).ConfigureAwait(false);
                return;
        }

        HmacAgentCapabilityAuthority? authority;
        byte[]? expectedAdminBytes;
        string hostNonce;
        string ownerId;
        lock (_gate)
        {
            authority = _capabilityAuthority;
            expectedAdminBytes = _adminTokenBytes;
            hostNonce = _hostInstanceNonce;
            ownerId = _ownerId;
        }

        if (authority is null)
        {
            await WriteJsonErrorAsync(stream, "503 Service Unavailable", "Capability authority is unavailable.", null, ct).ConfigureAwait(false);
            return;
        }

        var needsAdminSecret = maxTier >= AgentToolTier.Tier3AdminOnly || req.InteractiveAuthorized;
        if (needsAdminSecret)
        {
            if (expectedAdminBytes is null || !VerifyRawSecret(head.AdminToken, expectedAdminBytes))
            {
                _auditSink.Record(new AgentAuditRecord(
                    DateTimeOffset.UtcNow,
                    Guid.Empty,
                    0,
                    req.ProfileId ?? Guid.Empty,
                    audience,
                    ownerId,
                    "capability_issue",
                    AgentToolTier.Tier3AdminOnly,
                    "denied",
                    "admin_token_required",
                    ["api.capability_issue.admin_denied"],
                    "Rejected Tier 3 capability issuance without valid X-Isles-Admin-Token."));
                await WriteJsonErrorAsync(stream, "403 Forbidden", "Valid X-Isles-Admin-Token is required to issue Tier 3 or interactive admin capabilities.", null, ct)
                    .ConfigureAwait(false);
                return;
            }
        }

        long sessionGeneration = 1;
        string? relayIdentity = null;
        if (_launcher.GetRunningSessions().TryGetValue(targetProfileId, out var activeSession))
        {
            sessionGeneration = activeSession.SessionGeneration;
            relayIdentity = activeSession.RelayIdentity;
        }

        var ttlSeconds = Math.Clamp(req.TtlSeconds <= 0 ? 60 : req.TtlSeconds, 5, 300);
        var now = DateTimeOffset.UtcNow;
        var expires = now.AddSeconds(ttlSeconds);

        var token = authority.Issue(new AgentCapabilityClaims(
            TokenId: $"cap_{Guid.NewGuid():N}",
            ManifestVersion: AgentToolManifest.CurrentVersion,
            MaxTier: maxTier,
            ProfileId: targetProfileId,
            SessionGeneration: sessionGeneration,
            RelayIdentity: relayIdentity,
            HostInstanceNonce: hostNonce,
            OwnerId: ownerId,
            Audience: audience,
            ConnectionNonce: head.ConnectionNonce.Trim(),
            InteractiveAuthorized: req.InteractiveAuthorized && needsAdminSecret,
            IssuedAtUtc: now.AddSeconds(-2),
            ExpiresAtUtc: expires));

        _auditSink.Record(new AgentAuditRecord(
            now,
            Guid.Empty,
            0,
            targetProfileId,
            audience,
            ownerId,
            "capability_issue",
            maxTier,
            "allowed",
            null,
            ["api.capability_issued"],
            $"Issued {maxTier} capability for audience={audience}, profile={targetProfileId:D}, sessionGen={sessionGeneration.ToString(CultureInfo.InvariantCulture)}."));

        await WriteJsonResponseAsync(
            stream,
            "200 OK",
            new AutomationApiModels.IssueCapabilityResponse(token, expires, hostNonce, ownerId, sessionGeneration, relayIdentity),
            AutomationApiJsonContext.Default.IssueCapabilityResponse,
            ct).ConfigureAwait(false);
    }

    /// <summary>请求正文收完后继续监听连接，调用方断开时取消仍在执行的任务。</summary>
    /// <param name="stream">与调用方的连接。</param>
    /// <param name="workCts">调用方断开时要取消的令牌源。</param>
    /// <param name="cancellationToken">任务正常结束时停止监听的令牌。</param>
    /// <returns>异步任务。</returns>
    private static async Task CancelWhenClientLeavesAsync(NetworkStream stream, CancellationTokenSource workCts, CancellationToken cancellationToken)
    {
        var buffer = new byte[256];
        try
        {
            while (await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) > 0)
            {
                // 正文之后多余的数据不影响任务，忽略。
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }

        await workCts.CancelAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 分发 <c>/api/v1/agent/run</c> 与 <c>/api/v1/agent/batch</c> 路由，
    /// 全部在宿主进程内基于唯一 <see cref="BrowserToolRuntime"/>、真实 <see cref="AgentRelayKillSwitchRegistry"/>、
    /// 共享 <see cref="IProfileActionLeaseCoordinator"/> 与 <see cref="IApprovalGrantStore"/> 执行（要求本地管理员凭证防止普通脚本触发大模型消耗）。
    /// </summary>
    /// <param name="stream">输出流。</param>
    /// <param name="head">请求头。</param>
    /// <param name="segments">路径段。</param>
    /// <param name="body">请求正文。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleAgentRoutesAsync(
        NetworkStream stream,
        ParsedHttpHead head,
        string[] segments,
        string body,
        CancellationToken ct)
    {
        var method = head.Method;
        if (_agentRepository is null || _agentArtifactStore is null || _llmProvider is null)
        {
            await WriteJsonErrorAsync(stream, "503 Service Unavailable", "Host Agent services are not configured on this server instance.", null, ct)
                .ConfigureAwait(false);
            return;
        }

        if (segments.Length != 4 || !IsMethod(method, "POST"))
        {
            await WriteJsonErrorAsync(stream, segments.Length == 4 ? "405 Method Not Allowed" : "404 Not Found", "Unsupported agent endpoint or method.", null, ct)
                .ConfigureAwait(false);
            return;
        }

        HmacAgentCapabilityAuthority? authority;
        BrowserToolRuntime? runtime;
        byte[]? expectedAdminBytes;
        string ownerId;
        lock (_gate)
        {
            authority = _capabilityAuthority;
            runtime = _toolRuntime;
            expectedAdminBytes = _adminTokenBytes;
            ownerId = _ownerId;
        }

        if (expectedAdminBytes is null || !VerifyRawSecret(head.AdminToken, expectedAdminBytes))
        {
            _auditSink.Record(new AgentAuditRecord(
                DateTimeOffset.UtcNow,
                Guid.Empty,
                0,
                null,
                AgentCapabilityAudience.Api,
                ownerId,
                $"agent_{segments[3]}",
                AgentToolTier.Tier2ApprovalRequired,
                "denied",
                "admin_token_required",
                ["api.agent.admin_denied"],
                "Rejected host agent orchestration request without valid X-Isles-Admin-Token."));
            await WriteJsonErrorAsync(stream, "403 Forbidden", "Valid X-Isles-Admin-Token is required to invoke host Agent orchestration.", null, ct)
                .ConfigureAwait(false);
            return;
        }

        if (authority is null || runtime is null)
        {
            await WriteJsonErrorAsync(stream, "503 Service Unavailable", "Host Agent runtime is unavailable.", null, ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(segments[3], "run", StringComparison.Ordinal))
        {
            var req = DeserializeBody(body, AutomationApiJsonContext.Default.AgentRunApiRequest);
            if (req is null || req.ProfileId == Guid.Empty || req.ProviderId == Guid.Empty || string.IsNullOrWhiteSpace(req.Goal))
            {
                await WriteJsonErrorAsync(stream, "400 Bad Request", "Fields 'profileId', 'providerId', and 'goal' are required.", null, ct)
                    .ConfigureAwait(false);
                return;
            }

            var provider = await _agentRepository.GetProviderAsync(req.ProviderId, ct).ConfigureAwait(false);
            if (provider is null)
            {
                await WriteJsonErrorAsync(stream, "404 Not Found", $"Agent provider '{req.ProviderId:D}' not found.", null, ct).ConfigureAwait(false);
                return;
            }

            var allowedSet = ParseAllowedDomains(req.AllowAnyPublic, req.AllowedDomains);
            var opened = await OpenAgentSessionAsync(
                req.ProfileId,
                allowedSet,
                req.AutoLaunchIfStopped,
                req.Headless,
                req.EnableSidePanel,
                ct).ConfigureAwait(false);
            if (opened.Session is not { } session || opened.KillSwitch is not { } realKillSwitch)
            {
                await WriteJsonErrorAsync(stream, opened.Status, opened.Error, opened.ExitCode, ct).ConfigureAwait(false);
                return;
            }

            var orchestrator = new AgentOrchestrator(
                _llmProvider,
                runtime,
                _leaseCoordinator,
                _approvalStore,
                _agentRepository,
                _agentArtifactStore);
            orchestrator.RegisterKillSwitch(realKillSwitch);

            using var capability = new AgentRunCapability(authority, session);
            await using var hub = _hubFactory(realKillSwitch);
            await hub.ConnectAsync(session.CdpWebSocketUrl!, ct).ConfigureAwait(false);

            var finished = await orchestrator.RunAsync(
                new AgentRunRequest(
                    session.ProfileId,
                    session.SessionId.ToString("D"),
                    session.SessionGeneration,
                    session.RelayIdentity!,
                    IsAgentControlledSession: true,
                    provider,
                    req.Goal.Trim(),
                    allowedSet,
                    capability.Token,
                    AgentCapabilityAudience.AgentRuntime,
                    capability.ConnectionNonce,
                    MaxSteps: req.MaxSteps,
                    OwnerId: ownerId,
                    Unattended: true),
                hub,
                cancellationToken: ct).ConfigureAwait(false);

            await WriteJsonResponseAsync(stream, "200 OK", finished, AutomationApiJsonContext.Default.AgentRun, ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(segments[3], "batch", StringComparison.Ordinal))
        {
            var req = DeserializeBody(body, AutomationApiJsonContext.Default.AgentBatchApiRequest);
            if (req?.ProfileIds is not { Count: > 0 } || req.ProviderId == Guid.Empty || string.IsNullOrWhiteSpace(req.Goal))
            {
                await WriteJsonErrorAsync(stream, "400 Bad Request", "Fields 'profileIds', 'providerId', and 'goal' are required.", null, ct)
                    .ConfigureAwait(false);
                return;
            }

            var provider = await _agentRepository.GetProviderAsync(req.ProviderId, ct).ConfigureAwait(false);
            if (provider is null)
            {
                await WriteJsonErrorAsync(stream, "404 Not Found", $"Agent provider '{req.ProviderId:D}' not found.", null, ct).ConfigureAwait(false);
                return;
            }

            var allowedSet = ParseAllowedDomains(req.AllowAnyPublic, req.AllowedDomains);

            var orchestrator = new AgentOrchestrator(
                _llmProvider,
                runtime,
                _leaseCoordinator,
                _approvalStore,
                _agentRepository,
                _agentArtifactStore);
            var coordinator = new MultiProfileCoordinator(orchestrator, _agentRepository);

            var report = await coordinator.RunBatchAsync(
                new MultiProfileBatchRequest(
                    req.ProfileIds,
                    provider,
                    req.Goal.Trim(),
                    allowedSet,
                    MaxConcurrency: req.MaxConcurrency,
                    MaxStepsPerProfile: req.MaxSteps ?? provider.DefaultMaxSteps,
                    OwnerId: ownerId),
                async (parentRunId, profileId, workerCt) =>
                {
                    var opened = await OpenAgentSessionAsync(
                        profileId,
                        allowedSet,
                        req.AutoLaunchIfStopped,
                        req.Headless,
                        enableSidePanel: false,
                        workerCt).ConfigureAwait(false);
                    if (opened.Session is not { } active || opened.KillSwitch is not { } realKs)
                    {
                        // 单个环境打不开只计入该环境的结果，不影响同批其他环境。
                        throw new InvalidOperationException(opened.Error);
                    }

                    orchestrator.RegisterKillSwitch(realKs);

                    var hub = _hubFactory(realKs);
                    var scope = new AgentWorkerScope(new AgentRunCapability(authority, active), hub);
                    try
                    {
                        await hub.ConnectAsync(active.CdpWebSocketUrl!, workerCt).ConfigureAwait(false);
                    }
                    catch
                    {
                        await scope.DisposeAsync().ConfigureAwait(false);
                        throw;
                    }

                    var runReq = new AgentRunRequest(
                        profileId,
                        active.SessionId.ToString("D"),
                        active.SessionGeneration,
                        active.RelayIdentity!,
                        IsAgentControlledSession: true,
                        provider,
                        req.Goal.Trim(),
                        allowedSet,
                        scope.Capability.Token,
                        AgentCapabilityAudience.AgentRuntime,
                        scope.Capability.ConnectionNonce,
                        MaxSteps: req.MaxSteps,
                        ParentRunId: parentRunId,
                        OwnerId: ownerId,
                        Unattended: true);
                    return (runReq, hub, scope);
                },
                cancellationToken: ct).ConfigureAwait(false);

            await WriteJsonResponseAsync(stream, "200 OK", report, AutomationApiJsonContext.Default.MultiProfileBatchReport, ct).ConfigureAwait(false);
            return;
        }

        await WriteJsonErrorAsync(stream, "404 Not Found", "Unknown agent endpoint.", null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 取得一个可供 Agent 使用的受控会话：已在运行则核验其受控状态，未运行且调用方允许时以受控模式启动。
    /// </summary>
    /// <param name="profileId">目标环境标识。</param>
    /// <param name="allowedDomains">启动时绑定的允许域名集合。</param>
    /// <param name="autoLaunchIfStopped">环境未运行时是否自动启动。</param>
    /// <param name="headless">自动启动时是否使用无头模式。</param>
    /// <param name="enableSidePanel">是否要求会话带有 Agent 侧边栏。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>成功时返回会话与其中继闸门；否则两者为空，并给出应返回的 HTTP 状态、原因与可选内核退出码。</returns>
    private async Task<(ProfileSessionInfo? Session, AgentRelayKillSwitch? KillSwitch, string Status, string Error, int? ExitCode)> OpenAgentSessionAsync(
        Guid profileId,
        AllowedDomainSet allowedDomains,
        bool autoLaunchIfStopped,
        bool headless,
        bool enableSidePanel,
        CancellationToken ct)
    {
        var profile = await _profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return (null, null, "404 Not Found", $"Profile '{profileId:D}' not found.", null);
        }

        if (!_launcher.GetRunningSessions().TryGetValue(profileId, out var session))
        {
            if (!autoLaunchIfStopped)
            {
                return (null, null, "409 Conflict", $"Profile '{profile.Name}' is not running; start it as an Agent-controlled session or request auto-launch.", null);
            }

            if (enableSidePanel && !TryPrepareSidePanel(out var sidePanelError))
            {
                return (null, null, "503 Service Unavailable", sidePanelError, null);
            }

            var settings = await _settingsStore.LoadAsync(ct).ConfigureAwait(false);
            var kernel = _kernelLocator.Locate(settings.KernelPath);
            if (kernel is null)
            {
                return (null, null, "503 Service Unavailable", "No valid Chromium kernel detected.", null);
            }

            using var launchGuard = await _operationGate.AcquireAsync(profileId, ct).ConfigureAwait(false);
            var launched = await _launcher.LaunchAsync(
                profile,
                kernel,
                settings,
                new ProfileLaunchOptions(
                    EnableRemoteDebugging: true,
                    Headless: headless,
                    AgentControlled: true,
                    AgentAllowedDomains: allowedDomains,
                    EnableAgentSidePanel: enableSidePanel),
                ct).ConfigureAwait(false);
            if (!launched.Succeeded || launched.Session is null)
            {
                return (null, null, "409 Conflict", launched.ErrorMessage ?? "Failed to launch Agent-controlled session.", launched.ExitCode);
            }

            session = launched.Session;
        }

        if (string.IsNullOrWhiteSpace(session.CdpWebSocketUrl) || !session.IsAgentControlled || string.IsNullOrWhiteSpace(session.RelayIdentity))
        {
            return (null, null, "409 Conflict", $"Fail-closed: profile '{profile.Name}' is not running in Agent-controlled mode with Relay Kill Switch.", null);
        }

        if (enableSidePanel && !session.SidePanelEnabled)
        {
            return (null, null, "409 Conflict", $"Profile '{profile.Name}' is already running without the Agent side panel; stop it first.", null);
        }

        var killSwitch = _killSwitchRegistry.TryGetByRelayIdentity(session.RelayIdentity);
        if (killSwitch is null)
        {
            return (null, null, "409 Conflict", $"Fail-closed: real host AgentRelayKillSwitch '{session.RelayIdentity}' is not registered.", null);
        }

        return (session, killSwitch, "200 OK", string.Empty, null);
    }

    /// <summary>
    /// 启动带侧边栏的浏览器之前，确认这个宿主提供侧边栏，并注册侧边栏连回宿主所需的本机通信组件。
    /// </summary>
    /// <param name="error">无法提供侧边栏时返回给调用方的说明。</param>
    /// <returns>可以启动时返回 <see langword="true"/>。</returns>
    private bool TryPrepareSidePanel([NotNullWhen(false)] out string? error)
    {
        if (_sidePanelRegistrar is null)
        {
            error = "This host cannot provide the Agent side panel. Use the desktop app or launch without the side panel.";
            return false;
        }

        if (_sidePanelRegistrar.TryEnsureRegistered(out var registrationError))
        {
            error = null;
            return true;
        }

        error = registrationError ?? "Unable to register the Agent side panel on this computer.";
        return false;
    }

    /// <summary>
    /// 解析请求中的允许域名；两项都未填写时拒绝全部域名。
    /// </summary>
    /// <param name="allowAnyPublic">是否允许任意公网域名。</param>
    /// <param name="allowedDomains">显式允许的域名规则。</param>
    /// <returns>允许域名集合。</returns>
    private static AllowedDomainSet ParseAllowedDomains(bool allowAnyPublic, IReadOnlyList<string>? allowedDomains) =>
        allowAnyPublic
            ? AllowedDomainSet.AllowAnyPublicDomain
            : allowedDomains is { Count: > 0 }
                ? AllowedDomainSet.ParseStrict(allowedDomains)
                : AllowedDomainSet.DenyAll;

    /// <summary>
    /// 通过宿主唯一总闸 <see cref="BrowserToolRuntime"/> 统一派发全部受管浏览器会话动作，
    /// 集中执行能力令牌核验、单环境 <see cref="ProfileActionLease"/> 串行互斥、Agent 受控会话 Relay Kill Switch 检查、出网策略与统一审计。
    /// </summary>
    /// <typeparam name="T">动作返回值类型。</typeparam>
    /// <param name="stream">HTTP 响应流。</param>
    /// <param name="head">HTTP 请求头。</param>
    /// <param name="session">当前活动会话。</param>
    /// <param name="manifestToolName">工具清单规范名。</param>
    /// <param name="canonicalArgsJson">规范化参数 JSON（绝不含敏感密钥或 Cookie 明文）。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="navigationUrl">可选导航 URL。</param>
    /// <param name="isTier3">是否已完成 Tier 3 管理员入口二次核验。</param>
    /// <param name="action">底层受控执行委托。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>成功时返回 <c>(true, value)</c>；已被安全拦截并写出错误响应时返回 <c>(false, default)</c>。</returns>
    private async Task<(bool Succeeded, T? Value)> ExecuteManagedSessionToolAsync<T>(
        NetworkStream stream,
        ParsedHttpHead head,
        ProfileSessionInfo session,
        string manifestToolName,
        string canonicalArgsJson,
        string? targetId,
        string? navigationUrl,
        bool isTier3,
        Func<CancellationToken, Task<(T Value, string AuditSummary)>> action,
        CancellationToken ct)
    {
        var (succeeded, value, status, error) = await RunManagedSessionToolAsync(
            head.CapabilityToken,
            head.ConnectionNonce,
            session,
            manifestToolName,
            canonicalArgsJson,
            targetId,
            navigationUrl,
            isTier3,
            action,
            ct).ConfigureAwait(false);
        if (!succeeded)
        {
            await WriteJsonErrorAsync(stream, status, error, null, ct).ConfigureAwait(false);
            return (false, default);
        }

        return (true, value);
    }

    /// <summary>
    /// 受管会话动作总闸的核心流程，不写 HTTP 响应，可被多窗口广播并发调用：
    /// 核验能力令牌、独占动作租约、Relay Kill Switch 与出网策略，通过后执行动作并写入审计。
    /// </summary>
    /// <typeparam name="T">动作返回值类型。</typeparam>
    /// <param name="capabilityToken">绑定 <paramref name="session"/> 的能力令牌。</param>
    /// <param name="connectionNonce">连接防转交随机数。</param>
    /// <param name="session">当前活动会话。</param>
    /// <param name="manifestToolName">工具清单规范名。</param>
    /// <param name="canonicalArgsJson">规范化参数 JSON（绝不含敏感密钥或 Cookie 明文）。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="navigationUrl">可选导航 URL。</param>
    /// <param name="isTier3">是否已完成 Tier 3 管理员入口二次核验。</param>
    /// <param name="action">底层受控执行委托。</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="skipRoutineAudit">是否不逐条记录执行结果（拒绝仍会记录）。</param>
    /// <param name="enforcePublicEgress">是否强制按公网出网策略拦截本机回环与内网地址。</param>
    /// <returns>是否成功、动作返回值，以及被拒绝时应返回的 HTTP 状态与原因。</returns>
    private async Task<(bool Succeeded, T? Value, string Status, string Error)> RunManagedSessionToolAsync<T>(
        string? capabilityToken,
        string? connectionNonce,
        ProfileSessionInfo session,
        string manifestToolName,
        string canonicalArgsJson,
        string? targetId,
        string? navigationUrl,
        bool isTier3,
        Func<CancellationToken, Task<(T Value, string AuditSummary)>> action,
        CancellationToken ct,
        bool skipRoutineAudit = false,
        bool enforcePublicEgress = false)
    {
        BrowserToolRuntime? runtime;
        string ownerId;
        lock (_gate)
        {
            runtime = _toolRuntime;
            ownerId = _ownerId;
        }

        if (runtime is null)
        {
            return (false, default, "503 Service Unavailable", "Host BrowserToolRuntime is unavailable.");
        }

        if (string.IsNullOrWhiteSpace(capabilityToken) || string.IsNullOrWhiteSpace(connectionNonce))
        {
            _auditSink.Record(new AgentAuditRecord(
                DateTimeOffset.UtcNow,
                Guid.Empty,
                0,
                session.ProfileId,
                AgentCapabilityAudience.Api,
                ownerId,
                manifestToolName,
                isTier3 ? AgentToolTier.Tier3AdminOnly : AgentToolTier.Tier1Interaction,
                "denied",
                "capability_missing",
                ["api.capability.required"],
                $"Managed session tool '{manifestToolName}' requires X-Isles-Capability and X-Isles-Connection-Nonce."));
            return (false, default, "403 Forbidden", $"Managed browser action '{manifestToolName}' requires valid X-Isles-Capability and X-Isles-Connection-Nonce headers.");
        }

        var sessionIdStr = session.SessionId == Guid.Empty ? session.ProfileId.ToString("D") : session.SessionId.ToString("D");
        var isReadOnly = IsReadOnlyTool(manifestToolName);
        var leaseResult = await _leaseCoordinator.TryAcquireAsync(
            session.ProfileId,
            sessionIdStr,
            $"api:{connectionNonce}",
            isReadOnly ? ReadOnlyLeaseWait : ActionLeaseWait,
            ct).ConfigureAwait(false);

        if (!leaseResult.Succeeded || leaseResult.Lease is null)
        {
            _auditSink.Record(new AgentAuditRecord(
                DateTimeOffset.UtcNow,
                Guid.Empty,
                0,
                session.ProfileId,
                AgentCapabilityAudience.Api,
                ownerId,
                manifestToolName,
                isTier3 ? AgentToolTier.Tier3AdminOnly : AgentToolTier.Tier1Interaction,
                "denied",
                "action_lease_busy",
                ["api.lease.conflict"],
                leaseResult.ErrorMessage));
            return (false, default, "409 Conflict", leaseResult.ErrorMessage ?? "Profile action lease is currently held by an active Agent run or another operation.");
        }

        var lease = leaseResult.Lease;
        try
        {
            T? capturedValue = default;
            Exception? capturedException = null;

            var execReq = new AgentToolExecutionRequest(
                RunId: Guid.Empty,
                StepIndex: 0,
                ToolName: manifestToolName,
                CanonicalArgsJson: canonicalArgsJson,
                CapabilityToken: capabilityToken,
                Audience: AgentCapabilityAudience.Api,
                ConnectionNonce: connectionNonce,
                AgentMode: false,
                ProfileId: session.ProfileId,
                SessionId: sessionIdStr,
                IsAgentControlledSession: session.IsAgentControlled,
                SessionGeneration: session.SessionGeneration,
                RelayIdentity: session.RelayIdentity,
                TargetId: targetId ?? string.Empty,
                InitialUrl: string.Empty,
                RefId: null,
                DocumentEpoch: lease.DocumentEpoch,
                TargetAccessibleName: null,
                TargetRole: null,
                FormActionUrl: null,
                NavigationUrl: navigationUrl,
                AllowedDomains: AllowedDomainSet.AllowAnyPublicDomain,
                ActionLease: lease,
                RequireEntryPointAdminCheck: isTier3,
                SkipRoutineAudit: skipRoutineAudit,
                EnforcePublicEgress: enforcePublicEgress);

            var execRes = await runtime.ExecuteAsync(
                execReq,
                async innerCt =>
                {
                    if (isReadOnly)
                    {
                        // 总闸已确认没有其他任务占用该环境；读取和等待不改变页面，不必让后续操作排队。
                        _leaseCoordinator.Release(lease);
                    }

                    try
                    {
                        var (value, summary) = await action(innerCt).ConfigureAwait(false);
                        capturedValue = value;
                        return summary;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        capturedException = ex;
                        throw;
                    }
                },
                ct).ConfigureAwait(false);

            if (capturedException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(capturedException).Throw();
            }

            if (!execRes.Succeeded)
            {
                var status = execRes.ErrorCode is "action_lease_invalid" or "reobserve_required_after_resume"
                    ? "409 Conflict"
                    : "403 Forbidden";
                return (false, default, status, execRes.ErrorMessage ?? $"BrowserToolRuntime denied '{manifestToolName}' ({execRes.ErrorCode}).");
            }

            return (true, capturedValue, "200 OK", string.Empty);
        }
        finally
        {
            _leaseCoordinator.Release(lease);
        }
    }

    /// <summary>
    /// 判断工具是否只读取页面或等待，不会改变页面状态。
    /// </summary>
    /// <param name="manifestToolName">工具清单规范名。</param>
    /// <returns>只读返回 <see langword="true"/>。</returns>
    private static bool IsReadOnlyTool(string manifestToolName) =>
        manifestToolName is "list_tabs" or "observe_page" or "capture_screenshot" or "wait_for" or "cookies_export";

    /// <summary>使用恒定时间字节比对校验敏感请求头明文。</summary>
    /// <param name="candidate">调用方提供的请求头文本。</param>
    /// <param name="expectedBytes">服务端期望 UTF-8 字节。</param>
    /// <returns>一致返回 <see langword="true"/>。</returns>
    private static bool VerifyRawSecret(string? candidate, byte[] expectedBytes)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        var candidateBytes = Encoding.UTF8.GetBytes(candidate.Trim());
        return candidateBytes.Length == expectedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(candidateBytes, expectedBytes);
    }

    /// <summary>
    /// 对 Tier 3 管理员专属路由（raw CDP / eval / cookies）强制执行入口级能力令牌复核与脱敏审计（彻底移除 legacy bearer 旁路）。
    /// 必须携带有效且绑定本宿主实例、受众 <c>Api</c>、连接防转交随机数、环境、会话代次、中继身份及显式交互授权的 Tier 3 令牌。
    /// </summary>
    /// <param name="stream">响应流。</param>
    /// <param name="head">请求头。</param>
    /// <param name="session">目标活动会话。</param>
    /// <param name="toolName">对应工具清单规范名。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>允许放行返回 <see langword="true"/>，已写出 <c>403 Forbidden</c> 返回 <see langword="false"/>。</returns>
    private Task<bool> TryAuthorizeTier3EntryAsync(
        NetworkStream stream,
        ParsedHttpHead head,
        ProfileSessionInfo session,
        string toolName,
        CancellationToken ct) =>
        TryAuthorizeEntryAsync(stream, head, session, toolName, AgentToolTier.Tier3AdminOnly, ct);

    /// <summary>
    /// 在执行任何动作前，按所需权限级别核验调用方能力令牌并写入脱敏审计；Tier 3 额外要求显式交互授权。
    /// </summary>
    /// <param name="stream">响应流。</param>
    /// <param name="head">请求头。</param>
    /// <param name="session">令牌必须绑定的活动会话。</param>
    /// <param name="toolName">对应工具清单规范名。</param>
    /// <param name="tier">动作所需权限级别。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>允许放行返回 <see langword="true"/>，已写出 <c>403 Forbidden</c> 返回 <see langword="false"/>。</returns>
    private async Task<bool> TryAuthorizeEntryAsync(
        NetworkStream stream,
        ParsedHttpHead head,
        ProfileSessionInfo session,
        string toolName,
        AgentToolTier tier,
        CancellationToken ct)
    {
        var isTier3 = tier == AgentToolTier.Tier3AdminOnly;
        var rulePrefix = isTier3 ? "api.tier3" : "api.tier1";
        HmacAgentCapabilityAuthority? authority;
        string hostNonce;
        string ownerId;
        lock (_gate)
        {
            authority = _capabilityAuthority;
            hostNonce = _hostInstanceNonce;
            ownerId = _ownerId;
        }

        if (authority is null)
        {
            await WriteJsonErrorAsync(stream, "403 Forbidden", "Capability authority is unavailable.", null, ct).ConfigureAwait(false);
            return false;
        }

        var result = authority.Verify(
            head.CapabilityToken,
            new AgentCapabilityVerificationRequest(
                ExpectedAudience: AgentCapabilityAudience.Api,
                ExpectedHostInstanceNonce: hostNonce,
                ExpectedOwnerId: ownerId,
                ExpectedConnectionNonce: head.ConnectionNonce ?? string.Empty,
                RequiredTier: tier,
                ExpectedManifestVersion: AgentToolManifest.CurrentVersion,
                ExpectedProfileId: session.ProfileId,
                ExpectedSessionGeneration: session.SessionGeneration,
                ExpectedRelayIdentity: session.RelayIdentity,
                RequireInteractiveAuthorization: isTier3));

        if (!result.IsValid)
        {
            _auditSink.Record(new AgentAuditRecord(
                DateTimeOffset.UtcNow,
                Guid.Empty,
                0,
                session.ProfileId,
                AgentCapabilityAudience.Api,
                ownerId,
                toolName,
                tier,
                "denied",
                result.ErrorCode,
                [$"{rulePrefix}.entry_denied"],
                result.ErrorMessage));

            await WriteJsonErrorAsync(
                stream,
                "403 Forbidden",
                result.ErrorMessage ?? (isTier3 ? "Tier 3 admin capability token is required." : "A valid capability token is required."),
                null,
                ct).ConfigureAwait(false);
            return false;
        }

        _auditSink.Record(new AgentAuditRecord(
            DateTimeOffset.UtcNow,
            Guid.Empty,
            0,
            session.ProfileId,
            AgentCapabilityAudience.Api,
            ownerId,
            toolName,
            tier,
            "allowed",
            null,
            [$"{rulePrefix}.capability_verified"],
            $"{(isTier3 ? "Tier 3" : "Tier 1")} API '{toolName}' authorized via verified capability token."));
        return true;
    }

    /// <summary>
    /// 根据服务启动模式字符串与发现标志映射为规范的 <see cref="WorkspaceHostMode"/>。
    /// </summary>
    /// <param name="mode">启动模式字符串。</param>
    /// <param name="writeDiscoveryFile">是否发布发现文件。</param>
    /// <returns>规范宿主模式。</returns>
    private static WorkspaceHostMode ResolveHostMode(string mode, bool writeDiscoveryFile)
    {
        if (string.Equals(mode, "desktop", StringComparison.OrdinalIgnoreCase))
        {
            return WorkspaceHostMode.Desktop;
        }

        if (!writeDiscoveryFile || string.Equals(mode, "standalone", StringComparison.OrdinalIgnoreCase) || string.Equals(mode, "run", StringComparison.OrdinalIgnoreCase))
        {
            return WorkspaceHostMode.ExplicitStandalone;
        }

        return WorkspaceHostMode.CliServe;
    }

    /// <summary>
    /// 封装已完成解析的单条 HTTP 请求头数据结构。
    /// </summary>
    /// <param name="Method">大写 HTTP 方法名。</param>
    /// <param name="Path">规范路径。</param>
    /// <param name="Host">Host 头文本。</param>
    /// <param name="Authorization">Authorization 头文本。</param>
    /// <param name="CapabilityToken">可选进程能力令牌（<c>X-Isles-Capability</c>）。</param>
    /// <param name="ConnectionNonce">可选传输连接防转交随机数（<c>X-Isles-Connection-Nonce</c>）。</param>
    /// <param name="AdminToken">可选本地管理员票据签发凭证（<c>X-Isles-Admin-Token</c>）。</param>
    /// <param name="HasOriginHeader">是否携带 Origin 头。</param>
    /// <param name="ContentLength">声明的请求正文长度。</param>
    /// <param name="HasTransferEncoding">是否声明 Transfer-Encoding。</param>
    /// <param name="HasExpectContinue">是否声明 Expect: 100-continue。</param>
    /// <param name="PreReadBodyBytes">随首包一起读到的正文字节片段。</param>
    /// <param name="ErrorStatus">解析失败时的 HTTP 错误状态行；空字符串表示客户端空关闭。</param>
    /// <param name="ErrorMessage">解析失败时的错误说明。</param>
    private sealed record ParsedHttpHead(
        string Method,
        string Path,
        string? Host,
        string? Authorization,
        string? CapabilityToken,
        string? ConnectionNonce,
        string? AdminToken,
        bool HasOriginHeader,
        long ContentLength,
        bool HasTransferEncoding,
        bool HasExpectContinue,
        byte[] PreReadBodyBytes,
        string? ErrorStatus,
        string? ErrorMessage)
    {
        /// <summary>
        /// 构造客户端未发数据即关闭的哨兵结果。
        /// </summary>
        /// <returns>空关闭结果。</returns>
        public static ParsedHttpHead EmptyClose() =>
            new(string.Empty, string.Empty, null, null, null, null, null, false, 0, false, false, [], string.Empty, null);

        /// <summary>
        /// 构造带 HTTP 错误状态码与错误消息的解析失败结果。
        /// </summary>
        /// <param name="status">HTTP 状态行。</param>
        /// <param name="message">错误说明。</param>
        /// <returns>错误结果。</returns>
        public static ParsedHttpHead Error(string status, string message) =>
            new(string.Empty, string.Empty, null, null, null, null, null, false, 0, false, false, [], status, message);
    }
}
