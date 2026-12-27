using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Logging;
using IslesBrowser.Infrastructure.Networking;
using IslesBrowser.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 浏览器环境运行时会话管理器：按环境粒度的串行锁串联代理中继启动、出口 IP 地理探测、
/// 确定性指纹人格生成、匿名管道内核拉起以及取消/失败/停机/退出时的全量资源自动回收。
/// </summary>
public sealed class ProfileSessionManager : IProfileLauncher
{
    private static readonly TimeSpan DefaultEarlyExitCheckDelay = TimeSpan.FromMilliseconds(750);
    private static readonly TimeSpan DefaultGracefulStopTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan KillConfirmTimeout = TimeSpan.FromSeconds(2);

    private readonly IProxyRepository _proxies;
    private readonly ProfileKeyStore _keyStore;
    private readonly IKernelProcessLauncher _processLauncher;
    private readonly IProxyRelayFactory _relayFactory;
    private readonly IEgressIpLookupClient _egressLookup;
    private readonly ICdpEndpointResolver _cdpResolver;
    private readonly IProfileLeaseManager _leaseManager;
    private readonly IProfileRepository? _profileRepository;
    private readonly AgentRelayKillSwitchRegistry? _agentKillSwitches;
    private readonly IAgentAuditSink? _agentAuditSink;
    private readonly ISidePanelSessionProvisioner? _sidePanelProvisioner;
    private readonly TimeSpan _earlyExitCheckDelay;
    private readonly TimeSpan _gracefulStopTimeout;
    private readonly ILogger<ProfileSessionManager> _logger;
    private readonly ConcurrentDictionary<Guid, ManagedSession> _sessions = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _profileLocks = new();
    private readonly ConcurrentDictionary<Guid, long> _sessionGenerations = new();
    private readonly ConcurrentDictionary<Guid, byte> _launchingProfiles = new();
    private readonly ConcurrentDictionary<int, Guid> _reservedCdpPorts = new();
    private readonly ConcurrentDictionary<long, Task> _inflightLaunches = new();
    private readonly Lock _lifecycleLock = new();
    private CancellationTokenSource _launchCancelCts = new();
    private Task<bool>? _activeStopAllTask;
    private long _nextLaunchSeq;
    private bool _stoppingAll;
    private bool _disposed;

    /// <summary>
    /// 初始化浏览器会话管理器。
    /// </summary>
    /// <param name="proxies">
    /// 本地代理仓储（用于按需解密上游代理凭据）。
    /// </param>
    /// <param name="keyStore">
    /// 每环境独立的 32 字节 <c>os_crypt</c> 密钥存储器。
    /// </param>
    /// <param name="processLauncher">
    /// 可选匿名管道进程启动器（为空时使用默认 Windows 原生实现）。
    /// </param>
    /// <param name="relayFactory">
    /// 可选本地代理中继工厂（为空时使用默认回环 SOCKS5 工厂）。
    /// </param>
    /// <param name="egressLookup">
    /// 可选出口 IP 地理探测客户端（为空时使用默认 HTTP 客户端）。
    /// </param>
    /// <param name="logger">
    /// 可选诊断日志记录器。
    /// </param>
    /// <param name="earlyExitCheckDelay">
    /// 可选启动早期退出观察窗口时长（默认 750ms，供测试加速）。
    /// </param>
    /// <param name="gracefulStopTimeout">
    /// 可选优雅关闭窗口等待超时（默认 10s，供测试加速）。
    /// </param>
    /// <param name="cdpResolver">
    /// 可选本地回环 CDP 端点发现器（为空时使用默认 <see cref="CdpEndpointResolver"/>）。
    /// </param>
    /// <param name="leaseManager">
    /// 可选跨进程环境独占租约管理器（为空时默认基于 <see cref="ProfileKeyStore.LocksDirectory"/> 构造文件锁租约管理器）。
    /// </param>
    /// <param name="profileRepository">
    /// 可选浏览器环境仓储；提供时在获取跨进程租约后原子复核数据库记录仍存在，杜绝启动预读与跨进程删除交错重建孤儿目录。
    /// </param>
    /// <param name="agentKillSwitches">
    /// 可选进程内 Agent Relay Kill Switch 注册表（启用 Agent 受控会话时用于绑定真实 SOCKS5 出网闸门）。
    /// </param>
    /// <param name="agentAuditSink">
    /// 可选 Agent 审计日志接收器。
    /// </param>
    /// <param name="sidePanelProvisioner">
    /// 可选浏览器内零侵入 Agent 侧边栏（形态 2）会话级扩展物化与进程绑定器。
    /// </param>
    public ProfileSessionManager(
        IProxyRepository proxies,
        ProfileKeyStore keyStore,
        IKernelProcessLauncher? processLauncher = null,
        IProxyRelayFactory? relayFactory = null,
        IEgressIpLookupClient? egressLookup = null,
        ILogger<ProfileSessionManager>? logger = null,
        TimeSpan? earlyExitCheckDelay = null,
        TimeSpan? gracefulStopTimeout = null,
        ICdpEndpointResolver? cdpResolver = null,
        IProfileLeaseManager? leaseManager = null,
        IProfileRepository? profileRepository = null,
        AgentRelayKillSwitchRegistry? agentKillSwitches = null,
        IAgentAuditSink? agentAuditSink = null,
        ISidePanelSessionProvisioner? sidePanelProvisioner = null)
    {
        _proxies = proxies ?? throw new ArgumentNullException(nameof(proxies));
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
        _processLauncher = processLauncher ?? new Win32KernelProcessLauncher();
        _relayFactory = relayFactory ?? new LocalSocks5RelayFactory();
        _egressLookup = egressLookup ?? new HttpEgressIpLookupClient();
        _cdpResolver = cdpResolver ?? new CdpEndpointResolver();
        _leaseManager = leaseManager ?? new FileProfileLeaseManager(keyStore.LocksDirectory);
        _profileRepository = profileRepository;
        _agentKillSwitches = agentKillSwitches;
        _agentAuditSink = agentAuditSink;
        _sidePanelProvisioner = sidePanelProvisioner;
        _logger = logger ?? NullLogger<ProfileSessionManager>.Instance;
        _earlyExitCheckDelay = earlyExitCheckDelay ?? DefaultEarlyExitCheckDelay;
        _gracefulStopTimeout = gracefulStopTimeout ?? DefaultGracefulStopTimeout;
    }

    /// <inheritdoc />
    public event EventHandler? SessionsChanged;

    /// <inheritdoc />
    public IReadOnlyDictionary<Guid, ProfileSessionInfo> GetRunningSessions()
    {
        var snapshot = new Dictionary<Guid, ProfileSessionInfo>();
        foreach (var (id, managed) in _sessions)
        {
            if (managed.IsAlive)
            {
                snapshot[id] = managed.Info;
            }
        }

        return snapshot;
    }

    /// <inheritdoc />
    public bool IsRunning(Guid profileId) =>
        _sessions.TryGetValue(profileId, out var managed) && managed.IsAlive;

    /// <inheritdoc />
    public bool IsLaunching(Guid profileId) =>
        _launchingProfiles.ContainsKey(profileId);

