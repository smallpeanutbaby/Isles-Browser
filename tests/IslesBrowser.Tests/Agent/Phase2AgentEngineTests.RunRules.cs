using System.Collections.Concurrent;
using IslesBrowser.Core.Agent;
using Xunit;

namespace IslesBrowser.Tests.Agent;

/// <summary>
/// 编排器运行规则的回归测试：计时、无人值守、模型回复异常、对话历史、暂停与恢复、同一环境只跑一个任务。
/// </summary>
public sealed partial class Phase2AgentEngineTests
{
    /// <summary>
    /// 回归测试：等用户处理的时间比工作时长上限还久，任务也不会超时；等待期间网络保持打开，用户才能登录或过验证码。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_TimeSpentPaused_IsNotCounted_AndNetworkStaysOpen()
    {
        var ct = TestContext.Current.CancellationToken;
        RunProbe? probe = null;
        bool? openAfterLongPause = null;

        var (run, _, _) = await RunApprovingEverythingAsync(
            CreateStalledHub(),
            CallThenFinish("click", "{\"ref\":\"g1:e1\"}"),
            "Open help",
            ct,
            relayHeartbeatTtl: TimeSpan.FromSeconds(1),
            pauseReasons: new ConcurrentQueue<string>(),
            whenFirstHeldUp: async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(4), ct);
                openAfterLongPause = probe!.KillSwitch.IsAllowedNow();
            },
            onEvent: p => probe ??= p,
            runTimeout: TimeSpan.FromSeconds(3));

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.True(openAfterLongPause);
    }

    /// <summary>
    /// 回归测试：工作时长用完时任务以失败结束，并说明是超时而不是被用户取消。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_WorkingTimeUsedUp_FailsWithReason()
    {
        var ct = TestContext.Current.CancellationToken;

        var (run, _, _) = await RunApprovingEverythingAsync(
            new FakeCdpHub(page: CreateHelpPage),
            CallThenFinish("click", "{\"ref\":\"g1:e1\"}", thinkTime: TimeSpan.FromSeconds(30)),
            "Open help",
            ct,
            runTimeout: TimeSpan.FromMilliseconds(400));

        Assert.Equal(AgentRunStatus.Failed, run.Status);
        Assert.Contains("working time", run.LastError, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：无人值守的任务遇到需要审批的动作时立即拒绝并告诉模型，不会挂着等一个不存在的人。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_Unattended_RefusesApprovalAtOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub();

        var (run, steps, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("click", "{\"ref\":\"g1:e1\"}"), "Pay", ct, unattended: true);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Empty(approvals);
        Assert.Equal(0, hub.ClickCount);
        Assert.Equal("rejected", steps[0].ApprovalState);
        Assert.Contains("approval_unavailable", steps[0].ResultRedactedJson, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：无人值守的任务需要暂停时直接失败结束，不会停在没人能恢复的暂停状态。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_Unattended_FailsInsteadOfPausing()
    {
        var ct = TestContext.Current.CancellationToken;
        var pauseReasons = new ConcurrentQueue<string>();

        var (run, _, _) = await RunApprovingEverythingAsync(
            CreateStalledHub(),
            CallThenFinish("click", "{\"ref\":\"g1:e1\"}"),
            "Open help",
            ct,
            pauseReasons: pauseReasons,
            unattended: true);

        Assert.Equal(AgentRunStatus.Failed, run.Status);
        Assert.Empty(pauseReasons);
        Assert.Contains("unattended", run.LastError, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：空回复、没说完的回复与残缺的参数都不能当成任务完成，也不会执行或写进对话历史；请模型重答后任务照常完成。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_UnusableReplies_AreAskedAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: CreateHelpPage);
        var llm = new ScriptedLlmProvider(
        [
            new AgentLlmResponse(string.Empty, [], 10, 0, "stop"),
            new AgentLlmResponse("The order was", [], 10, 5, "length"),
            new AgentLlmResponse("Clicking", [new AgentToolCall("c1", "click", "{\"ref\":\"g1:e1\"}")], 10, 5, "tool_calls"),
            new AgentLlmResponse("Clicking", [new AgentToolCall("c2", "click", "{\"ref\":\"g2:")], 10, 5, "length"),
            new AgentLlmResponse("Done", [new AgentToolCall("c3", "finish", "{\"summary\":\"Finished\"}")], 10, 5, "tool_calls"),
        ]);

        var (run, steps, _) = await RunApprovingEverythingAsync(hub, llm, "Open help", ct);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Equal("Finished", run.FinalSummary);
        Assert.Equal(1, hub.ClickCount);
        Assert.Equal(["model_reply", "model_reply", "click", "model_reply", "finish"], steps.Select(static s => s.ToolName));
        AssertHistoryIsValid(llm.Requests[^1]);
    }

    /// <summary>
    /// 回归测试：模型一直答非所问时暂停等用户处理，而不是一路重试到步数用完。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_ThreeUnusableRepliesInARow_Pause()
    {
        var ct = TestContext.Current.CancellationToken;
        var empty = new AgentLlmResponse(string.Empty, [], 10, 0, "stop");
        var pauseReasons = new ConcurrentQueue<string>();

        var (run, _, _) = await RunApprovingEverythingAsync(
            new FakeCdpHub(page: CreateHelpPage),
            new ScriptedLlmProvider([empty, empty, empty, new AgentLlmResponse("All read.", [], 10, 5, "stop")]),
            "Read help",
            ct,
            pauseReasons: pauseReasons);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Contains("unusable replies", Assert.Single(pauseReasons), StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：对话里只保留最新一份页面快照，旧快照换成一句说明，Token 用量不会随步数成倍增长。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_KeepsOnlyLatestSnapshotInHistory()
    {
        var ct = TestContext.Current.CancellationToken;
        var llm = new ScriptedLlmProvider(
        [
            new AgentLlmResponse("Click", [new AgentToolCall("c1", "click", "{\"ref\":\"g1:e1\"}")], 10, 5, "tool_calls"),
            new AgentLlmResponse("Read", [new AgentToolCall("c2", "observe_page", "{}")], 10, 5, "tool_calls"),
            new AgentLlmResponse("Done", [new AgentToolCall("c3", "finish", "{\"summary\":\"Finished\"}")], 10, 5, "tool_calls"),
        ]);

        await RunApprovingEverythingAsync(new FakeCdpHub(page: CreateHelpPage), llm, "Open help", ct);

        var history = llm.Requests[^1];
        var snapshot = Assert.Single(history, static m => m.Content?.Contains("[snapshot=g", StringComparison.Ordinal) == true);
        Assert.Contains("[snapshot=g3", snapshot.Content, StringComparison.Ordinal);
        Assert.Equal(2, history.Count(static m => m.Content?.Contains("older page snapshot was removed", StringComparison.Ordinal) == true));
        AssertHistoryIsValid(history);
    }

    /// <summary>
    /// 回归测试：模型一次给出多个工具调用时只执行第一个，历史里也只写这一个；否则接口会因缺少结果而拒绝之后的全部请求。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_ExtraToolCalls_AreIgnoredAndReported()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: CreateHelpPage);
        var llm = new ScriptedLlmProvider(
        [
            new AgentLlmResponse(
                "Clicking twice",
                [new AgentToolCall("c1", "click", "{\"ref\":\"g1:e1\"}"), new AgentToolCall("c2", "click", "{\"ref\":\"g1:e1\"}")],
                10,
                5,
                "tool_calls"),
            new AgentLlmResponse("Done", [new AgentToolCall("c3", "finish", "{\"summary\":\"Finished\"}")], 10, 5, "tool_calls"),
        ]);

        await RunApprovingEverythingAsync(hub, llm, "Open help", ct);

        Assert.Equal(1, hub.ClickCount);
        AssertHistoryIsValid(llm.Requests[^1]);
        Assert.Contains(llm.Requests[^1], static m => m.Role == "tool" && m.Content!.Contains("other 1 were ignored", StringComparison.Ordinal));
    }

    /// <summary>
    /// 回归测试：模型思考时按暂停立即生效，不必等它答完；这次询问不占步数，恢复后从同一步继续。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_PauseWhileModelThinks_TakesEffectAtOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        RunProbe? probe = null;
        var asked = 0;
        var pauseReasons = new ConcurrentQueue<string>();
        var llm = new ScriptedLlmProvider([new AgentLlmResponse("Done", [new AgentToolCall("c1", "finish", "{\"summary\":\"Finished\"}")], 10, 5, "tool_calls")])
        {
            WhenAsked = async token =>
            {
                if (Interlocked.Increment(ref asked) == 1)
                {
                    Assert.True(probe!.Orchestrator.TryPause(probe.Event.RunId));
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
            },
        };

        var (run, steps, _) = await RunApprovingEverythingAsync(
            new FakeCdpHub(page: CreateHelpPage),
            llm,
            "Read help",
            ct,
            pauseReasons: pauseReasons,
            onEvent: p => probe ??= p);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Contains("Paused by user", Assert.Single(pauseReasons), StringComparison.Ordinal);
        Assert.Equal(1, Assert.Single(steps).StepIndex);
    }

    /// <summary>
    /// 回归测试：浏览器连接断开后已无法拦截敏感请求，此时按暂停不能重新放开网络。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_PauseAfterDisconnect_KeepsNetworkClosed()
    {
        var ct = TestContext.Current.CancellationToken;
        RunProbe? probe = null;
        bool? openBeforeDisconnect = null;
        bool? openWhilePaused = null;
        var hub = new FakeCdpHub(page: CreateHelpPage);
        var llm = new ScriptedLlmProvider([new AgentLlmResponse("Done", [new AgentToolCall("c1", "finish", "{\"summary\":\"Finished\"}")], 10, 5, "tool_calls")])
        {
            WhenAsked = async token =>
            {
                if (openBeforeDisconnect is null)
                {
                    openBeforeDisconnect = probe!.KillSwitch.IsAllowedNow();
                    hub.Disconnect();
                    probe.KillSwitch.Revoke("cdp_hub_reconnecting");
                    Assert.True(probe.Orchestrator.TryPause(probe.Event.RunId));
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
            },
        };

        await RunApprovingEverythingAsync(
            hub,
            llm,
            "Read help",
            ct,
            pauseReasons: new ConcurrentQueue<string>(),
            whenFirstHeldUp: () =>
            {
                openWhilePaused = probe!.KillSwitch.IsAllowedNow();
                return Task.CompletedTask;
            },
            onEvent: p => probe ??= p);

        Assert.True(openBeforeDisconnect);
        Assert.False(openWhilePaused);
    }

    /// <summary>
    /// 回归测试：按了暂停又马上点继续时不会停住，附带的说明会交给模型。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_ResumeBeforePauseTakesEffect_KeepsRunning()
    {
        var ct = TestContext.Current.CancellationToken;
        RunProbe? probe = null;
        var asked = 0;
        var pauseReasons = new ConcurrentQueue<string>();
        var llm = new ScriptedLlmProvider([new AgentLlmResponse("Done", [new AgentToolCall("c1", "finish", "{\"summary\":\"Finished\"}")], 10, 5, "tool_calls")])
        {
            WhenAsked = _ =>
            {
                if (Interlocked.Increment(ref asked) == 1)
                {
                    Assert.True(probe!.Orchestrator.TryPause(probe.Event.RunId));
                    Assert.True(probe.Orchestrator.TryResume(probe.Event.RunId, "Use the blue button"));
                }

                return Task.CompletedTask;
            },
        };

        var (run, _, _) = await RunApprovingEverythingAsync(
            new FakeCdpHub(page: CreateHelpPage),
            llm,
            "Read help",
            ct,
            pauseReasons: pauseReasons,
            onEvent: p => probe ??= p);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Empty(pauseReasons);
        Assert.Equal(2, llm.Requests.Count);
        Assert.Contains(llm.Requests[^1], static m => m.Role == "user" && m.Content!.Contains("Use the blue button", StringComparison.Ordinal));
    }

    /// <summary>
    /// 回归测试：拒绝动作后附带说明恢复时，说明排在工具结果之后；夹在调用与结果之间会让接口拒绝整个请求。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_GuidanceAfterRejection_FollowsToolResult()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub();
        var llm = CallThenFinish("click", "{\"ref\":\"g1:e1\"}");

        var (run, _, _) = await RunApprovingEverythingAsync(
            hub,
            llm,
            "Pay",
            ct,
            rejectApprovals: true,
            onEvent: static probe =>
            {
                if (probe.Event.Status == AgentRunStatus.Paused)
                {
                    Assert.True(probe.Orchestrator.TryResume(probe.Event.RunId, "Do not pay, just report the total"));
                }
            });

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Equal(0, hub.ClickCount);
        AssertHistoryIsValid(llm.Requests[^1]);
        Assert.Contains(llm.Requests[^1], static m => m.Role == "user" && m.Content!.Contains("just report the total", StringComparison.Ordinal));
    }

    /// <summary>
    /// 回归测试：任务暂停时不能在同一个浏览器里再开一个；新任务说明原因后结束，原任务仍可恢复并完成，网络也没有被关掉。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_SecondTaskInSameProfile_IsRefusedWhileFirstIsPaused()
    {
        var ct = TestContext.Current.CancellationToken;
        RunProbe? probe = null;
        AgentRun? second = null;
        bool? openAfterRefusal = null;
        var secondHub = new FakeCdpHub(page: CreateHelpPage);

        var (first, _, _) = await RunApprovingEverythingAsync(
            CreateStalledHub(),
            CallThenFinish("click", "{\"ref\":\"g1:e1\"}"),
            "Open help",
            ct,
            pauseReasons: new ConcurrentQueue<string>(),
            whenFirstHeldUp: async () =>
            {
                second = await probe!.Orchestrator.RunAsync(probe.Request with { Goal = "Second task" }, secondHub, null, ct);
                openAfterRefusal = probe.KillSwitch.IsAllowedNow();
            },
            onEvent: p => probe ??= p);

        Assert.Equal(AgentRunStatus.Failed, second?.Status);
        Assert.Contains("still running or paused", second?.LastError, StringComparison.Ordinal);
        Assert.Equal(0, secondHub.ObserveCount);
        Assert.True(openAfterRefusal);
        Assert.Equal(AgentRunStatus.Completed, first.Status);
    }

    /// <summary>
    /// 回归测试：点击后网页附带的广告、统计请求被挡住不算这一步失败，页面跳转被挡住才算；
    /// 被挡住的是提交数据的请求时，要告诉模型动作可能没有生效。
    /// </summary>
    /// <param name="method">请求方法。</param>
    /// <param name="mainFrame">是否为页面跳转。</param>
    /// <param name="stepSucceeds">这一步是否应算成功。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("GET", false, true)]
    [InlineData("GET", true, false)]
    [InlineData("POST", false, true)]
    [InlineData("POST", true, false)]
    public async Task AgentOrchestrator_BlockedBackgroundResource_DoesNotFailStep(string method, bool mainFrame, bool stepSucceeds)
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: CreateHelpPage)
        {
            RequestOnClick = new PostNavigationCheckRequest(
                "https://shop.example",
                "https://ads.example/track",
                method,
                IsMainFrameNavigation: mainFrame,
                IsDownload: false,
                AllowedDomainSet.ParseStrict(["shop.example"])),
        };

        var (run, steps, _) = await RunApprovingEverythingAsync(hub, CallThenFinish("click", "{\"ref\":\"g1:e1\"}"), "Open help", ct);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Equal(stepSucceeds, !steps[0].ResultRedactedJson.Contains("ERROR[", StringComparison.Ordinal));
        Assert.Equal(
            stepSucceeds && method == "POST",
            steps[0].ResultRedactedJson.Contains("also tried to send data to https://ads.example", StringComparison.Ordinal));
    }

    /// <summary>
    /// 回归测试：审批界面写明批准后具体会做什么；要输入的文字可能是密码，只写长度。
    /// </summary>
    /// <param name="toolName">工具名。</param>
    /// <param name="argsJson">工具参数 JSON。</param>
    /// <param name="expected">期望的动作说明。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("type", "{\"ref\":\"g1:e1\",\"text\":\"hunter2\",\"clearFirst\":true,\"pressEnter\":true}", "Clear the field, then type 7 characters, then press Enter")]
    [InlineData("press_key", "{\"key\":\"Enter\"}", "Press Enter")]
    [InlineData("submit_form", "{\"ref\":\"g1:e1\"}", "Submit the form")]
    public async Task AgentOrchestrator_ApprovalDescribesAction(string toolName, string argsJson, string expected)
    {
        var ct = TestContext.Current.CancellationToken;

        var (_, _, approvals) = await RunApprovingEverythingAsync(new FakeCdpHub(page: CreateFormPage), CallThenFinish(toolName, argsJson), "Top up", ct);

        var approval = Assert.Single(approvals);
        Assert.Equal(expected, approval.ActionDetail);
        Assert.Equal("Amount → Pay now", approval.TargetDescription);
    }

    /// <summary>
    /// 回归测试：<c>submit_form</c> 给出按钮就点击它，给出输入框就在其中按回车；其他元素说明原因，什么都不做。
    /// </summary>
    /// <param name="refId">元素引用。</param>
    /// <param name="typed">是否应在输入框里按回车。</param>
    /// <param name="acted">是否应真正提交。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("g1:e1", true, true)]
    [InlineData("g1:e2", false, true)]
    [InlineData("g1:e3", false, false)]
    public async Task AgentOrchestrator_SubmitForm_UsesButtonOrEnter(string refId, bool typed, bool acted)
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: CreateFormPage);

        var (_, steps, _) = await RunApprovingEverythingAsync(hub, CallThenFinish("submit_form", $"{{\"ref\":\"{refId}\"}}"), "Top up", ct);

        Assert.Equal(typed ? 1 : 0, hub.TypedTexts.Count);
        Assert.Equal(acted ? 1 : 0, hub.ClickCount);
        Assert.Contains(acted ? "Submitted the form" : "submit_form needs", steps[0].ResultRedactedJson, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：<c>wait_for</c> 真正等到文字出现，等不到时也如实说明。
    /// </summary>
    /// <param name="text">等待的文字。</param>
    /// <param name="expected">期望结果包含的说明。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("order shipped", "is on the page")]
    [InlineData("refund issued", "did not appear within 1200ms")]
    public async Task AgentOrchestrator_WaitFor_WaitsUntilTextAppears(string text, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: static ep => CreateHelpPage(ep) with { TextExcerpt = ep >= 3 ? "Order shipped" : "Loading" });

        var (_, steps, _) = await RunApprovingEverythingAsync(hub, CallThenFinish("wait_for", $"{{\"text\":\"{text}\",\"timeoutMs\":1200}}"), "Track order", ct);

        Assert.Contains(expected, steps[0].ResultRedactedJson, StringComparison.Ordinal);
        Assert.True(hub.ObserveCount >= 3);
    }

    /// <summary>
    /// 回归测试：截图路径记在截图那一步上，不会串到别的步骤。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_ScreenshotPath_IsStoredOnItsStep()
    {
        var ct = TestContext.Current.CancellationToken;

        var (_, steps, _) = await RunApprovingEverythingAsync(new FakeCdpHub(page: CreateHelpPage), CallThenFinish("capture_screenshot", "{}"), "Take a picture", ct);

        Assert.False(string.IsNullOrWhiteSpace(steps[0].ScreenshotRelPath));
        Assert.Null(steps[1].ScreenshotRelPath);
    }

    /// <summary>
    /// 回归测试：用量超出预算时停止继续执行，但模型已经给出最终结果时照常算完成。
    /// </summary>
    /// <param name="toolName">模型首次回复调用的工具。</param>
    /// <param name="expected">期望终态。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("finish", AgentRunStatus.Completed)]
    [InlineData("observe_page", AgentRunStatus.Failed)]
    public async Task AgentOrchestrator_TokenBudget_DoesNotDiscardFinishedWork(string toolName, AgentRunStatus expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var llm = new ScriptedLlmProvider([new AgentLlmResponse("Done", [new AgentToolCall("c1", toolName, "{}")], AgentRunRequest.DefaultMaxTotalTokens, 1, "tool_calls")]);

        var (run, _, _) = await RunApprovingEverythingAsync(new FakeCdpHub(page: CreateHelpPage), llm, "Read help", ct);

        Assert.Equal(expected, run.Status);
    }

    /// <summary>核对对话历史符合接口要求：每个工具调用后面紧跟它的结果，且没有空的模型消息。</summary>
    /// <param name="history">对话历史。</param>
    private static void AssertHistoryIsValid(IReadOnlyList<AgentChatMessage> history)
    {
        for (var i = 0; i < history.Count; i++)
        {
            if (history[i].Role == "assistant")
            {
                var call = Assert.Single(history[i].ToolCalls ?? []);
                Assert.True(i + 1 < history.Count);
                Assert.Equal("tool", history[i + 1].Role);
                Assert.Equal(call.Id, history[i + 1].ToolCallId);
            }
            else if (history[i].Role == "tool")
            {
                Assert.Equal("assistant", history[i - 1].Role);
            }
        }
    }

    /// <summary>构造前三次读取页面都没有响应的浏览器，任务会因此暂停一次。</summary>
    /// <returns>假 CDP 会话中心。</returns>
    private static FakeCdpHub CreateStalledHub()
    {
        var hub = new FakeCdpHub(page: CreateHelpPage);
        for (var i = 0; i < 3; i++)
        {
            hub.ObserveFaults.Enqueue(new TimeoutException("The browser did not answer."));
        }

        return hub;
    }

    /// <summary>构造一个付款表单：输入框、提交按钮，以及一个不能提交表单的链接。</summary>
    /// <param name="epoch">文档代次。</param>
    /// <returns>语义快照。</returns>
    private static SemanticPageSnapshot CreateFormPage(long epoch) => CreatePage(
        epoch,
        "https://shop.example/cart",
        new SemanticSnapshotElement($"g{epoch}:e1", "f1", 0, "textbox", "input", "Amount", "text", null, null, false, false, 100, 100, 80, 30, null, false)
        {
            IsFocused = true,
            SubmitLabel = "Pay now",
        },
        new SemanticSnapshotElement($"g{epoch}:e2", "f1", 0, "button", "button", "Pay now", "submit", null, null, false, false, 100, 160, 80, 30, null, true),
        new SemanticSnapshotElement($"g{epoch}:e3", "f1", 0, "link", "a", "Terms", null, null, null, false, false, 100, 220, 80, 30, null, false));
}
