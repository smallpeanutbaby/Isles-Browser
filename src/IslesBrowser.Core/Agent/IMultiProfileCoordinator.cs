namespace IslesBrowser.Core.Agent;

/// <summary>
/// Phase 4 受限多环境并行 Agent 协调器契约（<c>Coordinator → N Per-Profile Workers</c>，严格 <c>depth = 1</c>、
/// 单环境并发 = 1、独立预算与失败隔离、统一审批队列与动态背压降级）。
/// </summary>
public interface IMultiProfileCoordinator
{
    /// <summary>获取所有活跃 Worker 当前挂起的统一审批队列快照。</summary>
    /// <returns>待审批列表。</returns>
    IReadOnlyList<AgentPendingApproval> GetUnifiedPendingApprovals();

    /// <summary>在 Coordinator 统一审批队列中批准指定子任务的当前代次动作。</summary>
    /// <param name="childRunId">子任务 ID。</param>
    /// <param name="approvalGeneration">精确匹配的审批代次。</param>
    /// <returns>生效返回 <see langword="true"/>。</returns>
    bool TryApproveWorker(Guid childRunId, long approvalGeneration);

    /// <summary>在 Coordinator 统一审批队列中拒绝指定子任务的当前代次动作并暂停该 Worker。</summary>
    /// <param name="childRunId">子任务 ID。</param>
    /// <param name="approvalGeneration">精确匹配的审批代次。</param>
    /// <param name="guidance">可选修正指令。</param>
    /// <returns>生效返回 <see langword="true"/>。</returns>
    bool TryRejectWorker(Guid childRunId, long approvalGeneration, string? guidance = null);

    /// <summary>
    /// 按有界并发池（默认 2、硬顶 4，遇背压自动降级）并行驱动多个隔离环境执行相同自然语言目标，
    /// 并返回完整结构化汇总报告。
    /// </summary>
    /// <param name="request">批量执行请求。</param>
    /// <param name="workerSessionOpener">为单个隔离环境开启/提供受控会话上下文与 <see cref="ICdpSessionHub"/> 的异步委托。</param>
    /// <param name="onWorkerEvent">可选统一事件流回调。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>多环境结构化汇总报告。</returns>
    Task<MultiProfileBatchReport> RunBatchAsync(
        MultiProfileBatchRequest request,
        Func<Guid, Guid, CancellationToken, Task<(AgentRunRequest RunRequest, ICdpSessionHub Hub, IAsyncDisposable? SessionScope)>> workerSessionOpener,
        Action<AgentUiEvent>? onWorkerEvent = null,
        CancellationToken cancellationToken = default);
}
