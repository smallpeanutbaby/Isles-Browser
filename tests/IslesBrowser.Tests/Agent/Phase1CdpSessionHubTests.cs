using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Automation;
using Xunit;

namespace IslesBrowser.Tests.Agent;

/// <summary>
/// Phase 1 长连接 <see cref="CdpSessionHub"/> 与语义快照验收测试套件：
/// 覆盖单 WS 多路复用、<c>Target.setAutoAttach</c>、递增命令 ID、能力探测降级、open/closed Shadow DOM 与跨 iframe 坐标变换、
/// <c>g{epoch}:e{n}</c> 代次失效（<see cref="StaleRefException"/>）、原生 JS 弹窗非阻塞捕获、
/// Target attach 失败/销毁清理以及断线触发 Relay Kill Switch 网络闸门与取消未完成飞行命令后受控重连。
/// </summary>
public sealed partial class Phase1CdpSessionHubTests
{
    /// <summary>
    /// 验证长连接初始化、递增命令 ID、能力探测降级（缺失 Fetch 域不崩溃）、跨 iframe 坐标偏移、
    /// closed Shadow DOM 显式降级标记、密码/秘密脱敏与基于新鲜代次引用的真实鼠标/键盘输入。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_LongLivedAutoAttach_SemanticSnapshot_DegradationFlags_AndFreshRefInput()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        mock.CommandErrors["|Fetch.disable"] = "'Fetch.disable' wasn't found";

        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(mock.WebSocketUrl, ct);

        Assert.Equal(CdpHubConnectionState.Connected, hub.State);
        Assert.NotNull(hub.Capabilities);
        Assert.True(hub.Capabilities.SupportsAutoAttach);
        Assert.False(hub.Capabilities.SupportsFetchInterception);
        Assert.Contains("Fetch.enable", hub.Capabilities.DegradedDomains);
        Assert.True(mock.SawMonotonicIncreasingIds);

        var snap = await hub.CaptureSemanticSnapshotAsync(null, ct);
        Assert.True(snap.DocumentEpoch >= 2);
        Assert.True(snap.ClosedShadowSuspected);
        Assert.Equal(2, snap.Elements.Count);

        // 密码框值绝不回传明文，仅返回长度占位。
        var pwdEl = Assert.Single(snap.Elements, e => e.InputType == "password");
        Assert.Equal("[REDACTED_PASSWORD len=9]", pwdEl.Value);
        Assert.DoesNotContain("TopSecret", snap.FormatUntrustedForModel(), StringComparison.Ordinal);

        // 子 iframe 内按钮坐标应累加父 iframe 偏移 (100, 50) + (20, 10) = (120, 60)。
        var payBtn = Assert.Single(snap.Elements, e => e.Name.Contains("Checkout", StringComparison.Ordinal));
        Assert.True(payBtn.HighRiskHint);
        Assert.Equal(120d, payBtn.X, precision: 1);
        Assert.Equal(60d, payBtn.Y, precision: 1);

        // 点击新鲜引用与输入文本均派发真实 CDP Input 域事件。
        await hub.ClickRefAsync(payBtn.RefId, doubleClick: false, ct);
        await hub.TypeRefAsync(pwdEl.RefId, "hello", clearFirst: true, pressEnter: true, ct);

        // 点击使用滚动到位后的实时坐标，而不是快照里的旧坐标 (120, 60)。
        Assert.Contains(
            mock.RecordedCommands,
            c => c.Method == "Input.dispatchMouseEvent" && c.ParamsJson.Contains("\"x\":333,\"y\":222", StringComparison.Ordinal));
        Assert.DoesNotContain(
            mock.RecordedCommands,
            c => c.Method == "Input.dispatchMouseEvent" && c.ParamsJson.Contains("\"x\":120", StringComparison.Ordinal));
        Assert.Contains("Input.insertText", mock.RecordedMethods);
        Assert.Contains("Input.dispatchKeyEvent", mock.RecordedMethods);

        // 模拟主框导航事件推进 DocumentEpoch，旧 Ref 立即失效并抛出 StaleRefException。
        await mock.PushEventAsync("Page.frameNavigated", "{\"frame\":{\"id\":\"root-frame\"}}", ct);
        await WaitUntilAsync(() => hub.DocumentEpoch > snap.DocumentEpoch, ct);

