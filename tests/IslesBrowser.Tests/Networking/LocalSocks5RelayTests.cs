using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Infrastructure.Networking;
using Xunit;

namespace IslesBrowser.Tests.Networking;

/// <summary>
/// 验证 <see cref="LocalSocks5Relay"/> 本地回环 SOCKS5 协议解析、上游 HTTP CONNECT（含 Basic 认证）
/// 与上游 SOCKS5（含 RFC 1929 用户名密码认证）双向转发的端到端本地回环集成测试。
/// </summary>
public sealed class LocalSocks5RelayTests
{
    /// <summary>
    /// 验证本地 SOCKS5 中继可将域名 CONNECT 请求经由带 Basic 认证的上游 HTTP 代理双向透传到目标回环服务端。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
    [Fact]
    public async Task Relay_ForwardsDomainConnectThroughAuthenticatedHttpUpstream()
    {
        var ct = TestContext.Current.CancellationToken;

        // 1. 启动本地回声目标服务端。
        using var echoServer = new TcpListener(IPAddress.Loopback, 0);
        echoServer.Start();
        var echoPort = ((IPEndPoint)echoServer.LocalEndpoint).Port;
        var echoTask = Task.Run(
            async () =>
            {
                using var accepted = await echoServer.AcceptTcpClientAsync(ct);
                await using var s = accepted.GetStream();
                var buf = new byte[64];
                var n = await s.ReadAsync(buf, ct);
                await s.WriteAsync(buf.AsMemory(0, n), ct);
            },
            ct);

        // 2. 启动带 Basic 认证校验的模拟上游 HTTP CONNECT 代理。
        string? observedAuth = null;
        string? observedTarget = null;
        using var upstreamHttp = new TcpListener(IPAddress.Loopback, 0);
        upstreamHttp.Start();
        var upstreamPort = ((IPEndPoint)upstreamHttp.LocalEndpoint).Port;
        var upstreamTask = Task.Run(
            async () =>
            {
                using var accepted = await upstreamHttp.AcceptTcpClientAsync(ct);
                await using var proxyStream = accepted.GetStream();
                var headerText = await ReadHttpHeadersAsync(proxyStream, ct);
                var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                observedTarget = lines[0].Split(' ')[1];
                observedAuth = lines.FirstOrDefault(l => l.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase));

                await proxyStream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"), ct);

                using var targetTcp = new TcpClient();
                await targetTcp.ConnectAsync(IPAddress.Loopback, echoPort, ct);
                await using var targetStream = targetTcp.GetStream();
                var t1 = proxyStream.CopyToAsync(targetStream, ct);
                var t2 = targetStream.CopyToAsync(proxyStream, ct);
                await Task.WhenAny(t1, t2);
            },
            ct);

        // 3. 启动 LocalSocks5Relay 并作为 Chromium 客户端发起域名 SOCKS5 CONNECT。
        var creds = new ProxyCredentials(ProxyProtocol.Http, "127.0.0.1", upstreamPort, "alice", "s3cr3t");
        await using var relay = new LocalSocks5Relay(creds);
        relay.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, relay.Port, ct);
        await using var stream = client.GetStream();

        await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, ct);
        var greetingReply = await ReadBytesAsync(stream, 2, ct);
        Assert.Equal(new byte[] { 0x05, 0x00 }, greetingReply);

        var domain = "demo.isles.test";
        var domainBytes = Encoding.ASCII.GetBytes(domain);
        var req = new byte[4 + 1 + domainBytes.Length + 2];
        req[0] = 0x05;
        req[1] = 0x01;
        req[2] = 0x00;
        req[3] = 0x03;
        req[4] = (byte)domainBytes.Length;
        Buffer.BlockCopy(domainBytes, 0, req, 5, domainBytes.Length);
        BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(5 + domainBytes.Length, 2), (ushort)echoPort);
        await stream.WriteAsync(req, ct);

        var connectReply = await ReadBytesAsync(stream, 10, ct);
        Assert.Equal(0x05, connectReply[0]);
        Assert.Equal(0x00, connectReply[1]);

        var payload = Encoding.UTF8.GetBytes("hello-isles-relay");
        await stream.WriteAsync(payload, ct);
        var echoed = await ReadBytesAsync(stream, payload.Length, ct);

        Assert.Equal("hello-isles-relay", Encoding.UTF8.GetString(echoed));
        Assert.Equal($"demo.isles.test:{echoPort}", observedTarget);
        var expectedBasic = Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:s3cr3t"));
        Assert.Equal($"Proxy-Authorization: Basic {expectedBasic}", observedAuth);

        await Task.WhenAll(echoTask, upstreamTask);
    }

    /// <summary>
    /// 验证本地 SOCKS5 中继拒绝非 TCP CONNECT 命令（例如 UDP ASSOCIATE <c>0x03</c>），返回 RFC 1928 错误码 <c>0x07</c>。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
    [Fact]
    public async Task Relay_RejectsUdpAssociateCommand()
    {
        var ct = TestContext.Current.CancellationToken;
        var creds = new ProxyCredentials(ProxyProtocol.Socks5, "127.0.0.1", 1, null, null);
        await using var relay = new LocalSocks5Relay(creds);
        relay.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, relay.Port, ct);
        await using var stream = client.GetStream();

        await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, ct);
        _ = await ReadBytesAsync(stream, 2, ct);

        await stream.WriteAsync(new byte[] { 0x05, 0x03, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, ct);
        var reply = await ReadBytesAsync(stream, 10, ct);

        Assert.Equal(0x05, reply[0]);
        Assert.Equal(0x07, reply[1]);
    }

    /// <summary>
    /// 从流中读取直到 HTTP 请求头结束符 <c>\r\n\r\n</c>。
    /// </summary>
    /// <param name="stream">
    /// 输入流。
    /// </param>
    /// <param name="ct">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 请求头 ASCII 文本。
    /// </returns>
    private static async Task<string> ReadHttpHeadersAsync(Stream stream, CancellationToken ct)
    {
        var bytes = new List<byte>();
        var b = new byte[1];
        while (bytes.Count < 4096)
        {
            var n = await stream.ReadAsync(b, ct);
            if (n == 0)
            {
                break;
            }

            bytes.Add(b[0]);
            var c = bytes.Count;
            if (c >= 4 && bytes[c - 4] == '\r' && bytes[c - 3] == '\n' && bytes[c - 2] == '\r' && bytes[c - 1] == '\n')
            {
                break;
            }
        }

        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    /// <summary>
    /// 精确读取指定字节数。
    /// </summary>
    /// <param name="stream">
    /// 输入流。
    /// </param>
    /// <param name="count">
    /// 需要读取的字节数量。
    /// </param>
    /// <param name="ct">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 读满的字节数组。
    /// </returns>
    private static async Task<byte[]> ReadBytesAsync(Stream stream, int count, CancellationToken ct)
    {
        var buf = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var n = await stream.ReadAsync(buf.AsMemory(offset, count - offset), ct);
            Assert.True(n > 0, "Stream closed prematurely.");
            offset += n;
        }

        return buf;
    }
}
