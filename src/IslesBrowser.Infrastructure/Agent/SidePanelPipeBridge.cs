using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using IslesBrowser.Core.Agent;
using Microsoft.Win32.SafeHandles;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 浏览器内零侵入 Side Panel 扩展（形态 2）的宿主机 OS ACL 命名管道服务端：
/// 仅允许当前 Windows 登录用户连接；通过 Win32 <c>GetNamedPipeClientProcessId</c> 获取内核级真实对端 PID，
/// 经 <see cref="SidePanelExtensionMaterializer.TryVerifyClientBinding"/> 执行能力令牌 + 会话 Nonce + 父进程谱系三重核验后，
/// 仅允许该连接操作其唯一绑定的隔离环境会话，杜绝跨 Profile 控制与伪造。
/// </summary>
public sealed partial class SidePanelPipeBridge : IAsyncDisposable
{
    private const int MaxFrameBytes = 1024 * 1024;
    private const int MaxQueuedFrames = 512;
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(2);

    private readonly SidePanelExtensionMaterializer _materializer;
    private readonly Func<SidePanelSessionRecord, string, JsonElement, CancellationToken, Task<string?>> _commandHandler;
    private readonly IAgentAuditSink? _auditSink;
    private readonly Func<SafePipeHandle, int> _clientPidResolver;
    private readonly ConcurrentDictionary<Guid, ConnectedSidePanelClient> _clients = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoop;
    private int _disposed;

    /// <summary>
    /// 初始化 Side Panel 命名管道桥接服务端。
    /// </summary>
    /// <param name="materializer">会话物化与进程谱系核验器。</param>
    /// <param name="commandHandler">已通过三重绑定鉴权的命令分发器（参数：已核实会话记录、命令类型、JSON 根元素、取消令牌；返回 JSON 响应文本或 <see langword="null"/>）。</param>
    /// <param name="auditSink">可选脱敏审计接收器。</param>
    /// <param name="clientPidResolver">可选管道对端 PID 解析委托（生产默认调用 Win32 <c>GetNamedPipeClientProcessId</c>）。</param>
    public SidePanelPipeBridge(
        SidePanelExtensionMaterializer materializer,
        Func<SidePanelSessionRecord, string, JsonElement, CancellationToken, Task<string?>> commandHandler,
        IAgentAuditSink? auditSink = null,
        Func<SafePipeHandle, int>? clientPidResolver = null)
    {
        _materializer = materializer ?? throw new ArgumentNullException(nameof(materializer));
        _commandHandler = commandHandler ?? throw new ArgumentNullException(nameof(commandHandler));
        _auditSink = auditSink;
        _clientPidResolver = clientPidResolver ?? ResolvePipeClientPid;
    }

    /// <summary>获取监听的命名管道名称。</summary>
    public string PipeName => _materializer.PipeName;

    /// <summary>清理上次异常退出留下的会话文件，并启动命名管道监听循环。</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_acceptLoop is not null)
        {
            return;
        }

