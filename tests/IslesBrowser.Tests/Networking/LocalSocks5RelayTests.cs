using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Infrastructure.Networking;
using Xunit;

namespace IslesBrowser.Tests.Networking;

/// <summary>
/// 验证 <see cref="LocalSocks5Relay"/> 本地回环 SOCKS5 协议解析、上游 HTTP CONNECT（含 Basic 认证）、
/// 上游 SOCKS5（含 RFC 1929 用户名密码认证）、非法主机防注入、超大响应头拒绝与停机收尾的端到端集成测试。
/// </summary>
public sealed class LocalSocks5RelayTests
{
    /// <summary>
    /// 验证本地 SOCKS5 中继可将域名 CONNECT 请求经由带 Basic 认证的上游 HTTP 代理双向透传到目标回环服务端。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Relay_ForwardsDomainConnectThroughAuthenticatedHttpUpstream()
    {
        var ct = TestContext.Current.CancellationToken;

        using var echoServer = new TcpListener(IPAddress.Loopback, 0);
        echoServer.Start();
        var echoPort = ((IPEndPoint)echoServer.LocalEndpoint).Port;
        var echoTask = RunSingleEchoAsync(echoServer, ct);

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

        var creds = new ProxyCredentials(ProxyProtocol.Http, "127.0.0.1", upstreamPort, "alice", "s3cr3t");
        await using var relay = new LocalSocks5Relay(creds);
        relay.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, relay.Port, ct);
        await using var stream = client.GetStream();

