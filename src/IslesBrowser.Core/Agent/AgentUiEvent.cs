namespace IslesBrowser.Core.Agent;

/// <summary>
/// 由 <see cref="IAgentOrchestrator"/> 向桌面端工作台、侧边栏与 CLI 实时广播的增量运行事件（用于有界队列节流刷新）。
/// </summary>
/// <param name="RunId">任务标识。</param>
/// <param name="ProfileId">环境标识。</param>
/// <param name="Kind">事件类型（<c>status</c>、<c>delta</c>、<c>step</c>、<c>approval</c>、<c>completed</c>、<c>error</c>）。</param>
/// <param name="Status">最新任务状态。</param>
/// <param name="StepIndex">关联步骤号。</param>
/// <param name="TextDelta">可选流式文本片段。</param>
/// <param name="Step">可选已落库的完整步骤快照。</param>
/// <param name="PendingApproval">可选待人工确认的审批上下文。</param>
/// <param name="Summary">可选摘要或错误说明。</param>
/// <param name="TimestampUtc">事件产生 UTC 时间。</param>
public sealed record AgentUiEvent(
    Guid RunId,
    Guid ProfileId,
    string Kind,
    AgentRunStatus Status,
    int StepIndex,
    string? TextDelta = null,
    AgentRunStep? Step = null,
    AgentPendingApproval? PendingApproval = null,
    string? Summary = null,
    DateTimeOffset? TimestampUtc = null);
