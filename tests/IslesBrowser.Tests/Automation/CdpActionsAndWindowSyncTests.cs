using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Infrastructure.Automation;
using Xunit;

namespace IslesBrowser.Tests.Automation;

/// <summary>
/// 通过本地回环 HTTP + WebSocket 模拟 CDP 服务端，端到端验证 <see cref="CdpClient"/> 新增页面交互原语
/// （<c>ClickAsync</c>、<c>TypeAsync</c>、<c>WaitForSelectorAsync</c>、<c>ScrollAsync</c>）以及
/// <see cref="CdpWindowSynchronizer"/> 的启停、拟人抖动广播与跳过/失败从属窗口统计。
/// </summary>
public sealed class CdpActionsAndWindowSyncTests
{
    /// <summary>
    /// 验证 <see cref="CdpClient"/> 的点击、输入、等待选择器与滚轮滚动原语能准确派发对应 CDP 命令并返回结构化结果。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpClient_ClickTypeWaitAndScroll_DispatchExpectedCdpCommands()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockInteractiveCdpServer.StartAsync(ct);

        // 1. ClickAsync
        var (clickTarget, cx, cy) = await CdpClient.ClickAsync(mock.Port, "#submit-btn", cancellationToken: ct);
        Assert.Equal("PAGE-1", clickTarget);
        Assert.Equal(120, cx);
        Assert.Equal(64, cy);
        Assert.Contains("Input.dispatchMouseEvent", mock.RecordedMethods);

        // 2. TypeAsync (with clearFirst + pressEnter)
        var typeTarget = await CdpClient.TypeAsync(mock.Port, "#email", "alice@example.com", clearFirst: true, pressEnter: true, cancellationToken: ct);
        Assert.Equal("PAGE-1", typeTarget);
        Assert.Contains("Input.insertText", mock.RecordedMethods);
        Assert.Contains("Input.dispatchKeyEvent", mock.RecordedMethods);

        // 3. WaitForSelectorAsync (found + timeout not found)
        var (found, waitTarget, _) = await CdpClient.WaitForSelectorAsync(mock.Port, "#ready-banner", timeoutMs: 2000, requireVisible: true, cancellationToken: ct);
        Assert.True(found);
        Assert.Equal("PAGE-1", waitTarget);

        var (missingFound, _, _) = await CdpClient.WaitForSelectorAsync(mock.Port, "#never-exists", timeoutMs: 250, requireVisible: true, cancellationToken: ct);
        Assert.False(missingFound);

