using System.Collections.Concurrent;
using IslesBrowser.Core.Automation;
using IslesBrowser.Infrastructure.Logging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 轻量级本机自动化定时任务后台轮询调度器（基于 <see cref="PeriodicTimer"/>，零外部调度依赖）。
/// 统一托管后台定时轮询与手动“立即运行/一键重跑”任务：提供跨路径共享的按任务 ID 单飞去重、
/// 串行化启停状态机（停机未彻底结束前禁止 <see cref="Start"/> 启动新循环）、停机全量取消与限时等待，
/// 以及仓储瞬时异常告警恢复（循环不因单次瞬时读库失败而永久死亡）。
/// </summary>
public sealed class AutomationScheduleBackgroundRunner : IAutomationScheduleBackgroundRunner
{
    private readonly IAutomationScheduleRepository _schedules;
    private readonly IAutomationTaskRunner _runner;
    private readonly TimeSpan _pollInterval;
    private readonly ILogger<AutomationScheduleBackgroundRunner> _logger;
    private readonly ConcurrentDictionary<Guid, byte> _inFlightScheduleIds = new();
    private readonly ConcurrentDictionary<long, Task> _trackedRuns = new();
    private readonly object _gate = new();
    private long _nextRunSeq;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private CancellationTokenSource _runCts = new();
    private Task? _activeStopTask;
    private bool _stopping;
    private bool _disposed;

