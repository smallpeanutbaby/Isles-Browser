using System.Collections.Concurrent;
using System.Diagnostics;
using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// Phase 4 受限多环境并行 Agent 协调器（严格 <c>depth = 1</c>：Coordinator → N 个独立 Per-Profile Worker）：
/// <list type="bullet">
/// <item><description>每个目标环境去重并由独占 Worker 驱动（Per-Profile 并发恒为 1，独立步数/Token 预算与独立失败边界）。</description></item>
/// <item><description>并发池默认 2、硬顶 4；监测到 HTTP 429、SQLite 锁忙或代理竞争时动态将有效并发度降级至 1。</description></item>
/// <item><description>汇总全部活跃 Worker 的待审批项至统一队列，由 Coordinator 统一下发按代次校验的批准/拒绝决策。</description></item>
/// <item><description>严禁 Worker 递归派发子 Worker，且所有 Worker 均经既有 Tier 0–2 白名单工具运行时执行。</description></item>
/// </list>
/// </summary>
public sealed class MultiProfileCoordinator : IMultiProfileCoordinator
{
    private const int HardMaxConcurrency = 4;

    private readonly IAgentOrchestrator _workerOrchestrator;
    private readonly IAgentRepository _repository;
    private readonly ConcurrentDictionary<Guid, AgentPendingApproval> _unifiedApprovals = new();