        await Assert.ThrowsAsync<StaleRefException>(() => hub.ClickRefAsync(payBtn.RefId, false, ct));
    }

    /// <summary>
    /// 回归测试：元素已消失、滚动后仍不可见或被其他控件遮住时，必须报错且不派发任何鼠标事件，而不是照旧坐标点下去。
    /// </summary>
    /// <param name="elementCallValue">页面脚本返回的定位结果。</param>
    /// <param name="stale">是否应报告为引用失效。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("{\"status\":\"gone\"}", true)]
    [InlineData("{\"status\":\"offscreen\"}", false)]
    [InlineData("{\"status\":\"covered\",\"by\":\"button Pay\"}", false)]
    public async Task CdpSessionHub_DoesNotClick_WhenElementCannotBeReached(string elementCallValue, bool stale)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        mock.ElementCallValue = elementCallValue;

        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        var snap = await hub.CaptureSemanticSnapshotAsync(null, ct);

        var ex = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => hub.ClickRefAsync(snap.Elements[0].RefId, false, ct));

        Assert.Equal(stale, ex is StaleRefException);
        Assert.DoesNotContain("Input.dispatchMouseEvent", mock.RecordedMethods);
    }

    /// <summary>
    /// 回归测试：下拉框选择经快照句柄定位元素（不再依赖恒为 0 的节点编号），并如实报告选项被禁用等失败。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_SelectsOptionThroughSnapshotHandle()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        mock.ElementCallValue = "\"ok\"";

        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        var snap = await hub.CaptureSemanticSnapshotAsync(null, ct);
        var refId = snap.Elements[1].RefId;

        var selected = await hub.SelectOptionRefAsync(refId, "option-b", ct);

        Assert.Equal(refId, selected.RefId);
        Assert.Contains(
            mock.RecordedCommands,
            c => c.Method == "Runtime.callFunctionOn" &&
                 c.ParamsJson.Contains("\"objectId\":\"snapshot-1\"", StringComparison.Ordinal) &&
                 c.ParamsJson.Contains("[{\"value\":1},{\"value\":\"option-b\"}]", StringComparison.Ordinal));

        mock.ElementCallValue = "\"disabled\"";
        await Assert.ThrowsAsync<InvalidOperationException>(() => hub.SelectOptionRefAsync(refId, "option-b", ct));
    }

    /// <summary>
    /// 验证原生 JS 弹窗通过长连接事件非阻塞捕获、脱敏上报并在显式 <see cref="CdpSessionHub.HandleDialogAsync"/> 后清除。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_NativeJsDialogOpening_CapturedNonBlocking_AndHandled()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);

        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        _ = await hub.CaptureSemanticSnapshotAsync(null, ct);

        await mock.PushEventAsync(
            "Page.javascriptDialogOpening",
            "{\"type\":\"confirm\",\"message\":\"Confirm delete Bearer secret_abc_999?\",\"url\":\"https://app.example/\"}",
            ct);

        await WaitUntilAsync(() => hub.PendingDialog is not null, ct);
        var dlg = hub.PendingDialog!;
        Assert.Equal("confirm", dlg.DialogType);
        Assert.Contains("[REDACTED_SECRET]", dlg.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret_abc_999", dlg.Message, StringComparison.Ordinal);

        await hub.HandleDialogAsync(accept: false, promptText: null, ct);
        Assert.Null(hub.PendingDialog);
        Assert.Contains("Page.handleJavaScriptDialog", mock.RecordedMethods);
    }

    /// <summary>
    /// 回归测试：自动附着的页面也会开启弹窗通知；点击弹出确认框时点击立即返回，快照能读到弹窗，
    /// 弹窗关闭前不向页面发送其他动作，处理后恢复正常。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_ClickOpensDialog_ReturnsAtOnce_AndDialogCanBeReadAndAnswered()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        await mock.PushEventAsync("Target.attachedToTarget", CreatePageAttachedEvent("page-1", "sess-auto-1"), ct);
        await WaitUntilAsync(() => mock.RecordedCommands.Any(static c => c.SessionId == "sess-auto-1" && c.Method == "Page.enable"), ct);
        var snap = await hub.CaptureSemanticSnapshotAsync(null, ct);
        Assert.DoesNotContain("Target.attachToTarget", mock.RecordedMethods);

        mock.StallOnParams = "mouseReleased";
        var click = hub.ClickRefAsync(snap.Elements[1].RefId, false, ct);
        await WaitUntilAsync(() => mock.RecordedCommands.Any(static c => c.ParamsJson.Contains("mouseReleased", StringComparison.Ordinal)), ct);
        await mock.PushEventAsync("Page.javascriptDialogOpening", "{\"type\":\"confirm\",\"message\":\"Delete it?\",\"url\":\"https://shop.example/\"}", ct, "sess-auto-1");
        await click.WaitAsync(TimeSpan.FromSeconds(5), ct);

        var blocked = await hub.CaptureSemanticSnapshotAsync(null, ct);
        Assert.Equal("Delete it?", blocked.PendingDialog?.Message);
        Assert.Equal("https://shop.example/", blocked.Url);
        Assert.Empty(blocked.Elements);
        Assert.Contains("[PENDING_JS_DIALOG type=confirm message=\"Delete it?\"]", blocked.FormatUntrustedForModel(), StringComparison.Ordinal);

        var refused = await Assert.ThrowsAsync<CdpDialogOpenException>(() => hub.PressKeyAsync("Enter", null, ct));
        Assert.False(refused.CommandSent);
        Assert.DoesNotContain("Input.dispatchKeyEvent", mock.RecordedMethods);

        await hub.HandleDialogAsync(accept: true, promptText: null, ct);
        Assert.Null(hub.PendingDialog);
        Assert.NotEmpty((await hub.CaptureSemanticSnapshotAsync(null, ct)).Elements);
        await Assert.ThrowsAsync<InvalidOperationException>(() => hub.HandleDialogAsync(accept: true, promptText: null, ct));
    }

    /// <summary>
    /// 回归测试：接受输入框弹窗但不提供文字时，提交的是弹窗自带的默认文字（与真人直接点“确定”一致），而不是空字符串。
    /// </summary>
    /// <param name="accept">是否接受。</param>
    /// <param name="promptText">模型提供的文字。</param>
    /// <param name="expectedParams">应发给浏览器的参数。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData(true, null, "{\"accept\":true,\"promptText\":\"bob\"}")]
    [InlineData(true, "amy", "{\"accept\":true,\"promptText\":\"amy\"}")]
    [InlineData(false, "amy", "{\"accept\":false}")]
    public async Task CdpSessionHub_AnsweringPrompt_KeepsDefaultText(bool accept, string? promptText, string expectedParams)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        _ = await hub.CaptureSemanticSnapshotAsync(null, ct);
        await mock.PushEventAsync("Page.javascriptDialogOpening", "{\"type\":\"prompt\",\"message\":\"Name?\",\"url\":\"https://shop.example/\",\"defaultPrompt\":\"bob\"}", ct);
        await WaitUntilAsync(() => hub.PendingDialog is not null, ct);

        await hub.HandleDialogAsync(accept, promptText, ct);

        Assert.Equal(expectedParams, mock.RecordedCommands.Last(static c => c.Method == "Page.handleJavaScriptDialog").ParamsJson);
    }

    /// <summary>
    /// 回归测试：其他标签页的跳转与弹窗不影响当前页面；当前页面在采集途中跳转时会重新采集，返回的引用立即可用。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_PageEvents_AffectOnlyTheirOwnTab_AndMidCaptureNavigationIsRecaptured()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        await mock.PushEventAsync("Target.attachedToTarget", CreatePageAttachedEvent("page-1", "sess-auto-1"), ct);
        await mock.PushEventAsync("Target.attachedToTarget", CreatePageAttachedEvent("page-2", "sess-auto-2"), ct);
        await WaitUntilAsync(() => hub.AttachedTargetCount == 2, ct);
        var snap = await hub.CaptureSemanticSnapshotAsync("page-1", ct);

        await mock.PushEventAsync("Page.frameNavigated", "{\"frame\":{\"id\":\"other-root\"}}", ct, "sess-auto-2");
        await mock.PushEventAsync("Page.javascriptDialogOpening", "{\"type\":\"alert\",\"message\":\"Other tab\",\"url\":\"https://shop.example/\"}", ct, "sess-auto-2");
        await hub.ClickRefAsync(snap.Elements[1].RefId, false, ct);
        Assert.Null(hub.PendingDialog);
        Assert.Equal(snap.DocumentEpoch, hub.DocumentEpoch);

        mock.EventBeforeNextProbe = "{\"method\":\"Page.frameNavigated\",\"sessionId\":\"sess-auto-1\",\"params\":{\"frame\":{\"id\":\"root-frame\"}}}";
        var fresh = await hub.CaptureSemanticSnapshotAsync("page-1", ct);
        Assert.Null(mock.EventBeforeNextProbe);
        Assert.Equal(fresh.DocumentEpoch, hub.DocumentEpoch);
        await hub.ClickRefAsync(fresh.Elements[1].RefId, false, ct);
    }

    /// <summary>
    /// 验证意外断线立即触发 Relay Kill Switch 网络闸门、取消未完成飞行命令、在 <c>Reconnecting</c> 期间拒绝新命令，
    /// 并在受控重连后递增 <c>DocumentEpoch</c> 恢复服务；同时验证 Target attach 失败与 targetDestroyed 清理无泄漏。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_DisconnectTriggersKillSwitchAndCancelsInFlight_ReconnectRestores_AndTargetCleanupWorks()
    {
        var ct = TestContext.Current.CancellationToken;
        var profileId = Guid.NewGuid();
        using var killSwitch = new AgentRelayKillSwitch("relay-p1-gate", profileId);
        killSwitch.RenewHeartbeat(TimeSpan.FromSeconds(15));

        await using var mock = await MockBrowserCdpServer.StartAsync(stallMethod: "Runtime.stallForever", ct: ct);
        await using var hub = new CdpSessionHub(killSwitch, isBrowserAlive: () => true, commandTimeout: TimeSpan.FromSeconds(10));
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        var epochBefore = hub.DocumentEpoch;

        // 1) Target.attachToTarget 失败必须回收槽位，不留孤儿。
        mock.FailNextAttach = true;
        await Assert.ThrowsAsync<CdpCommandException>(() => hub.CaptureSemanticSnapshotAsync("bad-target", ct));
        Assert.Equal(0, hub.AttachedTargetCount);

        // 2) 正常附着后收到 Target.targetDestroyed 立刻清理槽位。
        mock.FailNextAttach = false;
        _ = await hub.CaptureSemanticSnapshotAsync("page-1", ct);
        Assert.Equal(1, hub.AttachedTargetCount);
        await mock.PushEventAsync("Target.targetDestroyed", "{\"targetId\":\"page-1\"}", ct);
        await WaitUntilAsync(() => hub.AttachedTargetCount == 0, ct);

        // 3) 发起挂起飞行命令并模拟 WebSocket 异常断开：立即吊销 Kill Switch 并取消飞行命令！
        var stalledTask = hub.SendCommandAsync(null, "Runtime.stallForever", null, ct);
        await WaitUntilAsync(() => hub.PendingCommandCount == 1, ct);

        Assert.True(killSwitch.IsAllowedNow());
        mock.ForceCloseActiveConnection();

        await Assert.ThrowsAnyAsync<Exception>(() => stalledTask);
        await WaitUntilAsync(() => hub.State == CdpHubConnectionState.Reconnecting, ct);
        Assert.False(killSwitch.IsAllowedNow());
        Assert.Contains("cdp_hub_reconnecting", killSwitch.LastRevokeReason, StringComparison.Ordinal);
        Assert.Equal(0, hub.PendingCommandCount);

        // Reconnecting 期间发送新命令必须 fail-closed 拒绝。
        await Assert.ThrowsAsync<InvalidOperationException>(() => hub.ListTabsAsync(ct));

        // 4) 受控重连成功后恢复 Connected 且 DocumentEpoch 已推进。
        var reconnected = await hub.ReconnectAsync(ct);
        Assert.True(reconnected);
        Assert.Equal(CdpHubConnectionState.Connected, hub.State);
        Assert.True(hub.DocumentEpoch > epochBefore);
        var tabs = await hub.ListTabsAsync(ct);
        Assert.Single(tabs);
    }

    /// <summary>
    /// 回归测试：单条命令超时必须报告为超时而不是取消，连接与后续命令不受影响；只有调用方自己取消时才报告取消。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_CommandTimeout_IsNotReportedAsCancellation()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(stallMethod: "Runtime.stallForever", ct: ct);
        await using var hub = new CdpSessionHub(commandTimeout: TimeSpan.FromSeconds(2));
        await hub.ConnectAsync(mock.WebSocketUrl, ct);

        await Assert.ThrowsAsync<TimeoutException>(() => hub.SendCommandAsync(null, "Runtime.stallForever", null, ct));
        Assert.Equal(CdpHubConnectionState.Connected, hub.State);
        Assert.Equal(0, hub.PendingCommandCount);
        Assert.Single(await hub.ListTabsAsync(ct));

        using var userCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        userCts.CancelAfter(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hub.SendCommandAsync(null, "Runtime.stallForever", null, userCts.Token));
    }

    /// <summary>
    /// 回归测试：标签页关闭时，正在等待回应和仍在排队的命令都必须立即失败，且不报告为取消。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_TargetClosed_FailsInFlightAndQueuedCommands()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(stallMethod: "Runtime.stallForever", ct: ct);
        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        _ = await hub.CaptureSemanticSnapshotAsync("page-1", ct);

        var inFlight = hub.SendCommandAsync("sess-page-1", "Runtime.stallForever", null, ct);
        var queued = hub.SendCommandAsync("sess-page-1", "Page.getFrameTree", null, ct);
        await WaitUntilAsync(() => mock.RecordedMethods.Contains("Runtime.stallForever"), ct);
        await mock.PushEventAsync("Target.targetDestroyed", "{\"targetId\":\"page-1\"}", ct);

        await Assert.ThrowsAnyAsync<IOException>(() => inFlight.WaitAsync(TimeSpan.FromSeconds(5), ct));
        await Assert.ThrowsAnyAsync<IOException>(() => queued.WaitAsync(TimeSpan.FromSeconds(5), ct));
        Assert.Equal(CdpHubConnectionState.Connected, hub.State);
    }

    /// <summary>
    /// 回归测试：当前标签页自行关闭后，按键等动作不会落到其他标签页；重新观测才会改用仍打开的标签页。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_ActiveTabClosed_OnlyObserveMovesToAnotherTab()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        _ = await hub.CaptureSemanticSnapshotAsync("page-2", ct);
        await mock.PushEventAsync("Target.detachedFromTarget", "{\"sessionId\":\"sess-page-1\",\"targetId\":\"page-2\"}", ct);
        await WaitUntilAsync(() => hub.AttachedTargetCount == 0, ct);

        mock.FailNextAttach = true;
        await Assert.ThrowsAsync<CdpCommandException>(() => hub.PressKeyAsync("Enter", null, ct));
        Assert.Contains("page-2", mock.RecordedCommands.Last(static c => c.Method == "Target.attachToTarget").ParamsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Input.dispatchKeyEvent", mock.RecordedMethods);

        mock.FailNextAttach = false;
        var snap = await hub.CaptureSemanticSnapshotAsync(null, ct);
        Assert.Equal("page-1", snap.TargetId);
    }

    /// <summary>
    /// 回归测试：网页卡住时不会确认子帧的自动附着，但命令已在浏览器里排队，任务照常开始；网页自身的请求拦截仍须确认开启。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_FrozenPage_DoesNotPreventInterception()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        using var killSwitch = new AgentRelayKillSwitch("relay-frozen-page", Guid.NewGuid());
        killSwitch.RenewHeartbeat(TimeSpan.FromSeconds(30));
        await using var hub = new CdpSessionHub(killSwitch, commandTimeout: TimeSpan.FromSeconds(2));
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        _ = await hub.CaptureSemanticSnapshotAsync("page-1", ct);
        mock.StallAutoAttachOnSessionId = "sess-page-1";

        await EnableInterceptionAsync(hub, CdpNetworkInterceptionAction.Continue, ct);

        Assert.True(killSwitch.IsAllowedNow());
        Assert.Contains(mock.RecordedCommands, static c => c.SessionId == "sess-page-1" && c.Method == "Fetch.enable");
    }

    /// <summary>
    /// P0-4 / P2-4 回归测试：验证 <see cref="CdpSessionHub.EnableNetworkInterceptionAsync"/> 真实启用 <c>Fetch.enable</c>，
    /// 并对每一条 <c>Fetch.requestPaused</c> 事件执行阶段 B 后置网络复核：
    /// 1) SSRF 私有/元数据目标立即调用 <c>Fetch.failRequest</c>；
    /// 2) 敏感跨域 POST/支付跳转挂起等待显式 <c>NetworkReleaseGrant</c> 放行后再调用 <c>Fetch.continueRequest</c>；
    /// 3) 拒绝的文件下载调用 <c>Fetch.failRequest</c> 终止。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_FetchRequestPaused_EnforcesStageBHold_FailAndNetworkReleaseContinue()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await MockBrowserCdpServer.StartAsync(ct: ct);
        using var killSwitch = new AgentRelayKillSwitch("relay-fetch-stageb", Guid.NewGuid());
        killSwitch.RenewHeartbeat(TimeSpan.FromSeconds(15));
        await using var hub = new CdpSessionHub(killSwitch);
        await hub.ConnectAsync(server.WebSocketUrl, ct);

        var allowed = AllowedDomainSet.ParseStrict(["shop.example", "pay.shop.example"]);
        var riskPolicy = RiskPolicyTable.CreateDefault();
        var holdEntered = new TaskCompletionSource<PostNavigationCheckRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        await hub.EnableNetworkInterceptionAsync(
            allowed,
            async (navReq, pauseCt) =>
            {
                var eval = riskPolicy.EvaluatePostNavigation(navReq);
                if (eval.HardBlocked)
                {
                    return new CdpNetworkInterceptionDecision(CdpNetworkInterceptionAction.FailBlocked, "BlockedByClient");
                }

                if (eval.AllowedWithoutRecheck)
                {
                    return new CdpNetworkInterceptionDecision(CdpNetworkInterceptionAction.Continue);
                }

                if (navReq.IsDownload)
                {
                    return new CdpNetworkInterceptionDecision(CdpNetworkInterceptionAction.FailAborted, "Aborted");
                }

                holdEntered.TrySetResult(navReq);
                var approved = await releaseHold.Task.WaitAsync(pauseCt);
                return approved
                    ? new CdpNetworkInterceptionDecision(CdpNetworkInterceptionAction.Continue)
                    : new CdpNetworkInterceptionDecision(CdpNetworkInterceptionAction.FailAborted, "Aborted");
            },
            cancellationToken: ct);

        Assert.Contains("Fetch.enable", server.RecordedMethods);

        // 1. SSRF 元数据请求 -> 必须立即 Fetch.failRequest。
        await server.PushEventAsync(
            "Fetch.requestPaused",
            "{\"requestId\":\"req-ssrf\",\"request\":{\"url\":\"http://169.254.169.254/latest/meta-data/\",\"method\":\"GET\"},\"resourceType\":\"Document\"}",
            ct);
        await WaitUntilAsync(() => server.RecordedMethods.Contains("Fetch.failRequest"), ct);

        // 2. 敏感跨域支付 POST -> 必须 Hold，在未获批准前绝不发送 Fetch.continueRequest！
        await server.PushEventAsync(
            "Fetch.requestPaused",
            "{\"requestId\":\"req-pay\",\"request\":{\"url\":\"https://pay.shop.example/checkout\",\"method\":\"POST\"},\"resourceType\":\"XHR\"}",
            ct);
        var heldReq = await holdEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal("POST", heldReq.HttpMethod);
        Assert.DoesNotContain("Fetch.continueRequest", server.RecordedMethods);

        // 明确批准后 -> 发送 Fetch.continueRequest 放行。
        releaseHold.SetResult(true);
        await WaitUntilAsync(() => server.RecordedMethods.Contains("Fetch.continueRequest"), ct);

        // 3. 文件下载响应阶段（Content-Disposition: attachment）被拒绝 -> 发送 Fetch.failRequest。
        await server.PushEventAsync(
            "Fetch.requestPaused",
            "{\"requestId\":\"req-dl\",\"request\":{\"url\":\"https://shop.example/export.csv\",\"method\":\"GET\"},\"resourceType\":\"Document\",\"responseStatusCode\":200,\"responseHeaders\":[{\"name\":\"Content-Disposition\",\"value\":\"attachment; filename=secret.csv\"}]}",
            ct);
        await WaitUntilAsync(() => server.RecordedMethods.Count(m => m == "Fetch.failRequest") >= 2, ct);

        // 4. 新页面/弹窗自动附着（Target.attachedToTarget）时，必须自动对其补发 Fetch.enable 拦截。
        var fetchEnableBefore = server.RecordedMethods.Count(m => m == "Fetch.enable");
        await server.PushEventAsync(
            "Target.attachedToTarget",
            "{\"sessionId\":\"SESSION-POPUP-2\",\"targetInfo\":{\"targetId\":\"PAGE-POPUP-2\",\"type\":\"page\",\"url\":\"https://shop.example/popup\"},\"waitingForDebugger\":true}",
            ct);
        await WaitUntilAsync(() => server.RecordedMethods.Count(m => m == "Fetch.enable") > fetchEnableBefore, ct);
        await hub.WaitForPendingNetworkChecksAsync(ct);
    }

    /// <summary>
    /// 回归测试：采集过页面快照后，同源 POST 直接放行，跨域 POST 仍被拦下。
    /// </summary>
    /// <param name="requestUrl">页面发出的 POST 地址（当前页面为 <c>https://shop.example/</c>）。</param>
    /// <param name="expectedMethod">Hub 应下发的裁决指令。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("https://shop.example/api/items", "Fetch.continueRequest")]
    [InlineData("https://other.example/api/items", "Fetch.failRequest")]
    public async Task CdpSessionHub_PostAfterSnapshot_IsStoppedOnlyWhenCrossOrigin(string requestUrl, string expectedMethod)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await MockBrowserCdpServer.StartAsync(ct: ct);
        using var killSwitch = new AgentRelayKillSwitch("relay-same-origin-post", Guid.NewGuid());
        killSwitch.RenewHeartbeat(TimeSpan.FromSeconds(15));
        await using var hub = new CdpSessionHub(killSwitch);
        await hub.ConnectAsync(server.WebSocketUrl, ct);
        _ = await hub.CaptureSemanticSnapshotAsync(null, ct);

        var riskPolicy = RiskPolicyTable.CreateDefault();
        await hub.EnableNetworkInterceptionAsync(
            AllowedDomainSet.ParseStrict(["shop.example", "other.example"]),
            (navReq, _) => Task.FromResult(riskPolicy.EvaluatePostNavigation(navReq).AllowedWithoutRecheck
                ? new CdpNetworkInterceptionDecision(CdpNetworkInterceptionAction.Continue)
                : new CdpNetworkInterceptionDecision(CdpNetworkInterceptionAction.FailAborted, "Aborted")),
            cancellationToken: ct);

        await server.PushEventAsync(
            "Fetch.requestPaused",
            $"{{\"requestId\":\"req-post\",\"request\":{{\"url\":\"{requestUrl}\",\"method\":\"POST\"}},\"resourceType\":\"XHR\"}}",
            ct);
        await WaitUntilAsync(() => server.RecordedMethods.Any(m => m is "Fetch.continueRequest" or "Fetch.failRequest"), ct);

        Assert.Contains(expectedMethod, server.RecordedMethods);
    }

    /// <summary>
    /// 回归测试：同一次提交只在发出前拦下一次；浏览器自动发出的预检、正常回应、出错的回应与跳转回应都不再重复拦下。
    /// 跳转后的新请求、网页自行发出的 <c>OPTIONS</c> 与文件下载仍各自拦下，跳往内网地址仍直接阻断。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_Submission_IsHeldOnlyOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await MockBrowserCdpServer.StartAsync(ct: ct);
        using var killSwitch = new AgentRelayKillSwitch("relay-held-once", Guid.NewGuid());
        killSwitch.RenewHeartbeat(TimeSpan.FromSeconds(15));
        await using var hub = new CdpSessionHub(killSwitch);
        await hub.ConnectAsync(server.WebSocketUrl, ct);
        _ = await hub.CaptureSemanticSnapshotAsync(null, ct);

        var riskPolicy = RiskPolicyTable.CreateDefault();
        var held = new List<string>();
        var seen = new List<string>();
        await hub.EnableNetworkInterceptionAsync(
            AllowedDomainSet.ParseStrict(["shop.example", "pay.example"]),
            (navReq, _) =>
            {
                seen.Add($"{navReq.Stage} {navReq.RequestId} from {navReq.RedirectedFromRequestId}");
                var check = riskPolicy.EvaluatePostNavigation(navReq);
                if (check.RequiresHoldAndApproval)
                {
                    held.Add($"{navReq.HttpMethod} {navReq.DestinationUrl}{(navReq.IsDownload ? " (download)" : string.Empty)}");
                }

                return Task.FromResult(new CdpNetworkInterceptionDecision(
                    check.HardBlocked ? CdpNetworkInterceptionAction.FailBlocked : CdpNetworkInterceptionAction.Continue));
            },
            cancellationToken: ct);

        // 逐条推送并等到对应指令发出，裁决顺序因此固定。
        async Task PauseAsync(string id, string method, string url, string extraJson, string expectedCommand)
        {
            var before = server.RecordedMethods.Count(m => m == expectedCommand);
            var headers = id == "preflight" ? "{\"Access-Control-Request-Method\":\"POST\"}" : "{}";
            await server.PushEventAsync(
                "Fetch.requestPaused",
                $"{{\"requestId\":\"{id}\",\"request\":{{\"url\":\"{url}\",\"method\":\"{method}\",\"headers\":{headers}}},\"resourceType\":\"XHR\"{extraJson}}}",
                ct);
            await WaitUntilAsync(() => server.RecordedMethods.Count(m => m == expectedCommand) > before, ct);
        }

        const string ok = ",\"responseStatusCode\":200,\"responseHeaders\":[]";
        await PauseAsync("preflight", "OPTIONS", "https://pay.example/checkout", string.Empty, "Fetch.continueRequest");
        await PauseAsync("preflight", "OPTIONS", "https://pay.example/checkout", ok, "Fetch.continueResponse");
        await PauseAsync("pay.0", "POST", "https://pay.example/checkout", string.Empty, "Fetch.continueRequest");
        await PauseAsync("pay.0", "POST", "https://pay.example/checkout", ",\"responseStatusCode\":307,\"responseHeaders\":[{\"name\":\"Location\",\"value\":\"/v2/items\"}]", "Fetch.continueResponse");
        await PauseAsync("pay.1", "POST", "https://pay.example/v2/items", ",\"redirectedRequestId\":\"pay.0\"", "Fetch.continueRequest");
        await PauseAsync("pay.1", "POST", "https://pay.example/v2/items", ",\"redirectedRequestId\":\"pay.0\",\"responseErrorReason\":\"ConnectionReset\"", "Fetch.continueResponse");
        Assert.Equal(["POST https://pay.example/checkout", "POST https://pay.example/v2/items"], held);
        Assert.Equal(["Request |pay.0 from ", "Redirect |pay.0 from ", "Request |pay.1 from |pay.0", "Response |pay.1 from |pay.0"], seen[2..]);

        held.Clear();
        await PauseAsync("options", "OPTIONS", "https://pay.example/checkout", string.Empty, "Fetch.continueRequest");
        await PauseAsync("file", "GET", "https://shop.example/files/1", string.Empty, "Fetch.continueRequest");
        await PauseAsync("file", "GET", "https://shop.example/files/1", ",\"responseStatusCode\":200,\"responseHeaders\":[{\"name\":\"Content-Disposition\",\"value\":\"attachment\"}]", "Fetch.continueResponse");
        await PauseAsync("ssrf", "GET", "https://shop.example/go", ",\"responseStatusCode\":302,\"responseHeaders\":[{\"name\":\"Location\",\"value\":\"http://169.254.169.254/\"}]", "Fetch.failRequest");
        Assert.Equal(["OPTIONS https://pay.example/checkout", "GET https://shop.example/files/1 (download)"], held);
    }

    /// <summary>
    /// P0-4 回归测试：验证启用阶段 B 拦截时严格开启 <c>Target.setAutoAttach(waitForDebuggerOnStart=true)</c>；
    /// 对自动附着的 popup 与 service_worker，必须在 <c>Fetch.enable</c> 完成后才发送 <c>Runtime.runIfWaitingForDebugger</c>；
    /// 若新目标 <c>Fetch.enable</c> 失败，绝不放行 <c>Runtime.runIfWaitingForDebugger</c>，立即吊销 Kill Switch 并关闭目标。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_AutoAttachedTargets_WaitForDebuggerUntilFetchEnabled_AndFailClosedOnFetchError()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await MockBrowserCdpServer.StartAsync(ct: ct);
        using var killSwitch = new AgentRelayKillSwitch("relay-p04-autoattach", Guid.NewGuid());
        killSwitch.RenewHeartbeat(TimeSpan.FromSeconds(15));
        await using var hub = new CdpSessionHub(killSwitch);
        await hub.ConnectAsync(server.WebSocketUrl, ct);

        var allowed = AllowedDomainSet.ParseStrict(["shop.example"]);
        await hub.EnableNetworkInterceptionAsync(
            allowed,
            (_, _) => Task.FromResult(new CdpNetworkInterceptionDecision(CdpNetworkInterceptionAction.Continue)),
            cancellationToken: ct);

        // 1) 必须向浏览器根会话下发 waitForDebuggerOnStart=true。
        Assert.Contains(
            server.RecordedCommands,
            c => c.SessionId is null &&
                 c.Method == "Target.setAutoAttach" &&
                 c.ParamsJson.Contains("\"waitForDebuggerOnStart\":true", StringComparison.Ordinal));

        // 2) 新弹窗与 Service Worker 以 waitingForDebugger=true 附着时，Fetch.enable 必须严格早于 Runtime.runIfWaitingForDebugger。
        await server.PushEventAsync(
            "Target.attachedToTarget",
            "{\"sessionId\":\"SESSION-POPUP-WAIT\",\"targetInfo\":{\"targetId\":\"PAGE-POPUP-WAIT\",\"type\":\"page\",\"url\":\"https://shop.example/popup\"},\"waitingForDebugger\":true}",
            ct);
        await server.PushEventAsync(
            "Target.attachedToTarget",
            "{\"sessionId\":\"SESSION-SW-WAIT\",\"targetInfo\":{\"targetId\":\"SW-WAIT\",\"type\":\"service_worker\",\"url\":\"https://shop.example/sw.js\"},\"waitingForDebugger\":true}",
            ct);

        await WaitUntilAsync(
            () => server.RecordedCommands.Any(c => c.SessionId == "SESSION-POPUP-WAIT" && c.Method == "Runtime.runIfWaitingForDebugger") &&
                  server.RecordedCommands.Any(c => c.SessionId == "SESSION-SW-WAIT" && c.Method == "Runtime.runIfWaitingForDebugger"),
            ct);
        await hub.WaitForPendingNetworkChecksAsync(ct);

        var cmds = server.RecordedCommands.ToArray();
        var popupFetchIdx = Array.FindIndex(cmds, c => c.SessionId == "SESSION-POPUP-WAIT" && c.Method == "Fetch.enable");
        var popupRunIdx = Array.FindIndex(cmds, c => c.SessionId == "SESSION-POPUP-WAIT" && c.Method == "Runtime.runIfWaitingForDebugger");
        Assert.True(popupFetchIdx >= 0 && popupRunIdx > popupFetchIdx, "Popup must enable Fetch strictly before Runtime.runIfWaitingForDebugger.");

        var swFetchIdx = Array.FindIndex(cmds, c => c.SessionId == "SESSION-SW-WAIT" && c.Method == "Fetch.enable");
        var swRunIdx = Array.FindIndex(cmds, c => c.SessionId == "SESSION-SW-WAIT" && c.Method == "Runtime.runIfWaitingForDebugger");
        Assert.True(swFetchIdx >= 0 && swRunIdx > swFetchIdx, "Service worker must enable Fetch strictly before Runtime.runIfWaitingForDebugger.");
        Assert.True(killSwitch.IsAllowedNow());

        // 3) 若某自动附着目标 Fetch.enable 失败：绝不得放行 Runtime.runIfWaitingForDebugger，必须立即撤销 Kill Switch 并尝试关闭目标！
        server.FailFetchEnableOnSessionId = "SESSION-BAD-SW";
        await server.PushEventAsync(
            "Target.attachedToTarget",
            "{\"sessionId\":\"SESSION-BAD-SW\",\"targetInfo\":{\"targetId\":\"SW-BAD\",\"type\":\"service_worker\",\"url\":\"https://shop.example/bad-sw.js\"},\"waitingForDebugger\":true}",
            ct);

        await WaitUntilAsync(
            () => !killSwitch.IsAllowedNow() &&
                  server.RecordedCommands.Any(c => c.Method == "Target.closeTarget" && c.ParamsJson.Contains("SW-BAD", StringComparison.Ordinal)),
            ct);
        await hub.WaitForPendingNetworkChecksAsync(ct);

        Assert.DoesNotContain(
            server.RecordedCommands,
            c => c.SessionId == "SESSION-BAD-SW" && c.Method == "Runtime.runIfWaitingForDebugger");
        Assert.False(killSwitch.IsAllowedNow());
    }

    /// <summary>
    /// 回归测试：打开的侧边栏在浏览器里也算页面，还排在第一个；Agent 必须操作网页标签，标签列表里也不能出现侧边栏。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_OpenSidePanel_IsNeverUsedAsTheAgentPage()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await MockBrowserCdpServer.StartAsync(ct: ct);
        server.TargetInfosJson =
            "[{\"targetId\":\"panel-1\",\"type\":\"page\",\"title\":\"Isles Agent Side Panel\",\"url\":\"chrome-extension://hddmeapndnoilkeiheiklekkhhilejml/sidepanel.html\"}," +
            "{\"targetId\":\"page-1\",\"type\":\"page\",\"title\":\"Shop\",\"url\":\"https://shop.example/\"}]";
        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(server.WebSocketUrl, ct);

        _ = await hub.CaptureSemanticSnapshotAsync(null, ct);
        var attach = Assert.Single(server.RecordedCommands, static c => c.Method == "Target.attachToTarget");
        Assert.Contains("\"page-1\"", attach.ParamsJson, StringComparison.Ordinal);

        var tab = Assert.Single(await hub.ListTabsAsync(ct));
        Assert.Equal("page-1", tab.Id);
    }

    /// <summary>
    /// 回归测试：开着多个标签页时，Agent 默认操作用户正在看的那个（用例中名为 <c>viewed</c>），而不是列表里的第一个。
    /// </summary>
    /// <param name="tabs">按最近活跃排列的标签页，每项为“名称:窗口编号:是否正在显示”；<c>null</c> 表示曾经显示过，<c>-</c> 表示不回应。</param>
    /// <param name="windowId">任务从哪个窗口的侧边栏发起；从桌面端发起时为空。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("viewed:1:true first:1:null", null)]
    [InlineData("opened-behind:1:false viewed:1:true first:1:null", null)]
    [InlineData("opened-behind:1:false viewed:1:null first:1:null", null)]
    [InlineData("viewed:1:- first:1:null", null)]
    [InlineData("asleep:1:- viewed:1:true", null)]
    [InlineData("other-window:2:true viewed:1:true first:1:null", 1)]
    [InlineData("viewed:2:true other-window:1:true", 3)]
    public async Task CdpSessionHub_SeveralTabs_UsesTheOneBeingViewed(string tabs, int? windowId)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await MockBrowserCdpServer.StartAsync(ct: ct);
        server.Tabs = [.. tabs.Split(' ').Select(static tab => tab.Split(':')).Select(static p => (p[0], int.Parse(p[1], CultureInfo.InvariantCulture), p[2]))];
        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(server.WebSocketUrl, ct);
        foreach (var (id, _, _) in server.Tabs)
        {
            await server.PushEventAsync("Target.attachedToTarget", CreatePageAttachedEvent(id, $"sess-{id}"), ct);
        }

        await WaitUntilAsync(() => hub.AttachedTargetCount == server.Tabs.Count, ct);
        if (windowId is { } preferred)
        {
            hub.PreferWindow(preferred);
        }

        var snapshot = await hub.CaptureSemanticSnapshotAsync(null, ct);

        Assert.Equal("viewed", snapshot.TargetId);
        Assert.Equal(CdpHubConnectionState.Connected, hub.State);
    }

    /// <summary>
    /// 回归测试：任务途中打开侧边栏时，扩展自带的脚本直接放行，不交给联网策略裁决；网页请求和打开扩展页面仍按策略拦下。
    /// </summary>
    /// <param name="requestUrl">请求地址。</param>
    /// <param name="resourceType">请求的资源类型。</param>
    /// <param name="expectedMethod">Hub 应下发的裁决指令。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("chrome-extension://hddmeapndnoilkeiheiklekkhhilejml/sidepanel.js", "Script", "Fetch.continueRequest")]
    [InlineData("chrome-extension://hddmeapndnoilkeiheiklekkhhilejml/sidepanel.html", "Document", "Fetch.failRequest")]
    [InlineData("https://other.example/app.js", "Script", "Fetch.failRequest")]
    public async Task CdpSessionHub_ExtensionFiles_AreNotBlockedByNetworkPolicy(string requestUrl, string resourceType, string expectedMethod)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await MockBrowserCdpServer.StartAsync(ct: ct);
        using var killSwitch = new AgentRelayKillSwitch("relay-extension-files", Guid.NewGuid());
        killSwitch.RenewHeartbeat(TimeSpan.FromSeconds(15));
        await using var hub = new CdpSessionHub(killSwitch);
        await hub.ConnectAsync(server.WebSocketUrl, ct);
        await hub.EnableNetworkInterceptionAsync(
            AllowedDomainSet.ParseStrict(["shop.example"]),
            (_, _) => Task.FromResult(new CdpNetworkInterceptionDecision(CdpNetworkInterceptionAction.FailBlocked, "BlockedByClient")),
            cancellationToken: ct);

        await server.PushEventAsync(
            "Fetch.requestPaused",
            $"{{\"requestId\":\"req-1\",\"request\":{{\"url\":\"{requestUrl}\",\"method\":\"GET\"}},\"resourceType\":\"{resourceType}\"}}",
            ct);
        await WaitUntilAsync(() => server.RecordedMethods.Any(static m => m is "Fetch.continueRequest" or "Fetch.failRequest"), ct);

        Assert.Equal(expectedMethod, Assert.Single(server.RecordedMethods, static m => m is "Fetch.continueRequest" or "Fetch.failRequest"));
    }

    /// <summary>构造页面自动附着事件的参数。</summary>
    /// <param name="targetId">目标页 ID。</param>
    /// <param name="sessionId">自动分配的会话 ID。</param>
    /// <returns>事件参数 JSON。</returns>
    private static string CreatePageAttachedEvent(string targetId, string sessionId) =>
        $"{{\"sessionId\":\"{sessionId}\",\"targetInfo\":{{\"targetId\":\"{targetId}\",\"type\":\"page\",\"url\":\"https://shop.example/\"}},\"waitingForDebugger\":false}}";

    /// <summary>
    /// 轮询等待异步条件达成（限时 3 秒）。
    /// </summary>
    /// <param name="condition">条件判断委托。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步等待任务。</returns>
    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(15, ct);
        }

        Assert.True(condition(), "Timed out waiting for expected CDP hub state.");
    }

    /// <summary>
    /// 本地回环 RFC 6455 浏览器级 CDP Mock 服务器（支持多连接重连、事件推送、递增 ID 校验与可控故障注入）。
    /// </summary>
    private sealed class MockBrowserCdpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly string? _stallMethod;
        private readonly Lock _activeLock = new();
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private TcpClient? _activeClient;
        private NetworkStream? _activeStream;
        private Task? _acceptTask;
        private long _lastCommandId;
        private bool _sawNonMonotonicId;

        /// <summary>
        /// 初始化 Mock 服务器实例。
        /// </summary>
        /// <param name="listener">已绑定监听端口。</param>
        /// <param name="stallMethod">可选永不回复的挂起方法名（测试断线取消）。</param>
        private MockBrowserCdpServer(TcpListener listener, string? stallMethod)
        {
            _listener = listener;
            _stallMethod = stallMethod;
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            WebSocketUrl = $"ws://127.0.0.1:{port}/devtools/browser/mock";
        }

        /// <summary>获取监听 WebSocket 地址。</summary>
        public string WebSocketUrl { get; }

        /// <summary>获取所有收到的 CDP 方法名。</summary>
        public ConcurrentQueue<string> RecordedMethods { get; } = new();

        /// <summary>获取所有收到的完整 CDP 命令记录（含会话 ID 与参数 JSON，用于校验精确先后顺序）。</summary>
        public ConcurrentQueue<(string? SessionId, string Method, string ParamsJson)> RecordedCommands { get; } = new();

        /// <summary>获取是否所有命令 ID 严格单调递增。</summary>
        public bool SawMonotonicIncreasingIds => !_sawNonMonotonicId && _lastCommandId > 0;

        /// <summary>获取或设置下一次 <c>Target.attachToTarget</c> 是否返回错误。</summary>
        public bool FailNextAttach { get; set; }

        /// <summary>获取或设置需要模拟 <c>Fetch.enable</c> 失败的目标会话 ID。</summary>
        public string? FailFetchEnableOnSessionId { get; set; }

        /// <summary>获取按“会话 ID|方法名”指定的错误说明；命中的命令以该错误回应。</summary>
        public ConcurrentDictionary<string, string> CommandErrors { get; } = new(StringComparer.Ordinal);

        /// <summary>获取或设置不回应 <c>Target.setAutoAttach</c> 的目标会话 ID（模拟页面卡住）。</summary>
        public string? StallAutoAttachOnSessionId { get; set; }

        /// <summary>获取或设置 <c>Target.getTargets</c> 返回的目标列表 JSON 数组（默认只有一个网页标签）。</summary>
        public string TargetInfosJson { get; set; } =
            "[{\"targetId\":\"page-1\",\"type\":\"page\",\"title\":\"Shop\",\"url\":\"https://shop.example/\"}]";

        /// <summary>获取或设置按最近活跃排列的多个标签页（会话 ID 为 <c>sess-</c> 加名称）；为空时使用 <see cref="TargetInfosJson"/>。</summary>
        public IReadOnlyList<(string Id, int WindowId, string Visible)> Tabs { get; set; } = [];

        /// <summary>获取或设置参数中含有该文字的命令不予回应（模拟页面被弹窗挡住）。</summary>
        public string? StallOnParams { get; set; }

        /// <summary>获取或设置下一次采集页面内容、回应之前先推送的完整事件 JSON；推送后自动清空。</summary>
        public string? EventBeforeNextProbe { get; set; }

        /// <summary>获取或设置在快照元素上执行函数时返回的 JSON 值（默认为滚动后的可点击坐标）。</summary>
        public string ElementCallValue { get; set; } = "{\"status\":\"ok\",\"x\":333,\"y\":222}";

        /// <summary>
        /// 启动本地回环 Mock CDP 服务器。
        /// </summary>
        /// <param name="stallMethod">可选挂起命令名。</param>
        /// <param name="ct">取消令牌。</param>
        /// <returns>已启动服务器实例。</returns>
        public static Task<MockBrowserCdpServer> StartAsync(
            string? stallMethod = null,
            CancellationToken ct = default)
        {
            _ = ct;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var server = new MockBrowserCdpServer(listener, stallMethod);
            server._acceptTask = Task.Run(() => server.AcceptLoopAsync(server._cts.Token), CancellationToken.None);
            return Task.FromResult(server);
        }

        /// <summary>
        /// 向当前活跃客户端主动推送一条 CDP 事件帧。
        /// </summary>
        /// <param name="method">事件方法名。</param>
        /// <param name="paramsJson">事件参数 JSON。</param>
        /// <param name="ct">取消令牌。</param>
        /// <param name="sessionId">可选事件所属会话 ID。</param>
        /// <returns>发送完成任务。</returns>
        public async Task PushEventAsync(string method, string paramsJson, CancellationToken ct, string? sessionId = null)
        {
            NetworkStream? stream;
            lock (_activeLock)
            {
                stream = _activeStream;
            }

            if (stream is null)
            {
                return;
            }

            var session = sessionId is null ? string.Empty : $"\"sessionId\":{JsonSerializer.Serialize(sessionId)},";
            var json = $"{{\"method\":{JsonSerializer.Serialize(method)},{session}\"params\":{paramsJson}}}";
            await WriteServerTextFrameAsync(stream, json, ct);
        }

        /// <summary>
        /// 强制掐断当前客户端底层 TCP 连接以模拟浏览器断线。
        /// </summary>
        public void ForceCloseActiveConnection()
        {
            TcpClient? c;
            lock (_activeLock)
            {
                c = _activeClient;
                _activeClient = null;
                _activeStream = null;
            }

            try
            {
                c?.Client?.Close(0);
                c?.Dispose();
            }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException or NullReferenceException)
            {
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            ForceCloseActiveConnection();
            _listener.Stop();
            if (_acceptTask is not null)
            {
                try
                {
                    await _acceptTask;
                }
                catch (OperationCanceledException)
                {
                }
            }

            _writeLock.Dispose();
            _cts.Dispose();
        }

        /// <summary>
        /// 循环接受 WebSocket 连接（支持断线后重连）。
        /// </summary>
        /// <param name="ct">取消令牌。</param>
        /// <returns>异步任务。</returns>
        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct);
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
                {
                    break;
                }

                _ = Task.Run(() => ServeClientAsync(client, ct), CancellationToken.None);
            }
        }

        /// <summary>
        /// 执行 RFC 6455 握手并响应全部 CDP 测试命令。
        /// </summary>
        /// <param name="client">客户端连接。</param>
        /// <param name="ct">取消令牌。</param>
        /// <returns>异步任务。</returns>
        private async Task ServeClientAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var headerBuf = new byte[4096];
                    var total = 0;
                    string headersText = string.Empty;
                    while (total < headerBuf.Length)
                    {
                        var n = await stream.ReadAsync(headerBuf.AsMemory(total, headerBuf.Length - total), ct);
                        if (n == 0)
                        {
                            return;
                        }

                        total += n;
                        headersText = Encoding.ASCII.GetString(headerBuf, 0, total);
                        if (headersText.Contains("\r\n\r\n", StringComparison.Ordinal))
                        {
                            break;
                        }
                    }

                    var keyLine = headersText.Split("\r\n")
                        .FirstOrDefault(l => l.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase));
                    if (keyLine is null)
                    {
                        if (Tabs.Count > 0 && headersText.StartsWith("GET /json/list ", StringComparison.Ordinal))
                        {
                            var body = $"[{string.Join(',', Tabs.Select(static t => $"{{\"id\":\"{t.Id}\",\"type\":\"page\"}}"))}]";
                            var reply = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
                            await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), ct);
                        }

                        return;
                    }

                    var key = keyLine[(keyLine.IndexOf(':') + 1)..].Trim();
