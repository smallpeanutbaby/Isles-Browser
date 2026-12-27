namespace IslesBrowser.Core.Agent;

/// <summary>
/// 阶段 A 执行前一次性审批授权（<c>PreActionGrant</c>）。
/// 严格仅绑定动作执行前可确知的全部静态与上下文事实（不包含尚未知晓的跳转后 <c>FinalUrl</c>，跳转副作用交由阶段 B 网络复核处理），单次消费后立即作废。
/// </summary>
/// <param name="GrantId">一次性授权唯一标识。</param>
/// <param name="RunId">所属 Agent 任务标识。</param>
/// <param name="StepIndex">绑定的步骤序号。</param>
/// <param name="ActionHash">规范化工具名与参数的 SHA-256 哈希。</param>
/// <param name="InitialCanonicalOrigin">执行前页面的规范化来源（<c>scheme://host:port</c>）。</param>
/// <param name="InitialUrl">执行前页面的规范化初始 URL。</param>
/// <param name="ProfileId">目标隔离环境标识。</param>
/// <param name="SessionId">目标浏览器运行会话标识。</param>
/// <param name="TargetId">目标标签页 Target 标识。</param>
/// <param name="LeaseGeneration">绑定的串行动作租约代次。</param>
/// <param name="RefId">可选绑定的元素短引用（如 <c>g3:e12</c>）。</param>
/// <param name="DocumentEpoch">绑定的页面快照代次。</param>
/// <param name="ExpectedActionKind">预期执行的工具规范名（如 <c>click</c>、<c>submit_form</c>）。</param>
/// <param name="RiskTier">经策略表评估后的风险级别。</param>
/// <param name="IssuedAtUtc">签发 UTC 时间。</param>
/// <param name="ExpiresAtUtc">过期 UTC 时间。</param>
public sealed record PreActionGrant(
    string GrantId,
    Guid RunId,
    int StepIndex,
    string ActionHash,
    string InitialCanonicalOrigin,
    string InitialUrl,
    Guid ProfileId,
    string SessionId,
    string TargetId,
    long LeaseGeneration,
    string? RefId,
    long DocumentEpoch,
    string ExpectedActionKind,
    AgentToolTier RiskTier,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc);
