namespace IslesBrowser.Core.Agent;

/// <summary>
/// 持久化在 SQLite <c>agent_run_steps</c> 表中的单步执行回执（含脱敏参数、风险分级、审批状态与产物相对路径）。
/// </summary>
/// <param name="Id">步骤记录唯一标识。</param>
/// <param name="RunId">所属任务运行标识（外键级联删除）。</param>
/// <param name="StepIndex">任务内唯一递增步骤序号（<c>UNIQUE(run_id, step_index)</c>）。</param>
/// <param name="ThoughtSummary">模型决策意图摘要（脱敏）。</param>
/// <param name="ToolName">调用的规范工具名。</param>
/// <param name="ToolArgsRedactedJson">经脱敏净化的工具参数 JSON。</param>
/// <param name="RiskTier">评估后的有效安全分级。</param>
/// <param name="ApprovalState">审批状态（<c>none</c> / <c>pending</c> / <c>approved</c> / <c>rejected</c> / <c>denied</c>）。</param>
/// <param name="ResultRedactedJson">经脱敏净化的工具执行结果。</param>
/// <param name="ScreenshotRelPath">可选受控产物目录内截图相对路径。</param>
/// <param name="DurationMs">本步耗时（毫秒）。</param>
/// <param name="CreatedAtUtc">步骤写入 UTC 时间。</param>
public sealed record AgentRunStep(
    Guid Id,
    Guid RunId,
    int StepIndex,
    string ThoughtSummary,
    string ToolName,
    string ToolArgsRedactedJson,
    AgentToolTier RiskTier,
    string ApprovalState,
    string ResultRedactedJson,
    string? ScreenshotRelPath,
    long DurationMs,
    DateTimeOffset CreatedAtUtc);