#pragma warning disable CA5350 // RFC 6455 Section 4.2.2 规范强制要求 Sec-WebSocket-Accept 使用 SHA-1
                    var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
#pragma warning restore CA5350
                    var upgrade =
                        "HTTP/1.1 101 Switching Protocols\r\n" +
                        "Upgrade: websocket\r\n" +
                        "Connection: Upgrade\r\n" +
                        $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(upgrade), ct);

                    lock (_activeLock)
                    {
                        _activeClient = client;
                        _activeStream = stream;
                    }

                    while (!ct.IsCancellationRequested)
                    {
                        var text = await ReadClientTextFrameAsync(stream, ct);
                        if (text is null)
                        {
                            break;
                        }

                        using var doc = JsonDocument.Parse(text);
                        var root = doc.RootElement;
                        var id = root.GetProperty("id").GetInt64();
                        var method = root.GetProperty("method").GetString() ?? string.Empty;
                        var sessionId = root.TryGetProperty("sessionId", out var sidEl) && sidEl.ValueKind == JsonValueKind.String
                            ? sidEl.GetString()
                            : null;
                        var paramsJson = root.TryGetProperty("params", out var paramsEl) ? paramsEl.GetRawText() : "{}";
                        RecordedMethods.Enqueue(method);
                        RecordedCommands.Enqueue((sessionId, method, paramsJson));

                        if (id <= _lastCommandId)
                        {
                            _sawNonMonotonicId = true;
                        }

                        _lastCommandId = id;

                        if (string.Equals(method, _stallMethod, StringComparison.Ordinal) ||
                            (StallOnParams is not null && paramsJson.Contains(StallOnParams, StringComparison.Ordinal)) ||
                            (string.Equals(method, "Page.createIsolatedWorld", StringComparison.Ordinal) &&
                             Tabs.Any(t => t.Visible == "-" && string.Equals(sessionId, $"sess-{t.Id}", StringComparison.Ordinal))) ||
                            (sessionId is not null &&
                             string.Equals(method, "Target.setAutoAttach", StringComparison.Ordinal) &&
                             string.Equals(sessionId, StallAutoAttachOnSessionId, StringComparison.Ordinal)))
                        {
                            continue;
                        }

                        if (EventBeforeNextProbe is { } injected && paramsJson.Contains("this.page", StringComparison.Ordinal))
                        {
                            EventBeforeNextProbe = null;
                            await WriteServerTextFrameAsync(stream, injected, ct);
                        }

                        var responseJson = BuildMockResponse(id, method, sessionId, paramsJson);
                        await WriteServerTextFrameAsync(stream, responseJson, ct);
                    }
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or EndOfStreamException)
                {
                }
            }
        }

        /// <summary>
        /// 构造对应 CDP 方法的模拟响应 JSON。
        /// </summary>
        /// <param name="id">命令 ID。</param>
        /// <param name="method">CDP 方法名。</param>
        /// <param name="sessionId">所属会话 ID。</param>
        /// <param name="paramsJson">命令参数 JSON。</param>
        /// <returns>JSON 字符串。</returns>
        private string BuildMockResponse(long id, string method, string? sessionId, string paramsJson)
        {
            if (CommandErrors.TryGetValue($"{sessionId}|{method}", out var error))
            {
                return $"{{\"id\":{id},\"error\":{{\"code\":-32000,\"message\":{JsonSerializer.Serialize(error)}}}}}";
            }

            if (string.Equals(method, "Target.attachToTarget", StringComparison.Ordinal) && FailNextAttach)
            {
                return $"{{\"id\":{id},\"error\":{{\"code\":-32000,\"message\":\"Cannot attach target\"}}}}";
            }

            if (string.Equals(method, "Fetch.enable", StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(FailFetchEnableOnSessionId) &&
                string.Equals(sessionId, FailFetchEnableOnSessionId, StringComparison.Ordinal))
            {
                return $"{{\"id\":{id},\"error\":{{\"code\":-32000,\"message\":\"Simulated Fetch.enable failure\"}}}}";
            }

            var result = method switch
            {
                "Browser.getVersion" => "{\"product\":\"Chrome/159.0.8154.59\"}",
                "Target.getTargets" when Tabs.Count > 0 =>
                    $"{{\"targetInfos\":[{string.Join(',', Tabs.Reverse().Select(static t => $"{{\"targetId\":\"{t.Id}\",\"type\":\"page\",\"url\":\"https://shop.example/\"}}"))}]}}",
                "Target.getTargets" => $"{{\"targetInfos\":{TargetInfosJson}}}",
                "Browser.getWindowForTarget" =>
                    $"{{\"windowId\":{Tabs.First(t => paramsJson.Contains($"\"{t.Id}\"", StringComparison.Ordinal)).WindowId}}}",
                "Page.createIsolatedWorld" => "{\"executionContextId\":7}",
                "Target.attachToTarget" => "{\"sessionId\":\"sess-page-1\"}",
                "Page.getFrameTree" => "{\"frameTree\":{\"frame\":{\"id\":\"root-frame\"},\"childFrames\":[{\"frame\":{\"id\":\"child-iframe\"}}]}}",
                "DOM.getFrameOwner" => "{\"backendNodeId\":500}",
                "DOM.getBoxModel" => "{\"model\":{\"content\":[100,50,300,50,300,250,100,250]}}",
                "Runtime.evaluate" when paramsJson.Contains("visibilityState", StringComparison.Ordinal) =>
                    $"{{\"result\":{{\"value\":{Tabs.First(t => string.Equals(sessionId, $"sess-{t.Id}", StringComparison.Ordinal)).Visible}}}}}",
                "Runtime.evaluate" => "{\"result\":{\"type\":\"object\",\"objectId\":\"snapshot-1\"}}",
                "Runtime.callFunctionOn" when !paramsJson.Contains("this.page", StringComparison.Ordinal) => $"{{\"result\":{{\"value\":{ElementCallValue}}}}}",
                "Runtime.callFunctionOn" => "{\"result\":{\"value\":{\"url\":\"https://shop.example/\",\"title\":\"Shop\",\"readyState\":\"complete\",\"vw\":1280,\"vh\":720,\"excerpt\":\"Welcome\",\"closedSuspected\":true,\"elements\":[{\"tag\":\"input\",\"role\":\"textbox\",\"name\":\"Password\",\"inputType\":\"password\",\"value\":\"TopSecret\",\"placeholder\":\"pwd\",\"disabled\":false,\"inShadowDom\":false,\"x\":40,\"y\":20,\"width\":100,\"height\":24,\"formAction\":null,\"backendNodeId\":0,\"frameId\":\"root-frame\"},{\"tag\":\"button\",\"role\":\"button\",\"name\":\"Checkout Now\",\"inputType\":null,\"value\":null,\"placeholder\":null,\"disabled\":false,\"inShadowDom\":false,\"x\":20,\"y\":10,\"width\":80,\"height\":30,\"formAction\":\"https://shop.example/checkout\",\"backendNodeId\":0,\"frameId\":\"child-iframe\"}]}}}",
                _ => "{}",
            };

            return $"{{\"id\":{id},\"result\":{result}}}";
        }

        /// <summary>
        /// 读取客户端发送的带掩码 RFC 6455 文本帧。
        /// </summary>
        /// <param name="stream">流。</param>
        /// <param name="ct">取消令牌。</param>
        /// <returns>文本内容或关闭时返回 <see langword="null"/>。</returns>
        private static async Task<string?> ReadClientTextFrameAsync(Stream stream, CancellationToken ct)
        {
            var header = new byte[2];
            if (!await TryReadExactAsync(stream, header, ct))
            {
                return null;
            }

            var opcode = header[0] & 0x0F;
            if (opcode == 0x08)
            {
                return null;
            }

            var masked = (header[1] & 0x80) != 0;
            long len = header[1] & 0x7F;
            if (len == 126)
            {
                var ext = new byte[2];
                await TryReadExactAsync(stream, ext, ct);
                len = BinaryPrimitives.ReadUInt16BigEndian(ext);
            }
            else if (len == 127)
            {
                var ext = new byte[8];
                await TryReadExactAsync(stream, ext, ct);
                len = (long)BinaryPrimitives.ReadUInt64BigEndian(ext);
            }

            var mask = new byte[4];
            if (masked)
            {
                await TryReadExactAsync(stream, mask, ct);
            }

            var payload = new byte[len];
            await TryReadExactAsync(stream, payload, ct);
            if (masked)
            {
                for (var i = 0; i < payload.Length; i++)
                {
                    payload[i] ^= mask[i % 4];
                }
            }

            return Encoding.UTF8.GetString(payload);
        }

        /// <summary>
        /// 发送服务端无掩码 RFC 6455 文本帧。
        /// </summary>
        /// <param name="stream">流。</param>
        /// <param name="text">文本载荷。</param>
        /// <param name="ct">取消令牌。</param>
        /// <returns>发送完成任务。</returns>
        private async Task WriteServerTextFrameAsync(Stream stream, string text, CancellationToken ct)
        {
            var payload = Encoding.UTF8.GetBytes(text);
            byte[] header;
            if (payload.Length < 126)
            {
                header = [0x81, (byte)payload.Length];
            }
            else if (payload.Length <= ushort.MaxValue)
            {
                header = [0x81, 126, 0, 0];
                BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2, 2), (ushort)payload.Length);
            }
            else
            {
                header = [0x81, 127, 0, 0, 0, 0, 0, 0, 0, 0];
                BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(2, 8), (ulong)payload.Length);
            }

            await _writeLock.WaitAsync(ct);
            try
            {
                await stream.WriteAsync(header, ct);
                await stream.WriteAsync(payload, ct);
                await stream.FlushAsync(ct);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// 尝试精确读取目标字节长度。
        /// </summary>
        /// <param name="stream">输入流。</param>
        /// <param name="buf">目标缓冲区。</param>
        /// <param name="ct">取消令牌。</param>
        /// <returns>完整读取返回 <see langword="true"/>，对端关闭返回 <see langword="false"/>。</returns>
        private static async Task<bool> TryReadExactAsync(Stream stream, byte[] buf, CancellationToken ct)
        {
            var offset = 0;
            while (offset < buf.Length)
            {
                var n = await stream.ReadAsync(buf.AsMemory(offset, buf.Length - offset), ct);
                if (n == 0)
                {
                    return false;
                }

                offset += n;
            }

            return true;
        }
    }
}
