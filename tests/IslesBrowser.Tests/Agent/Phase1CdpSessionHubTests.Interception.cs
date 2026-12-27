using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Infrastructure.Agent;
using Xunit;

namespace IslesBrowser.Tests.Agent;

/// <summary>按键数据，以及请求拦截在后台脚本、已取消的请求和任务结束时的表现。</summary>
public sealed partial class Phase1CdpSessionHubTests
{
    /// <summary>
    /// 回归测试：按键必须带物理键名、虚拟键码与输入文字，否则浏览器只通知网页脚本，回车不会提交表单、退格不会删除字符。
    /// </summary>
    /// <param name="name">传入的按键名。</param>
    /// <param name="type">按下事件的类型。</param>
    /// <param name="key">逻辑按键名。</param>
    /// <param name="code">物理按键名。</param>
    /// <param name="virtualKeyCode">虚拟键码。</param>
    /// <param name="text">按下后输入的文字。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("enter", "keyDown", "Enter", "Enter", 13, "\r")]
    [InlineData("Esc", "rawKeyDown", "Escape", "Escape", 27, null)]
    [InlineData("down", "rawKeyDown", "ArrowDown", "ArrowDown", 40, null)]
    [InlineData("Space", "keyDown", " ", "Space", 32, " ")]
    [InlineData("a", "keyDown", "a", "KeyA", 65, "a")]
    [InlineData("F5", "rawKeyDown", "F5", "F5", 116, null)]
    public async Task CdpSessionHub_PressKey_SendsCompleteKeyData(string name, string type, string key, string code, int virtualKeyCode, string? text)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(mock.WebSocketUrl, ct);

        await hub.PressKeyAsync(name, null, ct);

