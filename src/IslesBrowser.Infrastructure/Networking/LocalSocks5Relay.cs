using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Infrastructure.Logging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace IslesBrowser.Infrastructure.Networking;

/// <summary>
/// 绑定在 <c>127.0.0.1</c> 随机空闲端口的本地 RFC 1928 SOCKS5 代理中继。
/// 负责接收 Chromium 的无认证 SOCKS5 CONNECT 请求（保留域名远端解析以防 DNS 泄露），
/// 并向上游 SOCKS5 / HTTP / HTTPS 代理完成认证与双向流转发，避免上游代理凭据暴露到浏览器进程或命令行中。
/// </summary>
public sealed class LocalSocks5Relay : IProxyRelay
{
    private const int MaxHttpHeaderBytes = 16 * 1024;
    private static readonly TimeSpan ClientHandshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan UpstreamConnectTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ClientDrainTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HalfCloseDrainTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan AcceptRetryDelay = TimeSpan.FromMilliseconds(100);

    private readonly ProxyCredentials _upstream;
    private readonly ILogger<LocalSocks5Relay> _logger;
    private readonly TimeSpan _clientHandshakeTimeout;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<long, Task> _activeClients = new();
    private long _nextClientId;
    private Task? _acceptLoop;
    private int _disposed;

    /// <summary>
    /// 初始化面向指定上游代理的本地 SOCKS5 中继实例。
    /// </summary>
    /// <param name="upstream">
    /// 已解密的上游代理连接凭据。
    /// </param>
    /// <param name="logger">
    /// 可选脱敏诊断日志记录器（绝不记录上游用户名或密码）。
    /// </param>
    public LocalSocks5Relay(ProxyCredentials upstream, ILogger<LocalSocks5Relay>? logger = null)
        : this(upstream, ClientHandshakeTimeout, logger)
    {
    }

