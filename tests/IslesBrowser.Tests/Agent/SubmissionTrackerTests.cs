using IslesBrowser.Core.Agent;
using IslesBrowser.Infrastructure.Agent;
using Xunit;

namespace IslesBrowser.Tests.Agent;

/// <summary>
/// 验证断网前要等哪些提交收完结果，以及何时算收完。
/// </summary>
public sealed class SubmissionTrackerTests
{
    /// <summary>
    /// 收到回应后内容仍在传输时继续等待，网络安静下来才算收完。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Submission_IsAwaitedUntilItsAnswerHasFullyArrived()
    {
        var ct = TestContext.Current.CancellationToken;
        var idleTime = TimeSpan.Zero;
        var tracker = new SubmissionTracker(() => idleTime);
        Assert.True(tracker.WhenAnsweredAsync().IsCompleted);

        tracker.Track(Create("a", "POST"), approved: false);
        var answered = tracker.WhenAnsweredAsync();
        tracker.Observe(Create("a", "POST") with { Stage = NetworkCheckStage.Response });
        await Task.Delay(800, ct);
        Assert.False(answered.IsCompleted);

        idleTime = TimeSpan.FromMinutes(1);
        await answered.WaitAsync(TimeSpan.FromSeconds(5), ct);
    }

    /// <summary>
    /// 提交后跳转时继续等到跳转后的页面返回；跳转目标被拦下等审批时则不再等它，否则断网会一直等不到。
    /// </summary>
    /// <param name="targetHeld">跳转目标是否被拦下。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Redirect_IsFollowed_UnlessItsTargetIsHeld(bool targetHeld)
    {
        var ct = TestContext.Current.CancellationToken;
        var tracker = new SubmissionTracker(static () => TimeSpan.MaxValue);
        var target = Create("b", "GET") with { RedirectedFromRequestId = "a" };
        tracker.Track(Create("a", "POST"), approved: true);
        tracker.Observe(Create("a", "POST") with { Stage = NetworkCheckStage.Redirect });
        tracker.Observe(target);
        var answered = tracker.WhenAnsweredAsync();
        Assert.False(answered.IsCompleted);

        if (targetHeld)
        {
            tracker.Hold(target);
        }
        else
        {
            tracker.Observe(target with { Stage = NetworkCheckStage.Response });
        }

        await answered.WaitAsync(TimeSpan.FromSeconds(5), ct);
    }

    /// <summary>
    /// 网页收到第一个结果后接着发出的提交也要等，否则断网会把它切断。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SubmissionSentWhileWaiting_IsAwaitedToo()
    {
        var ct = TestContext.Current.CancellationToken;
        var tracker = new SubmissionTracker(static () => TimeSpan.MaxValue);
        tracker.Track(Create("a", "POST"), approved: false);
        var answered = tracker.WhenAnsweredAsync();

        tracker.Observe(Create("a", "POST") with { Stage = NetworkCheckStage.Response });
        tracker.Track(Create("b", "POST"), approved: false);
        await Task.Delay(1000, ct);
        Assert.False(answered.IsCompleted);

        tracker.Observe(Create("b", "POST") with { Stage = NetworkCheckStage.Response });
        await answered.WaitAsync(TimeSpan.FromSeconds(5), ct);
    }

    /// <summary>
    /// 只等会改动数据的请求与用户亲自批准的请求，普通读取不会推迟断网。
    /// </summary>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="approved">是否由用户批准。</param>
    /// <param name="tracked">是否应等待。</param>
    [Theory]
    [InlineData("post", false, true)]
    [InlineData("DELETE", false, true)]
    [InlineData("GET", true, true)]
    [InlineData("GET", false, false)]
    [InlineData("OPTIONS", false, false)]
    public void OnlySubmissionsAndApprovedRequests_AreAwaited(string method, bool approved, bool tracked)
    {
        var tracker = new SubmissionTracker(static () => TimeSpan.MaxValue);

        tracker.Track(Create("a", method), approved);

        Assert.Equal(!tracked, tracker.WhenAnsweredAsync().IsCompleted);
    }

    /// <summary>构造尚未发出的请求。</summary>
    /// <param name="id">请求编号。</param>
    /// <param name="method">HTTP 方法。</param>
    /// <returns>网络复核请求。</returns>
    private static PostNavigationCheckRequest Create(string id, string method) => new(
        "https://shop.example",
        "https://shop.example/api/items",
        method,
        IsMainFrameNavigation: false,
        IsDownload: false,
        AllowedDomainSet.AllowAnyPublicDomain)
    {
        RequestId = id,
    };
}
