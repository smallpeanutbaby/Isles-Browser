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
/// </summary>
public sealed class LocalCheckupServer : ICheckupServer
{
    private const int MaxRequestBytes = 8192;
    private const int ConnectionTimeoutMs = 5000;

    private static readonly byte[] NotFoundBytes = Encoding.UTF8.GetBytes("Not Found");
    private static readonly byte[] MethodNotAllowedBytes = Encoding.UTF8.GetBytes("Method Not Allowed");

    private readonly Lock _gate = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    /// <inheritdoc />
    public int? ListeningPort
    {
        get
        {
            lock (_gate)
            {
                return _listener is not null && _listener.LocalEndpoint is IPEndPoint ep ? ep.Port : null;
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
    /// 停止本地回环监听并释放取消令牌源。
    /// </summary>
    public void Dispose()
    {
        TcpListener? listener;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            listener = _listener;
            cts = _cts;
            _listener = null;
            _cts = null;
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

        cts?.Dispose();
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
            if (_listener is not null && _listener.LocalEndpoint is IPEndPoint existing)
            {
                return existing.Port;
            }

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var cts = new CancellationTokenSource();
            _listener = listener;
            _cts = cts;
            _ = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
    }

    /// <summary>
    /// 后台接收回环 TCP 连接并分派单个 HTTP 请求处理任务。
    /// </summary>
    /// <param name="listener">
    /// 已启动的本地回环 TCP 监听器。
    /// </param>
    /// <param name="cancellationToken">
    /// 停止监听的取消令牌。
    /// </param>
    /// <returns>
    /// 接收循环结束后的异步任务。
    /// </returns>
    private static async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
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
                break;
            }

            _ = HandleClientAsync(client, cancellationToken);
        }
    }

    /// <summary>
    /// 处理单条 HTTP/1.1 请求并返回静态嵌入式自检资源。
    /// </summary>
    /// <param name="client">
    /// 已接入的本地客户端连接。
    /// </param>
    /// <param name="shutdownToken">
    /// 服务关闭取消令牌。
    /// </param>
    /// <returns>
    /// 响应发送完成并关闭连接后的异步任务。
    /// </returns>
    private static async Task HandleClientAsync(TcpClient client, CancellationToken shutdownToken)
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
                var requestLine = await ReadRequestLineAsync(stream, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestLine))
                {
                    return;
                }

                var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    await WriteResponseAsync(stream, "400 Bad Request", "text/plain; charset=utf-8", NotFoundBytes, headOnly: false, ct).ConfigureAwait(false);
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
    /// 从网络流读取 HTTP 请求头直至空行，并提取首行请求行。
    /// </summary>
    /// <param name="stream">
    /// 客户端 TCP 数据流。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 请求首行文本；流关闭或未收到有效请求时返回 <see langword="null"/>。
    /// </returns>
    private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxRequestBytes];
        var total = 0;

        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (ContainsHeaderTerminator(buffer.AsSpan(0, total)))
            {
                break;
            }
        }

        if (total == 0)
        {
            return null;
        }

        var raw = Encoding.ASCII.GetString(buffer, 0, total);
        var lineEnd = raw.IndexOf("\r\n", StringComparison.Ordinal);
        if (lineEnd < 0)
        {
            lineEnd = raw.IndexOf('\n', StringComparison.Ordinal);
        }

        return lineEnd > 0 ? raw[..lineEnd] : raw.Trim();
    }

    /// <summary>
    /// 检查已接收的字节切片中是否已包含 HTTP 请求头结束标记（<c>\r\n\r\n</c>）。
    /// </summary>
    /// <param name="data">
    /// 当前已读入的请求字节切片。
    /// </param>
    /// <returns>
    /// 包含结束标记返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    private static bool ContainsHeaderTerminator(ReadOnlySpan<byte> data)
    {
        for (var i = 0; i <= data.Length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 写入带有严格离线 CSP 与防缓存头的 HTTP/1.1 响应。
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
            "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'self' 'unsafe-inline' 'unsafe-eval'; connect-src 'self'\r\nConnection: close\r\n\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes, cancellationToken).ConfigureAwait(false);
        if (!headOnly && body.Length > 0)
        {
            await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
