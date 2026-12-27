namespace IslesBrowser.Core.Agent;

/// <summary>
/// 创建或更新 <see cref="AgentProviderConfig"/> 时使用的校验草稿对象。
/// </summary>
/// <param name="Name">预设显示名称。</param>
/// <param name="Protocol">协议类型（默认 <c>openai-compatible</c>）。</param>
/// <param name="BaseUrl">API 基础地址。</param>
/// <param name="Model">模型名称。</param>
/// <param name="SecretRef">可选已存入独立密钥仓的引用标识。</param>
/// <param name="DefaultMaxSteps">默认最大步数（1..100，默认 25）。</param>
/// <param name="TimeoutSeconds">单步超时秒数（5..300，默认 60）。</param>
/// <param name="LlmProxyUrl">可选独立 LLM 代理地址。</param>
/// <param name="OperatorId">可选所属 <see cref="AgentOperatorConfig"/> 标识。</param>
public sealed record AgentProviderDraft(
    string Name,
    string Protocol,
    string BaseUrl,
    string Model,
    string? SecretRef = null,
    int DefaultMaxSteps = 25,
    int TimeoutSeconds = 60,
    string? LlmProxyUrl = null,
    Guid? OperatorId = null)
{
    /// <summary>
    /// 规范化并严格校验模型预设字段。
    /// </summary>
    /// <returns>规范化后的草稿实例。</returns>
    public AgentProviderDraft NormalizeAndValidate()
    {
        var name = (Name ?? string.Empty).Trim();
        if (name.Length is 0 or > 80)
        {
            throw new ArgumentException("Provider name must be between 1 and 80 characters.", nameof(Name));
        }

        var proto = string.IsNullOrWhiteSpace(Protocol) ? "openai-compatible" : Protocol.Trim().ToLowerInvariant();
        if (!string.Equals(proto, "openai-compatible", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Unsupported LLM protocol '{proto}'. Supported: openai-compatible.", nameof(Protocol));
        }

        var url = (BaseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Provider base URL must be an absolute http:// or https:// URL.", nameof(BaseUrl));
        }

        var model = (Model ?? string.Empty).Trim();
        if (model.Length is 0 or > 120)
        {
            throw new ArgumentException("Model name must be between 1 and 120 characters.", nameof(Model));
        }

        if (DefaultMaxSteps is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(DefaultMaxSteps), DefaultMaxSteps, "DefaultMaxSteps must be between 1 and 100.");
        }

        if (TimeoutSeconds is < 5 or > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(TimeoutSeconds), TimeoutSeconds, "TimeoutSeconds must be between 5 and 300.");
        }

        string? proxy = string.IsNullOrWhiteSpace(LlmProxyUrl) ? null : LlmProxyUrl.Trim();
        if (proxy is not null &&
            (!Uri.TryCreate(proxy, UriKind.Absolute, out var proxyUri) ||
             proxyUri.Scheme is not ("http" or "https" or "socks5")))
        {
            throw new ArgumentException("LLM proxy URL must use http://, https://, or socks5://.", nameof(LlmProxyUrl));
        }

        var secretRef = string.IsNullOrWhiteSpace(SecretRef) ? null : SecretRef.Trim();
        return new AgentProviderDraft(name, proto, url, model, secretRef, DefaultMaxSteps, TimeoutSeconds, proxy, OperatorId);
    }
}
