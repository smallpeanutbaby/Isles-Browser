namespace IslesBrowser.Core.Agent;

/// <summary>
/// 唯一总闸 <see cref="IBrowserToolRuntime"/> 的结构化执行结果。
/// </summary>
/// <param name="Succeeded">工具是否安全执行完成。</param>
/// <param name="ApprovalRequired">是否因命中阶段 A 策略表或阶段 B 后置网络重审而要求暂停人工审批。</param>
/// <param name="PostNavigationHold">是否属于阶段 B 执行后敏感跳转/网络副作用 Hold。</param>
/// <param name="EffectiveTier">评估后的有效安全等级。</param>
/// <param name="ErrorCode">失败或需审批时的机器可读码。</param>
/// <param name="ErrorMessage">脱敏错误或审批说明。</param>
/// <param name="ActionHash">本次规范化动作哈希（用于审批卡片绑定）。</param>
/// <param name="MatchedRuleIds">命中的风险策略规则列表。</param>
/// <param name="SanitizedOutput">经 <see cref="AgentObservationSanitizer"/> 净化后的输出结果。</param>
public sealed record AgentToolExecutionResult(
    bool Succeeded,
    bool ApprovalRequired,
    bool PostNavigationHold,
    AgentToolTier EffectiveTier,
    string? ErrorCode,
    string? ErrorMessage,
    string? ActionHash,
    IReadOnlyList<string> MatchedRuleIds,
    string? SanitizedOutput = null);
