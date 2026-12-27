namespace IslesBrowser.Core.Agent;

/// <summary>
/// 持久化在 SQLite <c>agent_operators</c> 表中的 AI 供应商接入配置：一个供应商只保存一份接口地址与密钥引用，
/// 其下可挂载多个 <see cref="AgentProviderConfig"/> 模型（仅存 <see cref="SecretRef"/>，绝不保存明文 API Key）。
/// </summary>
/// <param name="Id">供应商唯一标识。</param>
/// <param name="Name">显示名称。</param>
/// <param name="BaseUrl">OpenAI 兼容 API 基础地址。</param>
/// <param name="SecretRef">关联 <see cref="IAgentSecretStore"/> 的密钥引用（本地免鉴权服务可为空）。</param>
/// <param name="CreatedAtUtc">创建 UTC 时间。</param>
/// <param name="UpdatedAtUtc">更新 UTC 时间。</param>
public sealed record AgentOperatorConfig(
    Guid Id,
    string Name,
    string BaseUrl,
    string? SecretRef,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc)
{
    /// <summary>
    /// 规范化并严格校验供应商名称与接口地址（规则与 <see cref="AgentProviderDraft"/> 保持一致）。
    /// </summary>
    /// <returns>规范化后的供应商配置。</returns>
    public AgentOperatorConfig NormalizeAndValidate()
    {
        var name = (Name ?? string.Empty).Trim();
        if (name.Length is 0 or > 80)
        {
            throw new ArgumentException("Operator name must be between 1 and 80 characters.", nameof(Name));
        }

        var url = (BaseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Operator base URL must be an absolute http:// or https:// URL.", nameof(BaseUrl));
        }

        return this with
        {
            Name = name,
            BaseUrl = url,
            SecretRef = string.IsNullOrWhiteSpace(SecretRef) ? null : SecretRef.Trim(),
        };
    }
}