        await PerformLocalSocks5DomainConnectAsync(stream, "demo.isles.test", echoPort, expectedReply: 0x00, ct);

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
    /// 验证本地 SOCKS5 中继可将域名 CONNECT 请求经由启用 RFC 1929 用户名密码认证的上游 SOCKS5 服务器双向透传。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Relay_ForwardsDomainConnectThroughAuthenticatedSocks5Upstream()
    {
        var ct = TestContext.Current.CancellationToken;

        using var echoServer = new TcpListener(IPAddress.Loopback, 0);
        echoServer.Start();
        var echoPort = ((IPEndPoint)echoServer.LocalEndpoint).Port;
        var echoTask = RunSingleEchoAsync(echoServer, ct);

        string? observedUser = null;
        string? observedPass = null;
        string? observedDomain = null;
        int observedPort = 0;

        using var upstreamSocks = new TcpListener(IPAddress.Loopback, 0);
        upstreamSocks.Start();
        var upstreamPort = ((IPEndPoint)upstreamSocks.LocalEndpoint).Port;
        var upstreamTask = Task.Run(
            async () =>
            {
                using var accepted = await upstreamSocks.AcceptTcpClientAsync(ct);
                await using var s = accepted.GetStream();

                // 1. 协商 RFC 1929 认证方式 (0x02)
                var greetHead = await ReadBytesAsync(s, 2, ct);
                Assert.Equal(0x05, greetHead[0]);
                var methods = await ReadBytesAsync(s, greetHead[1], ct);
                Assert.Contains((byte)0x02, methods);
                await s.WriteAsync(new byte[] { 0x05, 0x02 }, ct);

                // 2. 读取用户名与密码子协商
                var authHead = await ReadBytesAsync(s, 2, ct);
                Assert.Equal(0x01, authHead[0]);
                var userBytes = await ReadBytesAsync(s, authHead[1], ct);
                var passLen = (await ReadBytesAsync(s, 1, ct))[0];
                var passBytes = await ReadBytesAsync(s, passLen, ct);
                observedUser = Encoding.UTF8.GetString(userBytes);
                observedPass = Encoding.UTF8.GetString(passBytes);
                await s.WriteAsync(new byte[] { 0x01, 0x00 }, ct);

                // 3. 读取上游 CONNECT 域名请求并转发至回声服务
                var reqHead = await ReadBytesAsync(s, 4, ct);
                Assert.Equal(0x05, reqHead[0]);
                Assert.Equal(0x01, reqHead[1]);
                Assert.Equal(0x03, reqHead[3]);
                var domLen = (await ReadBytesAsync(s, 1, ct))[0];
                observedDomain = Encoding.ASCII.GetString(await ReadBytesAsync(s, domLen, ct));
                var portBytes = await ReadBytesAsync(s, 2, ct);
                observedPort = BinaryPrimitives.ReadUInt16BigEndian(portBytes);

                await s.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, 0, 0 }, ct);

                using var targetTcp = new TcpClient();
                await targetTcp.ConnectAsync(IPAddress.Loopback, echoPort, ct);
                await using var targetStream = targetTcp.GetStream();
                var t1 = s.CopyToAsync(targetStream, ct);
                var t2 = targetStream.CopyToAsync(s, ct);
                await Task.WhenAny(t1, t2);
            },
            ct);

        var creds = new ProxyCredentials(ProxyProtocol.Socks5, "127.0.0.1", upstreamPort, "bob", "rfc1929-pass");
        await using var relay = new LocalSocks5Relay(creds);
        relay.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, relay.Port, ct);
        await using var stream = client.GetStream();

        await PerformLocalSocks5DomainConnectAsync(stream, "socks5.isles.test", echoPort, expectedReply: 0x00, ct);

        var payload = Encoding.UTF8.GetBytes("hello-socks5-auth");
        await stream.WriteAsync(payload, ct);
        var echoed = await ReadBytesAsync(stream, payload.Length, ct);

        Assert.Equal("hello-socks5-auth", Encoding.UTF8.GetString(echoed));
        Assert.Equal("bob", observedUser);
        Assert.Equal("rfc1929-pass", observedPass);
        Assert.Equal("socks5.isles.test", observedDomain);
        Assert.Equal(echoPort, observedPort);

        await Task.WhenAll(echoTask, upstreamTask);
    }

    /// <summary>
    /// 验证客户端发送完请求并半关闭后，上游收到结束信号且随后返回的响应仍完整送达客户端。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Relay_ClientHalfClose_StillDeliversRemainingResponse()
    {
        var ct = TestContext.Current.CancellationToken;
        var response = new byte[256 * 1024];
        Array.Fill(response, (byte)'r');

        using var upstreamSocks = new TcpListener(IPAddress.Loopback, 0);
        upstreamSocks.Start();
        var upstreamTask = Task.Run(
            async () =>
            {
                using var accepted = await upstreamSocks.AcceptTcpClientAsync(ct);
                await using var s = accepted.GetStream();
                var greetHead = await ReadBytesAsync(s, 2, ct);
                _ = await ReadBytesAsync(s, greetHead[1], ct);
                await s.WriteAsync(new byte[] { 0x05, 0x00 }, ct);
                _ = await ReadBytesAsync(s, 4, ct);
                var domLen = (await ReadBytesAsync(s, 1, ct))[0];
                _ = await ReadBytesAsync(s, domLen + 2, ct);
                await s.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, 0, 0 }, ct);

                // 读到请求结束后才开始回送响应。
                using var request = new MemoryStream();
                await s.CopyToAsync(request, ct);
                await s.WriteAsync(response, ct);
                return Encoding.ASCII.GetString(request.ToArray());
            },
            ct);

        var creds = new ProxyCredentials(ProxyProtocol.Socks5, "127.0.0.1", ((IPEndPoint)upstreamSocks.LocalEndpoint).Port, null, null);
        await using var relay = new LocalSocks5Relay(creds);
        relay.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, relay.Port, ct);
        await using var stream = client.GetStream();
        await PerformLocalSocks5DomainConnectAsync(stream, "half-close.isles.test", 80, expectedReply: 0x00, ct);

        await stream.WriteAsync("request"u8.ToArray(), ct);
        client.Client.Shutdown(SocketShutdown.Send);

        using var received = new MemoryStream();
        await stream.CopyToAsync(received, ct);

        Assert.Equal(response.Length, received.Length);
        Assert.Equal("request", await upstreamTask);
    }

    /// <summary>
    /// 验证上游 SOCKS5 认证失败时，中继向本地客户端返回错误应答（<c>0x05</c>）且不建立隧道。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Relay_ReturnsErrorReplyWhenUpstreamSocks5AuthFails()
    {
        var ct = TestContext.Current.CancellationToken;
        using var upstreamSocks = new TcpListener(IPAddress.Loopback, 0);
        upstreamSocks.Start();
        var upstreamPort = ((IPEndPoint)upstreamSocks.LocalEndpoint).Port;
        var upstreamTask = Task.Run(
            async () =>
            {
                using var accepted = await upstreamSocks.AcceptTcpClientAsync(ct);
                await using var s = accepted.GetStream();
                var greetHead = await ReadBytesAsync(s, 2, ct);
                _ = await ReadBytesAsync(s, greetHead[1], ct);
                await s.WriteAsync(new byte[] { 0x05, 0x02 }, ct);

                var authHead = await ReadBytesAsync(s, 2, ct);
                _ = await ReadBytesAsync(s, authHead[1], ct);
                var passLen = (await ReadBytesAsync(s, 1, ct))[0];
                _ = await ReadBytesAsync(s, passLen, ct);
                await s.WriteAsync(new byte[] { 0x01, 0x01 }, ct);
            },
            ct);

        var creds = new ProxyCredentials(ProxyProtocol.Socks5, "127.0.0.1", upstreamPort, "bob", "wrong");
        await using var relay = new LocalSocks5Relay(creds);
        relay.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, relay.Port, ct);
        await using var stream = client.GetStream();

        await PerformLocalSocks5DomainConnectAsync(stream, "denied.isles.test", 443, expectedReply: 0x05, ct);
        await upstreamTask;
    }

    /// <summary>
    /// 验证上游 SOCKS5 返回非法 RFC 1929 版本字节（即使状态字节为 <c>0x00</c> 成功）时，中继仍拒绝建连并返回错误应答 <c>0x05</c>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Relay_RejectsInvalidRfc1929AuthVersionEvenWhenStatusIsZero()
    {
        var ct = TestContext.Current.CancellationToken;
        using var upstreamSocks = new TcpListener(IPAddress.Loopback, 0);
        upstreamSocks.Start();
        var upstreamPort = ((IPEndPoint)upstreamSocks.LocalEndpoint).Port;
        var upstreamTask = Task.Run(
            async () =>
            {
                using var accepted = await upstreamSocks.AcceptTcpClientAsync(ct);
                await using var s = accepted.GetStream();
                var greetHead = await ReadBytesAsync(s, 2, ct);
                _ = await ReadBytesAsync(s, greetHead[1], ct);
                await s.WriteAsync(new byte[] { 0x05, 0x02 }, ct);

                var authHead = await ReadBytesAsync(s, 2, ct);
                _ = await ReadBytesAsync(s, authHead[1], ct);
                var passLen = (await ReadBytesAsync(s, 1, ct))[0];
                _ = await ReadBytesAsync(s, passLen, ct);

                // 非法版本号 0x02，即使状态码 0x00 也必须被中继拒绝。
                await s.WriteAsync(new byte[] { 0x02, 0x00 }, ct);
            },
            ct);

        var creds = new ProxyCredentials(ProxyProtocol.Socks5, "127.0.0.1", upstreamPort, "bob", "secret");
        await using var relay = new LocalSocks5Relay(creds);
        relay.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, relay.Port, ct);
        await using var stream = client.GetStream();

        await PerformLocalSocks5DomainConnectAsync(stream, "badver.isles.test", 443, expectedReply: 0x05, ct);
        await upstreamTask;
    }

    /// <summary>
    /// 验证本地客户端建连后长期不发送 SOCKS5 握手字节时，中继会在握手超时内主动关闭连接，防止半连接占槽泄漏。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Relay_ClosesIdleClientDuringHandshakeTimeout()
    {
        var ct = TestContext.Current.CancellationToken;
        var creds = new ProxyCredentials(ProxyProtocol.Socks5, "127.0.0.1", 1, null, null);
        await using var relay = new LocalSocks5Relay(creds, TimeSpan.FromMilliseconds(200));
        relay.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, relay.Port, ct);
        await using var stream = client.GetStream();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var buf = new byte[16];
        var read = await stream.ReadAsync(buf, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(3), ct);
        sw.Stop();

        Assert.Equal(0, read);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Idle handshake should close promptly, elapsed={sw.Elapsed}.");
    }

    /// <summary>
    /// 验证本地 SOCKS5 中继拒绝包含 CRLF 的非法目标域名（防止上游 HTTP CONNECT 请求头注入）。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Relay_RejectsDomainContainingCrlf()
    {
        var ct = TestContext.Current.CancellationToken;
        var creds = new ProxyCredentials(ProxyProtocol.Http, "127.0.0.1", 1, null, null);
        await using var relay = new LocalSocks5Relay(creds);
        relay.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, relay.Port, ct);
        await using var stream = client.GetStream();

        await PerformLocalSocks5DomainConnectAsync(stream, "evil.test\r\nX-Injected: 1", 443, expectedReply: 0x01, ct);
    }

    /// <summary>
    /// 验证上游 HTTP 代理返回超过 16 KB 且无终止符的畸形响应头时，中继显式拒绝并返回失败应答码。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Relay_RejectsOversizedUpstreamHttpHeaders()
    {
        var ct = TestContext.Current.CancellationToken;
        using var upstreamHttp = new TcpListener(IPAddress.Loopback, 0);
        upstreamHttp.Start();
        var upstreamPort = ((IPEndPoint)upstreamHttp.LocalEndpoint).Port;
        var upstreamTask = Task.Run(
            async () =>
            {
                using var accepted = await upstreamHttp.AcceptTcpClientAsync(ct);
                await using var s = accepted.GetStream();
                _ = await ReadHttpHeadersAsync(s, ct);

                // 发送超过 16 KB 且不包含 \r\n\r\n 的畸形响应头。
                var prefix = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nX-Pad: ");
                var filler = new byte[17 * 1024];
                Array.Fill(filler, (byte)'A');
                await s.WriteAsync(prefix, ct);
                await s.WriteAsync(filler, ct);
            },
            ct);

        var creds = new ProxyCredentials(ProxyProtocol.Http, "127.0.0.1", upstreamPort, null, null);
        await using var relay = new LocalSocks5Relay(creds);
        relay.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, relay.Port, ct);
        await using var stream = client.GetStream();

        await PerformLocalSocks5DomainConnectAsync(stream, "oversized.isles.test", 443, expectedReply: 0x05, ct);
        await upstreamTask;
    }

    /// <summary>
    /// 验证本地 SOCKS5 中继拒绝非 TCP CONNECT 命令（例如 UDP ASSOCIATE <c>0x03</c>），返回 RFC 1928 错误码 <c>0x07</c>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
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
    /// 启动单次连接回声服务端任务。
    /// </summary>
    /// <param name="listener">已启动的 TCP 监听器。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>回声任务。</returns>
    private static Task RunSingleEchoAsync(TcpListener listener, CancellationToken ct) =>
        Task.Run(
            async () =>
            {
                using var accepted = await listener.AcceptTcpClientAsync(ct);
                await using var s = accepted.GetStream();
                var buf = new byte[64];
                var n = await s.ReadAsync(buf, ct);
                await s.WriteAsync(buf.AsMemory(0, n), ct);
            },
            ct);

    /// <summary>
    /// 执行本地无认证 SOCKS5 握手与域名 CONNECT 请求，并断言应答码。
    /// </summary>
    /// <param name="stream">连接至本地中继的流。</param>
    /// <param name="domain">请求的目标域名。</param>
    /// <param name="port">请求的目标端口。</param>
    /// <param name="expectedReply">期望的 RFC 1928 应答码。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>握手完成后的异步任务。</returns>
    private static async Task PerformLocalSocks5DomainConnectAsync(
        Stream stream,
        string domain,
        int port,
        byte expectedReply,
        CancellationToken ct)
    {
        await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, ct);
        var greetingReply = await ReadBytesAsync(stream, 2, ct);
        Assert.Equal(new byte[] { 0x05, 0x00 }, greetingReply);

        var domainBytes = Encoding.ASCII.GetBytes(domain);
        var req = new byte[4 + 1 + domainBytes.Length + 2];
        req[0] = 0x05;
        req[1] = 0x01;
        req[2] = 0x00;
        req[3] = 0x03;
        req[4] = (byte)domainBytes.Length;
        Buffer.BlockCopy(domainBytes, 0, req, 5, domainBytes.Length);
        BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(5 + domainBytes.Length, 2), (ushort)port);
        await stream.WriteAsync(req, ct);

        var connectReply = await ReadBytesAsync(stream, 10, ct);
        Assert.Equal(0x05, connectReply[0]);
        Assert.Equal(expectedReply, connectReply[1]);
    }

    /// <summary>
    /// 从流中读取直到 HTTP 请求头结束符 <c>\r\n\r\n</c>。
    /// </summary>
    /// <param name="stream">输入流。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>请求头 ASCII 文本。</returns>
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
    /// <param name="stream">输入流。</param>
    /// <param name="count">需要读取的字节数量。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>读满的字节数组。</returns>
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
