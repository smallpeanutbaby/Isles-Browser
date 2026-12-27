namespace IslesBrowser.Core.Agent;

/// <summary>
/// 校验能力令牌时的期望上下文约束，任一约束失配即按 fail-closed 拒绝执行。
/// </summary>
/// <param name="ExpectedAudience">当前入口通道的受众类型。</param>
/// <param name="ExpectedHostInstanceNonce">当前活跃宿主实例随机数。</param>
/// <param name="ExpectedOwnerId">当前活跃宿主归属标识。</param>
/// <param name="ExpectedConnectionNonce">当前传输连接绑定的防转交随机数。</param>
/// <param name="RequiredTier">本次请求所需的最低工具安全级别。</param>
/// <param name="ExpectedManifestVersion">期望的工具清单版本号（默认 <see cref="AgentToolManifest.CurrentVersion"/>）。</param>
/// <param name="ExpectedProfileId">可选期望绑定的目标环境标识。</param>
/// <param name="ExpectedSessionGeneration">可选期望绑定的会话代次。</param>
/// <param name="ExpectedRelayIdentity">可选期望绑定的代理中继身份。</param>
/// <param name="RequireInteractiveAuthorization">是否强制要求显式交互授权标记（Tier 3 默认必选）。</param>
/// <param name="NowUtc">可选验证时间戳（测试注入时钟用，为空时取 <see cref="DateTimeOffset.UtcNow"/>）。</param>
public sealed record AgentCapabilityVerificationRequest(
    AgentCapabilityAudience ExpectedAudience,
    string ExpectedHostInstanceNonce,
    string ExpectedOwnerId,
    string ExpectedConnectionNonce,
    AgentToolTier RequiredTier,
    string ExpectedManifestVersion = AgentToolManifest.CurrentVersion,
    Guid? ExpectedProfileId = null,
    long? ExpectedSessionGeneration = null,
    string? ExpectedRelayIdentity = null,
    bool RequireInteractiveAuthorization = false,
    DateTimeOffset? NowUtc = null);
