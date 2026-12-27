using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IslesBrowser.Infrastructure.Networking;
using Xunit;

namespace IslesBrowser.Tests.Networking;

/// <summary>
/// 验证 <see cref="EgressIpLookupService"/> 对出口 IP 地理 JSON 报文的解析、
/// 端到端慢速响应体超时收敛、302 重定向禁用与 64 KiB 响应体上限防护。
/// </summary>
public sealed class EgressIpLookupTests
{
    /// <summary>
    /// 验证标准 <c>ipwho.is</c> 响应报文可正确提取 IPv4、国家码、IANA 时区与经纬度。
    /// </summary>
    [Fact]
    public void ParsePayload_ParsesIpWhoIsResponse()
    {
        const string json = """
            {
              "ip": "203.0.113.25",
              "success": true,
              "country_code": "JP",
              "latitude": 35.6894875,
              "longitude": 139.6917064,
              "timezone": { "id": "Asia/Tokyo" }
            }
            """;

        var info = EgressIpLookupService.ParsePayload(json);

        Assert.NotNull(info);
        Assert.Equal("203.0.113.25", info.PublicIp);
        Assert.Equal("JP", info.CountryCode);
        Assert.Equal("Asia/Tokyo", info.Timezone);
        Assert.Equal(35.6894875, info.Latitude);
        Assert.Equal(139.6917064, info.Longitude);
    }

    /// <summary>
    /// 验证 IPv6 出口仍保留国家与时区信息，映射形式的 IPv4 被还原为点分十进制。
    /// </summary>
    [Fact]
    public void ParsePayload_AcceptsIpv6Egress()
    {
        var info = EgressIpLookupService.ParsePayload(
            """{"ip":"2001:DB8::1","country_code":"JP","timezone":"Asia/Tokyo"}""");

        Assert.NotNull(info);
        Assert.Equal("2001:db8::1", info.PublicIp);
        Assert.Equal("JP", info.CountryCode);
        Assert.Equal("Asia/Tokyo", info.Timezone);
        Assert.Equal("203.0.113.9", EgressIpLookupService.ParsePayload("""{"ip":"::ffff:203.0.113.9"}""")?.PublicIp);
    }

    /// <summary>
    /// 验证 <c>success: false</c>、非法 IP 或非 JSON 报文均安全返回 <see langword="null"/>。
    /// </summary>
    [Fact]
    public void ParsePayload_RejectsFailureOrInvalidIp()
    {
        Assert.Null(EgressIpLookupService.ParsePayload("""{"success":false,"ip":"203.0.113.1"}"""));
        Assert.Null(EgressIpLookupService.ParsePayload("""{"ip":"203.0.113","country_code":"US"}"""));
        Assert.Null(EgressIpLookupService.ParsePayload("not-json"));
    }

    /// <summary>
    /// 验证服务端返回响应头后停滞响应体时，端到端总超时会立即中止流读取并返回 <see langword="null"/>，绝不无限阻塞启动流程。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LookupAsync_CancelsSlowResponseBodyWithinOverallTimeout()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var serverDone = new CancellationTokenSource();
        var serverTask = Task.Run(
            async () =>
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync(serverDone.Token);
                    await using var stream = client.GetStream();
                    var reqBuf = new byte[1024];
                    _ = await stream.ReadAsync(reqBuf, serverDone.Token);

                    // 立即发送 200 响应头与半截响应体，然后保持连接挂起等待超时触发。
                    var partial = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 512\r\n\r\n{\"ip\":\"203.0.");
                    await stream.WriteAsync(partial, serverDone.Token);
                    await stream.FlushAsync(serverDone.Token);
                    await Task.Delay(TimeSpan.FromSeconds(10), serverDone.Token);
                }
                catch (OperationCanceledException)
                {
                }
                catch (IOException)
                {
                }
            },
            CancellationToken.None);

        try
        {
            var sw = Stopwatch.StartNew();
            var result = await EgressIpLookupService.LookupAsync(
                $"http://127.0.0.1:{port}/",
                localSocks5Port: null,
                overallTimeout: TimeSpan.FromMilliseconds(300),
                cancellationToken: ct);
            sw.Stop();

            Assert.Null(result);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Expected slow body to cancel promptly, elapsed={sw.Elapsed}.");
        }
        finally
        {
            await serverDone.CancelAsync();
            listener.Stop();
            await serverTask;
        }
    }

    /// <summary>
    /// 验证 302 重定向不会被自动跟随，且无 <c>Content-Length</c> 的超长（&gt; 64 KiB）响应体会被截断拒绝并返回 <see langword="null"/>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LookupAsync_RejectsRedirectAndOversizedBody()
    {
        var ct = TestContext.Current.CancellationToken;

        // 1. 302 重定向应直接返回 null（AllowAutoRedirect = false）。
        var redirectResult = await RunSingleResponseLookupAsync(
            "HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:1/evil\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
            ct);
        Assert.Null(redirectResult);

        // 2. 超过 64 KiB 的无 Content-Length 响应体应被流式上限拒绝返回 null。
        var oversizedBody = "{\"ip\":\"203.0.113.1\",\"pad\":\"" + new string('A', 70 * 1024) + "\"}";
        var oversizedResult = await RunSingleResponseLookupAsync(
            "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n" + oversizedBody,
            ct);
        Assert.Null(oversizedResult);
    }

    /// <summary>
    /// 在临时本地回环端口返回单次原始 HTTP 响应并执行 <see cref="EgressIpLookupService.LookupAsync(string, int?, TimeSpan, CancellationToken)"/>。
    /// </summary>
    /// <param name="rawHttpResponse">原始 HTTP 响应全文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>探测解析结果。</returns>
    private static async Task<Core.Fingerprints.EgressNetworkInfo?> RunSingleResponseLookupAsync(
        string rawHttpResponse,
        CancellationToken cancellationToken)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(
            async () =>
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync(cancellationToken);
                    await using var stream = client.GetStream();
                    var reqBuf = new byte[1024];
                    _ = await stream.ReadAsync(reqBuf, cancellationToken);
                    var respBytes = Encoding.ASCII.GetBytes(rawHttpResponse);
                    await stream.WriteAsync(respBytes, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
                {
                }
            },
            CancellationToken.None);

        try
        {
            return await EgressIpLookupService.LookupAsync(
                $"http://127.0.0.1:{port}/",
                localSocks5Port: null,
                overallTimeout: TimeSpan.FromSeconds(3),
                cancellationToken: cancellationToken);
        }
        finally
        {
            listener.Stop();
            await serverTask;
        }
    }
}
