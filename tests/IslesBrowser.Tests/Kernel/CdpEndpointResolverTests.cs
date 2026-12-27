using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using IslesBrowser.Infrastructure.Kernel;
using Xunit;

namespace IslesBrowser.Tests.Kernel;

/// <summary>
/// 验证 <see cref="CdpEndpointResolver"/> 在显式端口模式下只接受由刚启动的浏览器进程提供的 CDP 端点。
/// </summary>
public sealed class CdpEndpointResolverTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-cdpres-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证端点报告的浏览器主进程 PID 与启动进程一致时返回端点，不一致时以明确错误拒绝接管其他浏览器。
    /// </summary>
    /// <param name="reportedProcessId">端点报告的浏览器主进程 PID。</param>
    /// <param name="accepted">是否应接受该端点。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData(4100, true)]
    [InlineData(4999, false)]
    public async Task WaitForEndpointAsync_ExplicitPort_AcceptsOnlyLaunchedProcess(int reportedProcessId, bool accepted)
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var serverTask = ServeCdpAsync(listener, port, reportedProcessId, serverCts.Token);
        try
        {
            var resolver = new CdpEndpointResolver(TimeSpan.FromSeconds(5));
            using var process = new RunningProcess(4100);
            if (accepted)
            {
                var endpoint = await resolver.WaitForEndpointAsync(_tempDir, port, process, ct);
                Assert.Equal(port, endpoint?.Port);
            }
            else
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => resolver.WaitForEndpointAsync(_tempDir, port, process, ct));
                Assert.Contains("another browser process", error.Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            await serverCts.CancelAsync();
            listener.Stop();
            await serverTask;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// 顺序应答 <c>/json/version</c> 与浏览器级 WebSocket 上的单条 CDP 命令。
    /// </summary>
    /// <param name="listener">已启动的回环监听器。</param>
    /// <param name="port">监听端口。</param>
    /// <param name="processId">报告的浏览器主进程 PID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>服务结束后的异步任务。</returns>
    private static async Task ServeCdpAsync(TcpListener listener, int port, int processId, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(cancellationToken);
                await using var stream = client.GetStream();
                var request = await ReadHeadersAsync(stream, cancellationToken);
                if (request.StartsWith("GET /json/version", StringComparison.Ordinal))
                {
                    var body = $"{{\"webSocketDebuggerUrl\":\"ws://127.0.0.1:{port}/devtools/browser/test\"}}";
                    await stream.WriteAsync(
                        Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"),
                        cancellationToken);
                    continue;
                }

                await AnswerCommandAsync(stream, request, processId, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or SocketException or WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>
    /// 完成 WebSocket 握手并以固定进程列表回复首条命令。
    /// </summary>
    /// <param name="stream">客户端连接流。</param>
    /// <param name="request">已读取的握手请求头。</param>
    /// <param name="processId">报告的浏览器主进程 PID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>应答结束后的异步任务。</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "RFC 6455 Section 4.2.2 WebSocket handshake mandates SHA-1 for Sec-WebSocket-Accept.")]
    private static async Task AnswerCommandAsync(Stream stream, string request, int processId, CancellationToken cancellationToken)
    {
        const string keyHeader = "Sec-WebSocket-Key:";
        var key = request.Split("\r\n")
            .Single(line => line.StartsWith(keyHeader, StringComparison.OrdinalIgnoreCase))[keyHeader.Length..]
            .Trim();
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        await stream.WriteAsync(
            Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"),
            cancellationToken);

        using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true });
        var buffer = new byte[4096];
        _ = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
        var reply = $"{{\"id\":1,\"result\":{{\"processInfo\":[{{\"type\":\"browser\",\"id\":{processId},\"cpuTime\":0}}]}}}}";
        await socket.SendAsync(Encoding.UTF8.GetBytes(reply).AsMemory(), WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
        _ = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cancellationToken);
    }

    /// <summary>
    /// 读取至空行为止的 HTTP 请求头。
    /// </summary>
    /// <param name="stream">客户端连接流。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>请求头文本。</returns>
    private static async Task<string> ReadHeadersAsync(Stream stream, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var buffer = new byte[1];
        while (!text.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(buffer.AsMemory(), cancellationToken) == 0)
            {
                throw new IOException("Client closed the connection.");
            }

            text.Append((char)buffer[0]);
        }

        return text.ToString();
    }

    /// <summary>
    /// 始终处于运行状态的内核进程替身。
    /// </summary>
    /// <param name="processId">模拟 PID。</param>
    private sealed class RunningProcess(int processId) : IKernelProcess
    {
        /// <inheritdoc />
        public event EventHandler? Exited
        {
            add
            {
            }

            remove
            {
            }
        }

        /// <inheritdoc />
        public int ProcessId { get; } = processId;

        /// <inheritdoc />
        public bool HasExited => false;

        /// <inheritdoc />
        public int ExitCode => 0;

        /// <inheritdoc />
        public bool CloseMainWindow() => false;

        /// <inheritdoc />
        public Task WaitForExitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public bool WaitForExit(TimeSpan timeout) => false;

        /// <inheritdoc />
        public void Kill(bool entireProcessTree)
        {
        }

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}
