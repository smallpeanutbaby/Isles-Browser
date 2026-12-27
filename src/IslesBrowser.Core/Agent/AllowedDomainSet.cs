namespace IslesBrowser.Core.Agent;

/// <summary>
/// 默认拒绝（default-deny）的规范化域名白名单集合；为空时拒绝所有外部域（除非显式构造为宽松模式）。
/// </summary>
public sealed class AllowedDomainSet
{
    private readonly IReadOnlyList<AllowedDomainRule> _rules;

    /// <summary>
    /// 获取拒绝一切外部域名的空集合单例（默认 fail-closed）。
    /// </summary>
    public static AllowedDomainSet DenyAll { get; } = new([], allowAnyPublicDomain: false);

    /// <summary>
    /// 获取允许任意非私网/非回环公网域名的策略实例（仅在显式配置无域名白名单限制时使用，仍受 <see cref="UrlEgressPolicy"/> SSRF 阻断约束）。
    /// </summary>
    public static AllowedDomainSet AllowAnyPublicDomain { get; } = new([], allowAnyPublicDomain: true);

    /// <summary>
    /// 初始化域名集合。
    /// </summary>
    /// <param name="rules">已规范化的规则列表。</param>
    /// <param name="allowAnyPublicDomain">是否放行全部公网域（默认 <see langword="false"/> 即严格白名单）。</param>
    private AllowedDomainSet(IReadOnlyList<AllowedDomainRule> rules, bool allowAnyPublicDomain)
    {
        _rules = rules;
        IsAllowAnyPublicDomain = allowAnyPublicDomain;
    }

    /// <summary>
    /// 获取一个值，指示是否允许任意已通过 SSRF 校验的公网域。
    /// </summary>
    public bool IsAllowAnyPublicDomain { get; }

    /// <summary>
    /// 获取集合内的全部规范化规则。
    /// </summary>
    public IReadOnlyList<AllowedDomainRule> Rules => _rules;

    /// <summary>
    /// 从原始规则列表解析并构造严格白名单集合；任意规则非法即整体失败（fail-closed）。
    /// </summary>
    /// <param name="rawRules">原始规则列表。</param>
    /// <returns>规范化的 <see cref="AllowedDomainSet"/>。</returns>
    public static AllowedDomainSet ParseStrict(IEnumerable<string>? rawRules)
    {
        if (rawRules is null)
        {
            return DenyAll;
        }

        var parsed = new List<AllowedDomainRule>();
        foreach (var raw in rawRules)
        {
            if (!AllowedDomainRule.TryParse(raw, out var rule, out var error) || rule is null)
            {
                throw new ArgumentException(error ?? "Invalid allowed domain rule.", nameof(rawRules));
            }

            parsed.Add(rule);
        }

        return parsed.Count == 0 ? DenyAll : new AllowedDomainSet(parsed, allowAnyPublicDomain: false);
    }

    /// <summary>
    /// 校验指定规范化主机与端口是否被允许访问。
    /// </summary>
    /// <param name="normalizedAsciiHost">小写 ASCII Punycode 主机。</param>
    /// <param name="port">目标端口。</param>
    /// <returns>允许返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    public bool IsAllowed(string normalizedAsciiHost, int port)
    {
        if (string.IsNullOrWhiteSpace(normalizedAsciiHost) || port is < 1 or > 65535)
        {
            return false;
        }

        if (IsAllowAnyPublicDomain)
        {
            return true;
        }

        for (var i = 0; i < _rules.Count; i++)
        {
            if (_rules[i].Matches(normalizedAsciiHost, port))
            {
                return true;
            }
        }

        return false;
    }
}