        // 4. ScrollAsync
        var scrollTarget = await CdpClient.ScrollAsync(mock.Port, deltaX: 0, deltaY: 360, selector: "#feed", cancellationToken: ct);
        Assert.Equal("PAGE-1", scrollTarget);
    }

    /// <summary>
    /// 验证 <see cref="CdpWindowSynchronizer"/> 支持主从参数校验、带拟人抖动的显式广播（含活跃从属与已停机跳过从属）以及干净同步/异步停机。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpWindowSynchronizer_BroadcastsToActiveFollowersAndSkipsStoppedFollowers()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var masterServer = await MockInteractiveCdpServer.StartAsync(ct);
        await using var followerServer = await MockInteractiveCdpServer.StartAsync(ct);

        var masterId = Guid.NewGuid();
        var activeFollowerId = Guid.NewGuid();
        var stoppedFollowerId = Guid.NewGuid();

        var launcher = new StaticSessionsLauncher(new Dictionary<Guid, ProfileSessionInfo>
        {
            [masterId] = CreateSession(masterId, masterServer.Port),
            [activeFollowerId] = CreateSession(activeFollowerId, followerServer.Port),
        });

        using var sync = new CdpWindowSynchronizer(launcher);

        // 参数边界：主控不能同时作为从属、抖动范围非法必须拒绝
        await Assert.ThrowsAsync<ArgumentException>(() =>
            sync.StartAsync(masterId, [masterId], 10, 20, ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            sync.StartAsync(masterId, [activeFollowerId], 100, 50, ct));

        var started = await sync.StartAsync(masterId, [activeFollowerId, stoppedFollowerId], jitterMinMs: 10, jitterMaxMs: 30, ct);
        Assert.True(started.Active);
        Assert.Equal(masterId, started.MasterProfileId);
        Assert.Equal(2, started.FollowerProfileIds.Count);

        var broadcast = await sync.BroadcastAsync(
            new WindowSyncAction
            {
                Kind = WindowSyncActionKind.Navigate,
                Url = "https://example.com/synced",
            },
            includeMaster: true,
            cancellationToken: ct);

        Assert.True(broadcast.MasterSucceeded);
        Assert.Contains(activeFollowerId, broadcast.SucceededFollowers);
        Assert.Contains(stoppedFollowerId, broadcast.SkippedFollowers);
        Assert.Empty(broadcast.FailedFollowers);

        Assert.Contains("Page.navigate", masterServer.RecordedMethods);
        Assert.Contains("Page.navigate", followerServer.RecordedMethods);

        var afterStatus = sync.GetStatus();
        Assert.True(afterStatus.SyncedActionsCount >= 1);

        await sync.StopAsync();
        Assert.False(sync.GetStatus().Active);
    }

    /// <summary>
    /// 回归测试（P1-2）：验证并发 <see cref="CdpWindowSynchronizer.StartAsync"/>、慢退出旧轮询循环（超过原 2 秒窗口）
    /// 以及 <see cref="CdpWindowSynchronizer.DisposeAsync"/> 后再次调用 <c>StartAsync</c> 均严格串行，绝不产生孤儿后台循环。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpWindowSynchronizer_ConcurrentStartSlowStopAndDispose_PreventOrphanLoops()
    {
        var ct = TestContext.Current.CancellationToken;
        var masterA = Guid.NewGuid();
        var masterB = Guid.NewGuid();
        var followerId = Guid.NewGuid();

        var launcher = new StaticSessionsLauncher(new Dictionary<Guid, ProfileSessionInfo>
        {
            [masterA] = CreateSession(masterA, 19221),
            [masterB] = CreateSession(masterB, 19222),
            [followerId] = CreateSession(followerId, 19223),
        });

        var activeLoops = 0;
        var maxObservedConcurrentLoops = 0;
        var totalStartedLoops = 0;
        var firstLoopStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thirdLoopStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstLoop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sync = new CdpWindowSynchronizer(
            launcher,
            async (_, loopCt) =>
            {
                var seq = Interlocked.Increment(ref totalStartedLoops);
                var current = Interlocked.Increment(ref activeLoops);
                while (true)
                {
                    var snapshot = Volatile.Read(ref maxObservedConcurrentLoops);
                    if (current <= snapshot || Interlocked.CompareExchange(ref maxObservedConcurrentLoops, current, snapshot) == snapshot)
                    {
                        break;
                    }
                }

                try
                {
                    if (seq == 1)
                    {
                        firstLoopStarted.TrySetResult();
                        // 模拟旧循环收到取消信号后需要额外收尾时间，直到允许退出前新循环不得发布。
                        await releaseFirstLoop.Task.ConfigureAwait(false);
                    }
                    else
                    {
                        if (seq == 3)
                        {
                            thirdLoopStarted.TrySetResult();
                        }

                        await Task.Delay(Timeout.InfiniteTimeSpan, loopCt).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                }
                finally
                {
                    Interlocked.Decrement(ref activeLoops);
                }
            });

        // 1. 启动首个循环并等待其进入执行体
        await sync.StartAsync(masterA, [followerId], 0, 0, ct);
        await firstLoopStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(1, Volatile.Read(ref activeLoops));

        // 2. 并发触发两次 StartAsync 重启：在首个循环未退出前，两次调用均必须排队等待，绝不可并发跑两个循环
        var restart1 = sync.StartAsync(masterB, [followerId], 0, 0, ct);
        var restart2 = sync.StartAsync(masterA, [followerId], 0, 0, ct);

        await Task.Delay(80, ct);
        Assert.False(restart1.IsCompleted);
        Assert.Equal(1, Volatile.Read(ref activeLoops));

        // 放行首个循环后，两次串行重启依次完成且历史最大并发循环数始终为 1
        releaseFirstLoop.TrySetResult();
        await Task.WhenAll(restart1, restart2).WaitAsync(TimeSpan.FromSeconds(5), ct);
        await thirdLoopStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(1, Volatile.Read(ref maxObservedConcurrentLoops));
        Assert.Equal(1, Volatile.Read(ref activeLoops));

        // 3. 停机与销毁后，活动循环数归零，再次 StartAsync / BroadcastAsync 必须抛出 ObjectDisposedException
        await sync.DisposeAsync();
        Assert.Equal(0, Volatile.Read(ref activeLoops));
        Assert.False(sync.GetStatus().Active);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => sync.StartAsync(masterA, [followerId], 0, 0, ct));
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            sync.BroadcastAsync(new WindowSyncAction { Kind = WindowSyncActionKind.Scroll, DeltaY = 10 }, cancellationToken: ct));
    }

    /// <summary>
    /// 回归测试（#2 P2-4 加固）：验证 <see cref="CdpWindowSynchronizer"/> 对页面镜像事件与显式广播均强制执行单字段长度上限
    /// 及单轮 64 KB UTF-8 字节预算，超限事件按受控原因丢弃且绝不放大内存或队列。
    /// </summary>
    [Fact]
    public void CdpWindowSynchronizer_EnforcesPerFieldLengthAndTotalPayloadByteBudget()
    {
        var oversizedSelector = "#" + new string('a', CdpWindowSynchronizer.MaxSelectorLength + 32);
        var oversizedText = new string('x', CdpWindowSynchronizer.MaxTypeTextLength + 128);
        var oversizedUrl = "https://example.com/" + new string('u', CdpWindowSynchronizer.MaxUrlLength + 64);
        var validText = new string('v', 3000);

        // 1. ValidateActionBounds 必须拦截超长 selector / text / url / expression
        Assert.Throws<ArgumentException>(() => CdpWindowSynchronizer.ValidateActionBounds(
            new WindowSyncAction { Kind = WindowSyncActionKind.ClickSelector, Selector = oversizedSelector }));
        Assert.Throws<ArgumentException>(() => CdpWindowSynchronizer.ValidateActionBounds(
            new WindowSyncAction { Kind = WindowSyncActionKind.Type, Selector = "#q", Text = oversizedText }));
        Assert.Throws<ArgumentException>(() => CdpWindowSynchronizer.ValidateActionBounds(
            new WindowSyncAction { Kind = WindowSyncActionKind.Navigate, Url = oversizedUrl }));
        Assert.Throws<ArgumentException>(() => CdpWindowSynchronizer.ValidateActionBounds(
            new WindowSyncAction { Kind = WindowSyncActionKind.Evaluate, Expression = new string('1', CdpWindowSynchronizer.MaxExpressionLength + 1) }));

        // 2. ParseBoundedMirrorSnapshot：超长单字段丢弃，超 64KB 累计预算后截断，合法事件保留
        var events = new List<object>
        {
            new { kind = "type", selector = oversizedSelector, text = "ok" },
            new { kind = "type", selector = "#good", text = oversizedText },
            new { kind = "clickRatio", rx = 0.5, ry = 0.25 },
        };
        for (var i = 0; i < 30; i++)
        {
            events.Add(new { kind = "type", selector = $"#f{i}", text = validText });
        }

        var json = JsonSerializer.Serialize(new { url = "https://example.com/ok", events });
        using var doc = JsonDocument.Parse(json);
        var (url, actions, dropped) = CdpWindowSynchronizer.ParseBoundedMirrorSnapshot(doc.RootElement, previousUrl: null);

        Assert.Equal("https://example.com/ok", url);
        Assert.True(dropped >= 2, "Oversized selector/text and over-budget events must be dropped.");
        Assert.Contains(actions, a => a.Kind == WindowSyncActionKind.ClickRatio && Math.Abs((a.RatioX ?? 0) - 0.5) < 0.001);
        Assert.DoesNotContain(actions, a => a.Selector == oversizedSelector);

        var totalTextBytes = actions.Sum(a => Encoding.UTF8.GetByteCount(a.Selector ?? string.Empty) + Encoding.UTF8.GetByteCount(a.Text ?? string.Empty));
        Assert.True(totalTextBytes <= CdpWindowSynchronizer.MaxDrainPayloadUtf8Bytes);

        // 3. 超长页面 URL 必须被丢弃返回 null
        var badUrlJson = JsonSerializer.Serialize(new { url = oversizedUrl, events = Array.Empty<object>() });
        using var badUrlDoc = JsonDocument.Parse(badUrlJson);
        var (badUrl, _, badDropped) = CdpWindowSynchronizer.ParseBoundedMirrorSnapshot(badUrlDoc.RootElement, previousUrl: null);
        Assert.Null(badUrl);
        Assert.True(badDropped >= 1);
    }

    /// <summary>创建带指定回环 CDP 端口的运行会话快照。</summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="port">本地 CDP 端口。</param>
    /// <returns>会话快照。</returns>
    private static ProfileSessionInfo CreateSession(Guid profileId, int port) =>
        new(
            profileId,
            ProcessId: 40000 + (port % 1000),
            KernelVersion: "159.0.8154.59",
            LocalRelayPort: null,
            PublicIp: "198.51.100.1",
            Timezone: "UTC",
            Locale: "en-US",
            StartedAt: DateTimeOffset.UtcNow,
            CdpPort: port,
            CdpHttpUrl: $"http://127.0.0.1:{port}",
            CdpWebSocketUrl: $"ws://127.0.0.1:{port}/devtools/browser/mock",
            SessionId: Guid.NewGuid());

    /// <summary>返回固定会话映射的测试启动器替身。</summary>
    private sealed class StaticSessionsLauncher(IReadOnlyDictionary<Guid, ProfileSessionInfo> sessions) : IProfileLauncher
    {
        /// <inheritdoc />
        public event EventHandler? SessionsChanged
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<Guid, ProfileSessionInfo> GetRunningSessions() => sessions;

        /// <inheritdoc />
        public bool IsRunning(Guid profileId) => sessions.ContainsKey(profileId);

        /// <inheritdoc />
        public bool IsLaunching(Guid profileId) => false;

        /// <inheritdoc />
        public Task<ProfileLaunchResult> LaunchAsync(
            BrowserProfile profile,
            KernelInfo kernel,
            AppSettings settings,
            string? initialUrl = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<ProfileLaunchResult> LaunchAsync(
            BrowserProfile profile,
            KernelInfo kernel,
            AppSettings settings,
            ProfileLaunchOptions? options,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, Guid? expectedSessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        /// <inheritdoc />
        public Task<ProfileStopOutcome> StopWithOutcomeAsync(
            Guid profileId,
            Guid? expectedSessionId = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(ProfileStopOutcome.NotRunning);

        /// <inheritdoc />
        public Task<bool> StopAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }

    /// <summary>轻量本地回环 HTTP + WebSocket 模拟 CDP 服务端。</summary>
    internal sealed class MockInteractiveCdpServer : IAsyncDisposable
    {
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;

        /// <summary>初始化模拟服务端。</summary>
        /// <param name="listener">已启动的监听器。</param>
        /// <param name="port">监听端口。</param>
        private MockInteractiveCdpServer(HttpListener listener, int port)
        {
            _listener = listener;
            Port = port;
            _acceptLoop = Task.Run(() => RunAcceptLoopAsync(_cts.Token), CancellationToken.None);
        }

        /// <summary>获取监听端口。</summary>
        public int Port { get; }

        /// <summary>获取已收到的全部 CDP 方法名记录。</summary>
        public ConcurrentQueue<string> RecordedMethods { get; } = new();

        /// <summary>在随机空闲回环端口上启动模拟 CDP 服务端。</summary>
        /// <param name="ct">取消令牌。</param>
        /// <returns>模拟服务端实例。</returns>
        public static Task<MockInteractiveCdpServer> StartAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var port = ReserveLoopbackPort();
                var listener = new HttpListener();
                listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                try
                {
                    listener.Start();
                    return Task.FromResult(new MockInteractiveCdpServer(listener, port));
                }
                catch (HttpListenerException)
                {
                    listener.Close();
                }
            }

            throw new InvalidOperationException("Failed to allocate loopback port for mock CDP server.");
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            try
            {
                _listener.Stop();
                _listener.Close();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
            }

            _cts.Dispose();
        }

        /// <summary>获取临时可用本地回环端口。</summary>
        /// <returns>端口号。</returns>
        private static int ReserveLoopbackPort()
        {
            using var tcp = new TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
            return ((IPEndPoint)tcp.LocalEndpoint).Port;
        }

        /// <summary>循环接收 HTTP 与 WebSocket 连接。</summary>
        /// <param name="ct">取消令牌。</param>
        /// <returns>循环任务。</returns>
        private async Task RunAcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    break;
                }

                _ = HandleRequestAsync(ctx, ct);
            }
        }

        /// <summary>处理单条 HTTP 发现请求或 WebSocket 升级请求。</summary>
        /// <param name="ctx">HTTP 上下文。</param>
        /// <param name="ct">取消令牌。</param>
        /// <returns>处理任务。</returns>
        private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
        {
            try
            {
                if (ctx.Request.IsWebSocketRequest)
                {
                    var wsCtx = await ctx.AcceptWebSocketAsync(null).ConfigureAwait(false);
                    await HandleWebSocketAsync(wsCtx.WebSocket, ct).ConfigureAwait(false);
                    return;
                }

                var path = ctx.Request.Url?.AbsolutePath ?? "/";
                var json = path == "/json/list"
                    ? $$"""[{"id":"PAGE-1","type":"page","title":"Mock Page","url":"https://example.com/","webSocketDebuggerUrl":"ws://127.0.0.1:{{Port}}/devtools/page/PAGE-1"}]"""
                    : $$"""{"Browser":"Chrome/159.0.8154.59","webSocketDebuggerUrl":"ws://127.0.0.1:{{Port}}/devtools/browser/mock"}""";

                var bytes = Encoding.UTF8.GetBytes(json);
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/json; charset=utf-8";
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);
                ctx.Response.Close();
            }
            catch (Exception ex) when (ex is IOException or HttpListenerException or WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }

        /// <summary>处理 WebSocket JSON-RPC 命令循环。</summary>
        /// <param name="ws">WebSocket 实例。</param>
        /// <param name="ct">取消令牌。</param>
        /// <returns>处理任务。</returns>
        private async Task HandleWebSocketAsync(WebSocket ws, CancellationToken ct)
        {
            using (ws)
            {
                var buf = new byte[65536];
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var received = await ws.ReceiveAsync(buf, ct).ConfigureAwait(false);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", ct).ConfigureAwait(false);
                        break;
                    }

                    var text = Encoding.UTF8.GetString(buf, 0, received.Count);
                    using var doc = JsonDocument.Parse(text);
                    var id = doc.RootElement.GetProperty("id").GetInt32();
                    var method = doc.RootElement.GetProperty("method").GetString() ?? string.Empty;
                    doc.RootElement.TryGetProperty("params", out var p);
                    RecordedMethods.Enqueue(method);

                    var resp = BuildMockResponse(id, method, p);
                    await ws.SendAsync(Encoding.UTF8.GetBytes(resp), WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
                }
            }
        }

        /// <summary>针对交互原语与同步脚本返回确定性 JSON-RPC 响应。</summary>
        /// <param name="id">请求 ID。</param>
        /// <param name="method">CDP 方法名。</param>
        /// <param name="p">参数对象。</param>
        /// <returns>JSON 响应文本。</returns>
        private static string BuildMockResponse(int id, string method, JsonElement p)
        {
            var idText = id.ToString(CultureInfo.InvariantCulture);
            if (method == "Page.navigate")
            {
                return $"{{\"id\":{idText},\"result\":{{\"frameId\":\"FRAME-SYNC\"}}}}";
            }

            if (method == "Runtime.evaluate")
            {
                var expr = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("expression", out var e)
                    ? e.GetString() ?? string.Empty
                    : string.Empty;

                if (expr.Contains("__islesSyncInstalled", StringComparison.Ordinal))
                {
                    return $"{{\"id\":{idText},\"result\":{{\"result\":{{\"type\":\"object\",\"value\":{{\"url\":\"https://example.com/\",\"events\":[]}}}}}}}}";
                }

                if (expr.Contains("#never-exists", StringComparison.Ordinal))
                {
                    return $"{{\"id\":{idText},\"result\":{{\"result\":{{\"type\":\"boolean\",\"value\":false}}}}}}";
                }

                if (expr.Contains("#ready-banner", StringComparison.Ordinal))
                {
                    return $"{{\"id\":{idText},\"result\":{{\"result\":{{\"type\":\"boolean\",\"value\":true}}}}}}";
                }

                if (expr.Contains("#submit-btn", StringComparison.Ordinal) || expr.Contains("#feed", StringComparison.Ordinal))
                {
                    return $"{{\"id\":{idText},\"result\":{{\"result\":{{\"type\":\"object\",\"value\":{{\"found\":true,\"x\":120,\"y\":64}}}}}}}}";
                }

                if (expr.Contains("#email", StringComparison.Ordinal))
                {
                    return $"{{\"id\":{idText},\"result\":{{\"result\":{{\"type\":\"object\",\"value\":{{\"found\":true,\"ok\":true}}}}}}}}";
                }

                return $"{{\"id\":{idText},\"result\":{{\"result\":{{\"type\":\"boolean\",\"value\":true}}}}}}";
            }

            return $"{{\"id\":{idText},\"result\":{{}}}}";
        }
    }
}
