using System.Net;
using System.Net.Sockets;
using System.Text;
using IslesBrowser.Infrastructure.Networking;
using Xunit;

namespace IslesBrowser.Tests.Networking;

/// <summary>
/// 验证 <see cref="LocalCheckupServer"/> 本地回环离线指纹自检页的路由、响应头、Host 防 DNS Rebinding 校验、超长头拦截与 404/405 处理。
/// </summary>
public sealed class LocalCheckupServerTests
{
    /// <summary>
    /// 验证自检主页面、Worker 探测脚本、同源 Iframe 探测页均可从 127.0.0.1 成功获取且附带严格离线 CSP 与 Referrer-Policy 头。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
    [Fact]
    public async Task Endpoints_ServeOfflineCheckupAssetsWithStrictCsp()
    {
        var ct = TestContext.Current.CancellationToken;
        using var server = new LocalCheckupServer();
        Assert.Null(server.ListeningPort);

        var checkupUrl = server.GetCheckupUrl("zh-CN", "Store Demo 01", preferDarkTheme: true);
        Assert.NotNull(server.ListeningPort);
        Assert.StartsWith("http://127.0.0.1:", checkupUrl, StringComparison.Ordinal);
        Assert.Contains("lang=zh-CN", checkupUrl, StringComparison.Ordinal);
        Assert.Contains("theme=dark", checkupUrl, StringComparison.Ordinal);
        Assert.Contains("profile=Store%20Demo%2001", checkupUrl, StringComparison.Ordinal);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        using var htmlResp = await http.GetAsync(checkupUrl, ct);
        Assert.Equal(HttpStatusCode.OK, htmlResp.StatusCode);
        Assert.Equal("text/html", htmlResp.Content.Headers.ContentType?.MediaType);
        Assert.True(htmlResp.Headers.TryGetValues("Content-Security-Policy", out var cspValues));
        var csp = string.Join(';', cspValues);
        Assert.Contains("default-src 'self'", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-eval", csp, StringComparison.Ordinal);
        Assert.True(htmlResp.Headers.TryGetValues("Referrer-Policy", out var refValues));
        Assert.Contains("no-referrer", string.Join(';', refValues), StringComparison.Ordinal);

        var html = await htmlResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("Isles Browser", html, StringComparison.Ordinal);
        Assert.Contains("/worker.js", html, StringComparison.Ordinal);
        Assert.Contains("/frame", html, StringComparison.Ordinal);
        Assert.Contains("TIMEOUT / UNAVAILABLE", html, StringComparison.Ordinal);
        Assert.Contains("worker.terminate()", html, StringComparison.Ordinal);
        Assert.Contains("timedOut: true", html, StringComparison.Ordinal);
        Assert.Contains("error: String(err)", html, StringComparison.Ordinal);
        Assert.Contains("webrtc.timedOut", html, StringComparison.Ordinal);

        var baseUri = $"http://127.0.0.1:{server.ListeningPort.Value}";

        using var workerResp = await http.GetAsync($"{baseUri}/worker.js", ct);
        Assert.Equal(HttpStatusCode.OK, workerResp.StatusCode);
        var workerJs = await workerResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("OffscreenCanvas", workerJs, StringComparison.Ordinal);

        using var frameResp = await http.GetAsync($"{baseUri}/frame", ct);
        Assert.Equal(HttpStatusCode.OK, frameResp.StatusCode);
        var frameHtml = await frameResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("isles-frame-probe", frameHtml, StringComparison.Ordinal);

        using var notFoundResp = await http.GetAsync($"{baseUri}/does-not-exist", ct);
        Assert.Equal(HttpStatusCode.NotFound, notFoundResp.StatusCode);

        using var postReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUri}/checkup");
        using var methodResp = await http.SendAsync(postReq, ct);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, methodResp.StatusCode);
    }

    /// <summary>
    /// 验证非本机回环 <c>Host</c> 头（DNS Rebinding）、缺失 <c>Host</c> 头与超长未结束请求头均被严格拒绝。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
    [Fact]
    public async Task RawHttpRequests_RejectForeignHostMissingHostAndOversizedHeaders()
    {
        var ct = TestContext.Current.CancellationToken;
        using var server = new LocalCheckupServer();
        _ = server.GetCheckupUrl("en-US");
        var port = server.ListeningPort!.Value;

        var badHostResp = await SendRawHttpAsync(port, $"GET /checkup HTTP/1.1\r\nHost: evil.example:{port}\r\n\r\n", ct);
        Assert.StartsWith("HTTP/1.1 403 Forbidden", badHostResp, StringComparison.Ordinal);

        var missingHostResp = await SendRawHttpAsync(port, "GET /checkup HTTP/1.1\r\nConnection: close\r\n\r\n", ct);
        Assert.StartsWith("HTTP/1.1 403 Forbidden", missingHostResp, StringComparison.Ordinal);

        var hugeHeader = "GET /checkup HTTP/1.1\r\nHost: 127.0.0.1:" + port + "\r\nX-Pad: " + new string('A', 9000);
        var oversizedResp = await SendRawHttpAsync(port, hugeHeader, ct);
        Assert.StartsWith("HTTP/1.1 431 Request Header Fields Too Large", oversizedResp, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证并发连接达到 32 上限时，第 33 个连接收到 <c>503 Service Unavailable</c>，
    /// 且调用 <see cref="LocalCheckupServer.Dispose"/> 能够及时排空并关闭所有在途连接。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ConcurrencyCap_Returns503On33rdConnectionAndDisposeDrainsActiveSockets()
    {
        var ct = TestContext.Current.CancellationToken;
        using var server = new LocalCheckupServer();
        _ = server.GetCheckupUrl("en-US");
        var port = server.ListeningPort!.Value;

        var heldClients = new List<TcpClient>(32);
        try
        {
            var partialReq = Encoding.ASCII.GetBytes("GET /checkup HTTP/1.1\r\n");
            for (var i = 0; i < 32; i++)
            {
                var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port, ct);
                await client.GetStream().WriteAsync(partialReq, ct);
                await client.GetStream().FlushAsync(ct);
                heldClients.Add(client);
            }

            // 等待 AcceptLoop 完成 32 个槽位占用后，第 33 个连接应立即获得 503。
            string? busyResp = null;
            for (var attempt = 0; attempt < 20; attempt++)
            {
                busyResp = await SendRawHttpAsync(port, $"GET /checkup HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n", ct);
                if (busyResp.StartsWith("HTTP/1.1 503 Service Unavailable", StringComparison.Ordinal))
                {
                    break;
                }

                await Task.Delay(25, ct);
            }

            Assert.NotNull(busyResp);
            Assert.StartsWith("HTTP/1.1 503 Service Unavailable", busyResp, StringComparison.Ordinal);

            // 停止服务器应在排空超时内返回，并关闭所有在途连接。
            var sw = System.Diagnostics.Stopwatch.StartNew();
            server.Dispose();
            sw.Stop();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Dispose should drain promptly, elapsed={sw.Elapsed}.");

            var probeBuf = new byte[16];
            foreach (var held in heldClients)
            {
                var read = await held.GetStream().ReadAsync(probeBuf, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(2), ct);
                Assert.Equal(0, read);
            }
        }
        finally
        {
            foreach (var held in heldClients)
            {
                held.Dispose();
            }
        }
    }

    /// <summary>
    /// 通过原始 TCP 套接字向回环自检服务器发送自定义 HTTP 请求并读取响应文本。
    /// </summary>
    /// <param name="port">本地回环监听端口。</param>
    /// <param name="rawRequest">原始 HTTP 请求文本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>响应 ASCII 文本。</returns>
    private static async Task<string> SendRawHttpAsync(int port, string rawRequest, CancellationToken cancellationToken)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
        await using var stream = tcp.GetStream();
        var reqBytes = Encoding.ASCII.GetBytes(rawRequest);
        await stream.WriteAsync(reqBytes, cancellationToken);
        await stream.FlushAsync(cancellationToken);

        using var ms = new MemoryStream();
        var buf = new byte[1024];
        int read;
        while ((read = await stream.ReadAsync(buf, cancellationToken)) > 0)
        {
            ms.Write(buf, 0, read);
            if (ms.Length >= 4096)
            {
                break;
            }
        }

        return Encoding.ASCII.GetString(ms.ToArray());
    }
}
