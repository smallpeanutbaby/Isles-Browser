using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using IslesBrowser.Core.Proxies;

namespace IslesBrowser.Infrastructure.Networking;

/// <summary>
/// 绑定在 <c>127.0.0.1</c> 随机空闲端口的本地 RFC 1928 SOCKS5 代理中继。
/// 负责接收 Chromium 的无认证 SOCKS5 CONNECT 请求（保留域名远端解析以防 DNS 泄露），
/// 并向上游 SOCKS5 / HTTP / HTTPS 代理完成认证与双向流转发，避免上游代理凭据暴露到浏览器进程或命令行中。
/// </summary>
public sealed class LocalSocks5Relay : IAsyncDisposable, IDisposable
{
    private const int MaxHttpHeaderBytes = 16 * 1024;
    private static readonly TimeSpan UpstreamConnectTimeout = TimeSpan.FromSeconds(15);

    private readonly ProxyCredentials _upstream;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoop;
    private bool _disposed;

    /// <summary>
    /// 初始化面向指定上游代理的本地 SOCKS5 中继实例。
    /// </summary>
    /// <param name="upstream">
    /// 已解密的上游代理连接凭据。
    /// </param>
    public LocalSocks5Relay(ProxyCredentials upstream)
    {
        _upstream = upstream ?? throw new ArgumentNullException(nameof(upstream));
        _listener = new TcpListener(IPAddress.Loopback, 0);
    }

    /// <summary>
    /// 获取本机回环监听端口号（在调用 <see cref="Start"/> 后有效）。
    /// </summary>
    public int Port { get; private set; }

