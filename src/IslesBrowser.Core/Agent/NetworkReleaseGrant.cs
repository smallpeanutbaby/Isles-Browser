namespace IslesBrowser.Core.Agent;

/// <summary>
/// 阶段 B 执行后导航/网络副作用二次审批放行授权（<c>NetworkReleaseGrant</c>），
/// 当动作触发非预期跨敏感域跳转或非幂等写请求（POST/PUT/DELETE）被 Hold 后，经用户二次确认签发的一次性放行凭证。
/// </summary>
/// <param name="GrantId">一次性网络放行标识。</param>
/// <param name="RunId">所属任务标识。</param>
/// <param name="StepIndex">所属步骤序号。</param>
/// <param name="ProfileId">目标隔离环境标识。</param>
/// <param name="SessionId">目标运行会话标识。</param>
/// <param name="TargetId">目标标签页标识。</param>
/// <param name="LeaseGeneration">绑定的动作租约代次。</param>
/// <param name="HttpMethod">放行的 HTTP 方法（如 <c>GET</c>、<c>POST</c>）。</param>
/// <param name="DestinationCanonicalOrigin">实际跳转/请求目标的规范化来源。</param>
/// <param name="DestinationUrl">实际跳转/请求的完整目标 URL。</param>
/// <param name="IssuedAtUtc">签发 UTC 时间。</param>
/// <param name="ExpiresAtUtc">过期 UTC 时间。</param>
public sealed record NetworkReleaseGrant(
    string GrantId,
    Guid RunId,
    int StepIndex,
    Guid ProfileId,
    string SessionId,
    string TargetId,
    long LeaseGeneration,
    string HttpMethod,
    string DestinationCanonicalOrigin,
    string DestinationUrl,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc);