    /// <inheritdoc />
    public Task<ProfileLaunchResult> LaunchAsync(
        BrowserProfile profile,
        KernelInfo kernel,
        AppSettings settings,
        string? initialUrl = null,
        CancellationToken cancellationToken = default)
    {
        var options = string.IsNullOrWhiteSpace(initialUrl)
            ? null
            : new ProfileLaunchOptions(InitialUrl: initialUrl);
        return LaunchAsync(profile, kernel, settings, options, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ProfileLaunchResult> LaunchAsync(
        BrowserProfile profile,
        KernelInfo kernel,
        AppSettings settings,
        ProfileLaunchOptions? options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(settings);
        options?.Validate();

        var agentControlled = options?.AgentControlled == true;
        var sidePanelRequested = options?.EnableAgentSidePanel == true;
        var cdpRequested = agentControlled || (options?.EnableRemoteDebugging switch
        {
            true => true,
            false => false,
            null => options?.RemoteDebuggingPort.HasValue == true || settings.EnableRemoteDebugging,
        });
        var requestedCdpPort = cdpRequested ? (options?.RemoteDebuggingPort ?? 0) : (int?)null;
        var initialUrl = options?.InitialUrl;
        var headless = options?.Headless ?? false;

        long launchSeq;
        TaskCompletionSource launchCompletion;
        CancellationToken shutdownToken;
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stoppingAll)
            {
                return new ProfileLaunchResult(false, null, "Session manager is shutting down.");
            }

            launchSeq = Interlocked.Increment(ref _nextLaunchSeq);
            launchCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _inflightLaunches[launchSeq] = launchCompletion.Task;
            shutdownToken = _launchCancelCts.Token;
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdownToken);
        var effectiveCt = linkedCts.Token;

        try
        {
            var gate = _profileLocks.GetOrAdd(profile.Id, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(effectiveCt).ConfigureAwait(false);
            try
            {
                if (IsShuttingDownOrDisposed())
                {
                    ObjectDisposedException.ThrowIf(IsDisposed(), this);
                    return new ProfileLaunchResult(false, null, "Session manager is shutting down.");
                }

                if (_sessions.TryGetValue(profile.Id, out var existing))
                {
                    if (existing.IsAlive)
                    {
                        if (existing.IsPendingCleanup)
                        {
                            return new ProfileLaunchResult(
                                false,
                                null,
                                "Profile still has an unterminated process from a previous failed launch. Wait for it to exit or stop it before relaunching.");
                        }

                        if (agentControlled && !existing.Info.IsAgentControlled)
                        {
                            return new ProfileLaunchResult(
                                false,
                                null,
                                "Profile is already running as a standard non-Agent session. Stop it first before launching an Agent-controlled session.");
                        }

                        if (!agentControlled && existing.Info.IsAgentControlled)
                        {
                            // Agent 会话的网络仅在任务运行期间放行，复用它会得到一个打不开网页的窗口。
                            return new ProfileLaunchResult(
                                false,
                                null,
                                "Profile is already open in agent mode, where the network only works while an agent run is active. Close it first, then launch it normally.");
                        }

                        if (sidePanelRequested && !existing.Info.SidePanelEnabled)
                        {
                            return new ProfileLaunchResult(
                                false,
                                null,
                                "Profile is already running without the Agent Side Panel enabled. Stop it first before relaunching with Side Panel.");
                        }

                        if (cdpRequested && existing.Info.CdpPort is null)
                        {
                            return new ProfileLaunchResult(
                                false,
                                null,
                                "Profile is already running without CDP enabled. Stop it and relaunch with CDP.");
                        }

                        if (options?.EnableRemoteDebugging == false && existing.Info.CdpPort is not null)
                        {
                            return new ProfileLaunchResult(
                                false,
                                null,
                                $"Profile is already running with CDP enabled on port {existing.Info.CdpPort}. Stop it first before relaunching with --no-cdp.");
                        }

                        if (requestedCdpPort is > 0 && existing.Info.CdpPort != requestedCdpPort)
                        {
                            return new ProfileLaunchResult(
                                false,
                                null,
                                $"Profile is already running on CDP port {existing.Info.CdpPort} instead of requested port {requestedCdpPort}.");
                        }

                        return new ProfileLaunchResult(true, existing.Info with { ReusedExisting = true });
                    }

                    _sessions.TryRemove(new KeyValuePair<Guid, ManagedSession>(profile.Id, existing));
                    await existing.DisposeOnceAsync().ConfigureAwait(false);
                }

                var profileLease = _leaseManager.TryAcquire(profile.Id);
                if (profileLease is null)
                {
                    return new ProfileLaunchResult(
                        false,
                        null,
                        "Profile is currently active or locked by another Isles Browser process.");
                }

                var reservedExplicitCdpPort = false;
                if (requestedCdpPort is > 0)
                {
                    if (!_reservedCdpPorts.TryAdd(requestedCdpPort.Value, profile.Id))
                    {
                        profileLease.Dispose();
                        return new ProfileLaunchResult(
                            false,
                            null,
                            $"Local CDP port {requestedCdpPort.Value} is already reserved by another launching profile.");
                    }

                    reservedExplicitCdpPort = true;
                    foreach (var (_, active) in _sessions)
                    {
                        if (active.IsAlive &&
                            (active.Info.CdpPort == requestedCdpPort.Value ||
                             active.ReservedExplicitCdpPort == requestedCdpPort.Value))
                        {
                            _reservedCdpPorts.TryRemove(new KeyValuePair<int, Guid>(requestedCdpPort.Value, profile.Id));
                            profileLease.Dispose();
                            return new ProfileLaunchResult(
                                false,
                                null,
                                $"Local CDP port {requestedCdpPort.Value} is already in use by another running profile.");
                        }
                    }

                    if (!IsLoopbackPortFree(requestedCdpPort.Value))
                    {
                        _reservedCdpPorts.TryRemove(new KeyValuePair<int, Guid>(requestedCdpPort.Value, profile.Id));
                        profileLease.Dispose();
                        return new ProfileLaunchResult(
                            false,
                            null,
                            $"Local CDP port {requestedCdpPort.Value} is already in use by another program. Choose a different port or close that program.");
                    }
                }

                _launchingProfiles[profile.Id] = 0;
                var sessionId = Guid.NewGuid();
                IProxyRelay? relay = null;
                IProxyRelay? upstreamProxyRelay = null;
                AgentRelayKillSwitch? agentKillSwitch = null;
                string? relayIdentity = null;
                var sidePanelProvisioned = false;
                IKernelProcess? process = null;
                byte[]? osCryptKey = null;
                var handedOff = false;

                try
                {
                    // 0. 持有跨进程独占租约后复核数据库记录仍存在，杜绝启动预读与跨进程删除交错重建目录与孤儿进程。
                    if (_profileRepository is not null)
                    {
                        var latestProfile = await _profileRepository.GetByIdAsync(profile.Id, effectiveCt).ConfigureAwait(false);
                        if (latestProfile is null)
                        {
                            return new ProfileLaunchResult(false, null, "Profile not found or was deleted before launch.");
                        }

                        profile = latestProfile;
                    }

                    // 1. 若环境绑定了上游代理，先在 127.0.0.1 随机端口拉起本地 SOCKS5 中继。
                    if (profile.ProxyId is Guid proxyId)
                    {
                        var creds = await _proxies.GetCredentialsByIdAsync(proxyId, effectiveCt).ConfigureAwait(false);
                        if (creds is null)
                        {
                            InfrastructureLog.LaunchBoundProxyMissing(_logger, profile.Id, proxyId);
                            return new ProfileLaunchResult(false, null, "Bound proxy was not found in the local store.");
                        }

                        upstreamProxyRelay = _relayFactory.Create(creds);
                        upstreamProxyRelay.Start();
                    }

                    // 2. 通过本地中继（或直连）探测出口公网 IP、时区与经纬度；查询不完整时以该代理最近一次已知出口信息补全。
                    var egress = await ResolveEgressAsync(profile, settings.IpLookupUrl, upstreamProxyRelay?.Port, effectiveCt).ConfigureAwait(false);
                    var regionUnknown = !HasEgressRegion(egress) && !IsRegionPinned(profile.FingerprintOverrides);
                    if (regionUnknown)
                    {
                        InfrastructureLog.EgressRegionUnknown(_logger, profile.Id);
                        if (profile.ProxyId is not null && !string.IsNullOrWhiteSpace(settings.IpLookupUrl))
                        {
                            // 地区未知时继续启动会让默认美国人格经其他国家的出口访问网站，直接暴露伪装。
                            return new ProfileLaunchResult(
                                false,
                                null,
                                "The exit region of the bound proxy could not be determined and no earlier check is stored, so time zone and language cannot be matched to it. Check the proxy and try again, or set a region in the fingerprint settings.");
                        }
                    }

                    // 2b. 若为 Agent 受控会话，以独立 Kill Switch + Pinned-IP AgentEgressRelay 作为唯一浏览器出网中继（默认闭合直至任务签发心跳）。
                    if (agentControlled)
                    {
                        relayIdentity = $"agent-relay-{profile.Id:N}-{sessionId:N}";
                        agentKillSwitch = new AgentRelayKillSwitch(relayIdentity, profile.Id);
                        var agentRelay = new AgentEgressRelay(
                            agentKillSwitch,
                            options?.AgentAllowedDomains ?? AllowedDomainSet.DenyAll,
                            _agentAuditSink,
                            upstreamSocks5Relay: upstreamProxyRelay);
                        agentRelay.Start();
                        relay = agentRelay;
                        upstreamProxyRelay = null;
                        _agentKillSwitches?.Register(agentKillSwitch);
                    }
                    else
                    {
                        relay = upstreamProxyRelay;
                        upstreamProxyRelay = null;
                    }

                    // 3. 读取或首次生成本环境专属的 32 字节 os_crypt 密钥，并构建通过强校验的指纹人格 JSON。
                    osCryptKey = await _keyStore.GetOrCreateKeyAsync(profile.Id, effectiveCt).ConfigureAwait(false);
                    var persona = FingerprintPersonaGenerator.Generate(profile, kernel.Version, egress);
                    var fingerprintJson = FingerprintPersonaGenerator.ToKernelJson(persona);

                    if (!FingerprintPersonaGenerator.ValidateKernelJson(fingerprintJson, out var validationError))
                    {
                        InfrastructureLog.FingerprintValidationFailed(_logger, profile.Id, validationError);
                        return new ProfileLaunchResult(false, null, $"Fingerprint config validation failed: {validationError}");
                    }

                    var userDataDir = _keyStore.GetUserDataDirectory(profile.Id);
                    Directory.CreateDirectory(userDataDir);

                    // 非破坏性同步该环境的预置书签到 Default/Bookmarks（受管 Isles Presets 文件夹，保留用户手动书签）；
                    // 若既有 Bookmarks 文件损坏、结构异常或被独占锁定则 Fail-Closed 跳过写入并保留原字节，不影响启动。
                    try
                    {
                        ChromiumBookmarksSeeder.Seed(userDataDir, profile.Bookmarks);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
                    {
                        InfrastructureLog.BookmarksSeedSkipped(_logger, ex, profile.Id);
                    }

                    try
                    {
                        ChromiumWindowPlacementSeeder.Seed(userDataDir, persona);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        InfrastructureLog.WindowPlacementSeedSkipped(_logger, ex, profile.Id);
                    }

                    var effectiveStartupUrls = ResolveEffectiveStartupUrls(initialUrl, options?.AdditionalStartupUrls, profile.StartupUrls);
                    var extensionCandidates = new List<string>();
                    if (profile.ExtensionPaths is not null)
                    {
                        extensionCandidates.AddRange(profile.ExtensionPaths);
                    }

                    if (options?.AdditionalExtensionPaths is not null)
                    {
                        extensionCandidates.AddRange(options.AdditionalExtensionPaths);
                    }

                    var sessionGeneration = _sessionGenerations.AddOrUpdate(profile.Id, 1, static (_, g) => g + 1);
                    if (sidePanelRequested)
                    {
                        if (_sidePanelProvisioner is null)
                        {
                            return new ProfileLaunchResult(false, null, "This host cannot provide the Agent side panel. Use the desktop app or launch without the side panel.");
                        }

                        var provisionedPath = _sidePanelProvisioner.ProvisionSessionExtension(profile.Id, sessionId, relayIdentity, sessionGeneration);
                        if (string.IsNullOrWhiteSpace(provisionedPath))
                        {
                            return new ProfileLaunchResult(false, null, "Agent Side Panel extension assets could not be provisioned.");
                        }

                        sidePanelProvisioned = true;
                        extensionCandidates.Add(provisionedPath);
                    }

                    var effectiveExtensions = ProfileExtensionValidator.NormalizeExtensionPaths(extensionCandidates);
                    if (!ProfileExtensionValidator.ValidateExistingExtensionDirectories(effectiveExtensions, out var extensionError))
                    {
                        return new ProfileLaunchResult(false, null, extensionError);
                    }

                    effectiveCt.ThrowIfCancellationRequested();
                    if (IsShuttingDownOrDisposed())
                    {
                        return new ProfileLaunchResult(false, null, "Session manager is shutting down.");
                    }

                    if (cdpRequested)
                    {
                        _cdpResolver.PrepareBeforeLaunch(userDataDir);
                    }

                    // 4. 创建子进程前先落盘启动未完成标记，拉起内核后立即强一致登记子进程 PID（任何登记 I/O 失败均不得静默报成功）。
                    profileLease.MarkLaunching();

                    process = agentControlled
                        ? _processLauncher.StartWithPipes(
                            kernel.ExecutablePath,
                            userDataDir,
                            fingerprintJson,
                            osCryptKey,
                            relay?.Port,
                            effectiveStartupUrls,
                            requestedCdpPort,
                            headless,
                            effectiveExtensions,
                            agentStrictEgress: true)
                        : effectiveExtensions is { Count: > 0 }
                        ? _processLauncher.StartWithPipes(
                            kernel.ExecutablePath,
                            userDataDir,
                            fingerprintJson,
                            osCryptKey,
                            relay?.Port,
                            effectiveStartupUrls,
                            requestedCdpPort,
                            headless,
                            effectiveExtensions)
                        : effectiveStartupUrls is { Count: > 1 }
                        ? _processLauncher.StartWithPipes(
                            kernel.ExecutablePath,
                            userDataDir,
                            fingerprintJson,
                            osCryptKey,
                            relay?.Port,
                            effectiveStartupUrls,
                            requestedCdpPort,
                            headless)
                        : _processLauncher.StartWithPipes(
                            kernel.ExecutablePath,
                            userDataDir,
                            fingerprintJson,
                            osCryptKey,
                            relay?.Port,
                            effectiveStartupUrls is { Count: 1 } ? effectiveStartupUrls[0] : null,
                            requestedCdpPort,
                            headless);

                    profileLease.AttachProcess(process.ProcessId);

                    // 5. 短暂观察早期退出（如配置被内核拒绝导致立即退出码 78）；若期间取消则在 finally 中强杀进程并释放中继。
                    if (_earlyExitCheckDelay > TimeSpan.Zero)
                    {
                        await Task.Delay(_earlyExitCheckDelay, effectiveCt).ConfigureAwait(false);
                    }

                    if (IsProcessConfirmedExited(process))
                    {
                        var exitCode = TryGetProcessExitCode(process);
                        var errMsg = exitCode == KernelSwitches.ConfigRejectedExitCode
                            ? "Kernel rejected the fingerprint configuration (exit code 78)."
                            : $"Kernel process exited immediately with code {exitCode}.";
                        InfrastructureLog.KernelExitedEarly(_logger, profile.Id, exitCode);
                        return new ProfileLaunchResult(false, null, errMsg, exitCode);
                    }

                    CdpEndpointInfo? cdpEndpoint = null;
                    if (cdpRequested)
                    {
                        cdpEndpoint = await _cdpResolver.WaitForEndpointAsync(
                            userDataDir,
                            requestedCdpPort!.Value,
                            process,
                            effectiveCt).ConfigureAwait(false);

                        if (IsProcessConfirmedExited(process))
                        {
                            var exitCode = TryGetProcessExitCode(process);
                            var errMsg = exitCode == KernelSwitches.ConfigRejectedExitCode
                                ? "Kernel rejected the fingerprint configuration (exit code 78)."
                                : $"Kernel process exited before CDP became ready (code {exitCode}).";
                            InfrastructureLog.KernelExitedEarly(_logger, profile.Id, exitCode);
                            return new ProfileLaunchResult(false, null, errMsg, exitCode);
                        }

                        if (cdpEndpoint is null)
                        {
                            InfrastructureLog.CdpDiscoveryTimedOut(_logger, profile.Id);
                            return new ProfileLaunchResult(false, null, "Timed out waiting for local CDP endpoint to become ready.");
                        }
                    }

                    if (sidePanelProvisioned && _sidePanelProvisioner is not null)
                    {
                        _sidePanelProvisioner.BindSessionProcess(profile.Id, sessionId, process.ProcessId, cdpEndpoint?.WebSocketUrl);
                    }

                    var info = new ProfileSessionInfo(
                        profile.Id,
                        process.ProcessId,
                        kernel.Version,
                        relay?.Port,
                        persona.WebRtcPublicIp,
                        persona.Timezone,
                        persona.Locale,
                        DateTimeOffset.UtcNow,
                        cdpEndpoint?.Port,
                        cdpEndpoint?.HttpUrl,
                        cdpEndpoint?.WebSocketUrl,
                        SessionId: sessionId,
                        ReusedExisting: false,
                        IsAgentControlled: agentControlled,
                        RelayIdentity: relayIdentity,
                        SidePanelEnabled: sidePanelProvisioned,
                        SessionGeneration: sessionGeneration,
                        StartupWarning: DescribeEgressGap(regionUnknown, egress, profile.FingerprintOverrides));

                    var capturedRelayId = relayIdentity;
                    var capturedSidePanel = sidePanelProvisioned;
                    var managed = new ManagedSession(
                        info,
                        process,
                        relay,
                        profileLease,
                        isPendingCleanup: false,
                        reservedExplicitCdpPort: requestedCdpPort is > 0 ? requestedCdpPort : null,
                        onCleanup: () =>
                        {
                            if (!string.IsNullOrWhiteSpace(capturedRelayId))
                            {
                                _agentKillSwitches?.UnregisterAndRevoke(capturedRelayId, "session_stopped");
                            }

                            if (capturedSidePanel)
                            {
                                _sidePanelProvisioner?.ReleaseSession(profile.Id, sessionId);
                            }
                        });

                    // 在全局生命周期锁内原子核查停机/销毁标记并登记会话，杜绝与 StopAllAsync / Dispose 竞态逃逸。
                    bool registered;
                    lock (_lifecycleLock)
                    {
                        if (_disposed || _stoppingAll)
                        {
                            registered = false;
                        }
                        else
                        {
                            registered = _sessions.TryAdd(profile.Id, managed);
                        }
                    }

                    if (!registered)
                    {
                        if (IsShuttingDownOrDisposed())
                        {
                            return new ProfileLaunchResult(false, null, "Session manager is shutting down.");
                        }

                        return _sessions.TryGetValue(profile.Id, out var raceWinner) && raceWinner.IsAlive
                            ? new ProfileLaunchResult(true, raceWinner.Info with { ReusedExisting = true })
                            : new ProfileLaunchResult(false, null, "Profile session state changed concurrently.");
                    }

                    // 交接所有权给受管会话集合；先完成交接再挂载 Exited 事件，避免交接前误触发重复释放。
                    handedOff = true;
                    process = null;
                    relay = null;
                    profileLease = null;

                    managed.Process.Exited += (_, _) => OnProcessExited(profile.Id, managed);

                    if (!managed.IsAlive)
                    {
                        OnProcessExited(profile.Id, managed);
                        return new ProfileLaunchResult(false, null, "Kernel process terminated shortly after launch.");
                    }

                    InfrastructureLog.ProfileLaunched(
                        _logger,
                        profile.Id,
                        info.ProcessId,
                        info.KernelVersion,
                        info.Timezone);
                    RaiseSessionsChanged();
                    return new ProfileLaunchResult(true, info);
                }
                catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    return new ProfileLaunchResult(false, null, "Launch canceled because session manager is shutting down.");
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or PlatformNotSupportedException or CryptographicException)
                {
                    InfrastructureLog.ProfileLaunchFailed(_logger, ex, profile.Id);
                    return new ProfileLaunchResult(false, null, ex.Message);
                }
                finally
                {
                    try
                    {
                        if (osCryptKey is not null)
                        {
                            CryptographicOperations.ZeroMemory(osCryptKey);
                        }

                        if (!handedOff)
                        {
                            if (!string.IsNullOrWhiteSpace(relayIdentity))
                            {
                                _agentKillSwitches?.UnregisterAndRevoke(relayIdentity, "launch_aborted");
                            }

                            if (sidePanelProvisioned)
                            {
                                _sidePanelProvisioner?.ReleaseSession(profile.Id, sessionId);
                            }

                            if (upstreamProxyRelay is not null)
                            {
                                await upstreamProxyRelay.DisposeAsync().ConfigureAwait(false);
                            }

                            await CleanupUnownedResourcesOrRetainAsync(
                                profile.Id,
                                kernel.Version,
                                requestedCdpPort,
                                process,
                                relay,
                                profileLease).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        if (reservedExplicitCdpPort && requestedCdpPort is > 0)
                        {
                            _reservedCdpPorts.TryRemove(new KeyValuePair<int, Guid>(requestedCdpPort.Value, profile.Id));
                        }

                        _launchingProfiles.TryRemove(profile.Id, out _);
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        }
        finally
        {
            _inflightLaunches.TryRemove(launchSeq, out _);
            launchCompletion.TrySetResult();
        }
    }

    /// <inheritdoc />
    public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        StopAsync(profileId, expectedSessionId: null, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> StopAsync(Guid profileId, Guid? expectedSessionId, CancellationToken cancellationToken = default) =>
        await StopWithOutcomeAsync(profileId, expectedSessionId, cancellationToken).ConfigureAwait(false) == ProfileStopOutcome.Stopped;

    /// <inheritdoc />
    public async Task<ProfileStopOutcome> StopWithOutcomeAsync(
        Guid profileId,
        Guid? expectedSessionId = null,
        CancellationToken cancellationToken = default)
    {
        var gate = _profileLocks.GetOrAdd(profileId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_sessions.TryGetValue(profileId, out var managed))
            {
                return ProfileStopOutcome.NotRunning;
            }

            if (!managed.IsAlive)
            {
                _sessions.TryRemove(new KeyValuePair<Guid, ManagedSession>(profileId, managed));
                await managed.DisposeOnceAsync().ConfigureAwait(false);
                RaiseSessionsChanged();
                return ProfileStopOutcome.NotRunning;
            }

            if (expectedSessionId.HasValue && managed.Info.SessionId != expectedSessionId.Value)
            {
                return ProfileStopOutcome.SessionMismatch;
            }

            // 标记显式停止中，防止 Exited 回调在 WaitForExitAsync 完成前并发释放底层 Process 句柄。
            managed.BeginExplicitStop();
            var completedTermination = false;
            try
            {
                var terminated = await TerminateProcessAsync(managed, cancellationToken).ConfigureAwait(false);
                if (!terminated)
                {
                    InfrastructureLog.ProfileTerminateFailed(_logger, managed.Info.ProcessId, profileId);
                    return ProfileStopOutcome.Failed;
                }

                completedTermination = true;
                _sessions.TryRemove(new KeyValuePair<Guid, ManagedSession>(profileId, managed));
                await managed.DisposeOnceAsync().ConfigureAwait(false);
                InfrastructureLog.ProfileStopped(_logger, profileId, managed.Info.ProcessId);
                RaiseSessionsChanged();
                return ProfileStopOutcome.Stopped;
            }
            finally
            {
                if (!completedTermination)
                {
                    managed.EndExplicitStop();
                    if (!managed.IsAlive)
                    {
                        OnProcessExited(profileId, managed);
                    }
                }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> StopAllAsync(CancellationToken cancellationToken = default)
    {
        Task<bool> stopTask;
        CancellationTokenSource? oldCtsToRun = null;
        Task[]? inflightToRun = null;
        TaskCompletionSource<bool>? tcsToRun = null;

        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return _sessions.IsEmpty;
            }

            if (_activeStopAllTask is null or { IsCompleted: true })
            {
                _stoppingAll = true;
                oldCtsToRun = _launchCancelCts;
                _launchCancelCts = new CancellationTokenSource();
                inflightToRun = _inflightLaunches.Values.ToArray();
                tcsToRun = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _activeStopAllTask = tcsToRun.Task;
            }

            stopTask = _activeStopAllTask;
        }

        if (tcsToRun is not null)
        {
            _ = RunStopAllCoreAsync(oldCtsToRun!, inflightToRun!, tcsToRun);
        }

        // 调用方取消仅解除自身等待，绝不提前放行 _stoppingAll 也不中断正在排空的关闭任务。
        return await stopTask.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 拒绝新启动、取消并限时等待所有在途启动与进行中的批量停机任务完成，随后优雅关闭全部已登记受管浏览器窗口与本地代理中继。
    /// </summary>
    public void Dispose()
    {
        CancellationTokenSource ctsToCancel;
        Task[] inflight;
        Task? activeStop;
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stoppingAll = true;
            ctsToCancel = _launchCancelCts;
            inflight = _inflightLaunches.Values.ToArray();
            activeStop = _activeStopAllTask;
        }

        try
        {
            ctsToCancel.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        if (activeStop is not null)
        {
            try
            {
                activeStop.Wait(_gracefulStopTimeout + KillConfirmTimeout);
            }
            catch (AggregateException)
            {
            }
        }

        if (inflight.Length > 0)
        {
            try
            {
                Task.WhenAll(inflight).Wait(_gracefulStopTimeout);
            }
            catch (AggregateException)
            {
            }
        }

        var snapshot = _sessions.ToArray();

        // 先向全部浏览器发出关闭请求再共用一个等待时限，避免多个环境逐个耗尽优雅退出时间。
        foreach (var (_, managed) in snapshot)
        {
            managed.BeginExplicitStop();
            if (!managed.IsAlive)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(managed.Info.CdpWebSocketUrl))
            {
                try
                {
                    _cdpResolver.TryCloseGracefullyAsync(managed.Info.CdpWebSocketUrl, CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or OperationCanceledException)
                {
                }
            }

            TryCloseMainWindow(managed.Process);
        }

        var closeWait = Stopwatch.StartNew();
        foreach (var (profileId, managed) in snapshot)
        {
            var confirmedExited = false;
            try
            {
                if (managed.IsAlive)
                {
                    var remaining = _gracefulStopTimeout - closeWait.Elapsed;
                    if (!managed.Process.WaitForExit(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero) && managed.IsAlive)
                    {
                        TryKillProcess(managed.Process, profileId);
                        managed.Process.WaitForExit(KillConfirmTimeout);
                    }
                }

                confirmedExited = IsProcessConfirmedExited(managed.Process);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ObjectDisposedException)
            {
                InfrastructureLog.DisposalShutdownError(_logger, ex, profileId);
                confirmedExited = IsProcessConfirmedExited(managed.Process);
            }
            finally
            {
                if (confirmedExited)
                {
                    _sessions.TryRemove(new KeyValuePair<Guid, ManagedSession>(profileId, managed));
                    try
                    {
                        managed.DisposeOnceAsync().GetAwaiter().GetResult();
                    }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
                    {
                        InfrastructureLog.DisposalShutdownError(_logger, ex, profileId);
                    }
                }
                else
                {
                    // 强杀失败或无法确认退出：保留可追踪的进程句柄、代理中继与跨进程租约，待真实退出时经 Exited 回调自动释放。
                    InfrastructureLog.ProfileTerminateFailed(_logger, managed.Info.ProcessId, profileId);
                    managed.EndExplicitStop();
                    if (!managed.IsAlive)
                    {
                        OnProcessExited(profileId, managed);
                    }
                }
            }
        }

        ctsToCancel.Dispose();
    }

    /// <summary>
    /// 执行共享的单次全量停机流程：取消并等待所有在途启动结束后，逐一停止已登记会话；先在锁内重置 <c>_activeStopAllTask</c> 与 <c>_stoppingAll</c> 再通知完成，彻底避免同步快路径覆盖已完成任务。
    /// </summary>
    /// <param name="oldCts">本次停机接管的启动取消令牌源。</param>
    /// <param name="initialInflight">停机瞬间快照的所有在途启动任务。</param>
    /// <param name="completion">对外暴露的共享停机结果完成源。</param>
    /// <returns>共享停机任务。</returns>
    private async Task RunStopAllCoreAsync(
        CancellationTokenSource oldCts,
        Task[] initialInflight,
        TaskCompletionSource<bool> completion)
    {
        var allStopped = true;
        try
        {
            await oldCts.CancelAsync().ConfigureAwait(false);
            if (initialInflight.Length > 0)
            {
                await Task.WhenAll(initialInflight).ConfigureAwait(false);
            }

            var ids = _sessions.Keys.ToArray();
            if (ids.Length > 0)
            {
                var results = await Task.WhenAll(
                    ids.Select(id => StopAsync(id, expectedSessionId: null, CancellationToken.None))).ConfigureAwait(false);
                allStopped = results.All(static stopped => stopped) && _sessions.IsEmpty;
            }
            else
            {
                allStopped = _sessions.IsEmpty;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            allStopped = false;
        }
        finally
        {
            oldCts.Dispose();
            lock (_lifecycleLock)
            {
                if (ReferenceEquals(_activeStopAllTask, completion.Task))
                {
                    _activeStopAllTask = null;
                }

                if (!_disposed)
                {
                    _stoppingAll = false;
                }
            }

            completion.TrySetResult(allStopped);
        }
    }

    /// <summary>
    /// 判断管理器当前是否已进入停机或已释放状态。
    /// </summary>
    /// <returns>处于停机或释放态返回 <see langword="true"/>。</returns>
    private bool IsShuttingDownOrDisposed()
    {
        lock (_lifecycleLock)
        {
            return _disposed || _stoppingAll;
        }
    }

    /// <summary>
    /// 判断管理器是否已被释放。
    /// </summary>
    /// <returns>已释放返回 <see langword="true"/>。</returns>
    private bool IsDisposed()
    {
        lock (_lifecycleLock)
        {
            return _disposed;
        }
    }

    /// <summary>
    /// 处理浏览器主进程自行退出事件；若当前正由 <see cref="StopAsync(Guid, Guid?, CancellationToken)"/> 显式停机则交由停机流程统一清理，避免竞态提前释放进程句柄。
    /// </summary>
    /// <param name="profileId">
    /// 退出的环境唯一标识。
    /// </param>
    /// <param name="managed">
    /// 对应的受管会话对象。
    /// </param>
    private void OnProcessExited(Guid profileId, ManagedSession managed)
    {
        if (managed.IsExplicitlyStopping)
        {
            return;
        }

        if (_sessions.TryRemove(new KeyValuePair<Guid, ManagedSession>(profileId, managed)))
        {
            InfrastructureLog.ProfileExited(_logger, profileId, managed.Info.ProcessId);
            _ = DisposeManagedSessionInBackgroundAsync(managed);
            RaiseSessionsChanged();
        }
    }

    /// <summary>
    /// 后台异步释放已退出会话的中继与进程句柄，捕获异常避免未观测任务失败。
    /// </summary>
    /// <param name="managed">
    /// 待释放的受管会话。
    /// </param>
    /// <returns>
    /// 释放完成后的异步任务。
    /// </returns>
    private async Task DisposeManagedSessionInBackgroundAsync(ManagedSession managed)
    {
        try
        {
            await managed.DisposeOnceAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            InfrastructureLog.ExitedSessionDisposeError(_logger, ex, managed.Info.ProfileId);
        }
    }

    /// <summary>
    /// 清理尚未移交到活动会话集合的临时进程、代理中继与跨进程租约；若强杀失败或无法确认进程已退出，
    /// 则绝不提前释放进程句柄、中继或租约，而是转为待清理可追踪会话（不可被复用，且继续保留已请求的显式 CDP 端口占用）直至进程真实退出。
    /// </summary>
    /// <param name="profileId">环境唯一标识。</param>
    /// <param name="kernelVersion">本次尝试启动的内核版本。</param>
    /// <param name="requestedCdpPort">本次启动请求的显式 CDP 端口（用于待清理期间继续阻止其他环境抢占同一端口）。</param>
    /// <param name="process">可选已拉起的浏览器进程句柄。</param>
    /// <param name="relay">可选已启动的本地代理中继。</param>
    /// <param name="profileLease">可选已持有的跨进程独占租约。</param>
    /// <returns>清理或保留登记完成后的异步任务。</returns>
    private async Task CleanupUnownedResourcesOrRetainAsync(
        Guid profileId,
        string kernelVersion,
        int? requestedCdpPort,
        IKernelProcess? process,
        IProxyRelay? relay,
        IProfileLease? profileLease)
    {
        if (process is not null)
        {
            if (!IsProcessConfirmedExited(process))
            {
                // 进程树部分终止失败时主进程可能仍在退出途中，因此无论强杀是否报错都要等待确认。
                TryKillProcess(process, profileId);
                try
                {
                    process.WaitForExit(KillConfirmTimeout);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    InfrastructureLog.CleanupKillFailed(_logger, ex);
                }
            }

            if (!IsProcessConfirmedExited(process))
            {
                // 无法确认进程已退出：保留待清理进程、代理中继、显式端口占用与跨进程租约，直到真实退出或后续重试停止成功。
                var pid = 0;
                try
                {
                    pid = process.ProcessId;
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or Win32Exception)
                {
                }

                InfrastructureLog.ProfileTerminateFailed(_logger, pid, profileId);
                var retainedInfo = new ProfileSessionInfo(
                    profileId,
                    pid,
                    kernelVersion,
                    relay?.Port,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    DateTimeOffset.UtcNow,
                    SessionId: Guid.NewGuid(),
                    ReusedExisting: false);
                var retained = new ManagedSession(
                    retainedInfo,
                    process,
                    relay,
                    profileLease,
                    isPendingCleanup: true,
                    reservedExplicitCdpPort: requestedCdpPort is > 0 ? requestedCdpPort : null);
                _sessions[profileId] = retained;
                retained.Process.Exited += (_, _) => OnProcessExited(profileId, retained);
                if (!retained.IsAlive)
                {
                    OnProcessExited(profileId, retained);
                }
                else
                {
                    RaiseSessionsChanged();
                }

                return;
            }

            process.Dispose();
        }

        if (relay is not null)
        {
            try
            {
                await relay.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
                InfrastructureLog.CleanupRelayFailed(_logger, ex);
            }
        }

        profileLease?.Dispose();
    }

    /// <summary>
    /// 探测启动出口信息；绑定代理且查询失败或不完整时，以该代理最近一次已知出口信息补全，查询成功时同步更新该信息。
    /// </summary>
    /// <param name="profile">待启动环境。</param>
    /// <param name="lookupUrl">出口查询接口地址。</param>
    /// <param name="localSocks5Port">可选本机 SOCKS5 中继端口。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可用的出口信息；完全未知时返回 <see langword="null"/>。</returns>
    private async Task<EgressNetworkInfo?> ResolveEgressAsync(
        BrowserProfile profile,
        string lookupUrl,
        int? localSocks5Port,
        CancellationToken cancellationToken)
    {
        var lookupWatch = Stopwatch.StartNew();
        var lookedUp = await _egressLookup.LookupAsync(lookupUrl, localSocks5Port, cancellationToken).ConfigureAwait(false);
        lookupWatch.Stop();

        // 查询客户端会把取消吞成空结果，不能当作出口未知继续启动。
        cancellationToken.ThrowIfCancellationRequested();
        if (profile.ProxyId is not Guid proxyId)
        {
            return lookedUp;
        }

        var resolved = lookedUp;
        if (!HasEgressRegion(lookedUp) || !FingerprintPersonaGenerator.IsValidIpv4(lookedUp.PublicIp))
        {
            var proxy = await _proxies.GetByIdAsync(proxyId, cancellationToken).ConfigureAwait(false);
            if (proxy?.LastHealth is { EgressIp: string knownIp } known)
            {
                resolved = lookedUp ?? new EgressNetworkInfo(knownIp, known.CountryCode, known.Timezone, Latitude: null, Longitude: null);
                if (!HasEgressRegion(resolved))
                {
                    resolved = resolved with { CountryCode = known.CountryCode, Timezone = known.Timezone };
                }

                if (!FingerprintPersonaGenerator.IsValidIpv4(resolved.PublicIp) &&
                    FingerprintPersonaGenerator.IsValidIpv4(knownIp) &&
                    string.Equals(resolved.CountryCode, known.CountryCode, StringComparison.OrdinalIgnoreCase))
                {
                    resolved = resolved with { PublicIp = knownIp };
                }

                InfrastructureLog.EgressFallbackUsed(_logger, profile.Id, known.CheckedAtUtc);
            }
        }

        if (lookedUp is not null && resolved is not null)
        {
            var latencyMs = (int)Math.Clamp(lookupWatch.ElapsedMilliseconds, 1, int.MaxValue);
            try
            {
                await _proxies.UpdateHealthAsync(
                    proxyId,
                    new ProxyHealthSnapshot(true, latencyMs, resolved.PublicIp, resolved.CountryCode, resolved.Timezone, DateTimeOffset.UtcNow),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
            {
                InfrastructureLog.ProxyEgressSaveFailed(_logger, ex, proxyId);
            }
        }

        return resolved;
    }

    /// <summary>
    /// 判断出口信息是否足以确定地区人格（国家或时区至少一项已知）。
    /// </summary>
    /// <param name="egress">出口信息。</param>
    /// <returns>地区已知返回 <see langword="true"/>。</returns>
    private static bool HasEgressRegion([NotNullWhen(true)] EgressNetworkInfo? egress) =>
        egress is not null && (egress.CountryCode is not null || egress.Timezone is not null);

    /// <summary>
    /// 判断环境是否已通过指纹覆写固定地区，从而不依赖出口查询结果。
    /// </summary>
    /// <param name="overrides">可选指纹覆写。</param>
    /// <returns>已固定地区返回 <see langword="true"/>。</returns>
    private static bool IsRegionPinned(FingerprintOverrides? overrides) =>
        overrides is not null && (overrides.RegionCode is not null || (overrides.Timezone is not null && overrides.Locale is not null));

    /// <summary>
    /// 描述本次启动的人格与真实出口之间可能存在的差异。
    /// </summary>
    /// <param name="regionUnknown">出口地区是否未知且未被覆写固定。</param>
    /// <param name="egress">出口信息。</param>
    /// <param name="overrides">可选指纹覆写。</param>
    /// <returns>可读提示；无差异时返回 <see langword="null"/>。</returns>
    private static string? DescribeEgressGap(bool regionUnknown, EgressNetworkInfo? egress, FingerprintOverrides? overrides)
    {
        if (regionUnknown)
        {
            return "The exit region could not be determined, so the default United States time zone and language are in use. Set a region in the fingerprint settings to match the real exit.";
        }

        return overrides?.WebRtcPublicIp is null && !FingerprintPersonaGenerator.IsValidIpv4(egress?.PublicIp)
            ? "The exit IPv4 address is unknown, so WebRTC reports a placeholder address."
            : null;
    }

    /// <summary>
    /// 检查本机回环端口当前是否可绑定。
    /// </summary>
    /// <param name="port">待检查端口。</param>
    /// <returns>未被占用返回 <see langword="true"/>。</returns>
    private static bool IsLoopbackPortFree(int port)
    {
        using var probe = new TcpListener(IPAddress.Loopback, port);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // 与 Chromium 的独占绑定方式一致，否则其他程序占用 0.0.0.0 时会误判为空闲。
                probe.ExclusiveAddressUse = true;
            }

            probe.Start();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>
    /// 安全读取已退出进程的退出码（若查询受限则回退返回 <c>-1</c>）。
    /// </summary>
    /// <param name="process">已退出的进程句柄。</param>
    /// <returns>进程退出码。</returns>
    private static int TryGetProcessExitCode(IKernelProcess process)
    {
        try
        {
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ObjectDisposedException)
        {
            return -1;
        }
    }

    /// <summary>
    /// 检查进程句柄是否已可确认处于退出态（若底层状态查询抛出权限异常等不确定错误则返回 <see langword="false"/>）。
    /// </summary>
    /// <param name="process">待检查的进程句柄。</param>
    /// <returns>可确认已退出返回 <see langword="true"/>，仍存活或无法确认返回 <see langword="false"/>。</returns>
    private static bool IsProcessConfirmedExited(IKernelProcess process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 优雅请求关闭浏览器窗口，仅在内部超时（而非外部取消）时强杀进程树，并确认进程已实际退出。
    /// </summary>
    /// <param name="managed">
    /// 待停止的受管会话。
    /// </param>
    /// <param name="cancellationToken">
    /// 调用方取消令牌。
    /// </param>
    /// <returns>
    /// 进程已确认退出返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    private async Task<bool> TerminateProcessAsync(ManagedSession managed, CancellationToken cancellationToken)
    {
        if (!managed.IsAlive)
        {
            return true;
        }

        var cdpClosed = false;
        if (!string.IsNullOrWhiteSpace(managed.Info.CdpWebSocketUrl))
        {
            cdpClosed = await _cdpResolver.TryCloseGracefullyAsync(managed.Info.CdpWebSocketUrl, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!cdpClosed)
        {
            TryCloseMainWindow(managed.Process);
        }

        using (var gracefulCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            gracefulCts.CancelAfter(_gracefulStopTimeout);
            try
            {
                await managed.Process.WaitForExitAsync(gracefulCts.Token).ConfigureAwait(false);
                return !managed.IsAlive;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // 调用方主动取消停止请求：绝不强杀浏览器，保留原运行会话记录并向上传递取消。
                throw;
            }
            catch (OperationCanceledException)
            {
                // 优雅关闭超时：升级为强杀整个进程树。
            }
        }

        if (!managed.IsAlive)
        {
            return true;
        }

        TryKillProcess(managed.Process, managed.Info.ProfileId);

        if (managed.IsAlive)
        {
            using var confirmCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            confirmCts.CancelAfter(KillConfirmTimeout);
            try
            {
                await managed.Process.WaitForExitAsync(confirmCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
            }
        }

        return !managed.IsAlive;
    }

    /// <summary>
    /// 尝试向受管进程发送窗口关闭消息并忽略已退出产生的无效操作异常。
    /// </summary>
    /// <param name="process">
    /// 目标进程抽象句柄。
    /// </param>
    private static void TryCloseMainWindow(IKernelProcess process)
    {
        try
        {
            process.CloseMainWindow();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// 尝试强制终止受管进程树并记录任何拒绝访问或无效操作告警。
    /// </summary>
    /// <param name="process">
    /// 目标进程抽象句柄。
    /// </param>
    /// <param name="profileId">
    /// 所属环境标识（用于日志关联）。
    /// </param>
    private void TryKillProcess(IKernelProcess process, Guid profileId)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            InfrastructureLog.KillProcessFailed(_logger, ex, profileId);
        }
    }

    /// <summary>
    /// 合并单次调用显式传入的初始地址与环境持久化默认启动页列表，全部按严格 <c>http(s)://</c> 白名单归一化去重。
    /// 若调用方显式指定了 <paramref name="explicitInitialUrl"/> 或 <paramref name="explicitAdditionalUrls"/>（例如离线指纹自检页或 CLI <c>--url</c>），
    /// 则优先打开显式指定的 URL；否则回退使用环境自身的 <paramref name="profileStartupUrls"/>。
    /// </summary>
    /// <param name="explicitInitialUrl">可选单次启动显式 URL。</param>
    /// <param name="explicitAdditionalUrls">可选单次启动附加 URL 列表。</param>
    /// <param name="profileStartupUrls">环境配置的默认启动页列表。</param>
    /// <returns>归一化后的有效启动页列表，为空时返回 <see langword="null"/>。</returns>
    private static IReadOnlyList<string>? ResolveEffectiveStartupUrls(
        string? explicitInitialUrl,
        IReadOnlyList<string>? explicitAdditionalUrls,
        IReadOnlyList<string>? profileStartupUrls)
    {
        var combined = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitInitialUrl))
        {
            combined.Add(explicitInitialUrl);
        }

        if (explicitAdditionalUrls is { Count: > 0 })
        {
            combined.AddRange(explicitAdditionalUrls);
        }

        if (combined.Count > 0)
        {
            return ProfileStartupValidator.NormalizeStartupUrls(combined);
        }

        return ProfileStartupValidator.NormalizeStartupUrls(profileStartupUrls);
    }

    /// <summary>
    /// 安全触发 <see cref="SessionsChanged"/> 状态变化通知。
    /// </summary>
    private void RaiseSessionsChanged()
    {
        try
        {
            SessionsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// 封装单条运行中的内核进程与其绑定的本地 SOCKS5 代理中继句柄，提供全会话唯一的幂等异步清理任务。
    /// </summary>
    private sealed class ManagedSession
    {
        private readonly Lock _cleanupLock = new();
        private readonly Action? _onCleanup;
        private Task? _cleanupTask;
        private int _explicitStop;

        /// <summary>
        /// 初始化受管会话包装对象。
        /// </summary>
        /// <param name="info">会话快照信息。</param>
        /// <param name="process">内核进程抽象。</param>
        /// <param name="relay">可选本地代理中继。</param>
        /// <param name="lease">跨进程独占环境租约。</param>
        /// <param name="isPendingCleanup">是否为失败启动遗留的待清理进程。</param>
        /// <param name="reservedExplicitCdpPort">失败遗留时需继续占用的显式 CDP 端口。</param>
        /// <param name="onCleanup">可选会话清理回调（用于撤销 Agent Kill Switch 与释放侧边栏扩展目录）。</param>
        public ManagedSession(
            ProfileSessionInfo info,
            IKernelProcess process,
            IProxyRelay? relay,
            IProfileLease? lease,
            bool isPendingCleanup = false,
            int? reservedExplicitCdpPort = null,
            Action? onCleanup = null)
        {
            Info = info;
            Process = process;
            Relay = relay;
            Lease = lease;
            IsPendingCleanup = isPendingCleanup;
            ReservedExplicitCdpPort = reservedExplicitCdpPort;
            _onCleanup = onCleanup;
        }

        /// <summary>
        /// 获取只读会话快照。
        /// </summary>
        public ProfileSessionInfo Info { get; }

        /// <summary>
        /// 获取浏览器主进程抽象实例。
        /// </summary>
        public IKernelProcess Process { get; }

        /// <summary>
        /// 获取可选本地 SOCKS5 代理中继实例。
        /// </summary>
        public IProxyRelay? Relay { get; }

        /// <summary>
        /// 获取该会话持有的跨进程环境独占租约。
        /// </summary>
        public IProfileLease? Lease { get; }

        /// <summary>
        /// 获取该会话是否为失败启动遗留的待清理进程（禁止被后续启动当作健康会话复用）。
        /// </summary>
        public bool IsPendingCleanup { get; }

        /// <summary>
        /// 获取该会话启动时请求的显式 CDP 端口（待进程确认退出后才释放端口占用）。
        /// </summary>
        public int? ReservedExplicitCdpPort { get; }

        /// <summary>
        /// 获取当前是否正处于显式停机流程（阻止 <c>Exited</c> 回调提前销毁进程句柄）。
        /// </summary>
        public bool IsExplicitlyStopping => Volatile.Read(ref _explicitStop) != 0;

        /// <summary>
        /// 获取进程是否仍在运行（当底层状态查询抛出 <see cref="Win32Exception"/> 等不确定错误时保守视为占用中）。
        /// </summary>
        public bool IsAlive
        {
            get
            {
                lock (_cleanupLock)
                {
                    if (_cleanupTask is not null)
                    {
                        return false;
                    }
                }

                return !IsProcessConfirmedExited(Process);
            }
        }

        /// <summary>
        /// 标记会话进入显式停机阶段。
        /// </summary>
        public void BeginExplicitStop() => Volatile.Write(ref _explicitStop, 1);

        /// <summary>
        /// 取消显式停机标记（用于停机取消或强杀未成功后恢复自然退出观察）。
        /// </summary>
        public void EndExplicitStop() => Volatile.Write(ref _explicitStop, 0);

        /// <summary>
        /// 返回会话级唯一的幂等清理任务；所有并发调用方均等待同一次中继与进程句柄释放完成。
        /// </summary>
        /// <returns>
        /// 清理完成后的共享任务。
        /// </returns>
        public Task DisposeOnceAsync()
        {
            lock (_cleanupLock)
            {
                _cleanupTask ??= ExecuteCleanupAsync();
                return _cleanupTask;
            }
        }

        /// <summary>
        /// 按顺序释放本地代理中继、内核进程句柄以及跨进程独占租约。
        /// </summary>
        /// <returns>清理完成后的异步任务。</returns>
        private async Task ExecuteCleanupAsync()
        {
            try
            {
                if (Relay is not null)
                {
                    await Relay.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                try
                {
                    _onCleanup?.Invoke();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                }

                try
                {
                    Process.Dispose();
                }
                finally
                {
                    Lease?.Dispose();
                }
            }
        }
    }
}
