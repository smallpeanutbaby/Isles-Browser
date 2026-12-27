using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IslesBrowser.Core.Runtime;

namespace IslesBrowser.Infrastructure.Networking;

/// <summary>
/// 轻量级本机回环 HTTP/1.1 服务器，用于向隔离浏览器内核提供完全离线的指纹自检页面（<c>http://127.0.0.1:&lt;port&gt;/checkup</c>）。
/// 借助 <c>127.0.0.1</c> 安全上下文，无需任何外部网络请求即可实测 Main Frame / Dedicated Worker / Same-Origin Iframe 一致性、
/// WebGPU 适配器对齐、Canvas 读回稳定性、ClientRects 与 measureText 对齐以及 WebRTC 本地候选泄露情况。
/// 强制校验 <c>Host</c> 请求头（防御 DNS Rebinding）、限制最大并发连接与请求头字节数，并在停止时限时等待在途连接收尾。
/// </summary>
public sealed class LocalCheckupServer : ICheckupServer
{
    private const int MaxRequestBytes = 8192;
    private const int MaxConcurrentConnections = 32;
    private const int ConnectionTimeoutMs = 5000;
    private static readonly TimeSpan ShutdownDrainTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan AcceptRetryDelay = TimeSpan.FromMilliseconds(100);

    private static readonly byte[] BadRequestBytes = Encoding.UTF8.GetBytes("Bad Request");
    private static readonly byte[] ForbiddenHostBytes = Encoding.UTF8.GetBytes("Forbidden Host");
    private static readonly byte[] NotFoundBytes = Encoding.UTF8.GetBytes("Not Found");
    private static readonly byte[] MethodNotAllowedBytes = Encoding.UTF8.GetBytes("Method Not Allowed");
    private static readonly byte[] HeadersTooLargeBytes = Encoding.UTF8.GetBytes("Request Header Fields Too Large");
    private static readonly byte[] ServiceUnavailableBytes = Encoding.UTF8.GetBytes("Service Unavailable");

    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _concurrencyGate = new(MaxConcurrentConnections, MaxConcurrentConnections);
    private readonly ConcurrentDictionary<long, Task> _activeClients = new();
    private long _nextClientId;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private int _listeningPort;
    private bool _disposed;

    /// <inheritdoc />
    public int? ListeningPort
    {
        get
        {
            lock (_gate)
            {
                return _listener is not null && _listeningPort > 0 ? _listeningPort : null;
            }
        }
    }

    /// <inheritdoc />
    public string GetCheckupUrl(string locale, string? profileName = null, bool preferDarkTheme = false)
    {
        var port = EnsureStarted();
        var lang = string.Equals(locale, "en-US", StringComparison.OrdinalIgnoreCase) ? "en-US" : "zh-CN";
        var theme = preferDarkTheme ? "dark" : "light";
        var sb = new StringBuilder(96);
        sb.Append("http://127.0.0.1:");
        sb.Append(port.ToString(CultureInfo.InvariantCulture));
        sb.Append("/checkup?lang=");
        sb.Append(Uri.EscapeDataString(lang));
        sb.Append("&theme=");
        sb.Append(theme);

        if (!string.IsNullOrWhiteSpace(profileName))
        {
            sb.Append("&profile=");
            sb.Append(Uri.EscapeDataString(profileName.Trim()));
        }

        return sb.ToString();
    }

    /// <summary>
    /// 停止本地回环监听、限时等待在途连接收尾并释放取消令牌源与信号量。
    /// </summary>
    public void Dispose()
    {
        TcpListener? listener;
        CancellationTokenSource? cts;
        Task? acceptLoop;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            listener = _listener;
            cts = _cts;
            acceptLoop = _acceptLoop;
            _listener = null;
            _cts = null;
            _acceptLoop = null;
            _listeningPort = 0;
        }

        try
        {
            cts?.Cancel();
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

        if (acceptLoop is not null)
        {
            try
            {
                acceptLoop.Wait(ShutdownDrainTimeout);
            }
            catch (AggregateException)
            {
            }
        }

        var inflight = _activeClients.Values.ToArray();
        if (inflight.Length > 0)
        {
            try
            {
                Task.WhenAll(inflight).Wait(ShutdownDrainTimeout);
            }
            catch (AggregateException)
            {
            }
        }

        cts?.Dispose();
        _concurrencyGate.Dispose();
    }

