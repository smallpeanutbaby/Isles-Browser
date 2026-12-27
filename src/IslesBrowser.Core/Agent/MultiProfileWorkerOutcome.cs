namespace IslesBrowser.Core.Agent;

/// <summary>
/// 单个 Per-Profile Worker 子任务的隔离执行结果摘要。
/// </summary>
/// <param name="ProfileId">目标环境 ID。</param>
/// <param name="ChildRunId">子任务运行 ID（其 <c>parent_run_id</c> 指向 Coordinator 主任务）。</param>
/// <param name="Status">最终状态。</param>
/// <param name="StepsExecuted">实际执行步骤数。</param>
/// <param name="TotalTokens">累计消耗 Token 数。</param>
/// <param name="Summary">脱敏后的最终摘要。</param>
/// <param name="ErrorMessage">失败时的脱敏错误原因。</param>
/// <param name="DurationMs">耗时毫秒数。</param>
public sealed record MultiProfileWorkerOutcome(
    Guid ProfileId,
    Guid ChildRunId,
    AgentRunStatus Status,
    int StepsExecuted,
    int TotalTokens,
    string? Summary,
    string? ErrorMessage,
    long DurationMs);