    /// <summary>初始化多环境并行 Agent 协调器。</summary>
    /// <param name="workerOrchestrator">单环境 Worker 编排器实例。</param>
    /// <param name="repository">SQLite v5 Agent 持久化仓储。</param>
    public MultiProfileCoordinator(IAgentOrchestrator workerOrchestrator, IAgentRepository repository)
    {
        _workerOrchestrator = workerOrchestrator ?? throw new ArgumentNullException(nameof(workerOrchestrator));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    /// <inheritdoc />
    public IReadOnlyList<AgentPendingApproval> GetUnifiedPendingApprovals() =>
        _unifiedApprovals.Values.OrderBy(static a => a.CreatedAtUtc).ToList();

    /// <inheritdoc />
    public bool TryApproveWorker(Guid childRunId, long approvalGeneration)
    {
        if (!_unifiedApprovals.TryGetValue(childRunId, out var pending) ||
            pending.ApprovalGeneration != approvalGeneration)
        {
            return false;
        }

        var ok = _workerOrchestrator.TryApprove(childRunId, approvalGeneration);
        if (ok)
        {
            _unifiedApprovals.TryRemove(new KeyValuePair<Guid, AgentPendingApproval>(childRunId, pending));
        }

        return ok;
    }

    /// <inheritdoc />
    public bool TryRejectWorker(Guid childRunId, long approvalGeneration, string? guidance = null)
    {
        if (!_unifiedApprovals.TryGetValue(childRunId, out var pending) ||
            pending.ApprovalGeneration != approvalGeneration)
        {
            return false;
        }

        var ok = _workerOrchestrator.TryRejectAndPause(childRunId, approvalGeneration, guidance);
        if (ok)
        {
            _unifiedApprovals.TryRemove(new KeyValuePair<Guid, AgentPendingApproval>(childRunId, pending));
        }

        return ok;
    }

    /// <inheritdoc />
    public async Task<MultiProfileBatchReport> RunBatchAsync(
        MultiProfileBatchRequest request,
        Func<Guid, Guid, CancellationToken, Task<(AgentRunRequest RunRequest, ICdpSessionHub Hub, IAsyncDisposable? SessionScope)>> workerSessionOpener,
        Action<AgentUiEvent>? onWorkerEvent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(workerSessionOpener);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Goal);

        // 严格去重目标环境，确保单环境并发度恒等于 1。
        var uniqueProfiles = new List<Guid>();
        var seen = new HashSet<Guid>();
        foreach (var pid in request.ProfileIds)
        {
            if (pid != Guid.Empty && seen.Add(pid))
            {
                uniqueProfiles.Add(pid);
            }
        }

        if (uniqueProfiles.Count == 0)
        {
            throw new ArgumentException("At least one non-empty ProfileId is required.", nameof(request));
        }

        var requestedConcurrency = Math.Clamp(request.MaxConcurrency, 1, HardMaxConcurrency);
        var slots = new WorkerSlots(requestedConcurrency);
        var goal = request.Goal.Trim();

        var startedAt = DateTimeOffset.UtcNow;
        var coordinatorRunId = Guid.NewGuid();
        var parentRun = new AgentRun(
            coordinatorRunId,
            ParentRunId: null,
            ProfileId: null,
            request.Provider.Id,
            request.SkillId,
            AgentRunSecretScrubber.RedactGoal(goal),
            AgentRunStatus.Running,
            request.OwnerId,
            CurrentStep: 0,
            MaxSteps: request.MaxStepsPerProfile * uniqueProfiles.Count,
            InputTokens: 0,
            OutputTokens: 0,
            FinalSummary: null,
            LastError: null,
            startedAt,
            FinishedAtUtc: null);
        await _repository.CreateRunAsync(parentRun, cancellationToken).ConfigureAwait(false);

        // 批量任务被取消时，已完成的结果照样要返回并写入历史，因此每个环境都把取消记成自己的结果，而不是向外抛。
        var results = await Task.WhenAll(uniqueProfiles.Select(async profileId =>
        {
            if (!await slots.EnterAsync(cancellationToken).ConfigureAwait(false))
            {
                return (Outcome: CancelledOutcome(profileId, Guid.Empty, durationMs: 0), InputTokens: 0, OutputTokens: 0);
            }

            try
            {
                return await ExecuteSingleWorkerAsync(
                    coordinatorRunId,
                    profileId,
                    request,
                    workerSessionOpener,
                    onWorkerEvent,
                    slots.ReduceToOne,
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                slots.Leave();
            }
        })).ConfigureAwait(false);

        var finishedAt = DateTimeOffset.UtcNow;
        var outcomes = results.Select(static r => r.Outcome).ToArray();
        var succeeded = outcomes.Count(static o => o.Status == AgentRunStatus.Completed);
        var summary = $"{succeeded}/{outcomes.Length} profiles succeeded.";
        var status = succeeded == outcomes.Length
            ? AgentRunStatus.Completed
            : cancellationToken.IsCancellationRequested ? AgentRunStatus.Cancelled : AgentRunStatus.Failed;

        await _repository.UpdateRunAsync(
            parentRun with
            {
                Status = status,
                CurrentStep = outcomes.Sum(static o => o.StepsExecuted),
                InputTokens = results.Sum(static r => r.InputTokens),
                OutputTokens = results.Sum(static r => r.OutputTokens),
                FinalSummary = summary,
                LastError = status switch
                {
                    AgentRunStatus.Completed => null,
                    AgentRunStatus.Cancelled => "The batch was cancelled before every profile finished.",
                    _ => $"{outcomes.Length - succeeded} of {outcomes.Length} profiles did not finish; see each profile's own run for the reason.",
                },
                FinishedAtUtc = finishedAt,
            },
            CancellationToken.None).ConfigureAwait(false);

        return new MultiProfileBatchReport(
            coordinatorRunId,
            parentRun.Goal,
            Depth: 1,
            RequestedConcurrency: requestedConcurrency,
            FinalEffectiveConcurrency: slots.Limit,
            DegradedDueToBackpressure: slots.WasReduced,
            StartedAtUtc: startedAt,
            FinishedAtUtc: finishedAt,
            Workers: outcomes);
    }

    /// <summary>在完全隔离的失败与预算边界内执行单个 Per-Profile Worker 子任务。</summary>
    /// <param name="coordinatorRunId">父 Coordinator 任务 ID。</param>
    /// <param name="profileId">目标环境 ID。</param>
    /// <param name="batchRequest">批量任务配置。</param>
    /// <param name="workerSessionOpener">环境会话与 CDP Hub 打开器。</param>
    /// <param name="onWorkerEvent">可选统一事件回调。</param>
    /// <param name="signalBackpressure">触发动态并发降级回调。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>该环境的独立执行摘要与输入、输出 Token 数。</returns>
    private async Task<(MultiProfileWorkerOutcome Outcome, int InputTokens, int OutputTokens)> ExecuteSingleWorkerAsync(
        Guid coordinatorRunId,
        Guid profileId,
        MultiProfileBatchRequest batchRequest,
        Func<Guid, Guid, CancellationToken, Task<(AgentRunRequest RunRequest, ICdpSessionHub Hub, IAsyncDisposable? SessionScope)>> workerSessionOpener,
        Action<AgentUiEvent>? onWorkerEvent,
        Action signalBackpressure,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        Guid childRunId = Guid.Empty;
        IAsyncDisposable? sessionScope = null;
        try
        {
            var (rawReq, hub, scope) = await workerSessionOpener(coordinatorRunId, profileId, cancellationToken).ConfigureAwait(false);
            sessionScope = scope;

            // 强制锁定单 Worker 预算、归属父任务（depth=1）与允许域名策略，防止越权覆盖。
            var enforcedReq = rawReq with
            {
                ProfileId = profileId,
                ParentRunId = coordinatorRunId,
                Provider = batchRequest.Provider,
                Goal = batchRequest.Goal.Trim(),
                AllowedDomains = batchRequest.AllowedDomains,
                MaxSteps = batchRequest.MaxStepsPerProfile,
                MaxTotalTokens = batchRequest.MaxTokensPerProfile,
                SkillId = batchRequest.SkillId,
                OwnerId = batchRequest.OwnerId,
            };

            var childRun = await _workerOrchestrator.RunAsync(
                enforcedReq,
                hub,
                evt =>
                {
                    if (childRunId == Guid.Empty && evt.RunId != Guid.Empty)
                    {
                        childRunId = evt.RunId;
                    }

                    if (evt.PendingApproval is not null)
                    {
                        _unifiedApprovals[evt.PendingApproval.RunId] = evt.PendingApproval;
                    }
                    else if (evt.Kind is "status" or "completed" or "error" && _workerOrchestrator.GetPendingApproval(evt.RunId) is null)
                    {
                        _unifiedApprovals.TryRemove(evt.RunId, out _);
                    }

                    onWorkerEvent?.Invoke(evt);
                },
                cancellationToken).ConfigureAwait(false);

            childRunId = childRun.Id;
            _unifiedApprovals.TryRemove(childRun.Id, out _);

            if (IsBackpressureMessage(childRun.LastError))
            {
                signalBackpressure();
            }

            var outcome = new MultiProfileWorkerOutcome(
                profileId,
                childRun.Id,
                childRun.Status,
                childRun.CurrentStep,
                childRun.InputTokens + childRun.OutputTokens,
                childRun.FinalSummary,
                childRun.LastError,
                sw.ElapsedMilliseconds);
            return (outcome, childRun.InputTokens, childRun.OutputTokens);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (childRunId != Guid.Empty)
            {
                _unifiedApprovals.TryRemove(childRunId, out _);
            }

            return (CancelledOutcome(profileId, childRunId, sw.ElapsedMilliseconds), 0, 0);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (childRunId != Guid.Empty)
            {
                _unifiedApprovals.TryRemove(childRunId, out _);
            }

            if (IsBackpressureMessage(ex.Message))
            {
                signalBackpressure();
            }

            var outcome = new MultiProfileWorkerOutcome(
                profileId,
                childRunId,
                AgentRunStatus.Failed,
                0,
                0,
                null,
                AgentObservationSanitizer.RedactSecrets(ex.Message),
                sw.ElapsedMilliseconds);
            return (outcome, 0, 0);
        }
        finally
        {
            if (sessionScope is not null)
            {
                try
                {
                    await sessionScope.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                }
            }
        }
    }

    /// <summary>生成被取消环境的结果。</summary>
    /// <param name="profileId">目标环境 ID。</param>
    /// <param name="childRunId">子任务 ID；还没开始时为空标识。</param>
    /// <param name="durationMs">已用毫秒数。</param>
    /// <returns>状态为已取消的结果。</returns>
    private static MultiProfileWorkerOutcome CancelledOutcome(Guid profileId, Guid childRunId, long durationMs) =>
        new(profileId, childRunId, AgentRunStatus.Cancelled, 0, 0, null, "The batch was cancelled before this profile finished.", durationMs);

    /// <summary>识别触发动态并发池降级的背压错误信号（HTTP 429、SQLite BUSY/LOCKED、代理拥塞）。</summary>
    /// <param name="message">错误文本。</param>
    /// <returns>命中背压信号返回 <see langword="true"/>。</returns>
    private static bool IsBackpressureMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        return message.Contains("429", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("database is locked", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("sqlite_busy", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("proxy", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 可以中途收紧的并发名额：遇到限流后一次只运行一个环境，已在运行的不受影响。
    /// </summary>
    /// <param name="limit">初始并发上限。</param>
    private sealed class WorkerSlots(int limit)
    {
        private readonly Lock _gate = new();
        private readonly Queue<TaskCompletionSource> _waiting = new();
        private int _limit = limit;
        private int _running;
        private bool _wasReduced;

        /// <summary>获取当前并发上限。</summary>
        public int Limit
        {
            get
            {
                lock (_gate)
                {
                    return _limit;
                }
            }
        }

        /// <summary>获取是否因限流收紧过。</summary>
        public bool WasReduced
        {
            get
            {
                lock (_gate)
                {
                    return _wasReduced;
                }
            }
        }

        /// <summary>按先后顺序等待一个名额。</summary>
        /// <param name="ct">取消令牌。</param>
        /// <returns>取得名额返回 <see langword="true"/>；等待期间被取消返回 <see langword="false"/>。</returns>
        public async Task<bool> EnterAsync(CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                return false;
            }

            var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _waiting.Enqueue(turn);
                AdmitWaiting();
            }

            using var cancelled = ct.Register(() => turn.TrySetCanceled(ct));
            try
            {
                await turn.Task.ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        /// <summary>归还名额，让下一个开始。</summary>
        public void Leave()
        {
            lock (_gate)
            {
                _running--;
                AdmitWaiting();
            }
        }

        /// <summary>从现在起一次只运行一个环境。</summary>
        public void ReduceToOne()
        {
            lock (_gate)
            {
                _limit = 1;
                _wasReduced = true;
            }
        }

        /// <summary>有空余名额时依次放行；已取消的等待者直接跳过。调用方必须持有锁。</summary>
        private void AdmitWaiting()
        {
            while (_running < _limit && _waiting.TryDequeue(out var next))
            {
                if (next.TrySetResult())
                {
                    _running++;
                }
            }
        }
    }
}
