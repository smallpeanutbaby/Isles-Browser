using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IslesBrowser.Core.Agent;
using IslesBrowser.Infrastructure.Networking;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 面向 Agent 受控浏览器环境的独立本地回环 SOCKS5 出网闸门中继（实现 <see cref="IProxyRelay"/>）。
/// 核心安全特性：
/// <list type="bullet">
/// <item><description>以 <see cref="AgentRelayKillSwitch"/> 为独立安全事实源：默认拒绝全部 CONNECT，仅有效短 TTL Capability Heartbeat 期间放行；撤销或过期瞬间切断全部既有 TCP 隧道。</description></item>
/// <item><description>严格校验 <see cref="UrlEgressPolicy"/> 与 <see cref="AllowedDomainSet"/>（含 IDN 规范化与变形数值 IP 拦截）。</description></item>
/// <item><description>直连出网时执行单次 DNS 解析 + 全量解析 IP 复检 + <b>Pinned-IP 固定 IP 拨号</b>，消除 DNS Rebinding 与 CONNECT TOCTOU 竞态。</description></item>
/// <item><description>环境绑定了上游代理时不做本机 DNS 解析（否则访问过的域名会泄露给本机 DNS）：域名原样交给上游代理解析，仅保留 IP 字面量与内网主机名拦截。</description></item>
/// </list>
/// </summary>
public sealed class AgentEgressRelay : IProxyRelay
{
    private static readonly TimeSpan DefaultHandshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(2);

    private readonly AgentRelayKillSwitch _killSwitch;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _dnsResolver;
    private readonly Func<IPAddress, int, CancellationToken, Task<TcpClient>> _pinnedDialer;
    private readonly IProxyRelay? _upstreamSocks5Relay;
    private readonly IAgentAuditSink? _auditSink;
    private readonly TimeSpan _handshakeTimeout;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<long, Task> _activeClients = new();
    private long _nextClientId;
    private Task? _acceptLoop;
    private int _disposed;

    /// <summary>
    /// 初始化面向 Agent 受控环境的本地回环 Pinned-IP SOCKS5 出网中继。
    /// </summary>
    /// <param name="killSwitch">绑定的独立 Kill Switch 与 Heartbeat 事实源。</param>
    /// <param name="allowedDomains">浏览器启动时的允许域名集合（默认应传入严格白名单或显式 <see cref="AllowedDomainSet.AllowAnyPublicDomain"/>）；写入 <see cref="AgentRelayKillSwitch.AllowedDomains"/>，之后随任务更换。</param>
    /// <param name="auditSink">可选脱敏审计接收器（记录出网拒绝事件）。</param>
    /// <param name="dnsResolver">可选 DNS 解析委托（供单元测试注入受控/DNS Rebinding 场景，默认 <see cref="Dns.GetHostAddressesAsync(string, CancellationToken)"/>）。</param>
    /// <param name="pinnedDialer">可选固定 IP 拨号委托（供单元测试断言实际拨号 IP 等于已验证的 Pinned IP）。</param>
    /// <param name="handshakeTimeout">可选本地 SOCKS5 握手超时时长。</param>
    /// <param name="upstreamSocks5Relay">可选上游环境代理的本地回环 SOCKS5 中继（提供时出网校验与 Kill Switch 通过后经该上游转发，域名由上游解析、不再触发本机 DNS，并在释放时一并回收）。</param>
    public AgentEgressRelay(
        AgentRelayKillSwitch killSwitch,
        AllowedDomainSet allowedDomains,
        IAgentAuditSink? auditSink = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null,
        Func<IPAddress, int, CancellationToken, Task<TcpClient>>? pinnedDialer = null,
        TimeSpan? handshakeTimeout = null,
        IProxyRelay? upstreamSocks5Relay = null)
    {
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _killSwitch.AllowedDomains = allowedDomains ?? throw new ArgumentNullException(nameof(allowedDomains));
        _auditSink = auditSink;
        _dnsResolver = dnsResolver ?? ResolveHostAddressesAsync;
        _pinnedDialer = pinnedDialer ?? DefaultPinnedDialAsync;
        _handshakeTimeout = handshakeTimeout is { } t && t > TimeSpan.Zero ? t : DefaultHandshakeTimeout;
        _upstreamSocks5Relay = upstreamSocks5Relay;
        _listener = new TcpListener(IPAddress.Loopback, 0);
    }

    /// <summary>
    /// 获取本中继绑定的独立 Kill Switch 实例。
    /// </summary>
    public AgentRelayKillSwitch KillSwitch => _killSwitch;