    /// <summary>
    /// 确保回环服务器已启动，并返回当前实际监听的随机空闲端口。
    /// </summary>
    /// <returns>
    /// 监听端口号。
    /// </returns>
    private int EnsureStarted()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_listener is not null && _listeningPort > 0)
            {
                return _listeningPort;
            }

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var cts = new CancellationTokenSource();
            _listener = listener;
            _listeningPort = port;
            _cts = cts;
            _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, port, cts.Token));
            return port;
        }
    }

    /// <summary>
    /// 后台接收回环 TCP 连接，在并发上限内登记并分派单个 HTTP 请求处理任务。
    /// </summary>
    /// <param name="listener">
    /// 已启动的本地回环 TCP 监听器。
    /// </param>
    /// <param name="expectedPort">
    /// 当前监听端口（用于 <c>Host</c> 头防 DNS Rebinding 校验）。
    /// </param>
    /// <param name="cancellationToken">
    /// 停止监听的取消令牌。
    /// </param>
    /// <returns>
    /// 接收循环结束后的异步任务。
    /// </returns>
    private async Task AcceptLoopAsync(TcpListener listener, int expectedPort, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                // 单次接入失败（连接被重置、句柄暂时耗尽）不代表监听失效，短暂等待后继续受理。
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

            if (entered)
            {
                RunTracked(() => HandleAdmittedClientAsync(client, expectedPort, cancellationToken));
            }
            else
            {
                RunTracked(() => SendBusyAndCloseAsync(client, cancellationToken));
            }
        }
    }

    /// <summary>
    /// 在后台执行连接处理，并在启动前登记其完成信号，确保停机收尾能等到它且完成后不残留登记。
    /// </summary>
    /// <param name="handler">单条连接的处理逻辑。</param>
    private void RunTracked(Func<Task> handler)
    {
        var clientId = Interlocked.Increment(ref _nextClientId);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _activeClients[clientId] = completion.Task;
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await handler().ConfigureAwait(false);
                }
                finally
                {
                    _activeClients.TryRemove(clientId, out _);
                    completion.TrySetResult();
                }
            },
            CancellationToken.None);
    }

    /// <summary>
    /// 在达到最大并发上限时向多余连接快速返回 <c>503 Service Unavailable</c> 并关闭套接字。
    /// </summary>
    /// <param name="client">待拒绝的客户端连接。</param>
    /// <param name="shutdownToken">停止取消令牌。</param>
    /// <returns>拒绝完成后的异步任务。</returns>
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
                await WriteResponseAsync(stream, "503 Service Unavailable", "text/plain; charset=utf-8", ServiceUnavailableBytes, headOnly: false, cts.Token).ConfigureAwait(false);
                await GracefulCloseAfterRejectAsync(client, stream, shutdownToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// 写完提前拒绝响应后先执行半关闭发送端并短时排空接收缓冲区的未读请求字节，
    /// 避免 Windows Winsock 在关闭套接字时因存在未读数据而发出 <c>TCP RST</c> 导致客户端来不及读取 <c>503</c>。
    /// </summary>
    /// <param name="client">客户端套接字。</param>
    /// <param name="stream">连接网络流。</param>
    /// <param name="shutdownToken">停止取消令牌。</param>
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
    /// 处理已占用并发名额的单条客户端请求，并在结束时归还名额。
    /// </summary>
    /// <param name="client">客户端套接字。</param>
    /// <param name="expectedPort">当前监听端口。</param>
    /// <param name="shutdownToken">停止取消令牌。</param>
    /// <returns>处理完成后的异步任务。</returns>
    private async Task HandleAdmittedClientAsync(TcpClient client, int expectedPort, CancellationToken shutdownToken)
    {
        try
        {
            await HandleClientAsync(client, expectedPort, shutdownToken).ConfigureAwait(false);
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
    /// 处理单条 HTTP/1.1 请求：校验请求头完整性与 <c>Host</c> 白名单后返回嵌入式自检资源。
    /// </summary>
    /// <param name="client">
    /// 已接入的本地客户端连接。
    /// </param>
    /// <param name="expectedPort">
    /// 当前监听端口。
    /// </param>
    /// <param name="shutdownToken">
    /// 服务关闭取消令牌。
    /// </param>
    /// <returns>
    /// 响应发送完成并关闭连接后的异步任务。
    /// </returns>
    private static async Task HandleClientAsync(TcpClient client, int expectedPort, CancellationToken shutdownToken)
    {
        using (client)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
            timeoutCts.CancelAfter(ConnectionTimeoutMs);
            var ct = timeoutCts.Token;

            try
            {
                client.NoDelay = true;
                using var stream = client.GetStream();
                var (status, requestLine, hostHeader) = await ReadHttpRequestHeadAsync(stream, ct).ConfigureAwait(false);
                if (status == RequestReadStatus.Empty)
                {
                    return;
                }

                if (status == RequestReadStatus.HeadersTooLarge)
                {
                    await WriteResponseAsync(stream, "431 Request Header Fields Too Large", "text/plain; charset=utf-8", HeadersTooLargeBytes, headOnly: false, ct).ConfigureAwait(false);
                    await GracefulCloseAfterRejectAsync(client, stream, shutdownToken).ConfigureAwait(false);
                    return;
                }

                if (status != RequestReadStatus.Ok || string.IsNullOrWhiteSpace(requestLine))
                {
                    await WriteResponseAsync(stream, "400 Bad Request", "text/plain; charset=utf-8", BadRequestBytes, headOnly: false, ct).ConfigureAwait(false);
                    return;
                }

                if (!IsAllowedLoopbackHost(hostHeader, expectedPort))
                {
                    await WriteResponseAsync(stream, "403 Forbidden", "text/plain; charset=utf-8", ForbiddenHostBytes, headOnly: false, ct).ConfigureAwait(false);
                    return;
                }

                var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    await WriteResponseAsync(stream, "400 Bad Request", "text/plain; charset=utf-8", BadRequestBytes, headOnly: false, ct).ConfigureAwait(false);
                    return;
                }

                var method = parts[0];
                var headOnly = string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase);
                if (!headOnly && !string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteResponseAsync(stream, "405 Method Not Allowed", "text/plain; charset=utf-8", MethodNotAllowedBytes, headOnly: false, ct).ConfigureAwait(false);
                    return;
                }

                var rawTarget = parts[1];
                var queryIdx = rawTarget.IndexOf('?', StringComparison.Ordinal);
                var path = queryIdx >= 0 ? rawTarget[..queryIdx] : rawTarget;

                switch (path)
                {
                    case "/":
                    case "/checkup":
                        await WriteResponseAsync(stream, "200 OK", "text/html; charset=utf-8", CheckupPageAssets.CheckupHtmlBytes, headOnly, ct).ConfigureAwait(false);
                        break;
                    case "/worker.js":
                        await WriteResponseAsync(stream, "200 OK", "application/javascript; charset=utf-8", CheckupPageAssets.WorkerJsBytes, headOnly, ct).ConfigureAwait(false);
                        break;
                    case "/frame":
                        await WriteResponseAsync(stream, "200 OK", "text/html; charset=utf-8", CheckupPageAssets.FrameHtmlBytes, headOnly, ct).ConfigureAwait(false);
                        break;
                    case "/favicon.ico":
                        await WriteResponseAsync(stream, "204 No Content", "image/x-icon", [], headOnly: true, ct).ConfigureAwait(false);
                        break;
                    default:
                        await WriteResponseAsync(stream, "404 Not Found", "text/plain; charset=utf-8", NotFoundBytes, headOnly, ct).ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // 客户端主动断开或连接超时，静默回收连接。
            }
        }
    }

    /// <summary>
    /// 校验 HTTP <c>Host</c> 头严格指向当前回环地址与端口（防御 DNS Rebinding 跨站读取）。
    /// </summary>
    /// <param name="hostHeader">
    /// 请求中的 <c>Host</c> 头值。
    /// </param>
    /// <param name="expectedPort">
    /// 当前服务器实际监听端口。
    /// </param>
    /// <returns>
    /// 合法回环 Host 返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    private static bool IsAllowedLoopbackHost(string? hostHeader, int expectedPort)
    {
        if (string.IsNullOrWhiteSpace(hostHeader))
        {
            return false;
        }

        var trimmed = hostHeader.Trim();
        var portText = expectedPort.ToString(CultureInfo.InvariantCulture);
        return string.Equals(trimmed, $"127.0.0.1:{portText}", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, $"localhost:{portText}", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 读取完整 HTTP 请求头（要求在 8 KiB 内出现 <c>\r\n\r\n</c>），并提取首行与 <c>Host</c> 头值。
    /// </summary>
    /// <param name="stream">
    /// 客户端 TCP 数据流。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 读取状态、请求首行与 <c>Host</c> 头值。
    /// </returns>
    private static async Task<(RequestReadStatus Status, string? RequestLine, string? Host)> ReadHttpRequestHeadAsync(
        NetworkStream stream,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxRequestBytes];
        var total = 0;
        var terminatorIndex = -1;

        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            terminatorIndex = FindHeaderTerminator(buffer.AsSpan(0, total));
            if (terminatorIndex >= 0)
            {
                break;
            }
        }

        if (total == 0)
        {
            return (RequestReadStatus.Empty, null, null);
        }

        if (terminatorIndex < 0)
        {
            return total >= buffer.Length
                ? (RequestReadStatus.HeadersTooLarge, null, null)
                : (RequestReadStatus.Malformed, null, null);
        }

        var headerBlock = Encoding.ASCII.GetString(buffer, 0, terminatorIndex);
        var lines = headerBlock.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0 || string.IsNullOrWhiteSpace(lines[0]))
        {
            return (RequestReadStatus.Malformed, null, null);
        }

        string? host = null;
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var name = line[..colon].Trim();
            if (string.Equals(name, "Host", StringComparison.OrdinalIgnoreCase))
            {
                if (host is not null)
                {
                    // 拒绝重复 Host 头，避免代理/解析歧义。
                    return (RequestReadStatus.Malformed, null, null);
                }

                host = line[(colon + 1)..].Trim();
            }
        }

        return (RequestReadStatus.Ok, lines[0].Trim(), host);
    }

    /// <summary>
    /// 在已接收的字节切片中查找 HTTP 请求头结束标记（<c>\r\n\r\n</c>）的起始下标。
    /// </summary>
    /// <param name="data">
    /// 当前已读入的请求字节切片。
    /// </param>
    /// <returns>
    /// 找到时返回起始偏移量，否则返回 -1。
    /// </returns>
    private static int FindHeaderTerminator(ReadOnlySpan<byte> data)
    {
        for (var i = 0; i <= data.Length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// 写入带有严格离线 CSP、防嗅探与防外泄来源头的 HTTP/1.1 响应。
    /// </summary>
    /// <param name="stream">
    /// 客户端 TCP 数据流。
    /// </param>
    /// <param name="status">
    /// HTTP 状态码与原因短语（如 <c>200 OK</c>）。
    /// </param>
    /// <param name="contentType">
    /// 响应 MIME 类型。
    /// </param>
    /// <param name="body">
    /// UTF-8 响应体字节数组。
    /// </param>
    /// <param name="headOnly">
    /// 是否仅发送响应头不发送响应体。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 写入并刷盘完成后的异步任务。
    /// </returns>
    private static async Task WriteResponseAsync(
        NetworkStream stream,
        string status,
        string contentType,
        byte[] body,
        bool headOnly,
        CancellationToken cancellationToken)
    {
        var headers = string.Concat(
            "HTTP/1.1 ",
            status,
            "\r\nContent-Type: ",
            contentType,
            "\r\nContent-Length: ",
            body.Length.ToString(CultureInfo.InvariantCulture),
            "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; connect-src 'self'; frame-ancestors 'self'\r\nConnection: close\r\n\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes, cancellationToken).ConfigureAwait(false);
        if (!headOnly && body.Length > 0)
        {
            await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 描述 HTTP 请求头读取结果状态。
    /// </summary>
    private enum RequestReadStatus
    {
        /// <summary>正常读取到完整请求头。</summary>
        Ok,

        /// <summary>客户端未发送数据直接断开。</summary>
        Empty,

        /// <summary>请求头不完整或格式非法。</summary>
        Malformed,

        /// <summary>请求头超出最大允许长度仍未结束。</summary>
        HeadersTooLarge,
    }
}
