namespace IslesBrowser.Core.Agent;

/// <summary>
/// 持久化在 SQLite <c>agent_runs</c> 表中的单次 Agent 任务运行总记录（支持 Phase 4 <see cref="ParentRunId"/> 协调者关联）。
/// </summary>
/// <param name="Id">任务运行唯一标识。</param>
/// <param name="ParentRunId">可选父协调者运行 ID（单环境任务为 <see langword="null"/>，Phase 4 Worker 指向协调者 ID）。</param>
/// <param name="ProfileId">目标隔离环境标识（环境删除后外键置空以保留审计）。</param>
/// <param name="ProviderId">使用的模型预设标识。</param>
/// <param name="SkillId">可选使用的技能模板标识。</param>
/// <param name="Goal">脱敏后的用户目标描述。</param>
/// <param name="Status">当前任务状态。</param>
/// <param name="OwnerId">执行该任务的宿主归属标识。</param>
/// <param name="CurrentStep">已执行步数。</param>
/// <param name="MaxSteps">本次任务最大步数预算。</param>
/// <param name="InputTokens">累计输入 Token 数。</param>
/// <param name="OutputTokens">累计输出 Token 数。</param>
/// <param name="FinalSummary">任务完成后的脱敏总结。</param>
/// <param name="LastError">最近一次错误摘要（脱敏）。</param>
/// <param name="StartedAtUtc">启动 UTC 时间。</param>
/// <param name="FinishedAtUtc">结束 UTC 时间（运行中为空）。</param>
public sealed record AgentRun(
    Guid Id,
    Guid? ParentRunId,
    Guid? ProfileId,
    Guid? ProviderId,
    Guid? SkillId,
    string Goal,
    AgentRunStatus Status,
    string OwnerId,
    int CurrentStep,
    int MaxSteps,
    int InputTokens,
    int OutputTokens,
    string? FinalSummary,
    string? LastError,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc);
