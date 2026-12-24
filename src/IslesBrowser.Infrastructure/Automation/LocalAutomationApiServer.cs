using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using IslesBrowser.Core;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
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
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan ErrorWriteTimeout = TimeSpan.FromSeconds(2);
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
    private string _mode = "desktop";
    private bool _discoveryFileWritten;
    private IDisposable? _publisherLock;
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
        IWindowSynchronizer? windowSynchronizer = null)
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
        _requestTimeout = requestTimeout ?? DefaultRequestTimeout;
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

        _logger = logger ?? NullLogger<LocalAutomationApiServer>.Instance;
    }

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
        IDisposable? acquiredPublisherLock = null;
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
                    Mode = _mode,
                    StartedAtUtc = DateTimeOffset.UtcNow,
                };
            }

            if (writeDiscoveryFile)
            {
                acquiredPublisherLock = AutomationDiscoveryStore.TryAcquirePublisherLock(_paths.LocksDirectory);
                if (acquiredPublisherLock is null)
                {
                    var existing = AutomationDiscoveryStore.TryReadLive(DiscoveryFilePath);
                    var detail = existing is not null
                        ? $" ({existing.BaseUrl}, PID {existing.ProcessId})"
                        : string.Empty;
                    throw new InvalidOperationException(
                        $"Another Isles Browser automation API publisher is already running for this data directory{detail}.");
                }
            }

            try
            {
                newListener = new TcpListener(IPAddress.Loopback, port);
                newListener.Start();
            }
            catch
            {
                acquiredPublisherLock?.Dispose();
                throw;
            }

            var actualPort = ((IPEndPoint)newListener.LocalEndpoint).Port;
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var normalizedMode = string.IsNullOrWhiteSpace(mode) ? "desktop" : mode.Trim();
            newCts = new CancellationTokenSource();

            _listener = newListener;
            _listeningPort = actualPort;
            _token = token;
            _tokenBytes = Encoding.UTF8.GetBytes(token);
            _mode = normalizedMode;
            _discoveryFileWritten = writeDiscoveryFile;
            _publisherLock = acquiredPublisherLock;
            _cts = newCts;
            _acceptLoop = Task.Run(() => AcceptLoopAsync(newListener, actualPort, _tokenBytes, newCts.Token), CancellationToken.None);
            startedNew = true;

            discovery = new AutomationDiscoveryInfo
            {
                ProcessId = Environment.ProcessId,
                Port = actualPort,
                BaseUrl = $"http://127.0.0.1:{actualPort.ToString(CultureInfo.InvariantCulture)}",
                Token = token,
                Mode = normalizedMode,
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
        bool hadDiscoveryFile;
        IDisposable? publisherLock;

        lock (_gate)
        {
            listener = _listener;
            cts = _cts;
            acceptLoop = _acceptLoop;
            port = _listeningPort;
            token = _token;
            hadDiscoveryFile = _discoveryFileWritten;
            publisherLock = _publisherLock;

            _listener = null;
            _cts = null;
            _acceptLoop = null;
            _listeningPort = 0;
            _token = null;
            _tokenBytes = null;
            _discoveryFileWritten = false;
            _publisherLock = null;
        }

        if (listener is null && cts is null && publisherLock is null)
        {
            if (_ownsSynchronizer)
            {
                await _windowSynchronizer.StopAsync().ConfigureAwait(false);
            }

            return;
        }

        if (_ownsSynchronizer)
        {
            await _windowSynchronizer.StopAsync().ConfigureAwait(false);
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
            try
            {
                await acceptLoop.WaitAsync(drainCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        var inflight = _activeClients.Values.ToArray();
        if (inflight.Length > 0)
        {
            try
            {
                await Task.WhenAll(inflight).WaitAsync(drainCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        cts?.Dispose();

        try
        {
            if (hadDiscoveryFile && !string.IsNullOrEmpty(token))
            {
                try
                {
                    AutomationDiscoveryStore.TryRemoveIfOwned(DiscoveryFilePath, Environment.ProcessId, token);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    InfrastructureLog.AutomationDiscoveryCleanupFailed(_logger, ex);
                }
            }
        }
        finally
        {
            publisherLock?.Dispose();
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
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                break;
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
                var busyId = Interlocked.Increment(ref _nextClientId);
                _activeClients[busyId] = Task.Run(() => SendBusyAndCloseAsync(busyId, client, cancellationToken), CancellationToken.None);
                continue;
            }

            var clientId = Interlocked.Increment(ref _nextClientId);
            _activeClients[clientId] = Task.Run(
                () => RunTrackedClientAsync(clientId, client, expectedPort, expectedTokenBytes, cancellationToken),
                CancellationToken.None);
        }
    }

    /// <summary>
    /// 在并发槽位满载时快速返回 <c>503 Service Unavailable</c>。
    /// </summary>
    /// <param name="clientId">客户端序号。</param>
    /// <param name="client">待拒绝套接字。</param>
    /// <param name="shutdownToken">停止取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task SendBusyAndCloseAsync(long clientId, TcpClient client, CancellationToken shutdownToken)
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
                await GracefulCloseAfterRejectAsync(client, stream, shutdownToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            _activeClients.TryRemove(clientId, out _);
        }
    }

    /// <summary>
    /// 在提前拒绝连接并写回错误响应后先发送半关闭 <c>FIN</c> 并短时排空接收缓冲区未读请求字节，
    /// 防止 Windows Winsock 因接收缓冲区仍有未读数据而发出 <c>TCP RST</c> 冲毁客户端尚未读完的响应。
    /// </summary>
    /// <param name="client">客户端 TCP 连接。</param>
    /// <param name="stream">连接网络流。</param>
    /// <param name="shutdownToken">服务停机令牌。</param>
    /// <returns>半关闭与排空完成后的异步任务。</returns>
    private static async Task GracefulCloseAfterRejectAsync(TcpClient client, NetworkStream stream, CancellationToken shutdownToken)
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
        drainCts.CancelAfter(250);
        var discard = new byte[1024];
        var drained = 0;
        try
        {
            while (drained < 8192)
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
    /// <param name="clientId">连接序号。</param>
    /// <param name="client">客户端套接字。</param>
    /// <param name="expectedPort">当前监听端口。</param>
    /// <param name="expectedTokenBytes">当前令牌字节数组。</param>
    /// <param name="shutdownToken">停止取消令牌。</param>
    /// <returns>处理任务。</returns>
    private async Task RunTrackedClientAsync(
        long clientId,
        TcpClient client,
        int expectedPort,
        byte[] expectedTokenBytes,
        CancellationToken shutdownToken)
    {
        try
        {
            await HandleClientAsync(client, expectedPort, expectedTokenBytes, shutdownToken).ConfigureAwait(false);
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

            _activeClients.TryRemove(clientId, out _);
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
                        await WriteJsonErrorWithGraceAsync(stream, head.ErrorStatus, head.ErrorMessage ?? "Bad request.", null, shutdownToken)
                            .ConfigureAwait(false);
                    }

                    return;
                }

                // 1. 严格校验 Host 头，防御 DNS Rebinding（在读取请求体前即拦截）。
                if (!IsAllowedLoopbackHost(head.Host, expectedPort))
                {
                    await WriteJsonErrorWithGraceAsync(stream, "403 Forbidden", "Forbidden Host header.", null, shutdownToken)
                        .ConfigureAwait(false);
                    return;
                }

                // 2. 拒绝所有携带 Origin 头的浏览器跨源/同源网页脚本请求。
                if (head.HasOriginHeader)
                {
                    await WriteJsonErrorWithGraceAsync(stream, "403 Forbidden", "Browser Origin requests are not permitted.", null, shutdownToken)
                        .ConfigureAwait(false);
                    return;
                }

                // 3. 强制 Bearer Token 恒定时间鉴权（未授权绝不缓冲正文）。
                if (!VerifyBearerToken(head.Authorization, expectedTokenBytes))
                {
                    await WriteJsonErrorWithGraceAsync(stream, "401 Unauthorized", "Missing or invalid bearer token.", null, shutdownToken)
                        .ConfigureAwait(false);
                    return;
                }

                // 4. 校验长度并按需回应 Expect: 100-continue 后再读取定长请求正文。
                if (head.HasTransferEncoding)
                {
                    await WriteJsonErrorWithGraceAsync(stream, "411 Length Required", "Chunked transfer encoding is not supported; send Content-Length.", null, shutdownToken)
                        .ConfigureAwait(false);
                    return;
                }

                var maxBody = GetMaxBodyBytesForPath(head.Path);
                if (head.ContentLength < 0 || head.ContentLength > maxBody)
                {
                    await WriteJsonErrorWithGraceAsync(stream, "413 Content Too Large", $"Request body exceeds maximum size ({maxBody} bytes).", null, shutdownToken)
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

                await DispatchRouteAsync(stream, head.Method, head.Path, body, ct, shutdownToken).ConfigureAwait(false);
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
    /// <param name="method">HTTP 方法名。</param>
    /// <param name="path">不含查询字符串的规范路径。</param>
    /// <param name="body">UTF-8 请求体文本。</param>
    /// <param name="ct">单次请求处理取消令牌。</param>
    /// <param name="shutdownToken">服务端停机取消令牌。</param>
    /// <returns>路由处理任务。</returns>
    private async Task DispatchRouteAsync(
        NetworkStream stream,
        string method,
        string path,
        string body,
        CancellationToken ct,
        CancellationToken shutdownToken)
    {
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
                await HandleSessionsRoutesAsync(stream, method, segments, body, ct).ConfigureAwait(false);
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

            // /api/v1/sync
            if (resource == "sync")
            {
                await HandleSyncRoutesAsync(stream, method, segments, body, ct).ConfigureAwait(false);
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
        lock (_gate)
        {
            mode = _mode;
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
            ActiveSessions: activeCount);

        await WriteJsonResponseAsync(stream, "200 OK", response, AutomationApiJsonContext.Default.HealthResponse, ct)
            .ConfigureAwait(false);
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
                    var previewPersona = FingerprintPersonaGenerator.Generate(previewProfile, "159.0.8154.59");
                    var previewJson = FingerprintPersonaGenerator.ToKernelJson(previewPersona);
                    if (!FingerprintPersonaGenerator.ValidateKernelJson(previewJson, out var validationError))
                    {
                        await WriteJsonErrorAsync(
                            stream,
                            "400 Bad Request",
                            validationError ?? "Custom fingerprint failed kernel validation.",
                            null,
                            ct).ConfigureAwait(false);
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
            if (req is null || req.ProfileIds.Count == 0)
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
            if (req is null || req.ProfileIds.Count == 0)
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
            if (req is null || req.ProfileIds.Count == 0)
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
                    var candidatePersona = FingerprintPersonaGenerator.Generate(candidate, "159.0.8154.59");
                    var candidateJson = FingerprintPersonaGenerator.ToKernelJson(candidatePersona);
                    if (!FingerprintPersonaGenerator.ValidateKernelJson(candidateJson, out var validationError))
                    {
                        await WriteJsonErrorAsync(
                            stream,
                            "400 Bad Request",
                            validationError ?? "Custom fingerprint failed kernel validation.",
                            null,
                            ct).ConfigureAwait(false);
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

                var options = new ProfileLaunchOptions(
                    InitialUrl: req.InitialUrl,
                    EnableRemoteDebugging: req.EnableCdp ?? true,
                    RemoteDebuggingPort: req.CdpPort,
                    Headless: req.Headless,
                    AdditionalStartupUrls: req.StartupUrls,
                    AdditionalExtensionPaths: req.ExtensionPaths);
                options.Validate();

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

            var settings = await _settingsStore.LoadAsync(ct).ConfigureAwait(false);
            var lookupUrl = req.LookupUrl ?? settings.IpLookupUrl;
            IReadOnlyList<Guid> targetIds = req.ProxyIds is { Count: > 0 }
                ? req.ProxyIds
                : (await _proxies.ListAsync(ct).ConfigureAwait(false)).Select(p => p.Id).ToList();

            var results = await _proxyHealthChecker.CheckManyAsync(targetIds, lookupUrl, req.MaxConcurrency, ct)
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
    /// <param name="method">HTTP 方法。</param>
    /// <param name="segments">路径段数组。</param>
    /// <param name="body">请求正文。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleSessionsRoutesAsync(
        NetworkStream stream,
        string method,
        string[] segments,
        string body,
        CancellationToken ct)
    {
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

                var targets = await CdpClient.ListTargetsAsync(cdpPort, ct).ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.TargetsListResponse(targets),
                    AutomationApiJsonContext.Default.TargetsListResponse,
                    ct).ConfigureAwait(false);
                return;

            case "cookies":
                if (IsMethod(method, "GET"))
                {
                    var cookies = await CdpClient.ExportCookiesAsync(session.CdpWebSocketUrl, ct).ConfigureAwait(false);
                    var envelope = new CookieExportEnvelope
                    {
                        ProfileId = profileId,
                        ExportedAtUtc = DateTimeOffset.UtcNow,
                        Cookies = cookies,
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
                    var parsed = BrowserCookieParser.Parse(body);
                    if (parsed.Cookies.Count == 0 && parsed.Errors.Count > 0)
                    {
                        await WriteJsonErrorAsync(stream, "400 Bad Request", parsed.Errors[0].Message, null, ct)
                            .ConfigureAwait(false);
                        return;
                    }

                    var imported = await CdpClient.ImportCookiesAsync(session.CdpWebSocketUrl, parsed.Cookies, ct)
                        .ConfigureAwait(false);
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

                var navReq = DeserializeBody(body, AutomationApiJsonContext.Default.NavigateRequest);
                if (navReq is null || string.IsNullOrWhiteSpace(navReq.Url))
                {
                    await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'url' is required.", null, ct).ConfigureAwait(false);
                    return;
                }

                var (navTargetId, frameId, navErr) = await CdpClient.NavigateAsync(cdpPort, navReq.Url, navReq.TargetId, ct)
                    .ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.NavigateResponse(navTargetId, frameId, navErr),
                    AutomationApiJsonContext.Default.NavigateResponse,
                    ct).ConfigureAwait(false);
                return;

            case "observe":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                var obsReq = string.IsNullOrWhiteSpace(body)
                    ? new AutomationApiModels.ObserveRequest()
                    : DeserializeBody(body, AutomationApiJsonContext.Default.ObserveRequest)
                        ?? new AutomationApiModels.ObserveRequest();

                var obs = await CdpClient.ObservePageAsync(cdpPort, obsReq.TargetId, obsReq.IncludeScreenshot, ct)
                    .ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    obs,
                    AutomationApiJsonContext.Default.PageObservation,
                    ct).ConfigureAwait(false);
                return;

            case "eval":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                var evalReq = DeserializeBody(body, AutomationApiJsonContext.Default.EvalRequest);
                if (evalReq is null || string.IsNullOrWhiteSpace(evalReq.Expression))
                {
                    await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'expression' is required.", null, ct)
                        .ConfigureAwait(false);
                    return;
                }

                var (evalTargetId, evalVal) = await CdpClient.EvaluateAsync(
                    cdpPort,
                    evalReq.Expression,
                    evalReq.TargetId,
                    evalReq.AwaitPromise,
                    ct).ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.EvalResponse(evalTargetId, evalVal),
                    AutomationApiJsonContext.Default.EvalResponse,
                    ct).ConfigureAwait(false);
                return;

            case "screenshot":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                var shotReq = string.IsNullOrWhiteSpace(body)
                    ? new AutomationApiModels.ScreenshotRequest()
                    : DeserializeBody(body, AutomationApiJsonContext.Default.ScreenshotRequest)
                        ?? new AutomationApiModels.ScreenshotRequest();

                var (shotTargetId, pngBase64) = await CdpClient.CaptureScreenshotAsync(
                    cdpPort,
                    shotReq.TargetId,
                    shotReq.FullPage,
                    ct).ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.ScreenshotResponse(shotTargetId, "png", pngBase64),
                    AutomationApiJsonContext.Default.ScreenshotResponse,
                    ct).ConfigureAwait(false);
                return;

            case "click":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                var clickReq = DeserializeBody(body, AutomationApiJsonContext.Default.ClickRequest);
                if (clickReq is null || string.IsNullOrWhiteSpace(clickReq.Selector))
                {
                    await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'selector' is required.", null, ct).ConfigureAwait(false);
                    return;
                }

                var (clickTargetId, clickX, clickY) = await CdpClient.ClickAsync(cdpPort, clickReq.Selector, clickReq.TargetId, ct)
                    .ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.ClickResponse(clickTargetId, clickX, clickY),
                    AutomationApiJsonContext.Default.ClickResponse,
                    ct).ConfigureAwait(false);
                return;

            case "type":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                var typeReq = DeserializeBody(body, AutomationApiJsonContext.Default.TypeTextRequest);
                if (typeReq is null)
                {
                    await WriteJsonErrorAsync(stream, "400 Bad Request", "Request body is required.", null, ct).ConfigureAwait(false);
                    return;
                }

                var typeTargetId = await CdpClient.TypeAsync(
                    cdpPort,
                    typeReq.Selector,
                    typeReq.Text,
                    typeReq.ClearFirst,
                    typeReq.PressEnter,
                    typeReq.TargetId,
                    ct).ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.ActionTargetResponse(true, typeTargetId),
                    AutomationApiJsonContext.Default.ActionTargetResponse,
                    ct).ConfigureAwait(false);
                return;

            case "wait":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                var waitReq = DeserializeBody(body, AutomationApiJsonContext.Default.WaitForSelectorRequest);
                if (waitReq is null || string.IsNullOrWhiteSpace(waitReq.Selector))
                {
                    await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'selector' is required.", null, ct).ConfigureAwait(false);
                    return;
                }

                var (found, waitTargetId, elapsedMs) = await CdpClient.WaitForSelectorAsync(
                    cdpPort,
                    waitReq.Selector,
                    waitReq.TimeoutMs,
                    waitReq.Visible,
                    waitReq.TargetId,
                    ct).ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.WaitForSelectorResponse(found, waitTargetId, elapsedMs),
                    AutomationApiJsonContext.Default.WaitForSelectorResponse,
                    ct).ConfigureAwait(false);
                return;

            case "scroll":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                var scrollReq = string.IsNullOrWhiteSpace(body)
                    ? new AutomationApiModels.ScrollRequest()
                    : DeserializeBody(body, AutomationApiJsonContext.Default.ScrollRequest)
                        ?? new AutomationApiModels.ScrollRequest();
                var scrollTargetId = await CdpClient.ScrollAsync(
                    cdpPort,
                    scrollReq.DeltaX,
                    scrollReq.DeltaY,
                    scrollReq.Selector,
                    scrollReq.TargetId,
                    ct).ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.ActionTargetResponse(true, scrollTargetId),
                    AutomationApiJsonContext.Default.ActionTargetResponse,
                    ct).ConfigureAwait(false);
                return;

            case "cdp":
                if (!IsMethod(method, "POST"))
                {
                    await WriteMethodNotAllowedAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                var cdpReq = DeserializeBody(body, AutomationApiJsonContext.Default.CdpCommandRequest);
                if (cdpReq is null || string.IsNullOrWhiteSpace(cdpReq.Method))
                {
                    await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'method' is required.", null, ct)
                        .ConfigureAwait(false);
                    return;
                }

                string wsUrl;
                if (!string.IsNullOrWhiteSpace(cdpReq.TargetId) ||
                    string.Equals(cdpReq.Scope, "page", StringComparison.OrdinalIgnoreCase))
                {
                    var target = await CdpClient.ResolvePageTargetAsync(cdpPort, cdpReq.TargetId, ct).ConfigureAwait(false);
                    wsUrl = target.WebSocketDebuggerUrl!;
                }
                else
                {
                    wsUrl = session.CdpWebSocketUrl;
                }

                var cdpResult = await CdpClient.SendCommandAsync(wsUrl, cdpReq.Method, cdpReq.Params, ct)
                    .ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    new AutomationApiModels.CdpCommandResponse(cdpReq.Method, cdpResult),
                    AutomationApiJsonContext.Default.CdpCommandResponse,
                    ct).ConfigureAwait(false);
                return;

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
    /// <param name="method">HTTP 方法。</param>
    /// <param name="segments">路径段数组。</param>
    /// <param name="body">请求正文。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleSyncRoutesAsync(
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

                var req = DeserializeBody(body, AutomationApiJsonContext.Default.StartWindowSyncRequest);
                if (req is null)
                {
                    await WriteJsonErrorAsync(stream, "400 Bad Request", "Sync start payload is required.", null, ct).ConfigureAwait(false);
                    return;
                }

                var status = await _windowSynchronizer.StartAsync(
                    req.MasterProfileId,
                    req.FollowerProfileIds,
                    req.JitterMinMs,
                    req.JitterMaxMs,
                    ct).ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    status,
                    AutomationApiJsonContext.Default.WindowSyncStatus,
                    ct).ConfigureAwait(false);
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

                var req = DeserializeBody(body, AutomationApiJsonContext.Default.BroadcastWindowSyncRequest);
                if (req?.Action is null)
                {
                    await WriteJsonErrorAsync(stream, "400 Bad Request", "Field 'action' is required.", null, ct).ConfigureAwait(false);
                    return;
                }

                var result = await _windowSynchronizer.BroadcastAsync(req.Action, req.IncludeMaster, ct).ConfigureAwait(false);
                await WriteJsonResponseAsync(
                    stream,
                    "200 OK",
                    result,
                    AutomationApiJsonContext.Default.WindowSyncBroadcastResult,
                    ct).ConfigureAwait(false);
                return;
            }
        }

        await WriteJsonErrorAsync(stream, "404 Not Found", "Unknown sync endpoint.", null, ct).ConfigureAwait(false);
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
    /// 封装已完成解析的单条 HTTP 请求头数据结构。
    /// </summary>
    /// <param name="Method">大写 HTTP 方法名。</param>
    /// <param name="Path">规范路径。</param>
    /// <param name="Host">Host 头文本。</param>
    /// <param name="Authorization">Authorization 头文本。</param>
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
            new(string.Empty, string.Empty, null, null, false, 0, false, false, [], string.Empty, null);

        /// <summary>
        /// 构造带 HTTP 错误状态码与错误消息的解析失败结果。
        /// </summary>
        /// <param name="status">HTTP 状态行。</param>
        /// <param name="message">错误说明。</param>
        /// <returns>错误结果。</returns>
        public static ParsedHttpHead Error(string status, string message) =>
            new(string.Empty, string.Empty, null, null, false, 0, false, false, [], status, message);
    }
}
