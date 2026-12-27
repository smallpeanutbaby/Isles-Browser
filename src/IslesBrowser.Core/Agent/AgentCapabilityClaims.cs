namespace IslesBrowser.Core.Agent;

/// <summary>
/// 进程级短效能力令牌（Capability Token）的强类型声明载荷，绑定宿主实例、受众、会话代次、传输连接标识与最高工具等级。
/// </summary>
/// <param name="TokenId">令牌唯一标识。</param>
/// <param name="ManifestVersion">绑定的工具清单版本号。</param>
/// <param name="MaxTier">该令牌授予的最高工具安全级别。</param>
/// <param name="ProfileId">可选绑定的唯一浏览器环境标识（SidePanel 与单环境 Worker 必须非空）。</param>
/// <param name="SessionGeneration">绑定的会话/租约代次（宿主或会话重启后自动失效）。</param>
/// <param name="RelayIdentity">可选绑定的 <c>LocalSocks5Relay</c> 身份标识（防跨环境代理混用）。</param>
/// <param name="HostInstanceNonce">签发宿主的随机实例标识（宿主重启即全体失效）。</param>
/// <param name="OwnerId">宿主归属标识（如 <c>desktop</c>、<c>cli-serve</c>、<c>standalone</c>）。</param>
/// <param name="Audience">允许消费该令牌的唯一受众通道（禁止跨受众混用）。</param>
/// <param name="ConnectionNonce">传输层防转交绑定标识（由一次性票据、OS ACL 管道或连接握手建立，不信任客户端自报 PID）。</param>
/// <param name="InteractiveAuthorized">是否已通过显式交互授权（Tier 3 管理员能力必需条件之一）。</param>
/// <param name="IssuedAtUtc">签发 UTC 时间。</param>
/// <param name="ExpiresAtUtc">过期 UTC 时间。</param>
public sealed record AgentCapabilityClaims(
    string TokenId,
    string ManifestVersion,
    AgentToolTier MaxTier,
    Guid? ProfileId,
    long SessionGeneration,
    string? RelayIdentity,
    string HostInstanceNonce,
    string OwnerId,
    AgentCapabilityAudience Audience,
    string ConnectionNonce,
    bool InteractiveAuthorized,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc);
