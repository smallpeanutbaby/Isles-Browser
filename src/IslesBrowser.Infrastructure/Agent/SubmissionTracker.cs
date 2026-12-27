using System.Collections.Concurrent;
using System.Diagnostics;
using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 跟踪已放行、仍在等服务器结果的提交。提交一旦发出，服务器可能已经处理；此时断网会让网页误报失败，
/// 用户或 Agent 再试一次就会重复提交，因此等审批或暂停而要断网时，先让它们收完结果。
/// </summary>
/// <param name="trafficIdleTime">读取网络已有多久没有数据往来。</param>
internal sealed class SubmissionTracker(Func<TimeSpan> trafficIdleTime)
{
    private static readonly TimeSpan MaxAnswerTime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private readonly ConcurrentDictionary<string, TaskCompletionSource> _inFlight = new(StringComparer.Ordinal);

    /// <summary>
    /// 根据请求的进展更新跟踪状态：跳转后改为跟踪新请求，收到最终回应后等内容传完再视为结束。
    /// </summary>
    /// <param name="request">网络复核请求。</param>
    public void Observe(PostNavigationCheckRequest request)
    {
        if (request.RequestId is not { } id)
        {
            return;
        }

        if (request.Stage == NetworkCheckStage.Response && _inFlight.TryGetValue(id, out var answered))
        {
            _ = CompleteWhenQuietAsync(answered);
        }
        else if (request.Stage == NetworkCheckStage.Request &&
                 request.RedirectedFromRequestId is { } origin &&
                 _inFlight.TryGetValue(origin, out var redirected))
        {
            // 先登记新编号再移除旧编号，中间不留空档。
            _inFlight[id] = redirected;
            _inFlight.TryRemove(origin, out _);
        }
    }

    /// <summary>
    /// 开始跟踪即将放行的请求；必须在放行之前调用。只跟踪会改动数据的请求和用户亲自批准的请求。
    /// </summary>
    /// <param name="request">网络复核请求。</param>
    /// <param name="approved">是否由用户亲自批准。</param>
    public void Track(PostNavigationCheckRequest request, bool approved)
    {
        if (request.Stage != NetworkCheckStage.Request ||
            request.RequestId is not { } id ||
            !(approved || request.HttpMethod.ToUpperInvariant() is "POST" or "PUT" or "DELETE" or "PATCH"))
        {
            return;
        }

        var submission = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_inFlight.TryAdd(id, submission))
        {
            _ = ForgetWhenDoneAsync(submission);
        }
    }

    /// <summary>
    /// 请求被拦下或阻断时停止跟踪：它不会自己等到结果，不能让断网一直等它。
    /// 回应阶段被拦下（如提交后返回文件）则不受影响，内容仍在传输，安静下来后自会结束。
    /// </summary>
    /// <param name="request">网络复核请求。</param>
    public void Hold(PostNavigationCheckRequest request)
    {
        if (request.Stage != NetworkCheckStage.Response &&
            request.RequestId is { } id &&
            _inFlight.TryRemove(id, out var submission))
        {
            submission.TrySetResult();
        }
    }

    /// <summary>
    /// 等待在途提交全部收完结果，包括等待期间网页接着发出的提交；没有在途提交时返回已完成的任务。
    /// 单个提交最多等待 30 秒，但网页可能不断发出新的提交，总时长由调用方限制。
    /// </summary>
    /// <returns>全部收完结果的异步任务。</returns>
    public async Task WhenAnsweredAsync()
    {
        while (_inFlight.Values.FirstOrDefault(static s => !s.Task.IsCompleted) is { } submission)
        {
            await submission.Task.ConfigureAwait(false);
        }
    }

    /// <summary>收到回应后，等网络安静下来（内容已传完）再视为结束。</summary>
    /// <param name="submission">在途提交。</param>
    /// <returns>异步任务。</returns>
    private async Task CompleteWhenQuietAsync(TaskCompletionSource submission)
    {
        var started = Stopwatch.GetTimestamp();
        do
        {
            await Task.Delay(PollInterval).ConfigureAwait(false);
        }
        while (!submission.Task.IsCompleted &&
               (Stopwatch.GetElapsedTime(started) < QuietPeriod || trafficIdleTime() < QuietPeriod));

        submission.TrySetResult();
    }

    /// <summary>提交结束后移除登记；页面中途放弃的请求不会再有任何通知，超时后同样移除。</summary>
    /// <param name="submission">在途提交。</param>
    /// <returns>异步任务。</returns>
    private async Task ForgetWhenDoneAsync(TaskCompletionSource submission)
    {
        try
        {
            await submission.Task.WaitAsync(MaxAnswerTime).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            submission.TrySetResult();
        }

        foreach (var entry in _inFlight)
        {
            if (ReferenceEquals(entry.Value, submission))
            {
                _inFlight.TryRemove(entry);
            }
        }
    }
}
