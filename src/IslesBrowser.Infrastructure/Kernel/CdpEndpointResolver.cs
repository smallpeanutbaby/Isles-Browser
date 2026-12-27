using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using IslesBrowser.Infrastructure.Automation;

namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 通过读取 <c>DevToolsActivePort</c> 并核验 <c>http://127.0.0.1:&lt;port&gt;/json/version</c> 来发现就绪的本地回环 CDP 端点。
/// 全程禁用系统 HTTP 代理并强制校验回环主机，杜绝代理劫持与非回环 SSRF。
/// </summary>
public sealed class CdpEndpointResolver : ICdpEndpointResolver
{
    private const string ActivePortFileName = "DevToolsActivePort";
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan ProbeRequestTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan OwnerQueryTimeout = TimeSpan.FromSeconds(2);

    private static readonly HttpClient LoopbackHttpClient = new(
        new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(1),
        })
    {
        Timeout = ProbeRequestTimeout,
    };

    private readonly TimeSpan _timeout;

    /// <summary>
    /// 初始化本地 CDP 端点发现器。
    /// </summary>
    /// <param name="timeout">
    /// 可选等待就绪超时时长（默认 10 秒）。
    /// </param>
    public CdpEndpointResolver(TimeSpan? timeout = null)
    {
        _timeout = timeout ?? DefaultTimeout;
    }

    /// <inheritdoc />
    public void PrepareBeforeLaunch(string userDataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userDataDirectory);
        var activePortPath = Path.Combine(userDataDirectory, ActivePortFileName);
        if (!File.Exists(activePortPath))
        {
            return;
        }

        try
        {
            File.Delete(activePortPath);
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    /// <inheritdoc />
    public async Task<CdpEndpointInfo?> WaitForEndpointAsync(
        string userDataDirectory,
        int requestedPort,
        IKernelProcess process,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userDataDirectory);
        ArgumentNullException.ThrowIfNull(process);

        var activePortPath = Path.Combine(userDataDirectory, ActivePortFileName);
        var deadline = Environment.TickCount64 + (long)_timeout.TotalMilliseconds;

        while (Environment.TickCount64 <= deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsProcessConfirmedExited(process))
            {
                return null;
            }

            var candidate = TryReadActivePortFile(activePortPath, requestedPort);
            if (candidate is not null)
            {
                var verified = await TryVerifyVersionEndpointAsync(candidate.Value.Port, candidate.Value.WsPath, cancellationToken)
                    .ConfigureAwait(false);
                if (verified is not null)
                {
                    return verified;
                }
            }
            else if (requestedPort > 0)
            {
                // 显式端口不会写入 DevToolsActivePort，必须核对端点所属进程，避免接管恰好占用该端口的其他浏览器。
                var verified = await TryVerifyVersionEndpointAsync(requestedPort, null, cancellationToken)
                    .ConfigureAwait(false);
                if (verified is not null &&
                    await IsOwnedByProcessAsync(verified, process.ProcessId, cancellationToken).ConfigureAwait(false))
                {
                    return verified;
                }
            }

            if (Environment.TickCount64 >= deadline)
            {
                break;
            }

            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>
    /// 检查目标进程是否可确认已退出（遇到 <see cref="Win32Exception"/> 等查询受限状态时按仍存活处理）。
    /// </summary>
    /// <param name="process">目标进程句柄。</param>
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

    /// <inheritdoc />
    public async Task<bool> TryCloseGracefullyAsync(string browserWebSocketUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(browserWebSocketUrl))
        {
            return false;
        }

        using var closeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        closeCts.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            _ = await CdpClient.SendCommandAsync(browserWebSocketUrl, "Browser.close", null, closeCts.Token)
                .ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or WebSocketException or CdpCommandException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// 通过 CDP 核对端点背后的浏览器主进程是否就是刚启动的进程。
    /// </summary>
    /// <param name="endpoint">已就绪的回环端点。</param>
    /// <param name="expectedProcessId">刚启动的浏览器主进程 PID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>确认归属返回 <see langword="true"/>；暂时无法确认返回 <see langword="false"/>。</returns>
    /// <exception cref="InvalidOperationException">端点属于其他浏览器进程。</exception>
    private static async Task<bool> IsOwnedByProcessAsync(
        CdpEndpointInfo endpoint,
        int expectedProcessId,
        CancellationToken cancellationToken)
    {
        using var queryCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        queryCts.CancelAfter(OwnerQueryTimeout);
        JsonElement result;
        try
        {
            result = await CdpClient.SendCommandAsync(endpoint.WebSocketUrl, "SystemInfo.getProcessInfo", null, queryCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or WebSocketException or JsonException or CdpCommandException or OperationCanceledException)
        {
            return false;
        }

        if (result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("processInfo", out var processes) ||
            processes.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var entry in processes.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Object &&
                entry.TryGetProperty("type", out var type) &&
                type.ValueKind == JsonValueKind.String &&
                type.ValueEquals("browser") &&
                entry.TryGetProperty("id", out var id) &&
                id.ValueKind == JsonValueKind.Number &&
                id.TryGetInt32(out var processId))
            {
                return processId == expectedProcessId
                    ? true
                    : throw new InvalidOperationException(
                        $"Local CDP port {endpoint.Port} belongs to another browser process. Choose a different port or close that browser.");
            }
        }

        return false;
    }

    /// <summary>
    /// 校验给定的 WebSocket URL 是否指向本机回环地址且端口匹配。
    /// </summary>
    /// <param name="webSocketUrl">
    /// 待验证的 WebSocket 地址。
    /// </param>
    /// <param name="expectedPort">
    /// 期望的回环端口号。
    /// </param>
    /// <returns>
    /// 合法且严格指向回环地址返回 <see langword="true"/>。
    /// </returns>
    public static bool IsValidLoopbackWebSocketUrl(string? webSocketUrl, int expectedPort)
    {
        if (string.IsNullOrWhiteSpace(webSocketUrl) ||
            !Uri.TryCreate(webSocketUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, "ws", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (uri.Port != expectedPort)
        {
            return false;
        }

        if (!uri.AbsolutePath.StartsWith("/devtools/", StringComparison.Ordinal))
        {
            return false;
        }

        return string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal) ||
            string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            (IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip));
    }

    /// <summary>
    /// 尝试以共享读写模式读取 Chromium 写入的 <c>DevToolsActivePort</c> 文件。
    /// </summary>
    /// <param name="activePortPath">
    /// <c>DevToolsActivePort</c> 绝对路径。
    /// </param>
    /// <param name="requestedPort">
    /// 请求端口（大于 0 时校验匹配）。
    /// </param>
    /// <returns>
    /// 解析成功返回端口与 WebSocket 路径元组，否则返回 <see langword="null"/>。
    /// </returns>
    private static (int Port, string WsPath)? TryReadActivePortFile(string activePortPath, int requestedPort)
    {
        try
        {
            if (!File.Exists(activePortPath))
            {
                return null;
            }

            using var stream = new FileStream(
                activePortPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var portLine = reader.ReadLine()?.Trim();
            var pathLine = reader.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(portLine) || string.IsNullOrEmpty(pathLine))
            {
                return null;
            }

            if (!int.TryParse(portLine, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
                port is < 1 or > 65535)
            {
                return null;
            }

            if (requestedPort > 0 && port != requestedPort)
            {
                return null;
            }

            if (!pathLine.StartsWith("/devtools/", StringComparison.Ordinal))
            {
                return null;
            }

            return (port, pathLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// 向 <c>http://127.0.0.1:&lt;port&gt;/json/version</c> 发送回环探测请求并提取经校验的浏览器级 WebSocket URL。
    /// </summary>
    /// <param name="port">
    /// 待探测的本机回环端口。
    /// </param>
    /// <param name="fallbackWsPath">
    /// 从 <c>DevToolsActivePort</c> 读出的备用 WebSocket 路径。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 验证通过返回 <see cref="CdpEndpointInfo"/>，未就绪或校验失败返回 <see langword="null"/>。
    /// </returns>
    private static async Task<CdpEndpointInfo?> TryVerifyVersionEndpointAsync(
        int port,
        string? fallbackWsPath,
        CancellationToken cancellationToken)
    {
        var httpUrl = $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}";
        using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        reqCts.CancelAfter(ProbeRequestTimeout);

        try
        {
            using var response = await LoopbackHttpClient.GetAsync($"{httpUrl}/json/version", reqCts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var bodyStream = await response.Content.ReadAsStreamAsync(reqCts.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(bodyStream, cancellationToken: reqCts.Token).ConfigureAwait(false);

            string? wsUrl = null;
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("webSocketDebuggerUrl", out var wsProp) &&
                wsProp.ValueKind == JsonValueKind.String)
            {
                wsUrl = wsProp.GetString()?.Trim();
            }

            if (string.IsNullOrEmpty(wsUrl) && !string.IsNullOrEmpty(fallbackWsPath))
            {
                wsUrl = $"ws://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}{fallbackWsPath}";
            }

            if (!IsValidLoopbackWebSocketUrl(wsUrl, port))
            {
                return null;
            }

            return new CdpEndpointInfo(port, httpUrl, wsUrl!);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            return null;
        }
    }
}
