namespace IslesBrowser.Core.Agent;

/// <summary>
/// 单环境内置 Agent 编排引擎契约：驱动 Observe → Think → Guard → Act → Checkpoint 状态机，
/// 支持高危审批暂停/批准/拒绝、用户手动接管浏览器后 CAS 重获租约续跑与实时流式事件推送。
/// </summary>
public interface IAgentOrchestrator
{
    /// <summary>
    /// 启动并运行一条单环境 Agent 任务直至终态（<c>Completed</c> / <c>Failed</c> / <c>Cancelled</c>）。
    /// </summary>
    /// <param name="request">任务启动参数。</param>
    /// <param name="hub">目标环境已连接的长连接 <see cref="ICdpSessionHub"/>。</param>
    /// <param name="onEvent">可选实时流式事件回调。</param>
    /// <param name="cancellationToken">外部取消令牌。</param>
    /// <returns>任务结束时的最终 <see cref="AgentRun"/> 持久化快照。</returns>
    Task<AgentRun> RunAsync(
        AgentRunRequest request,
        ICdpSessionHub hub,
        Action<AgentUiEvent>? onEvent = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 批准处于 <see cref="AgentRunStatus.WaitingApproval"/> 状态的当前待审步骤（须提供精确匹配的 <paramref name="approvalGeneration"/> 防陈旧回调误批）。
    /// </summary>
    /// <param name="runId">任务标识。</param>
    /// <param name="approvalGeneration">弹窗展示的审批代次。</param>
    /// <returns>批准生效返回 <see langword="true"/>，代次过期或任务不在审批态返回 <see langword="false"/>。</returns>
    bool TryApprove(Guid runId, long approvalGeneration);

    /// <summary>
    /// 拒绝处于 <see cref="AgentRunStatus.WaitingApproval"/> 状态的待审动作并将任务转入 <see cref="AgentRunStatus.Paused"/>（可选附带修正指令）。
    /// </summary>
    /// <param name="runId">任务标识。</param>
    /// <param name="approvalGeneration">审批代次。</param>
    /// <param name="guidance">可选用户修正说明。</param>
    /// <returns>操作生效返回 <see langword="true"/>。</returns>
    bool TryRejectAndPause(Guid runId, long approvalGeneration, string? guidance = null);

    /// <summary>
    /// 请求暂停运行中的任务：正在等待的模型回复立即作废，已经发出的单个动作做完后撤销动作租约，把浏览器窗口交给用户手动操作（如登录、验证码）。
    /// 真正停下时发出 <see cref="AgentRunStatus.Paused"/> 状态事件；暂停期间网络保持可用，允许域名与敏感请求审批照常生效。
    /// </summary>
    /// <param name="runId">任务标识。</param>
    /// <returns>成功请求暂停返回 <see langword="true"/>。</returns>
    bool TryPause(Guid runId);

    /// <summary>
    /// 恢复处于 <see cref="AgentRunStatus.Paused"/> 状态的任务（编排器将通过 CAS 重获租约并强制执行 <c>observe_page</c> 刷新 <c>DocumentEpoch</c>）；
    /// 已请求暂停但还没停下时，撤回这次暂停请求。
    /// </summary>
    /// <param name="runId">任务标识。</param>
    /// <param name="userGuidance">可选人工介入后的补充说明。</param>
    /// <returns>成功唤醒返回 <see langword="true"/>。</returns>
    bool TryResume(Guid runId, string? userGuidance = null);

    /// <summary>
    /// 急停取消指定任务并立即撤销关联租约与未消费授权。
    /// </summary>
    /// <param name="runId">任务标识。</param>
    /// <returns>成功触发急停返回 <see langword="true"/>。</returns>
    bool TryCancel(Guid runId);

    /// <summary>
    /// 获取指定活跃任务的当前待审批上下文（若不在审批态返回 <see langword="null"/>）。
    /// </summary>
    /// <param name="runId">任务标识。</param>
    /// <returns>待审批上下文或 <see langword="null"/>。</returns>
    AgentPendingApproval? GetPendingApproval(Guid runId);
}