    /// <summary>
    /// 初始化本机定时任务后台调度器。
    /// </summary>
    /// <param name="schedules">定时任务仓储。</param>
    /// <param name="runner">自动化脚本执行器。</param>
    /// <param name="pollInterval">轮询检查周期（默认 30 秒）。</param>
    /// <param name="logger">可选日志记录器。</param>
    public AutomationScheduleBackgroundRunner(
        IAutomationScheduleRepository schedules,
        IAutomationTaskRunner runner,
        TimeSpan? pollInterval = null,
        ILogger<AutomationScheduleBackgroundRunner>? logger = null)
    {
        _schedules = schedules ?? throw new ArgumentNullException(nameof(schedules));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        var interval = pollInterval ?? TimeSpan.FromSeconds(30);
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollInterval), interval, "Poll interval must be positive.");
        }

        _pollInterval = interval;
        _logger = logger ?? NullLogger<AutomationScheduleBackgroundRunner>.Instance;
    }

    /// <inheritdoc />
    public event EventHandler? ScheduleExecuted;

    /// <inheritdoc />
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return !_disposed && !_stopping && _loopTask is { IsCompleted: false };
            }
        }
    }

    /// <summary>
    /// 判断指定定时任务在给定 UTC 时刻是否已到达下一次触发窗口。
    /// </summary>
    /// <param name="schedule">定时任务定义。</param>
    /// <param name="utcNow">当前 UTC 时间。</param>
    /// <returns>到期需要触发返回 <see langword="true"/>。</returns>
    public static bool IsScheduleDue(AutomationSchedule schedule, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        if (!schedule.Enabled)
        {
            return false;
        }

        var baseline = schedule.LastRunAtUtc ?? schedule.CreatedAt;
        var interval = TimeSpan.FromMinutes(Math.Clamp(schedule.IntervalMinutes, AutomationScheduleDraft.MinIntervalMinutes, AutomationScheduleDraft.MaxIntervalMinutes));
        return utcNow - baseline >= interval;
    }

    /// <inheritdoc />
    public void Start()
    {
        lock (_gate)
        {
            // 停机尚未彻底退出（_stopping）或已释放时严格禁止启动新循环，防止与 StopAsync 交错产生双循环或停机后残留循环。
            if (_disposed || _stopping || _loopTask is { IsCompleted: false })
            {
                return;
            }

            _loopCts?.Dispose();
            var cts = new CancellationTokenSource();
            _loopCts = cts;
            _loopTask = Task.Run(() => RunLoopAsync(cts.Token));
        }
    }

    /// <inheritdoc />
    public Task<(bool Succeeded, int ExitCode, string Summary)> RunScheduleNowAsync(
        AutomationSchedule schedule,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        return ExecuteTrackedScheduleAsync(schedule, rejectIfAlreadyRunning: true, cancellationToken);
    }

    /// <inheritdoc />
    public Task<(bool Succeeded, int ExitCode, string Summary)> RunScriptForProfileAsync(
        string scriptPath,
        Guid profileId,
        bool headless = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptPath);
        if (profileId == Guid.Empty)
        {
            throw new ArgumentException("Profile ID cannot be empty.", nameof(profileId));
        }

        CancellationToken runToken;
        long runKey;
        var tcs = new TaskCompletionSource<(bool Succeeded, int ExitCode, string Summary)>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stopping)
            {
                throw new OperationCanceledException("Automation runner is shutting down.");
            }

            runToken = _runCts.Token;
            runKey = Interlocked.Increment(ref _nextRunSeq);
            _trackedRuns[runKey] = tcs.Task;
        }

        _ = RunTrackedScriptCoreAsync(runKey, tcs, scriptPath, profileId, headless, runToken, cancellationToken);
        return tcs.Task;
    }

    /// <summary>
    /// 执行单轮到期检查并按顺序触发到期任务（与手动触发共享按 ID 单飞闸门与停机追踪集合）。
    /// </summary>
    /// <param name="utcNow">当前 UTC 时间。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>本轮实际触发执行的任务数量。</returns>
    public async Task<int> ExecuteDueSchedulesOnceAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default)
    {
        var all = await _schedules.ListAsync(cancellationToken).ConfigureAwait(false);
        var executed = 0;

        foreach (var schedule in all)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsScheduleDue(schedule, utcNow))
            {
                continue;
            }

            try
            {
                var (ran, _) = await TryExecuteTrackedScheduleInternalAsync(schedule, cancellationToken).ConfigureAwait(false);
                if (ran)
                {
                    executed++;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                InfrastructureLog.AutomationScheduleRunFailed(_logger, ex, schedule.Id);
            }
        }

        return executed;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task stopTask;
        TaskCompletionSource? publishedTcs = null;

        lock (_gate)
        {
            if (_activeStopTask is { IsCompleted: false } existingStop)
            {
                stopTask = existingStop;
            }
            else if (_loopTask is null && _trackedRuns.IsEmpty)
            {
                return Task.CompletedTask;
            }
            else
            {
                _stopping = true;
                publishedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _activeStopTask = publishedTcs.Task;
                stopTask = publishedTcs.Task;
            }
        }

        if (publishedTcs is not null)
        {
            _ = ExecuteStopCoreAsync(publishedTcs);
        }

        return cancellationToken.CanBeCanceled
            ? stopTask.WaitAsync(cancellationToken)
            : stopTask;
    }

    /// <summary>
    /// 取消后台调度与全部在途自动化任务并释放资源。
    /// </summary>
    public void Dispose()
    {
        Task? stopTask = null;
        TaskCompletionSource? publishedTcs = null;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stopping = true;
            if (_activeStopTask is { IsCompleted: false } existingStop)
            {
                stopTask = existingStop;
            }
            else
            {
                publishedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _activeStopTask = publishedTcs.Task;
                stopTask = publishedTcs.Task;
            }
        }

        if (publishedTcs is not null)
        {
            _ = ExecuteStopCoreAsync(publishedTcs);
        }

        if (stopTask is not null)
        {
            try
            {
                stopTask.Wait(TimeSpan.FromSeconds(1));
            }
            catch (AggregateException)
            {
            }
        }
    }

    /// <summary>
    /// 后台定时轮询循环主方法（捕获仓储等瞬时可恢复异常并记录告警后继续在下一周期重试）。
    /// </summary>
    /// <param name="ct">循环取消令牌。</param>
    /// <returns>循环结束任务。</returns>
    private async Task RunLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_pollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await ExecuteDueSchedulesOnceAsync(DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    InfrastructureLog.AutomationSchedulerPollFailed(_logger, ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// 在锁外执行完整停机：先取消循环与全部在途任务、等待全部退出后才在锁内清空引用与放行状态。
    /// </summary>
    /// <param name="tcs">本次停机共享完成源。</param>
    /// <returns>异步停机任务。</returns>
    private async Task ExecuteStopCoreAsync(TaskCompletionSource tcs)
    {
        CancellationTokenSource? loopCts;
        Task? loopTask;
        CancellationTokenSource runCts;
        Task[] trackedSnapshot;

        lock (_gate)
        {
            loopCts = _loopCts;
            loopTask = _loopTask;
            runCts = _runCts;
            trackedSnapshot = _trackedRuns.Values.ToArray();
        }

        try
        {
            if (loopCts is not null)
            {
                try
                {
                    loopCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            try
            {
                runCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            if (loopTask is not null)
            {
                try
                {
                    await loopTask.ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }

            // 再次检查循环退出前后可能刚登记的残留任务并全部等待收尾。
            var allTracked = trackedSnapshot.Concat(_trackedRuns.Values).Distinct().ToArray();
            if (allTracked.Length > 0)
            {
                try
                {
                    await Task.WhenAll(allTracked).ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_loopTask, loopTask))
                {
                    _loopTask = null;
                }

                if (ReferenceEquals(_loopCts, loopCts))
                {
                    _loopCts = null;
                }

                if (ReferenceEquals(_activeStopTask, tcs.Task))
                {
                    _activeStopTask = null;
                }

                if (!_disposed)
                {
                    _runCts = new CancellationTokenSource();
                    _stopping = false;
                }
            }

            loopCts?.Dispose();
            runCts.Dispose();
            tcs.TrySetResult();
        }
    }

    /// <summary>
    /// 在共享按 ID 单飞闸门与停机追踪集合中执行单条定时任务。
    /// </summary>
    /// <param name="schedule">定时任务记录。</param>
    /// <param name="rejectIfAlreadyRunning">若同 ID 任务正在运行，是否直接返回忙错误。</param>
    /// <param name="cancellationToken">调用方取消令牌。</param>
    /// <returns>任务执行结果。</returns>
    private async Task<(bool Succeeded, int ExitCode, string Summary)> ExecuteTrackedScheduleAsync(
        AutomationSchedule schedule,
        bool rejectIfAlreadyRunning,
        CancellationToken cancellationToken)
    {
        var (ran, result) = await TryExecuteTrackedScheduleInternalAsync(schedule, cancellationToken).ConfigureAwait(false);
        if (!ran && rejectIfAlreadyRunning)
        {
            return (false, 1, $"Schedule '{schedule.Name}' is already running.");
        }

        return result;
    }

    /// <summary>
    /// 原子登记单飞锁与在途追踪表并执行指定定时任务；若同 ID 已在途则返回 <c>(false, default)</c>。
    /// </summary>
    /// <param name="schedule">定时任务记录。</param>
    /// <param name="callerToken">调用方取消令牌。</param>
    /// <returns>是否实际发起执行及对应结果。</returns>
    private Task<(bool Ran, (bool Succeeded, int ExitCode, string Summary) Result)> TryExecuteTrackedScheduleInternalAsync(
        AutomationSchedule schedule,
        CancellationToken callerToken)
    {
        CancellationToken runToken;
        long runKey;
        var tcs = new TaskCompletionSource<(bool Ran, (bool Succeeded, int ExitCode, string Summary) Result)>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stopping)
            {
                throw new OperationCanceledException("Automation runner is shutting down.");
            }

            if (!_inFlightScheduleIds.TryAdd(schedule.Id, 0))
            {
                return Task.FromResult((false, (false, 1, $"Schedule '{schedule.Name}' is already running.")));
            }

            runToken = _runCts.Token;
            runKey = Interlocked.Increment(ref _nextRunSeq);
            _trackedRuns[runKey] = tcs.Task;
        }

        _ = RunTrackedScheduleCoreAsync(runKey, tcs, schedule, runToken, callerToken);
        return tcs.Task;
    }

    /// <summary>执行已登记的定时任务并在完成时释放单飞锁、移除追踪并广播事件。</summary>
    /// <param name="runKey">追踪表键。</param>
    /// <param name="tcs">结果完成源。</param>
    /// <param name="schedule">目标任务。</param>
    /// <param name="shutdownToken">调度器停机取消令牌。</param>
    /// <param name="callerToken">调用方取消令牌。</param>
    /// <returns>后台包装任务。</returns>
    private async Task RunTrackedScheduleCoreAsync(
        long runKey,
        TaskCompletionSource<(bool Ran, (bool Succeeded, int ExitCode, string Summary) Result)> tcs,
        AutomationSchedule schedule,
        CancellationToken shutdownToken,
        CancellationToken callerToken)
    {
        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken, callerToken);
            var res = await _runner.RunScheduleAsync(schedule, linkedCts.Token).ConfigureAwait(false);
            ScheduleExecuted?.Invoke(this, EventArgs.Empty);
            tcs.TrySetResult((true, res));
        }
        catch (OperationCanceledException)
        {
            tcs.TrySetCanceled(callerToken.IsCancellationRequested ? callerToken : CancellationToken.None);
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
        finally
        {
            _inFlightScheduleIds.TryRemove(schedule.Id, out _);
            _trackedRuns.TryRemove(runKey, out _);
        }
    }

    /// <summary>执行已登记的手动单脚本任务并在完成时移除追踪。</summary>
    /// <param name="runKey">追踪表键。</param>
    /// <param name="tcs">结果完成源。</param>
    /// <param name="scriptPath">脚本绝对路径。</param>
    /// <param name="profileId">目标环境标识。</param>
    /// <param name="headless">是否无头运行。</param>
    /// <param name="shutdownToken">调度器停机取消令牌。</param>
    /// <param name="callerToken">调用方取消令牌。</param>
    /// <returns>后台包装任务。</returns>
    private async Task RunTrackedScriptCoreAsync(
        long runKey,
        TaskCompletionSource<(bool Succeeded, int ExitCode, string Summary)> tcs,
        string scriptPath,
        Guid profileId,
        bool headless,
        CancellationToken shutdownToken,
        CancellationToken callerToken)
    {
        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken, callerToken);
            var res = await _runner.RunScriptForProfileAsync(scriptPath, profileId, headless, linkedCts.Token).ConfigureAwait(false);
            tcs.TrySetResult(res);
        }
        catch (OperationCanceledException)
        {
            tcs.TrySetCanceled(callerToken.IsCancellationRequested ? callerToken : CancellationToken.None);
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
        finally
        {
            _trackedRuns.TryRemove(runKey, out _);
        }
    }
}