        var events = mock.RecordedCommands.Where(static c => c.Method == "Input.dispatchKeyEvent").Select(static c => c.ParamsJson).ToArray();
        Assert.Equal(2, events.Length);
        using var down = JsonDocument.Parse(events[0]);
        Assert.Equal(type, down.RootElement.GetProperty("type").GetString());
        Assert.Equal(key, down.RootElement.GetProperty("key").GetString());
        Assert.Equal(code, down.RootElement.GetProperty("code").GetString());
        Assert.Equal(virtualKeyCode, down.RootElement.GetProperty("windowsVirtualKeyCode").GetInt32());
        Assert.Equal(text, down.RootElement.TryGetProperty("text", out var typed) ? typed.GetString() : null);
        using var up = JsonDocument.Parse(events[1]);
        Assert.Equal("keyUp", up.RootElement.GetProperty("type").GetString());
    }

    /// <summary>
    /// 回归测试：不支持的组合键直接说明原因，不能当成别的按键发出去。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_PressKey_RefusesKeyCombinations()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(mock.WebSocketUrl, ct);

        var error = await Assert.ThrowsAsync<ArgumentException>(() => hub.PressKeyAsync("Ctrl+A", null, ct));

        Assert.Contains("not supported", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Input.dispatchKeyEvent", mock.RecordedMethods);
    }

    /// <summary>
    /// 回归测试：网页自己取消了被暂停的请求时，放行命令必然失败，不能因此切断整个任务的网络；其他失败仍然切断。
    /// </summary>
    /// <param name="error">浏览器对放行命令返回的错误。</param>
    /// <param name="staysOpen">网络是否应保持开放。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("Invalid InterceptionId.", true)]
    [InlineData("Internal error", false)]
    public async Task CdpSessionHub_RequestCancelledByPage_KeepsNetworkOpen(string error, bool staysOpen)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        using var killSwitch = new AgentRelayKillSwitch("relay-cancelled-request", Guid.NewGuid());
        killSwitch.RenewHeartbeat(TimeSpan.FromSeconds(30));
        await using var hub = new CdpSessionHub(killSwitch);
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        await EnableInterceptionAsync(hub, CdpNetworkInterceptionAction.Continue, ct);
        mock.CommandErrors["sess-page-1|Fetch.continueRequest"] = error;

        await mock.PushEventAsync(
            "Fetch.requestPaused",
            "{\"requestId\":\"req-1\",\"request\":{\"url\":\"https://shop.example/a\",\"method\":\"GET\"},\"resourceType\":\"XHR\"}",
            ct,
            "sess-page-1");
        await WaitUntilAsync(() => mock.RecordedMethods.Contains("Fetch.continueRequest"), ct);
        await hub.WaitForPendingNetworkChecksAsync(ct);

        Assert.Equal(staysOpen, killSwitch.IsAllowedNow());
    }

    /// <summary>
    /// 回归测试：网页自己的后台脚本不提供请求拦截，它的请求由网页的会话拦截；不能因此切断网络或让它一直停着。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_DedicatedWorker_RunsWithoutItsOwnInterception()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        using var killSwitch = new AgentRelayKillSwitch("relay-worker", Guid.NewGuid());
        killSwitch.RenewHeartbeat(TimeSpan.FromSeconds(30));
        await using var hub = new CdpSessionHub(killSwitch);
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        await EnableInterceptionAsync(hub, CdpNetworkInterceptionAction.Continue, ct);
        mock.CommandErrors["sess-worker|Fetch.enable"] = "'Fetch.enable' wasn't found";

        await mock.PushEventAsync("Target.attachedToTarget", CreateWorkerAttachedEvent("worker", "worker-1", "sess-worker"), ct, "sess-page-1");
        await WaitUntilAsync(() => mock.RecordedCommands.Any(static c => c.SessionId == "sess-worker" && c.Method == "Runtime.runIfWaitingForDebugger"), ct);
        await hub.WaitForPendingNetworkChecksAsync(ct);

        Assert.True(killSwitch.IsAllowedNow());
        Assert.DoesNotContain("Target.closeTarget", mock.RecordedMethods);
    }

    /// <summary>
    /// 回归测试：同一个 Service Worker 会由浏览器和它的网页各附着一次，只能拦截一次，否则同一次提交要审批两遍。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CdpSessionHub_ServiceWorker_IsInterceptedOnlyOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        await EnableInterceptionAsync(hub, CdpNetworkInterceptionAction.Continue, ct);

        await mock.PushEventAsync("Target.attachedToTarget", CreateWorkerAttachedEvent("service_worker", "sw-1", "sess-sw-page"), ct, "sess-page-1");
        await mock.PushEventAsync("Target.attachedToTarget", CreateWorkerAttachedEvent("service_worker", "sw-1", "sess-sw-root"), ct);
        await WaitUntilAsync(() => mock.RecordedCommands.Count(static c => c.Method == "Runtime.runIfWaitingForDebugger") == 2, ct);

        Assert.Equal("sess-sw-root", Assert.Single(mock.RecordedCommands, static c => c.Method == "Fetch.enable" && c.SessionId != "sess-page-1").SessionId);
    }

    /// <summary>
    /// 回归测试：任务开始前就在运行的后台脚本不会再次触发附着事件，开启拦截时必须一并覆盖，否则它发出的提交不经复核。
    /// </summary>
    /// <param name="type">后台脚本类型。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("service_worker")]
    [InlineData("shared_worker")]
    public async Task CdpSessionHub_WorkerAlreadyRunning_IsIntercepted(string type)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        await using var hub = new CdpSessionHub();
        await hub.ConnectAsync(mock.WebSocketUrl, ct);
        await mock.PushEventAsync("Target.attachedToTarget", CreateWorkerAttachedEvent(type, "worker-1", "sess-worker"), ct);
        await WaitUntilAsync(() => mock.RecordedCommands.Any(static c => c.SessionId == "sess-worker" && c.Method == "Runtime.runIfWaitingForDebugger"), ct);
        Assert.DoesNotContain("Fetch.enable", mock.RecordedMethods);

        await EnableInterceptionAsync(hub, CdpNetworkInterceptionAction.Continue, ct);

        Assert.Single(mock.RecordedCommands, static c => c.SessionId == "sess-worker" && c.Method == "Fetch.enable");
    }

    /// <summary>
    /// 回归测试：没有开启拦截就结束的连接不切断网络，它可能只是没抢到环境，另一个任务仍在使用；开启过拦截的结束时必须切断。
    /// </summary>
    /// <param name="intercepts">是否开启过请求拦截。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CdpSessionHub_Dispose_ClosesNetworkOnlyForTheTaskThatUsedIt(bool intercepts)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mock = await MockBrowserCdpServer.StartAsync(ct: ct);
        using var killSwitch = new AgentRelayKillSwitch("relay-dispose", Guid.NewGuid());
        killSwitch.RenewHeartbeat(TimeSpan.FromSeconds(30));
        await using (var hub = new CdpSessionHub(killSwitch))
        {
            await hub.ConnectAsync(mock.WebSocketUrl, ct);
            if (intercepts)
            {
                await EnableInterceptionAsync(hub, CdpNetworkInterceptionAction.Continue, ct);
            }
        }

        Assert.Equal(!intercepts, killSwitch.IsAllowedNow());
    }

    /// <summary>开启请求拦截，对每个请求给出同一裁决。</summary>
    /// <param name="hub">浏览器连接。</param>
    /// <param name="action">裁决。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>开启完成异步任务。</returns>
    private static Task EnableInterceptionAsync(CdpSessionHub hub, CdpNetworkInterceptionAction action, CancellationToken ct) =>
        hub.EnableNetworkInterceptionAsync(
            AllowedDomainSet.ParseStrict(["shop.example"]),
            (_, _) => Task.FromResult(new CdpNetworkInterceptionDecision(action)),
            cancellationToken: ct);

    /// <summary>构造后台脚本附着事件的参数；脚本停在启动前等待放行。</summary>
    /// <param name="type">目标类型。</param>
    /// <param name="targetId">目标 ID。</param>
    /// <param name="sessionId">自动分配的会话 ID。</param>
    /// <returns>事件参数 JSON。</returns>
    private static string CreateWorkerAttachedEvent(string type, string targetId, string sessionId) =>
        $"{{\"sessionId\":\"{sessionId}\",\"targetInfo\":{{\"targetId\":\"{targetId}\",\"type\":\"{type}\",\"url\":\"https://shop.example/worker.js\"}},\"waitingForDebugger\":true}}";
}