        _materializer.DeleteLeftoverSessions();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token), CancellationToken.None);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
            }
        }

        _cts.Dispose();
    }

    /// <summary>从流中读取单帧 Chromium Native Messaging（4 字节小端长度前缀 + UTF-8 JSON）载荷。</summary>
    /// <param name="stream">输入流。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>JSON 字符串；流自然结束返回 <see langword="null"/>。</returns>
    public static async Task<string?> ReadFramedJsonAsync(Stream stream, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var lenBuf = new byte[4];
        var read = 0;
        while (read < 4)
        {
            var n = await stream.ReadAsync(lenBuf.AsMemory(read, 4 - read), ct).ConfigureAwait(false);
            if (n == 0)
            {
                return null;
            }

            read += n;
        }

        var payloadLen = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (payloadLen <= 0 || payloadLen > MaxFrameBytes)
        {
            throw new InvalidDataException($"Invalid Native Messaging frame length: {payloadLen}.");
        }

        var payload = new byte[payloadLen];
        var offset = 0;
        while (offset < payloadLen)
        {
            var n = await stream.ReadAsync(payload.AsMemory(offset, payloadLen - offset), ct).ConfigureAwait(false);
            if (n == 0)
            {
                throw new EndOfStreamException("Unexpected EOF while reading Native Messaging frame payload.");
            }

            offset += n;
        }

        return Encoding.UTF8.GetString(payload);
    }

    /// <summary>向流写出单帧 Chromium Native Messaging（4 字节小端长度前缀 + UTF-8 JSON）载荷。</summary>
    /// <param name="stream">输出流。</param>
    /// <param name="json">UTF-8 JSON 文本。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>写入异步任务。</returns>
    public static async Task WriteFramedJsonAsync(Stream stream, string json, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(json);
        var bytes = Encoding.UTF8.GetBytes(json);
        if (bytes.Length > MaxFrameBytes)
        {
            throw new InvalidOperationException("Outbound Native Messaging frame exceeds 1 MiB limit.");
        }

        var lenBuf = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, bytes.Length);
        await stream.WriteAsync(lenBuf, ct).ConfigureAwait(false);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 把实时事件发给指定环境的侧边栏，其他环境收不到。只排入各连接的发送队列后立即返回，因此同一连接收到的顺序与调用顺序一致。
    /// </summary>
    /// <param name="profileId">目标浏览器环境 ID。</param>
    /// <param name="evt">实时事件载荷。</param>
    public void BroadcastProfileEvent(Guid profileId, AgentUiEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);

        // 侧边栏不显示逐字输出，发过去只会挤占队列。
        if (string.Equals(evt.Kind, "delta", StringComparison.Ordinal))
        {
            return;
        }

        string? json = null;
        foreach (var client in _clients.Values)
        {
            if (client.ProfileId == profileId)
            {
                client.Send(json ??= SerializeAgentEventJson(evt));
            }
        }
    }

    /// <summary>使用零反射 <see cref="Utf8JsonWriter"/> 将 <see cref="AgentUiEvent"/> 编码为 Side Panel 协议 JSON 帧。</summary>
    /// <param name="evt">事件载荷。</param>
    /// <param name="isRunState">是否为侧边栏索取任务现状时的答复；侧边栏据此区分答复与实时事件。</param>
    /// <returns>UTF-8 JSON 文本。</returns>
    public static string SerializeAgentEventJson(AgentUiEvent evt, bool isRunState = false)
    {
        ArgumentNullException.ThrowIfNull(evt);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", evt.Kind);
            w.WriteString("runId", evt.RunId.ToString("D"));
            w.WriteString("profileId", evt.ProfileId.ToString("D"));
            w.WriteString("status", evt.Status.ToString());
            w.WriteNumber("stepIndex", evt.StepIndex);
            if (isRunState)
            {
                w.WriteBoolean("runState", true);
            }

            if (!string.IsNullOrEmpty(evt.TextDelta))
            {
                w.WriteString("textDelta", evt.TextDelta);
            }

            if (!string.IsNullOrEmpty(evt.Summary))
            {
                w.WriteString("summary", evt.Summary);
            }

            if (evt.Step is not null)
            {
                w.WriteString("toolName", evt.Step.ToolName);
                w.WriteString("approvalState", evt.Step.ApprovalState);
            }

            if (evt.PendingApproval is { } pa)
            {
                w.WritePropertyName("pendingApproval");
                w.WriteStartObject();
                w.WriteString("runId", pa.RunId.ToString("D"));
                w.WriteString("profileId", pa.ProfileId.ToString("D"));
                w.WriteNumber("approvalGeneration", pa.ApprovalGeneration);
                w.WriteBoolean("isPostNavigationHold", pa.IsPostNavigationHold);
                w.WriteString("toolName", pa.ToolName);
                w.WriteString("initialOrigin", pa.InitialOrigin);
                w.WriteString("initialUrl", pa.InitialUrl);
                if (!string.IsNullOrWhiteSpace(pa.RefId))
                {
                    w.WriteString("refId", pa.RefId);
                }

                w.WriteNumber("documentEpoch", pa.DocumentEpoch);
                w.WriteString("targetDescription", pa.TargetDescription);
                if (!string.IsNullOrWhiteSpace(pa.ActionDetail))
                {
                    w.WriteString("actionDetail", pa.ActionDetail);
                }

                if (!string.IsNullOrWhiteSpace(pa.DestinationUrl))
                {
                    w.WriteString("destinationUrl", pa.DestinationUrl);
                    w.WriteString("httpMethod", pa.HttpMethod);
                }

                w.WriteString("reason", pa.Reason);
                w.WriteEndObject();
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>构造简单错误 JSON 帧（零反射 <see cref="Utf8JsonWriter"/>）。</summary>
    /// <param name="code">机器可读错误码。</param>
    /// <param name="message">错误说明。</param>
    /// <param name="command">可选出错的命令类型。</param>
    /// <returns>JSON 字符串。</returns>
    public static string BuildErrorJson(string code, string message, string? command = null)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "error");
            w.WriteString("code", code);
            w.WriteString("message", message);
            if (command is not null)
            {
                w.WriteString("command", command);
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>循环接受受当前用户 ACL 保护的命名管道连接。</summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>监听任务。</returns>
    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = CreateCurrentUserAclPipeServer(_materializer.PipeName);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var connected = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connected, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                server?.Dispose();
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>处理单条已连接的 Side Panel 客户端管道：首帧强制 <c>hello</c> 三重鉴权，后续仅允许操作其唯一绑定环境。</summary>
    /// <param name="pipe">已连接管道流。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>连接处理任务。</returns>
    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                var clientPid = _clientPidResolver(pipe.SafePipeHandle);
                string? helloJson;
                using (var helloCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    helloCts.CancelAfter(HelloTimeout);
                    helloJson = await ReadFramedJsonAsync(pipe, helloCts.Token).ConfigureAwait(false);
                }

                if (string.IsNullOrWhiteSpace(helloJson))
                {
                    return;
                }

                SidePanelSessionRecord? verified;
                string? failureReason;
                using (var doc = JsonDocument.Parse(helloJson))
                {
                    var root = doc.RootElement;
                    var msgType = root.TryGetProperty("type", out var tEl) ? tEl.GetString() : null;
                    if (!string.Equals(msgType, "hello", StringComparison.Ordinal))
                    {
                        await WriteFramedJsonAsync(pipe, BuildErrorJson("hello_required", "First frame must be a 'hello' authentication handshake."), ct).ConfigureAwait(false);
                        return;
                    }

                    var profileStr = root.TryGetProperty("profileId", out var pEl) ? pEl.GetString() : null;
                    var sessionStr = root.TryGetProperty("sessionId", out var sEl) ? sEl.GetString() : null;
                    var nonce = root.TryGetProperty("connectionNonce", out var nEl) ? nEl.GetString() : null;
                    var token = root.TryGetProperty("capabilityToken", out var cEl) ? cEl.GetString() : null;

                    if (!Guid.TryParse(profileStr, out var claimedProfileId) ||
                        !Guid.TryParse(sessionStr, out var claimedSessionId))
                    {
                        await WriteFramedJsonAsync(pipe, BuildErrorJson("invalid_handshake", "Missing or malformed profileId/sessionId."), ct).ConfigureAwait(false);
                        return;
                    }

                    if (!_materializer.TryVerifyClientBinding(
                        clientPid,
                        claimedProfileId,
                        claimedSessionId,
                        nonce,
                        token,
                        out verified,
                        out failureReason) || verified is null)
                    {
                        _auditSink?.Record(new AgentAuditRecord(
                            DateTimeOffset.UtcNow,
                            Guid.Empty,
                            0,
                            claimedProfileId,
                            AgentCapabilityAudience.SidePanel,
                            _materializer.OwnerId,
                            "sidepanel_hello",
                            AgentToolTier.Tier2ApprovalRequired,
                            "denied",
                            "binding_rejected",
                            [],
                            AgentObservationSanitizer.RedactSecrets($"clientPid={clientPid}; {failureReason}")));
                        await WriteFramedJsonAsync(pipe, BuildErrorJson("binding_rejected", failureReason ?? "Side Panel binding verification failed."), ct).ConfigureAwait(false);
                        return;
                    }
                }

                // 握手通过：就绪帧必须最先收到，而且侧边栏收到它时就已经能收到实时事件，因此先排队、再登记，最后才开始发送。
                var client = new ConnectedSidePanelClient(pipe, verified.ProfileId);
                client.Send($"{{\"type\":\"ready\",\"profileId\":\"{verified.ProfileId:D}\",\"sessionId\":\"{verified.SessionId:D}\"}}");
                var clientKey = Guid.NewGuid();
                _clients[clientKey] = client;
                var sending = client.SendQueuedFramesAsync(ct);
                try
                {
                    while (!ct.IsCancellationRequested && pipe.IsConnected)
                    {
                        var frame = await ReadFramedJsonAsync(pipe, ct).ConfigureAwait(false);
                        if (frame is null)
                        {
                            break;
                        }

                        // 每条指令前再次确认该会话尚未被释放或撤销（Fail-Closed）。
                        if (_materializer.TryGetSession(verified.SessionId) is null)
                        {
                            client.Send(BuildErrorJson("session_released", "Bound browser session has been closed."));
                            break;
                        }

                        using var cmdDoc = JsonDocument.Parse(frame);
                        var cmdRoot = cmdDoc.RootElement;
                        var cmdType = cmdRoot.TryGetProperty("type", out var typeEl) ? typeEl.GetString() ?? string.Empty : string.Empty;

                        // 严格禁止客户端在已建立连接后声明不同的 profileId。
                        if (cmdRoot.TryGetProperty("profileId", out var cmdProfileEl) &&
                            cmdProfileEl.ValueKind == JsonValueKind.String &&
                            Guid.TryParse(cmdProfileEl.GetString(), out var cmdProfileId) &&
                            cmdProfileId != verified.ProfileId)
                        {
                            client.Send(BuildErrorJson("cross_profile_denied", "Command profileId does not match authenticated Side Panel session.", cmdType));
                            continue;
                        }

                        string? response;
                        try
                        {
                            response = await _commandHandler(verified, cmdType, cmdRoot, ct).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
                        {
                            // 一条命令失败只回报这条命令，连接与正在运行的任务不受影响。
                            response = BuildErrorJson("command_failed", AgentObservationSanitizer.RedactSecrets(ex.Message), cmdType);
                        }

                        if (!string.IsNullOrWhiteSpace(response))
                        {
                            client.Send(response);
                        }
                    }
                }
                finally
                {
                    _clients.TryRemove(clientKey, out _);
                    await client.FinishAsync(sending).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or InvalidOperationException or OperationCanceledException)
            {
                // 连接已断开、没有按时握手或帧格式不对：关闭这条连接，侧边栏会自行重连。
            }
        }
    }

    /// <summary>创建仅允许当前 Windows 登录用户访问的命名管道服务端实例。</summary>
    /// <param name="pipeName">管道名。</param>
    /// <returns>受 ACL 保护的 <see cref="NamedPipeServerStream"/>。</returns>
    private static NamedPipeServerStream CreateCurrentUserAclPipeServer(string pipeName)
    {
        if (OperatingSystem.IsWindows())
        {
            var userSid = WindowsIdentity.GetCurrent().User
                ?? throw new InvalidOperationException("Unable to resolve current Windows user SID for named pipe ACL.");
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(userSid, PipeAccessRights.FullControl, AccessControlType.Allow));
            return NamedPipeServerStreamAcl.Create(
                pipeName,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                inBufferSize: 65536,
                outBufferSize: 65536,
                pipeSecurity: security);
        }

        return new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 65536,
            outBufferSize: 65536);
    }

    /// <summary>调用 Win32 <c>GetNamedPipeClientProcessId</c> 获取内核级真实对端进程 PID。</summary>
    /// <param name="handle">已连接的服务端管道句柄。</param>
    /// <returns>客户端进程 PID（非 Windows 或失败返回 0）。</returns>
    private static int ResolvePipeClientPid(SafePipeHandle handle)
    {
        if (!OperatingSystem.IsWindows() || handle.IsInvalid || handle.IsClosed)
        {
            return 0;
        }

        return GetNamedPipeClientProcessId(handle, out var pid) ? unchecked((int)pid) : 0;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    /// <summary>已通过鉴权的侧边栏连接。所有帧都经同一个队列逐帧发出，互不交错，也不会乱序。</summary>
    /// <param name="pipe">命名管道流。</param>
    /// <param name="profileId">连接绑定的浏览器环境 ID。</param>
    private sealed class ConnectedSidePanelClient(NamedPipeServerStream pipe, Guid profileId)
    {
        private readonly Channel<string> _frames = Channel.CreateBounded<string>(
            new BoundedChannelOptions(MaxQueuedFrames) { SingleReader = true });

        /// <summary>获取连接绑定的浏览器环境 ID。</summary>
        public Guid ProfileId { get; } = profileId;

        /// <summary>把一帧排入发送队列。对方迟迟不读取、队列已满时断开连接：侧边栏会重连并重新索取任务现状，比漏掉其中几帧可靠。</summary>
        /// <param name="json">待发 JSON 帧。</param>
        public void Send(string json)
        {
            if (!_frames.Writer.TryWrite(json))
            {
                pipe.Dispose();
            }
        }

        /// <summary>按顺序发出队列中的帧，直到 <see cref="FinishAsync"/> 或连接断开。</summary>
        /// <param name="ct">取消令牌。</param>
        /// <returns>全部发完或连接断开时完成的异步任务。</returns>
        public async Task SendQueuedFramesAsync(CancellationToken ct)
        {
            try
            {
                await foreach (var json in _frames.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    await WriteFramedJsonAsync(pipe, json, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
            {
                // 连接已断开；读取一侧会随之结束。
            }
        }

        /// <summary>不再接受新帧，并等已排队的帧发完。</summary>
        /// <param name="sending"><see cref="SendQueuedFramesAsync"/> 返回的任务。</param>
        /// <returns>发完或等待超时后完成的异步任务。</returns>
        public async Task FinishAsync(Task sending)
        {
            _frames.Writer.TryComplete();
            try
            {
                await sending.WaitAsync(FlushTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // 对方不再读取；关闭管道后发送自会结束。
            }
        }
    }
}
