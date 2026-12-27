namespace IslesBrowser.Core.Agent;

/// <summary>
/// 经脱敏处理的不可绕过工具执行与审批审计记录（绝不含原始凭据、能力令牌或密码明文）。
/// </summary>
/// <param name="TimestampUtc">记录时间（UTC）。</param>
/// <param name="RunId">所属任务标识（非任务直调时为 <see cref="Guid.Empty"/>）。</param>
/// <param name="StepIndex">步骤序号。</param>
/// <param name="ProfileId">目标隔离环境标识。</param>
/// <param name="Audience">调用通道受众。</param>
/// <param name="OwnerId">宿主归属标识。</param>
/// <param name="ToolName">请求执行的工具名称。</param>
/// <param name="EffectiveTier">评估后的有效安全等级。</param>
/// <param name="Outcome">执行裁决（<c>allowed</c>、<c>denied</c>、<c>approval_required</c>、<c>post_nav_hold</c>、<c>error</c>）。</param>
/// <param name="ErrorCode">拒绝或失败时的结构化错误码。</param>
/// <param name="MatchedPolicyRules">命中的策略表规则 ID。</param>
/// <param name="RedactedDetail">经 <see cref="AgentObservationSanitizer.RedactSecrets"/> 净化的简明说明。</param>
public sealed record AgentAuditRecord(
    DateTimeOffset TimestampUtc,
    Guid RunId,
    int StepIndex,
    Guid? ProfileId,
    AgentCapabilityAudience Audience,
    string OwnerId,
    string ToolName,
    AgentToolTier EffectiveTier,
    string Outcome,
    string? ErrorCode,
    IReadOnlyList<string> MatchedPolicyRules,
    string? RedactedDetail);
