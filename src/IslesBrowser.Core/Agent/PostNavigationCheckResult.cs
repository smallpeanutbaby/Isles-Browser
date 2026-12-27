namespace IslesBrowser.Core.Agent;

/// <summary>
/// 阶段 B 后置导航与网络副作用复核结果。
/// </summary>
/// <param name="AllowedWithoutRecheck">是否可直接放行而无需暂停二次审批。</param>
/// <param name="HardBlocked">是否因违反 SSRF / 协议 / 域名硬边界而直接硬阻断（不可经人工审批绕过）。</param>
/// <param name="RequiresHoldAndApproval">是否应立即 Hold 请求并切回 <c>WaitingApproval</c> 等待人工签发 <see cref="NetworkReleaseGrant"/>。</param>
/// <param name="DestinationCanonicalOrigin">规范化的目标来源（硬阻断时可为空）。</param>
/// <param name="MatchedRuleIds">命中的后置风险规则 ID。</param>
/// <param name="Reason">结构化阻断或暂停审批原因。</param>
public sealed record PostNavigationCheckResult(
    bool AllowedWithoutRecheck,
    bool HardBlocked,
    bool RequiresHoldAndApproval,
    string? DestinationCanonicalOrigin,
    IReadOnlyList<string> MatchedRuleIds,
    string? Reason);
