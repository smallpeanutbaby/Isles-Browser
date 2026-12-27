using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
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
    private static readonly TimeSpan DefaultClaimLeaseDuration = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ClockDriftTolerance = TimeSpan.FromMinutes(1);

    private readonly IAutomationScheduleRepository _schedules;
    private readonly IAutomationTaskRunner _runner;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _claimLeaseDuration;
    private readonly string _schedulerOwnerId;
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
    /// <param name="ownerId">可选调度器跨进程实例标识（用于 SQLite 原子 <c>claim</c> 归属标记）。</param>
    /// <param name="claimLeaseDuration">可选跨进程任务租约有效期（默认 2 分钟，执行期间自动按 1/3 周期续租心跳）。</param>
    public AutomationScheduleBackgroundRunner(
        IAutomationScheduleRepository schedules,
        IAutomationTaskRunner runner,
        TimeSpan? pollInterval = null,
        ILogger<AutomationScheduleBackgroundRunner>? logger = null,
        string? ownerId = null,
        TimeSpan? claimLeaseDuration = null)
    {
        _schedules = schedules ?? throw new ArgumentNullException(nameof(schedules));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        var interval = pollInterval ?? TimeSpan.FromSeconds(30);
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollInterval), interval, "Poll interval must be positive.");
        }

        _pollInterval = interval;
        _claimLeaseDuration = claimLeaseDuration is { } d && d > TimeSpan.Zero ? d : DefaultClaimLeaseDuration;
        _schedulerOwnerId = string.IsNullOrWhiteSpace(ownerId)
            ? $"sched-{Environment.ProcessId}-{Guid.NewGuid():N}"
            : ownerId.Trim();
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
        var elapsed = utcNow - baseline;

        // 上次运行时间明显在将来，说明系统时间被调回过；按到期处理，否则任务会一直停到原来的时间。
        return elapsed >= interval || elapsed < -ClockDriftTolerance;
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
    public async Task<(bool Succeeded, int ExitCode, string Summary)> RunScheduleNowAsync(
        AutomationSchedule schedule,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        var (_, result) = await TryExecuteTrackedScheduleInternalAsync(schedule, requireEnabledClaim: false, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
        return result;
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
        var startedAt = Stopwatch.GetTimestamp();
        var all = await _schedules.ListAsync(cancellationToken).ConfigureAwait(false);
        var executed = 0;

        foreach (var schedule in all)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 前面的任务可能已运行了很久，按现在的时刻判断和计算租约，否则租约一到手就已过期。
            var nowUtc = utcNow + Stopwatch.GetElapsedTime(startedAt);
            if (!IsScheduleDue(schedule, nowUtc))
            {
                continue;
            }

            try
            {
                var (ran, _) = await TryExecuteTrackedScheduleInternalAsync(schedule, requireEnabledClaim: true, nowUtc, cancellationToken).ConfigureAwait(false);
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
    /// 原子登记进程内单飞锁、跨进程 SQLite <c>BEGIN IMMEDIATE</c> 租约与在途追踪表并执行指定定时任务；若同 ID 已在途或被其他进程抢占则返回 <c>(false, default)</c>。
    /// </summary>
    /// <param name="schedule">定时任务记录。</param>
    /// <param name="requireEnabledClaim">是否在抢占租约时要求任务处于启用态。</param>
    /// <param name="claimTimeUtc">抢占参考 UTC 时间。</param>
    /// <param name="callerToken">调用方取消令牌。</param>
    /// <returns>是否实际发起执行及对应结果。</returns>
    private Task<(bool Ran, (bool Succeeded, int ExitCode, string Summary) Result)> TryExecuteTrackedScheduleInternalAsync(
        AutomationSchedule schedule,
        bool requireEnabledClaim,
        DateTimeOffset claimTimeUtc,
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

        _ = RunTrackedScheduleCoreAsync(runKey, tcs, schedule, requireEnabledClaim, claimTimeUtc, runToken, callerToken);
        return tcs.Task;
    }

    /// <summary>执行已登记的定时任务（先获取跨进程 SQLite 原子租约并维持心跳续租，完成或异常时按令牌精确释放）。</summary>
    /// <param name="runKey">追踪表键。</param>
    /// <param name="tcs">结果完成源。</param>
    /// <param name="schedule">目标任务。</param>
    /// <param name="requireEnabledClaim">是否在抢占租约时要求任务启用。</param>
    /// <param name="claimTimeUtc">抢占参考 UTC 时间。</param>
    /// <param name="shutdownToken">调度器停机取消令牌。</param>
    /// <param name="callerToken">调用方取消令牌。</param>
    /// <returns>后台包装任务。</returns>
    private async Task RunTrackedScheduleCoreAsync(
        long runKey,
        TaskCompletionSource<(bool Ran, (bool Succeeded, int ExitCode, string Summary) Result)> tcs,
        AutomationSchedule schedule,
        bool requireEnabledClaim,
        DateTimeOffset claimTimeUtc,
        CancellationToken shutdownToken,
        CancellationToken callerToken)
    {
        AutomationScheduleClaim? claim = null;
        var claimState = ClaimState.Held;
        var completed = false;
        var ran = false;
        (bool Succeeded, int ExitCode, string Summary) result = default;
        Exception? failure = null;
        var cancelledByCaller = false;
        var wasCancelled = false;

        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken, callerToken);
            var claimedAt = Stopwatch.GetTimestamp();
            claim = await _schedules.TryClaimScheduleAsync(
                schedule.Id,
                _schedulerOwnerId,
                _claimLeaseDuration,
                claimTimeUtc,
                requireEnabledClaim,
                linkedCts.Token).ConfigureAwait(false);
            if (claim is null)
            {
                completed = true;
                result = (false, 1, $"Schedule '{schedule.Name}' is already claimed by another Isles Browser instance.");
                return;
            }

            // 传入的记录可能是同一轮里前面的任务开始前读到的：占住任务后重新读取，避免按旧设置执行，或把别处刚跑完的任务再跑一遍。
            var current = await _schedules.GetByIdAsync(schedule.Id, linkedCts.Token).ConfigureAwait(false);
            if (current is null)
            {
                completed = true;
                result = (false, 1, $"Schedule '{schedule.Name}' no longer exists.");
                return;
            }

            if (requireEnabledClaim && !IsScheduleDue(current, claimTimeUtc))
            {
                completed = true;
                result = (false, 1, $"Schedule '{schedule.Name}' is no longer due.");
                return;
            }

            (claimState, result) = await RunWhileClaimedAsync(current, claim, claimedAt, linkedCts.Token).ConfigureAwait(false);
            ran = true;
            completed = true;
            if (claimState == ClaimState.Held)
            {
                ScheduleExecuted?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            cancelledByCaller = callerToken.IsCancellationRequested;
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            // 已被其他实例接管的租约不归我方释放（仓储 SQL 亦再次按 claim_token 精确匹配）。
            if (claim is not null && claimState != ClaimState.TakenOver)
            {
                try
                {
                    var stillOurs = await _schedules.ReleaseClaimAsync(schedule.Id, claim.ClaimToken, CancellationToken.None).ConfigureAwait(false);
                    if (stillOurs && claimState == ClaimState.Expired)
                    {
                        // 记为失败，等到下个周期再跑，而不是下一轮检查时立即从头重来。
                        await _schedules.RecordRunResultAsync(schedule.Id, DateTimeOffset.UtcNow, false, result.Summary, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                }
            }

            _inFlightScheduleIds.TryRemove(schedule.Id, out _);
            _trackedRuns.TryRemove(runKey, out _);

            if (completed)
            {
                tcs.TrySetResult((ran, result));
            }
            else if (wasCancelled)
            {
                tcs.TrySetCanceled(cancelledByCaller ? callerToken : CancellationToken.None);
            }
            else if (failure is not null)
            {
                tcs.TrySetException(failure);
            }
        }
    }

    /// <summary>在租约有效期间执行任务并持续续租；租约失效时立即终止任务，避免两个实例同时运行同一任务。</summary>
    /// <param name="schedule">占住任务后重新读取的任务记录。</param>
    /// <param name="claim">我方持有的租约。</param>
    /// <param name="claimedAt">申请租约时的 <see cref="Stopwatch"/> 时间戳。</param>
    /// <param name="ct">停机与调用方取消令牌。</param>
    /// <returns>结束时的租约状态与任务结果。</returns>
    private async Task<(ClaimState State, (bool Succeeded, int ExitCode, string Summary) Result)> RunWhileClaimedAsync(
        AutomationSchedule schedule,
        AutomationScheduleClaim claim,
        long claimedAt,
        CancellationToken ct)
    {
        using var execCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var heartbeatCts = new CancellationTokenSource();
        var heartbeat = KeepClaimAliveAsync(claim, claimedAt, execCts, heartbeatCts.Token);
        (bool Succeeded, int ExitCode, string Summary) result = default;
        ExceptionDispatchInfo? failure = null;
        try
        {
            result = await _runner.RunScheduleAsync(schedule, execCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ExceptionDispatchInfo.Capture(ex);
        }

        await heartbeatCts.CancelAsync().ConfigureAwait(false);
        var state = await heartbeat.ConfigureAwait(false);
        if (state != ClaimState.Held)
        {
            return (state, (false, 1, $"Schedule '{schedule.Name}' claim lease was lost during execution; run aborted."));
        }

        failure?.Throw();
        return (state, result);
    }

    /// <summary>
    /// 定期续租直到任务结束。续租报错（如数据库暂时繁忙）不代表租约已丢，会一直重试到租约真正可能过期为止。
    /// </summary>
    /// <param name="claim">我方持有的租约。</param>
    /// <param name="claimedAt">申请租约时的 <see cref="Stopwatch"/> 时间戳。</param>
    /// <param name="execCts">租约失效时用于终止任务的取消源。</param>
    /// <param name="stopToken">任务结束时取消的令牌。</param>
    /// <returns>停止续租时的租约状态。</returns>
    private async Task<ClaimState> KeepClaimAliveAsync(
        AutomationScheduleClaim claim,
        long claimedAt,
        CancellationTokenSource execCts,
        CancellationToken stopToken)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Max(50, _claimLeaseDuration.TotalMilliseconds / 3.0));
        var retryDelay = interval / 4;
        var renewedAt = claimedAt;
        var delay = interval;
        while (true)
        {
            try
            {
                await Task.Delay(delay, stopToken).ConfigureAwait(false);
                var attemptAt = Stopwatch.GetTimestamp();
                var renewed = await _schedules.RenewClaimHeartbeatAsync(
                    claim.ScheduleId,
                    claim.ClaimToken,
                    _claimLeaseDuration,
                    DateTimeOffset.UtcNow,
                    stopToken).ConfigureAwait(false);
                if (!renewed)
                {
                    await execCts.CancelAsync().ConfigureAwait(false);
                    return ClaimState.TakenOver;
                }

                renewedAt = attemptAt;
                delay = interval;
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
            {
                return ClaimState.Held;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (Stopwatch.GetElapsedTime(renewedAt) + retryDelay >= _claimLeaseDuration)
                {
                    await execCts.CancelAsync().ConfigureAwait(false);
                    return ClaimState.Expired;
                }

                delay = retryDelay;
            }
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

    /// <summary>任务结束时我方租约的状态。</summary>
    private enum ClaimState
    {
        /// <summary>仍由我方持有。</summary>
        Held,

        /// <summary>已被其他实例接管。</summary>
        TakenOver,

        /// <summary>长时间无法续租，可能已经过期。</summary>
        Expired,
    }
}