    /// <summary>
    /// 初始化面向指定上游代理的本地 SOCKS5 中继实例并允许自定义本地握手超时（供自动化测试加速验证超时行为）。
    /// </summary>
    /// <param name="upstream">
    /// 已解密的上游代理连接凭据。
    /// </param>
    /// <param name="clientHandshakeTimeout">
    /// 本地客户端 SOCKS5 握手与 CONNECT 解析超时时长。
    /// </param>
    /// <param name="logger">
    /// 可选脱敏诊断日志记录器（绝不记录上游用户名或密码）。
    /// </param>
    internal LocalSocks5Relay(ProxyCredentials upstream, TimeSpan clientHandshakeTimeout, ILogger<LocalSocks5Relay>? logger = null)
    {
        _upstream = upstream ?? throw new ArgumentNullException(nameof(upstream));
        _clientHandshakeTimeout = clientHandshakeTimeout > TimeSpan.Zero ? clientHandshakeTimeout : ClientHandshakeTimeout;
        _logger = logger ?? NullLogger<LocalSocks5Relay>.Instance;
        _listener = new TcpListener(IPAddress.Loopback, 0);
    }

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
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    /// <summary>
    /// 异步停止监听、等待在途客户端连接限时收尾并释放全部资源。
    /// </summary>
    /// <returns>
    /// 释放完成后的异步任务。
    /// </returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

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
                await Task.WhenAll(inflight).WaitAsync(ClientDrainTimeout).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                InfrastructureLog.RelayDrainTimedOut(_logger, inflight.Length, Port);
            }
        }

        _cts.Dispose();
    }

    /// <summary>
    /// 同步停止监听并限时等待受理循环与在途客户端连接收尾后释放中继资源。
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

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
                Task.WhenAll(inflight).Wait(ClientDrainTimeout);
            }
            catch (AggregateException)
            {
            }
        }

        _cts.Dispose();
    }

    /// <summary>
    /// 安全停止本地回环监听器，忽略重复停止或底层套接字关闭异常。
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
    /// 后台循环接收来自本机 Chromium 的 SOCKS5 客户端连接，并登记全部在途连接任务以便停机收尾。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 监听循环退出后的异步任务。
    /// </returns>
    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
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
                // 句柄耗尽等错误会立即重复出现：短暂等待再重试，避免空转占满 CPU。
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

            var clientId = Interlocked.Increment(ref _nextClientId);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeClients[clientId] = completion.Task;
            _ = Task.Run(() => RunTrackedClientAsync(clientId, client, completion, cancellationToken), CancellationToken.None);
        }
    }

    /// <summary>
    /// 执行单条客户端连接并在退出时自动从在途任务集合中注销并通知停机等待器。
    /// </summary>
    /// <param name="clientId">
    /// 连接追踪序号。
    /// </param>
    /// <param name="client">
    /// 已接受的客户端套接字。
    /// </param>
    /// <param name="completion">
    /// 先于任务启动前已登记的完成信号源，杜绝快速完成导致字典残留。
    /// </param>
    /// <param name="cancellationToken">
    /// 中继关闭取消令牌。
    /// </param>
    /// <returns>
    /// 客户端处理完成后的异步任务。
    /// </returns>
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
    /// 处理单条本地 SOCKS5 客户端连接：完成握手、解析目标地址、连接上游并双向转发数据。
    /// </summary>
    /// <param name="client">
    /// 已接受的本机客户端套接字。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 单条连接结束后的异步任务。
    /// </returns>
    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            client.NoDelay = true;
            await using var clientStream = client.GetStream();

            try
            {
                // 1. RFC 1928 方法协商与 CONNECT 请求解析（绑定 10 秒握手超时，防止空闲半连接长期占槽）
                byte atyp;
                byte[] rawAddrPayload;
                string targetHost;
                byte[] portBuf;
                ushort targetPort;

                using (var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    handshakeCts.CancelAfter(_clientHandshakeTimeout);
                    var hsToken = handshakeCts.Token;

                    var greetingHeader = new byte[2];
                    await ReadExactAsync(clientStream, greetingHeader, hsToken).ConfigureAwait(false);
                    if (greetingHeader[0] != 0x05)
                    {
                        return;
                    }

                    var methodCount = greetingHeader[1];
                    var methods = new byte[methodCount];
                    await ReadExactAsync(clientStream, methods, hsToken).ConfigureAwait(false);
                    if (!methods.Contains((byte)0x00))
                    {
                        await clientStream.WriteAsync(new byte[] { 0x05, 0xFF }, hsToken).ConfigureAwait(false);
                        return;
                    }

                    await clientStream.WriteAsync(new byte[] { 0x05, 0x00 }, hsToken).ConfigureAwait(false);

                    // 2. 读取 CONNECT 请求与目标地址
                    var reqHeader = new byte[4];
                    await ReadExactAsync(clientStream, reqHeader, hsToken).ConfigureAwait(false);
                    if (reqHeader[0] != 0x05)
                    {
                        return;
                    }

                    if (reqHeader[1] != 0x01)
                    {
                        // 仅允许 TCP CONNECT；显式拒绝 UDP ASSOCIATE / BIND 以避免绕过代理。
                        await SendReplyAsync(clientStream, 0x07, hsToken).ConfigureAwait(false);
                        return;
                    }

                    atyp = reqHeader[3];
                    switch (atyp)
                    {
                        case 0x01:
                            rawAddrPayload = new byte[4];
                            await ReadExactAsync(clientStream, rawAddrPayload, hsToken).ConfigureAwait(false);
                            targetHost = new IPAddress(rawAddrPayload).ToString();
                            break;
                        case 0x03:
                            var lenBuf = new byte[1];
                            await ReadExactAsync(clientStream, lenBuf, hsToken).ConfigureAwait(false);
                            var domainLen = lenBuf[0];
                            rawAddrPayload = new byte[1 + domainLen];
                            rawAddrPayload[0] = domainLen;
                            await ReadExactAsync(clientStream, rawAddrPayload.AsMemory(1, domainLen), hsToken).ConfigureAwait(false);
                            targetHost = Encoding.ASCII.GetString(rawAddrPayload, 1, domainLen);
                            if (!IsSafeTargetHost(targetHost))
                            {
                                await SendReplyAsync(clientStream, 0x01, hsToken).ConfigureAwait(false);
                                return;
                            }

                            break;
                        case 0x04:
                            rawAddrPayload = new byte[16];
                            await ReadExactAsync(clientStream, rawAddrPayload, hsToken).ConfigureAwait(false);
                            targetHost = new IPAddress(rawAddrPayload).ToString();
                            break;
                        default:
                            await SendReplyAsync(clientStream, 0x08, hsToken).ConfigureAwait(false);
                            return;
                    }

                    portBuf = new byte[2];
                    await ReadExactAsync(clientStream, portBuf, hsToken).ConfigureAwait(false);
                    targetPort = BinaryPrimitives.ReadUInt16BigEndian(portBuf);
                }

                // 3. 建立上游代理隧道
                using var upstreamTcp = new TcpClient { NoDelay = true };
                Stream? upstreamStream = null;
                try
                {
                    using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    connectCts.CancelAfter(UpstreamConnectTimeout);

                    await upstreamTcp.ConnectAsync(_upstream.Host, _upstream.Port, connectCts.Token).ConfigureAwait(false);
                    upstreamStream = await NegotiateUpstreamAsync(
                        upstreamTcp,
                        atyp,
                        rawAddrPayload,
                        portBuf,
                        targetHost,
                        targetPort,
                        connectCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or InvalidOperationException or System.Security.Authentication.AuthenticationException)
                {
                    if (upstreamStream is not null)
                    {
                        await upstreamStream.DisposeAsync().ConfigureAwait(false);
                    }

                    if (!cancellationToken.IsCancellationRequested)
                    {
                        InfrastructureLog.RelayUpstreamFailed(
                            _logger,
                            _upstream.Protocol,
                            ex.GetType().Name);
                    }

                    await SendReplyAsync(clientStream, 0x05, cancellationToken).ConfigureAwait(false);
                    return;
                }

                await using (upstreamStream)
                {
                    // 4. 回复本地客户端建立成功，开始双向透传
                    await SendReplyAsync(clientStream, 0x00, cancellationToken).ConfigureAwait(false);

                    using var pipeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    var c2u = PumpAsync(clientStream, upstreamStream, upstreamTcp.Client, pipeCts);
                    var u2c = PumpAsync(upstreamStream, clientStream, client.Client, pipeCts);
                    await Task.WhenAll(c2u, u2c).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or EndOfStreamException)
            {
                // 客户端断开、隧道关闭或中继停止均为正常连接终止路径。
            }
        }
    }

    /// <summary>
    /// 校验 SOCKS5 域名目标主机不含控制字符、空白或 CRLF，防止向上游 HTTP CONNECT 转发时发生请求头注入。
    /// </summary>
    /// <param name="host">
    /// 待校验的目标主机字符串。
    /// </param>
    /// <returns>
    /// 合法安全返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    private static bool IsSafeTargetHost(string host)
    {
        if (string.IsNullOrEmpty(host))
        {
            return false;
        }

        foreach (var ch in host)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 按上游代理协议类型完成握手与隧道建立，返回可供双向读写的数据流。
    /// </summary>
    /// <param name="upstreamTcp">
    /// 已建立 TCP 连接的上游代理客户端。
    /// </param>
    /// <param name="atyp">
    /// 本地 SOCKS5 请求中的目标地址类型字节。
    /// </param>
    /// <param name="rawAddrPayload">
    /// 目标地址原始字节（域名类型已包含首字节长度）。
    /// </param>
    /// <param name="portBuf">
    /// 大端序 2 字节目标端口。
    /// </param>
    /// <param name="targetHost">
    /// 文本形式目标主机或 IP。
    /// </param>
    /// <param name="targetPort">
    /// 目标端口号。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 已打通目标端点的上游数据流。
    /// </returns>
    private async Task<Stream> NegotiateUpstreamAsync(
        TcpClient upstreamTcp,
        byte atyp,
        byte[] rawAddrPayload,
        byte[] portBuf,
        string targetHost,
        int targetPort,
        CancellationToken cancellationToken)
    {
        Stream stream = upstreamTcp.GetStream();

        if (_upstream.Protocol == ProxyProtocol.Socks5)
        {
            await NegotiateUpstreamSocks5Async(stream, atyp, rawAddrPayload, portBuf, cancellationToken).ConfigureAwait(false);
            return stream;
        }

        if (_upstream.Protocol == ProxyProtocol.Https)
        {
            var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
            try
            {
                await ssl.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions { TargetHost = _upstream.Host },
                    cancellationToken).ConfigureAwait(false);
                await NegotiateUpstreamHttpConnectAsync(ssl, targetHost, targetPort, cancellationToken).ConfigureAwait(false);
                return ssl;
            }
            catch
            {
                await ssl.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        await NegotiateUpstreamHttpConnectAsync(stream, targetHost, targetPort, cancellationToken).ConfigureAwait(false);
        return stream;
    }

    /// <summary>
    /// 与上游 SOCKS5 服务器完成版本/认证协商并转发目标 <c>CONNECT</c> 请求。
    /// </summary>
    /// <param name="stream">
    /// 上游连接流。
    /// </param>
    /// <param name="atyp">
    /// 目标地址类型字节。
    /// </param>
    /// <param name="rawAddrPayload">
    /// 目标地址原始字节。
    /// </param>
    /// <param name="portBuf">
    /// 大端序目标端口字节。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 握手完成后的异步任务。
    /// </returns>
    private async Task NegotiateUpstreamSocks5Async(
        Stream stream,
        byte atyp,
        byte[] rawAddrPayload,
        byte[] portBuf,
        CancellationToken cancellationToken)
    {
        var hasCredentials = !string.IsNullOrEmpty(_upstream.Username) || !string.IsNullOrEmpty(_upstream.Password);
        byte[] greeting = hasCredentials ? [0x05, 0x02, 0x00, 0x02] : [0x05, 0x01, 0x00];
        await stream.WriteAsync(greeting, cancellationToken).ConfigureAwait(false);

        var choice = new byte[2];
        await ReadExactAsync(stream, choice, cancellationToken).ConfigureAwait(false);
        if (choice[0] != 0x05)
        {
            throw new IOException("Upstream SOCKS5 server returned an invalid version.");
        }

        if (choice[1] == 0x02)
        {
            var userBytes = Encoding.UTF8.GetBytes(_upstream.Username ?? string.Empty);
            var passBytes = Encoding.UTF8.GetBytes(_upstream.Password ?? string.Empty);
            byte[]? auth = null;
            try
            {
                if (userBytes.Length > 255 || passBytes.Length > 255)
                {
                    throw new InvalidOperationException("SOCKS5 username/password exceeds 255 bytes.");
                }

                auth = new byte[3 + userBytes.Length + passBytes.Length];
                auth[0] = 0x01;
                auth[1] = (byte)userBytes.Length;
                Buffer.BlockCopy(userBytes, 0, auth, 2, userBytes.Length);
                auth[2 + userBytes.Length] = (byte)passBytes.Length;
                Buffer.BlockCopy(passBytes, 0, auth, 3 + userBytes.Length, passBytes.Length);

                await stream.WriteAsync(auth, cancellationToken).ConfigureAwait(false);
                var authResp = new byte[2];
                await ReadExactAsync(stream, authResp, cancellationToken).ConfigureAwait(false);
                if (authResp[0] != 0x01 || authResp[1] != 0x00)
                {
                    throw new IOException("Upstream SOCKS5 authentication failed.");
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(userBytes);
                CryptographicOperations.ZeroMemory(passBytes);
                if (auth is not null)
                {
                    CryptographicOperations.ZeroMemory(auth);
                }
            }
        }
        else if (choice[1] != 0x00)
        {
            throw new IOException($"Upstream SOCKS5 rejected auth methods (0x{choice[1]:X2}).");
        }

        var connectReq = new byte[4 + rawAddrPayload.Length + 2];
        connectReq[0] = 0x05;
        connectReq[1] = 0x01;
        connectReq[2] = 0x00;
        connectReq[3] = atyp;
        Buffer.BlockCopy(rawAddrPayload, 0, connectReq, 4, rawAddrPayload.Length);
        Buffer.BlockCopy(portBuf, 0, connectReq, 4 + rawAddrPayload.Length, 2);

        await stream.WriteAsync(connectReq, cancellationToken).ConfigureAwait(false);

        var replyHead = new byte[4];
        await ReadExactAsync(stream, replyHead, cancellationToken).ConfigureAwait(false);
        if (replyHead[0] != 0x05 || replyHead[1] != 0x00)
        {
            throw new IOException($"Upstream SOCKS5 CONNECT failed with code 0x{replyHead[1]:X2}.");
        }

        // 消费上游回复中的 BND.ADDR 与 BND.PORT 字节。
        var skipLen = replyHead[3] switch
        {
            0x01 => 4 + 2,
            0x04 => 16 + 2,
            0x03 => await ReadByteLengthAsync(stream, cancellationToken).ConfigureAwait(false) + 2,
            _ => throw new IOException($"Upstream SOCKS5 returned unsupported address type 0x{replyHead[3]:X2}."),
        };
        var discard = new byte[skipLen];
        await ReadExactAsync(stream, discard, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 与上游 HTTP/HTTPS 代理通过 <c>CONNECT</c> 建立加密或明文隧道（自动附加 Basic 认证头并校验响应头上限）。
    /// </summary>
    /// <param name="stream">
    /// 上游连接流。
    /// </param>
    /// <param name="targetHost">
    /// 目标主机或 IP。
    /// </param>
    /// <param name="targetPort">
    /// 目标端口。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 隧道建立完成后的异步任务。
    /// </returns>
    private async Task NegotiateUpstreamHttpConnectAsync(
        Stream stream,
        string targetHost,
        int targetPort,
        CancellationToken cancellationToken)
    {
        if (!IsSafeTargetHost(targetHost))
        {
            throw new IOException("Target host contains forbidden control or whitespace characters.");
        }

        var formattedHost = targetHost.Contains(':', StringComparison.Ordinal) && !targetHost.StartsWith('[')
            ? $"[{targetHost}]"
            : targetHost;
        var authority = string.Create(CultureInfo.InvariantCulture, $"{formattedHost}:{targetPort}");

        var sb = new StringBuilder(160);
        sb.Append("CONNECT ").Append(authority).Append(" HTTP/1.1\r\n");
        sb.Append("Host: ").Append(authority).Append("\r\n");
        sb.Append("Proxy-Connection: Keep-Alive\r\n");

        if (!string.IsNullOrEmpty(_upstream.Username) || !string.IsNullOrEmpty(_upstream.Password))
        {
            var rawCreds = Encoding.UTF8.GetBytes($"{_upstream.Username ?? string.Empty}:{_upstream.Password ?? string.Empty}");
            try
            {
                var token = Convert.ToBase64String(rawCreds);
                sb.Append("Proxy-Authorization: Basic ").Append(token).Append("\r\n");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(rawCreds);
            }
        }

        sb.Append("\r\n");
        var reqBytes = Encoding.ASCII.GetBytes(sb.ToString());
        try
        {
            await stream.WriteAsync(reqBytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(reqBytes);
        }

        var headerBytes = new List<byte>(256);
        var single = new byte[1];
        var foundTerminator = false;
        while (headerBytes.Count < MaxHttpHeaderBytes)
        {
            var read = await stream.ReadAsync(single, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException("Upstream HTTP proxy closed connection during CONNECT handshake.");
            }

            headerBytes.Add(single[0]);
            var count = headerBytes.Count;
            if (count >= 4 &&
                headerBytes[count - 4] == '\r' &&
                headerBytes[count - 3] == '\n' &&
                headerBytes[count - 2] == '\r' &&
                headerBytes[count - 1] == '\n')
            {
                foundTerminator = true;
                break;
            }
        }

        if (!foundTerminator)
        {
            throw new IOException($"Upstream HTTP proxy response headers exceeded {MaxHttpHeaderBytes} bytes.");
        }

        var headerText = Encoding.ASCII.GetString(headerBytes.ToArray());
        var firstLineEnd = headerText.IndexOf("\r\n", StringComparison.Ordinal);
        var statusLine = firstLineEnd > 0 ? headerText[..firstLineEnd] : headerText;
        var parts = statusLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !parts[0].StartsWith("HTTP/1.", StringComparison.OrdinalIgnoreCase) || parts[1] != "200")
        {
            throw new IOException($"Upstream HTTP proxy rejected CONNECT: '{statusLine}'.");
        }
    }

    /// <summary>
    /// 从流中读取单字节域名长度。
    /// </summary>
    /// <param name="stream">
    /// 输入流。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 读取到的长度字节值。
    /// </returns>
    private static async Task<int> ReadByteLengthAsync(Stream stream, CancellationToken cancellationToken)
    {
        var b = new byte[1];
        await ReadExactAsync(stream, b, cancellationToken).ConfigureAwait(false);
        return b[0];
    }

    /// <summary>
    /// 向本地 SOCKS5 客户端发送标准 10 字节应答报文。
    /// </summary>
    /// <param name="stream">
    /// 客户端流。
    /// </param>
    /// <param name="replyCode">
    /// RFC 1928 应答码（<c>0x00</c> 表示成功）。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 写入完成后的异步任务。
    /// </returns>
    private static Task SendReplyAsync(Stream stream, byte replyCode, CancellationToken cancellationToken)
    {
        byte[] reply = [0x05, replyCode, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        return stream.WriteAsync(reply, cancellationToken).AsTask();
    }

    /// <summary>
    /// 持续单向拷贝流：源端正常结束时仅半关闭目标发送端，让对向剩余数据限时传完；异常时立即取消对向拷贝。
    /// </summary>
    /// <param name="source">
    /// 源数据流。
    /// </param>
    /// <param name="destination">
    /// 目标数据流。
    /// </param>
    /// <param name="destinationSocket">
    /// 目标数据流的底层套接字。
    /// </param>
    /// <param name="cts">
    /// 双向共享的取消令牌源。
    /// </param>
    /// <returns>
    /// 拷贝结束后的异步任务。
    /// </returns>
    private static async Task PumpAsync(Stream source, Stream destination, Socket destinationSocket, CancellationTokenSource cts)
    {
        var halfClosed = false;
        try
        {
            await source.CopyToAsync(destination, 16384, cts.Token).ConfigureAwait(false);
            if (destination is SslStream tls)
            {
                await tls.ShutdownAsync().WaitAsync(cts.Token).ConfigureAwait(false);
            }

            destinationSocket.Shutdown(SocketShutdown.Send);

            // 限时防止对端始终不关闭造成半开连接泄漏。
            cts.CancelAfter(HalfCloseDrainTimeout);
            halfClosed = true;
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            if (!halfClosed)
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 精确读满目标缓冲区，流提前关闭时抛出 <see cref="EndOfStreamException"/>。
    /// </summary>
    /// <param name="stream">
    /// 输入流。
    /// </param>
    /// <param name="buffer">
    /// 目标缓冲区。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 读满完成后的异步任务。
    /// </returns>
    private static async Task ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException("Unexpected end of stream during SOCKS5 handshake.");
            }

            offset += read;
        }
    }
}