    /// <inheritdoc />
    public int Port { get; private set; }

    /// <inheritdoc />
    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_acceptLoop is not null)
        {
            return;
        }

        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token), CancellationToken.None);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _killSwitch.Revoke("relay_disposing");
        await _cts.CancelAsync().ConfigureAwait(false);
        StopListenerSafely();

        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.ConfigureAwait(false);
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
                await Task.WhenAll(inflight).WaitAsync(DrainTimeout).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
            }
        }

        if (_upstreamSocks5Relay is not null)
        {
            await _upstreamSocks5Relay.DisposeAsync().ConfigureAwait(false);
        }

        _cts.Dispose();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _killSwitch.Revoke("relay_disposing");
        _cts.Cancel();
        StopListenerSafely();

        if (_acceptLoop is not null)
        {
            try
            {
                _acceptLoop.Wait(TimeSpan.FromMilliseconds(500));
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
                Task.WhenAll(inflight).Wait(DrainTimeout);
            }
            catch (AggregateException)
            {
            }
        }

        _upstreamSocks5Relay?.Dispose();
        _cts.Dispose();
    }

    /// <summary>
    /// 后台接收本地回环 SOCKS5 客户端连接并追踪生命周期。
    /// </summary>
    /// <param name="cancellationToken">关闭取消令牌。</param>
    /// <returns>监听循环异步任务。</returns>
    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            var id = Interlocked.Increment(ref _nextClientId);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeClients[id] = completion.Task;
            _ = Task.Run(() => RunTrackedClientAsync(id, client, completion, cancellationToken), CancellationToken.None);
        }
    }

    /// <summary>
    /// 运行单条客户端连接并在结束时注销。
    /// </summary>
    /// <param name="clientId">客户端序号。</param>
    /// <param name="client">客户端套接字。</param>
    /// <param name="completion">完成通知信号源。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task RunTrackedClientAsync(
        long clientId,
        TcpClient client,
        TaskCompletionSource completion,
        CancellationToken cancellationToken)
    {
        try
        {
            await HandleClientAsync(client, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _activeClients.TryRemove(clientId, out _);
            completion.TrySetResult();
        }
    }

    /// <summary>
    /// 执行单条 SOCKS5 握手、Kill Switch 心跳检查、SSRF/域名策略检验、单次解析 Pinned-IP 拨号与受控双向转发。
    /// </summary>
    /// <param name="client">本地回环客户端连接。</param>
    /// <param name="cancellationToken">关闭取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            client.NoDelay = true;
            await using var clientStream = client.GetStream();

            try
            {
                string targetHost;
                ushort targetPort;
                byte atyp;

                using (var hsCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    hsCts.CancelAfter(_handshakeTimeout);
                    var hsToken = hsCts.Token;

                    var greeting = new byte[2];
                    await ReadExactAsync(clientStream, greeting, hsToken).ConfigureAwait(false);
                    if (greeting[0] != 0x05)
                    {
                        return;
                    }

                    var methods = new byte[greeting[1]];
                    await ReadExactAsync(clientStream, methods, hsToken).ConfigureAwait(false);
                    if (!methods.Contains((byte)0x00))
                    {
                        await clientStream.WriteAsync(new byte[] { 0x05, 0xFF }, hsToken).ConfigureAwait(false);
                        return;
                    }

                    await clientStream.WriteAsync(new byte[] { 0x05, 0x00 }, hsToken).ConfigureAwait(false);

                    var req = new byte[4];
                    await ReadExactAsync(clientStream, req, hsToken).ConfigureAwait(false);
                    if (req[0] != 0x05)
                    {
                        return;
                    }

                    if (req[1] != 0x01)
                    {
                        // 仅允许 TCP CONNECT，禁止 UDP ASSOCIATE / BIND。
                        await SendReplyAsync(clientStream, 0x07, hsToken).ConfigureAwait(false);
                        return;
                    }

                    atyp = req[3];
                    switch (atyp)
                    {
                        case 0x01:
                            var v4 = new byte[4];
                            await ReadExactAsync(clientStream, v4, hsToken).ConfigureAwait(false);
                            targetHost = new IPAddress(v4).ToString();
                            break;
                        case 0x03:
                            var len = new byte[1];
                            await ReadExactAsync(clientStream, len, hsToken).ConfigureAwait(false);
                            var hostBuf = new byte[len[0]];
                            await ReadExactAsync(clientStream, hostBuf, hsToken).ConfigureAwait(false);
                            targetHost = Encoding.ASCII.GetString(hostBuf);
                            break;
                        case 0x04:
                            var v6 = new byte[16];
                            await ReadExactAsync(clientStream, v6, hsToken).ConfigureAwait(false);
                            targetHost = new IPAddress(v6).ToString();
                            break;
                        default:
                            await SendReplyAsync(clientStream, 0x08, hsToken).ConfigureAwait(false);
                            return;
                    }

                    var portBuf = new byte[2];
                    await ReadExactAsync(clientStream, portBuf, hsToken).ConfigureAwait(false);
                    targetPort = BinaryPrimitives.ReadUInt16BigEndian(portBuf);
                }

                // 1. Kill Switch 独立事实源检查：无有效 Heartbeat 一律拒绝（SOCKS5 0x02 Connection not allowed by ruleset）
                if (!_killSwitch.IsAllowedNow())
                {
                    RecordBlockedAudit(targetHost, targetPort, "relay_killswitch_closed", _killSwitch.LastRevokeReason);
                    await SendReplyAsync(clientStream, 0x02, cancellationToken).ConfigureAwait(false);
                    return;
                }

                // 2. 静态 URL/主机/端口与 AllowedDomains 白名单校验
                var allowedDomains = _killSwitch.AllowedDomains;
                if (!UrlEgressPolicy.TryValidateTargetHostAndPort(targetHost, targetPort, allowedDomains, out var normalizedHost, out var egressError))
                {
                    RecordBlockedAudit(targetHost, targetPort, "relay_egress_policy_blocked", egressError);
                    await SendReplyAsync(clientStream, 0x02, cancellationToken).ConfigureAwait(false);
                    return;
                }

                // 3. 有上游代理时域名原样交给上游解析，本机不发 DNS 查询；直连时单次 DNS 解析 + 全量解析 IP SSRF 复检 + 选定 Pinned IP（彻底消除 DNS Rebinding / TOCTOU）
                IPAddress? pinnedIp = null;
                if (IPAddress.TryParse(normalizedHost, out var literalIp))
                {
                    if (UrlEgressPolicy.IsBlockedIpAddress(literalIp))
                    {
                        RecordBlockedAudit(normalizedHost, targetPort, "relay_ip_blocked", $"Blocked IP {literalIp}.");
                        await SendReplyAsync(clientStream, 0x02, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    pinnedIp = literalIp;
                }
                else if (_upstreamSocks5Relay is not null)
                {
                    // 本机看不到解析结果，无法复检 IP：只能在域名层面拦下明显指向内网的名称。
                    if (UrlEgressPolicy.IsPrivateNetworkHostName(normalizedHost))
                    {
                        RecordBlockedAudit(normalizedHost, targetPort, "relay_private_name_blocked", "Private network host name is not sent to the upstream proxy.");
                        await SendReplyAsync(clientStream, 0x02, cancellationToken).ConfigureAwait(false);
                        return;
                    }
                }
                else
                {
                    IPAddress[] resolved;
                    try
                    {
                        using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        dnsCts.CancelAfter(TimeSpan.FromSeconds(5));
                        resolved = await _dnsResolver(normalizedHost, dnsCts.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException)
                    {
                        RecordBlockedAudit(normalizedHost, targetPort, "relay_dns_failed", ex.GetType().Name);
                        await SendReplyAsync(clientStream, 0x04, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    if (!UrlEgressPolicy.TrySelectPinnedAddress(resolved, out var selected, out var dnsError) || selected is null)
                    {
                        RecordBlockedAudit(normalizedHost, targetPort, "relay_dns_rebind_blocked", dnsError);
                        await SendReplyAsync(clientStream, 0x02, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    pinnedIp = selected;
                }

                // 4. 拨号前再次确认 Kill Switch 仍然打开，随后拨号已校验的 Pinned IP（或把已校验的域名交给上游代理）
                if (!_killSwitch.IsAllowedNow())
                {
                    RecordBlockedAudit(normalizedHost, targetPort, "relay_killswitch_closed", _killSwitch.LastRevokeReason);
                    await SendReplyAsync(clientStream, 0x02, cancellationToken).ConfigureAwait(false);
                    return;
                }

                TcpClient remoteTcp;
                try
                {
                    using var dialCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    dialCts.CancelAfter(DefaultConnectTimeout);
                    if (_upstreamSocks5Relay is not null)
                    {
                        remoteTcp = await DialViaUpstreamSocks5Async(_upstreamSocks5Relay.Port, normalizedHost, pinnedIp, targetPort, dialCts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        // 直连路径必须有已校验的固定 IP，缺失时拒绝拨号。
                        remoteTcp = pinnedIp is not null
                            ? await _pinnedDialer(pinnedIp, targetPort, dialCts.Token).ConfigureAwait(false)
                            : throw new IOException("No validated address is available for a direct connection.");
                    }
                }
                catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
                {
                    await SendReplyAsync(clientStream, 0x05, cancellationToken).ConfigureAwait(false);
                    return;
                }

                using (remoteTcp)
                using (var tunnelCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    remoteTcp.NoDelay = true;

                    // 5. 将活动隧道登记至 Kill Switch：一旦 Heartbeat 过期或 Revoke，立即强制销毁双方套接字切断长连接/SW
                    if (!_killSwitch.TryRegisterTunnel(
                            tunnelCts,
                            () =>
                            {
                                TryCloseSocket(client);
                                TryCloseSocket(remoteTcp);
                            },
                            out var tunnelId))
                    {
                        await SendReplyAsync(clientStream, 0x02, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    try
                    {
                        // 解析与拨号期间已换成新任务：这条连接是按上一个任务的域名放行的，不能带进来。
                        if (!ReferenceEquals(allowedDomains, _killSwitch.AllowedDomains))
                        {
                            RecordBlockedAudit(normalizedHost, targetPort, "relay_task_changed", "Allowed domains changed while connecting.");
                            await SendReplyAsync(clientStream, 0x02, cancellationToken).ConfigureAwait(false);
                            return;
                        }

                        await using var remoteStream = remoteTcp.GetStream();
                        await SendReplyAsync(clientStream, 0x00, tunnelCts.Token).ConfigureAwait(false);

                        var c2r = PumpAsync(clientStream, remoteStream, tunnelCts, _killSwitch.RecordTraffic);
                        var r2c = PumpAsync(remoteStream, clientStream, tunnelCts, _killSwitch.RecordTraffic);
                        await Task.WhenAll(c2r, r2c).ConfigureAwait(false);
                    }
                    finally
                    {
                        _killSwitch.UnregisterTunnel(tunnelId);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or EndOfStreamException or ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>
    /// 记录出网被中继安全策略阻断的脱敏审计日志。
    /// </summary>
    /// <param name="host">目标主机。</param>
    /// <param name="port">目标端口。</param>
    /// <param name="code">拒绝码。</param>
    /// <param name="detail">原因详情。</param>
    private void RecordBlockedAudit(string host, int port, string code, string? detail)
    {
        _auditSink?.Record(new AgentAuditRecord(
            DateTimeOffset.UtcNow,
            Guid.Empty,
            0,
            _killSwitch.ProfileId,
            AgentCapabilityAudience.AgentRuntime,
            _killSwitch.RelayIdentity,
            "relay_connect",
            AgentToolTier.Tier1Interaction,
            "denied",
            code,
            [code],
            $"Blocked CONNECT to {host}:{port}: {detail}"));
    }

    /// <summary>
    /// 默认 DNS 解析委托。
    /// </summary>
    /// <param name="host">目标域名。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>解析出的全部 IP 地址数组。</returns>
    private static Task<IPAddress[]> ResolveHostAddressesAsync(string host, CancellationToken ct) =>
        Dns.GetHostAddressesAsync(host, ct);

    /// <summary>
    /// 默认固定 IP TCP 拨号器（直接使用已校验的 <see cref="IPAddress"/>，不再次触发 DNS 解析）。
    /// </summary>
    /// <param name="ip">已校验的固定 IP。</param>
    /// <param name="port">目标端口。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>已连接的 <see cref="TcpClient"/>。</returns>
    private static async Task<TcpClient> DefaultPinnedDialAsync(IPAddress ip, int port, CancellationToken ct)
    {
        var tcp = new TcpClient(ip.AddressFamily) { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(ip, port, ct).ConfigureAwait(false);
            return tcp;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>经由环境绑定的本地上游 SOCKS5 中继建立出网连接：域名以 ATYP=0x03 交给上游代理解析，IP 字面量按原 IP 发送。</summary>
    /// <param name="upstreamPort">本地上游 SOCKS5 中继端口。</param>
    /// <param name="host">已通过出网策略校验的 ASCII 主机名。</param>
    /// <param name="literalIp">目标本身是 IP 字面量时为已通过 SSRF 校验的 IP；目标是域名时为 <see langword="null"/>。</param>
    /// <param name="targetPort">目标端口。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>已建立转发隧道的客户端连接。</returns>
    private static async Task<TcpClient> DialViaUpstreamSocks5Async(int upstreamPort, string host, IPAddress? literalIp, int targetPort, CancellationToken ct)
    {
        var tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(IPAddress.Loopback, upstreamPort, ct).ConfigureAwait(false);
            var s = tcp.GetStream();
            await s.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, ct).ConfigureAwait(false);
            var greet = new byte[2];
            await ReadExactAsync(s, greet, ct).ConfigureAwait(false);
            if (greet[0] != 0x05 || greet[1] != 0x00)
            {
                throw new IOException("Upstream SOCKS5 relay rejected anonymous local handshake.");
            }

            byte atyp;
            byte[] addressPayload;
            if (literalIp is not null)
            {
                addressPayload = literalIp.GetAddressBytes();
                atyp = addressPayload.Length == 4 ? (byte)0x01 : (byte)0x04;
            }
            else
            {
                // 主机名已校验为不超过 253 字节的 ASCII，长度必定放得进单字节长度前缀。
                var hostBytes = Encoding.ASCII.GetBytes(host);
                addressPayload = [(byte)hostBytes.Length, .. hostBytes];
                atyp = 0x03;
            }

            var req = new byte[4 + addressPayload.Length + 2];
            req[0] = 0x05;
            req[1] = 0x01;
            req[2] = 0x00;
            req[3] = atyp;
            Buffer.BlockCopy(addressPayload, 0, req, 4, addressPayload.Length);
            BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(4 + addressPayload.Length, 2), (ushort)targetPort);
            await s.WriteAsync(req, ct).ConfigureAwait(false);

            var rep = new byte[4];
            await ReadExactAsync(s, rep, ct).ConfigureAwait(false);
            if (rep[0] != 0x05 || rep[1] != 0x00)
            {
                throw new IOException($"Upstream SOCKS5 relay CONNECT failed (code 0x{rep[1]:X2}).");
            }

            int skip = rep[3] switch
            {
                0x01 => 4 + 2,
                0x04 => 16 + 2,
                0x03 => -1,
                _ => throw new IOException("Upstream SOCKS5 relay returned invalid ATYP."),
            };
            if (skip < 0)
            {
                var lb = new byte[1];
                await ReadExactAsync(s, lb, ct).ConfigureAwait(false);
                skip = lb[0] + 2;
            }

            await ReadExactAsync(s, new byte[skip], ct).ConfigureAwait(false);
            return tcp;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 安全停止监听器。
    /// </summary>
    private void StopListenerSafely()
    {
        try
        {
            _listener.Stop();
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// 强制关闭指定 <see cref="TcpClient"/> 以瞬间中断在途阻塞读写。
    /// </summary>
    /// <param name="tcp">目标客户端连接。</param>
    private static void TryCloseSocket(TcpClient? tcp)
    {
        if (tcp is null)
        {
            return;
        }

        try
        {
            var socket = tcp.Client;
            socket?.Close(0);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or SocketException)
        {
        }

        try
        {
            tcp.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// 从流中精确读取指定字节数。
    /// </summary>
    /// <param name="stream">输入流。</param>
    /// <param name="buffer">目标缓冲区。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private static async Task ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], ct).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException("Unexpected EOF during SOCKS5 handshake.");
            }

            offset += read;
        }
    }

    /// <summary>
    /// 向本地客户端发送 RFC 1928 回复帧。
    /// </summary>
    /// <param name="stream">客户端流。</param>
    /// <param name="replyCode">回复状态码。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private static ValueTask SendReplyAsync(Stream stream, byte replyCode, CancellationToken ct)
    {
        byte[] frame = [0x05, replyCode, 0x00, 0x01, 0, 0, 0, 0, 0, 0];
        return stream.WriteAsync(frame, ct);
    }

    /// <summary>
    /// 单向流转发并在任一侧关闭或取消时立即取消对侧。
    /// </summary>
    /// <param name="source">源流。</param>
    /// <param name="destination">目标流。</param>
    /// <param name="cts">共享取消令牌源。</param>
    /// <param name="onTraffic">每转发一段数据时调用。</param>
    /// <returns>转发结束异步任务。</returns>
    private static async Task PumpAsync(Stream source, Stream destination, CancellationTokenSource cts, Action onTraffic)
    {
        var buf = new byte[16 * 1024];
        try
        {
            while (!cts.IsCancellationRequested)
            {
                var read = await source.ReadAsync(buf, cts.Token).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                onTraffic();
                await destination.WriteAsync(buf.AsMemory(0, read), cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            try
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
