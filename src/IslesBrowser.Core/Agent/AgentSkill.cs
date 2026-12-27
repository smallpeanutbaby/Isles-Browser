using System.Security.Cryptography;
using System.Text;

namespace IslesBrowser.Core.Agent;

/// <summary>
/// 持久化在 SQLite <c>agent_skills</c> 表中的可复用自然语言技能模板（对标妙招，仅含受控指令与域名策略，含完整性哈希、来源、信任根、版本与吊销字段）。
/// </summary>
/// <param name="Id">技能唯一标识。</param>
/// <param name="Name">技能名称。</param>
/// <param name="Version">技能语义化版本号。</param>
/// <param name="Source">来源标识（如 <c>local-user</c>、<c>imported</c>）。</param>
/// <param name="TrustRoot">关联信任根 ID（参见 <see cref="AgentTrustRoot"/>）。</param>
/// <param name="PromptTemplate">自然语言任务指令模板。</param>
/// <param name="AllowedDomains">允许访问的规范域名规则列表（为空表示默认严格策略）。</param>
/// <param name="ApprovalPolicy">审批策略档位（<c>standard</c> / <c>strict</c> / <c>readonly</c>）。</param>
/// <param name="ContentSha256">技能内容规范化 SHA-256 完整性哈希。</param>
/// <param name="Signature">可选外部签名载荷（本地用户创建可为空）；目前只保存，不核验。</param>
/// <param name="RevokedAtUtc">吊销 UTC 时间；非空时 <see cref="VerifyIntegrity"/> 返回 <see langword="false"/>。</param>
/// <param name="CreatedAtUtc">创建 UTC 时间。</param>
/// <param name="UpdatedAtUtc">更新 UTC 时间。</param>
public sealed record AgentSkill(
    Guid Id,
    string Name,
    string Version,
    string Source,
    string TrustRoot,
    string PromptTemplate,
    IReadOnlyList<string> AllowedDomains,
    string ApprovalPolicy,
    string ContentSha256,
    string? Signature,
    DateTimeOffset? RevokedAtUtc,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc)
{
    /// <summary>
    /// 基于技能核心不可变字段计算确定性 SHA-256 完整性摘要。
    /// </summary>
    /// <param name="name">技能名称。</param>
    /// <param name="version">版本。</param>
    /// <param name="source">来源。</param>
    /// <param name="trustRoot">信任根。</param>
    /// <param name="promptTemplate">提示词模板。</param>
    /// <param name="allowedDomains">允许域名列表。</param>
    /// <param name="approvalPolicy">审批策略。</param>
    /// <returns>小写十六进制 SHA-256 摘要。</returns>
    public static string ComputeContentSha256(
        string name,
        string version,
        string source,
        string trustRoot,
        string promptTemplate,
        IReadOnlyList<string> allowedDomains,
        string approvalPolicy)
    {
        var canonical = string.Join(
            "\n",
            name.Trim(),
            version.Trim(),
            source.Trim(),
            trustRoot.Trim(),
            approvalPolicy.Trim().ToLowerInvariant(),
            string.Join(",", allowedDomains.Select(static d => d.Trim().ToLowerInvariant()).OrderBy(static d => d, StringComparer.Ordinal)),
            promptTemplate.Trim());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    /// <summary>
    /// 校验技能未被吊销且内容完整性哈希未遭篡改。
    /// </summary>
    /// <returns>完整有效返回 <see langword="true"/>。</returns>
    public bool VerifyIntegrity()
    {
        if (RevokedAtUtc.HasValue)
        {
            return false;
        }

        var expected = ComputeContentSha256(Name, Version, Source, TrustRoot, PromptTemplate, AllowedDomains, ApprovalPolicy);
        return string.Equals(expected, ContentSha256, StringComparison.OrdinalIgnoreCase);
    }
}
