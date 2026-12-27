using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IslesBrowser.Core.Agent;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Networking;
using Xunit;

namespace IslesBrowser.Tests.Agent;

/// <summary>
/// 验证环境绑定上游代理时，Agent 出网中继把域名原样交给上游解析，不向本机 DNS 泄露访问过的网站。
/// </summary>
public sealed class AgentEgressRelayUpstreamDnsTests
{
    /// <summary>
    /// 有上游代理：域名以 ATYP=0x03 原样送达上游且本机零解析；内网主机名在本机即被拒绝，不会送到上游。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task UpstreamProxy_ReceivesHostName_WithoutLocalDnsLookup()
    {
        var ct = TestContext.Current.CancellationToken;
        var localLookups = 0;
        var upstream = new RecordingUpstreamRelay();
        upstream.Start();
        using var killSwitch = new AgentRelayKillSwitch("relay-upstream-dns", Guid.NewGuid());
        await using var relay = new AgentEgressRelay(
            killSwitch,
            AllowedDomainSet.AllowAnyPublicDomain,
            dnsResolver: (_, _) =>
            {
                Interlocked.Increment(ref localLookups);
                return Task.FromResult<IPAddress[]>([IPAddress.Parse("198.18.0.5")]);
            },
            pinnedDialer: (_, _, _) => throw new InvalidOperationException("Direct dialing must not be used with an upstream proxy."),
            upstreamSocks5Relay: upstream);
        relay.Start();
        killSwitch.RenewHeartbeat(TimeSpan.FromSeconds(15));

        Assert.Equal((byte)0x00, await ConnectAsync(relay.Port, "shop.example.com", 443, ct));
        Assert.Equal("3|shop.example.com:443", await upstream.FirstRequest.WaitAsync(TimeSpan.FromSeconds(5), ct));
        Assert.Equal((byte)0x02, await ConnectAsync(relay.Port, "nas", 443, ct));
        Assert.Equal((byte)0x02, await ConnectAsync(relay.Port, "router.lan", 443, ct));
        Assert.Equal((byte)0x02, await ConnectAsync(relay.Port, "192.168.1.1", 443, ct));
        Assert.Equal(1, upstream.RequestCount);
        Assert.Equal(0, localLookups);
    }

    /// <summary>
    /// 只在内网有意义的名称应被识别，普通公网域名不受影响。
    /// </summary>
    /// <param name="host">主机名。</param>
    /// <param name="expected">是否属于内网名称。</param>
    [Theory]
    [InlineData("nas", true)]
    [InlineData("router.lan", true)]
    [InlineData("printer.home.arpa", true)]
    [InlineData("wiki.corp", true)]
    [InlineData("example.com", false)]
    [InlineData("lan.example.com", false)]
    public void IsPrivateNetworkHostName_RecognisesInternalNames(string host, bool expected) =>
        Assert.Equal(expected, UrlEgressPolicy.IsPrivateNetworkHostName(host));

    /// <summary>以域名形式向中继发起 SOCKS5 CONNECT 并返回回复码。</summary>
    /// <param name="relayPort">中继端口。</param>
    /// <param name="host">目标主机。</param>
    /// <param name="port">目标端口。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>SOCKS5 回复码。</returns>
    private static async Task<byte> ConnectAsync(int relayPort, string host, ushort port, CancellationToken ct)
    {
        using var tcp = new TcpClient(AddressFamily.InterNetwork);
        await tcp.ConnectAsync(IPAddress.Loopback, relayPort, ct);
        var stream = tcp.GetStream();
        await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, ct);
        await stream.ReadExactlyAsync(new byte[2], ct);

        var hostBytes = Encoding.ASCII.GetBytes(host);
        var request = new byte[5 + hostBytes.Length + 2];
        request[0] = 0x05;
        request[1] = 0x01;
        request[3] = 0x03;
        request[4] = (byte)hostBytes.Length;
        hostBytes.CopyTo(request, 5);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(5 + hostBytes.Length, 2), port);
        await stream.WriteAsync(request, ct);

        var reply = new byte[10];
        await stream.ReadExactlyAsync(reply, ct);
        return reply[1];
    }

    /// <summary>记录收到的 CONNECT 目标并一律回复成功的假上游中继。</summary>
    private sealed class RecordingUpstreamRelay : IProxyRelay
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource<string> _firstRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _requestCount;

        /// <inheritdoc />
        public int Port { get; private set; }

        /// <summary>获取首个 CONNECT 请求，格式为 <c>ATYP|主机:端口</c>。</summary>
        public Task<string> FirstRequest => _firstRequest.Task;

        /// <summary>获取收到的 CONNECT 请求总数。</summary>
        public int RequestCount => Volatile.Read(ref _requestCount);

        /// <inheritdoc />
        public void Start()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
        }

        /// <inheritdoc />
        public void Dispose() => _listener.Stop();

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            _listener.Stop();
            return ValueTask.CompletedTask;
        }

        /// <summary>逐个受理连接，直到监听停止。</summary>
        /// <returns>异步任务。</returns>
        private async Task AcceptLoopAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    await HandleAsync(client.GetStream());
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException or IOException)
            {
                _firstRequest.TrySetException(ex);
            }
        }

        /// <summary>完成一次匿名握手并记录 CONNECT 目标。</summary>
        /// <param name="stream">客户端流。</param>
        /// <returns>异步任务。</returns>
        private async Task HandleAsync(NetworkStream stream)
        {
            await stream.ReadExactlyAsync(new byte[3]);
            await stream.WriteAsync(new byte[] { 0x05, 0x00 });
            var head = new byte[4];
            await stream.ReadExactlyAsync(head);
            var length = head[3] switch
            {
                0x03 => stream.ReadByte(),
                0x04 => 16,
                _ => 4,
            };
            var address = new byte[length + 2];
            await stream.ReadExactlyAsync(address);
            var host = head[3] == 0x03
                ? Encoding.ASCII.GetString(address, 0, length)
                : new IPAddress(address.AsSpan(0, length)).ToString();
            Interlocked.Increment(ref _requestCount);
            _firstRequest.TrySetResult($"{head[3]}|{host}:{BinaryPrimitives.ReadUInt16BigEndian(address.AsSpan(length, 2))}");
            await stream.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0, 0 });
        }
    }
}
