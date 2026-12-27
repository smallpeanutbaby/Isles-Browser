namespace IslesBrowser.Core.Agent;

/// <summary>
/// 持久化在 SQLite <c>agent_trust_roots</c> 表中的技能签名信任根记录（支持信任根轮换与显式吊销）。
/// </summary>
/// <param name="Id">信任根唯一标识（如 <c>local-user</c> 或发布者指纹）。</param>
/// <param name="Name">显示名称。</param>
/// <param name="PublicKeyMaterial">公钥或校验材料（仅公开材料，绝不存私钥）。</param>
/// <param name="Active">当前是否启用。</param>
/// <param name="RevokedAtUtc">吊销 UTC 时间（非空即永久不可信）。</param>
/// <param name="CreatedAtUtc">创建 UTC 时间。</param>
public sealed record AgentTrustRoot(
    string Id,
    string Name,
    string PublicKeyMaterial,
    bool Active,
    DateTimeOffset? RevokedAtUtc,
    DateTimeOffset CreatedAtUtc);
