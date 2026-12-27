namespace IslesBrowser.Core.Agent;

/// <summary>
/// 风险策略表对单次执行前动作的评估结论。
/// </summary>
/// <param name="EffectiveTier">评估后的最终安全分级（可能从 Tier 1 升级为 Tier 2）。</param>
/// <param name="RequiresPreActionApproval">是否必须先获得阶段 A <see cref="PreActionGrant"/> 才允许执行。</param>
/// <param name="MatchedRuleIds">命中的全部策略规则 ID 列表。</param>
/// <param name="Reason">向人工审批界面与审计日志展示的风险说明。</param>
public sealed record RiskPolicyEvaluation(
    AgentToolTier EffectiveTier,
    bool RequiresPreActionApproval,
    IReadOnlyList<string> MatchedRuleIds,
    string? Reason);