    /// <summary>
    /// 启动本地回环监听并开始在后台异步受理 SOCKS5 连接。
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_acceptLoop is not null)
        {
            return;
        }

        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    /// <summary>
    /// 异步停止监听并释放所有中继资源。
    /// </summary>
    /// <returns>
    /// 释放完成后的异步任务。
    /// </returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _cts.CancelAsync().ConfigureAwait(false);
        _listener.Stop();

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

        _cts.Dispose();
    }

    /// <summary>
    /// 同步停止监听并释放中继资源。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();
        _listener.Stop();
        _cts.Dispose();
    }

    /// <summary>
    /// 后台循环接收来自本机 Chromium 的 SOCKS5 客户端连接。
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
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None);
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
                // 1. RFC 1928 方法协商（本地回环仅接受无认证 0x00）
                var greetingHeader = new byte[2];
                await ReadExactAsync(clientStream, greetingHeader, cancellationToken).ConfigureAwait(false);
                if (greetingHeader[0] != 0x05)
                {
                    return;
                }

                var methodCount = greetingHeader[1];
                var methods = new byte[methodCount];
                await ReadExactAsync(clientStream, methods, cancellationToken).ConfigureAwait(false);
                if (!methods.Contains((byte)0x00))
                {
                    await clientStream.WriteAsync(new byte[] { 0x05, 0xFF }, cancellationToken).ConfigureAwait(false);
                    return;
                }

                await clientStream.WriteAsync(new byte[] { 0x05, 0x00 }, cancellationToken).ConfigureAwait(false);

                // 2. 读取 CONNECT 请求与目标地址
                var reqHeader = new byte[4];
                await ReadExactAsync(clientStream, reqHeader, cancellationToken).ConfigureAwait(false);
                if (reqHeader[0] != 0x05)
                {
                    return;
                }

                if (reqHeader[1] != 0x01)
                {
                    // 仅允许 TCP CONNECT；显式拒绝 UDP ASSOCIATE / BIND 以避免绕过代理。
                    await SendReplyAsync(clientStream, 0x07, cancellationToken).ConfigureAwait(false);
                    return;
                }

                var atyp = reqHeader[3];
                byte[] rawAddrPayload;
                string targetHost;
                switch (atyp)
                {
                    case 0x01:
                        rawAddrPayload = new byte[4];
                        await ReadExactAsync(clientStream, rawAddrPayload, cancellationToken).ConfigureAwait(false);
                        targetHost = new IPAddress(rawAddrPayload).ToString();
                        break;
                    case 0x03:
                        var lenBuf = new byte[1];
                        await ReadExactAsync(clientStream, lenBuf, cancellationToken).ConfigureAwait(false);
                        var domainLen = lenBuf[0];
                        rawAddrPayload = new byte[1 + domainLen];
                        rawAddrPayload[0] = domainLen;
                        await ReadExactAsync(clientStream, rawAddrPayload.AsMemory(1, domainLen), cancellationToken).ConfigureAwait(false);
                        targetHost = Encoding.ASCII.GetString(rawAddrPayload, 1, domainLen);
                        break;
                    case 0x04:
                        rawAddrPayload = new byte[16];
                        await ReadExactAsync(clientStream, rawAddrPayload, cancellationToken).ConfigureAwait(false);
                        targetHost = new IPAddress(rawAddrPayload).ToString();
                        break;
                    default:
                        await SendReplyAsync(clientStream, 0x08, cancellationToken).ConfigureAwait(false);
                        return;
                }

                var portBuf = new byte[2];
                await ReadExactAsync(clientStream, portBuf, cancellationToken).ConfigureAwait(false);
                var targetPort = BinaryPrimitives.ReadUInt16BigEndian(portBuf);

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
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or InvalidOperationException)
                {
                    if (upstreamStream is not null)
                    {
                        await upstreamStream.DisposeAsync().ConfigureAwait(false);
                    }

                    await SendReplyAsync(clientStream, 0x05, cancellationToken).ConfigureAwait(false);
                    return;
                }

                await using (upstreamStream)
                {
                    // 4. 回复本地客户端建立成功，开始双向透传
                    await SendReplyAsync(clientStream, 0x00, cancellationToken).ConfigureAwait(false);

                    using var pipeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    var c2u = PumpAsync(clientStream, upstreamStream, pipeCts);
                    var u2c = PumpAsync(upstreamStream, clientStream, pipeCts);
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
                stream = ssl;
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
            if (userBytes.Length > 255 || passBytes.Length > 255)
            {
                throw new InvalidOperationException("SOCKS5 username/password exceeds 255 bytes.");
            }

            var auth = new byte[3 + userBytes.Length + passBytes.Length];
            auth[0] = 0x01;
            auth[1] = (byte)userBytes.Length;
            Buffer.BlockCopy(userBytes, 0, auth, 2, userBytes.Length);
            auth[2 + userBytes.Length] = (byte)passBytes.Length;
            Buffer.BlockCopy(passBytes, 0, auth, 3 + userBytes.Length, passBytes.Length);

            await stream.WriteAsync(auth, cancellationToken).ConfigureAwait(false);
            var authResp = new byte[2];
            await ReadExactAsync(stream, authResp, cancellationToken).ConfigureAwait(false);
            if (authResp[1] != 0x00)
            {
                throw new IOException("Upstream SOCKS5 authentication failed.");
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
    /// 与上游 HTTP/HTTPS 代理通过 <c>CONNECT</c> 建立加密或明文隧道（自动附加 Basic 认证头）。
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
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_upstream.Username ?? string.Empty}:{_upstream.Password ?? string.Empty}"));
            sb.Append("Proxy-Authorization: Basic ").Append(token).Append("\r\n");
        }

        sb.Append("\r\n");
        var reqBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(reqBytes, cancellationToken).ConfigureAwait(false);

        var headerBytes = new List<byte>(256);
        var single = new byte[1];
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
                break;
            }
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
    /// 持续单向拷贝流并在任一端结束或异常时取消对向拷贝，避免半开连接泄漏。
    /// </summary>
    /// <param name="source">
    /// 源数据流。
    /// </param>
    /// <param name="destination">
    /// 目标数据流。
    /// </param>
    /// <param name="cts">
    /// 双向共享的取消令牌源。
    /// </param>
    /// <returns>
    /// 拷贝结束后的异步任务。
    /// </returns>
    private static async Task PumpAsync(Stream source, Stream destination, CancellationTokenSource cts)
    {
        try
        {
            await source.CopyToAsync(destination, 16384, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            await cts.CancelAsync().ConfigureAwait(false);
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
