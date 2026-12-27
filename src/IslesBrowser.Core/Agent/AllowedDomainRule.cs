using System.Globalization;
using System.Net;

namespace IslesBrowser.Core.Agent;

/// <summary>
/// 表示一条经过严格 IDN Punycode、通配符与显式端口规范化的允许域名规则（用于 default-deny 的 <see cref="AllowedDomainSet"/>）。
/// </summary>
public sealed record AllowedDomainRule
{
    private static readonly IdnMapping Idn = new()
    {
        AllowUnassigned = false,
        UseStd3AsciiRules = true,
    };

    /// <summary>
    /// 初始化已规范化的允许域名规则。
    /// </summary>
    /// <param name="normalizedHost">小写 ASCII Punycode 主机或基础域（不含前导 <c>*.</c>）。</param>
    /// <param name="includeSubdomains">是否为受限子域通配规则（<c>*.example.com</c> 仅匹配直接与多级子域，不匹配裸根域除非另有规则）。</param>
    /// <param name="explicitPort">可选显式限定端口；为空时仅允许标准默认端口（80 / 443）。</param>
    private AllowedDomainRule(string normalizedHost, bool includeSubdomains, int? explicitPort)
    {
        NormalizedHost = normalizedHost;
        IncludeSubdomains = includeSubdomains;
        ExplicitPort = explicitPort;
    }

    /// <summary>
    /// 获取规范化后的小写 ASCII（Punycode）域名。
    /// </summary>
    public string NormalizedHost { get; }

    /// <summary>
    /// 获取一个值，指示该规则是否匹配子域（<c>*.domain</c>）。
    /// </summary>
    public bool IncludeSubdomains { get; }

    /// <summary>
    /// 获取可选的显式端口约束（为空时仅允许 80/443）。
    /// </summary>
    public int? ExplicitPort { get; }

    /// <summary>
    /// 解析并严格校验一条域名白名单规则（拒绝裸 <c>*</c>、单标签公共后缀通配 <c>*.com</c>、IP 字面量或非法端口）。
    /// </summary>
    /// <param name="rawRule">原始规则字符串（如 <c>example.com</c>、<c>*.example.com</c>、<c>app.example.com:8443</c>）。</param>
    /// <param name="rule">解析成功时输出规范化规则。</param>
    /// <param name="error">解析失败时输出拒绝原因。</param>
    /// <returns>规则合法返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    public static bool TryParse(string? rawRule, out AllowedDomainRule? rule, out string? error)
    {
        rule = null;
        error = null;

        if (string.IsNullOrWhiteSpace(rawRule))
        {
            error = "Allowed domain rule must not be empty.";
            return false;
        }

        var trimmed = rawRule.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal) ||
            trimmed.IndexOfAny(['/', '?', '#', '@', '\\', ' ', '\t', '\r', '\n']) >= 0)
        {
            error = $"Allowed domain rule '{trimmed}' must be a host or host:port pattern without scheme, path, or credentials.";
            return false;
        }

        int? explicitPort = null;
        var hostPart = trimmed;
        var colonIdx = trimmed.LastIndexOf(':');
        if (colonIdx >= 0)
        {
            if (trimmed.IndexOf(':') != colonIdx)
            {
                error = $"Allowed domain rule '{trimmed}' contains multiple colons (IPv6 literals are not permitted in domain rules).";
                return false;
            }

            hostPart = trimmed[..colonIdx];
            var portPart = trimmed[(colonIdx + 1)..];
            if (!int.TryParse(portPart, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedPort) ||
                parsedPort is < 1 or > 65535)
            {
                error = $"Allowed domain rule '{trimmed}' specifies an invalid port.";
                return false;
            }

            explicitPort = parsedPort;
        }

        var includeSubdomains = false;
        if (hostPart.StartsWith("*.", StringComparison.Ordinal))
        {
            includeSubdomains = true;
            hostPart = hostPart[2..];
        }

        if (hostPart.Contains('*', StringComparison.Ordinal))
        {
            error = $"Allowed domain rule '{trimmed}' contains an unsupported wildcard placement.";
            return false;
        }

        hostPart = hostPart.TrimEnd('.');
        if (string.IsNullOrEmpty(hostPart))
        {
            error = $"Allowed domain rule '{trimmed}' has an empty host.";
            return false;
        }

        if (IPAddress.TryParse(hostPart, out _) || UrlEgressPolicy.IsObfuscatedNumericHost(hostPart))
        {
            error = $"Allowed domain rule '{trimmed}' must be a domain name, not an IP or numeric host.";
            return false;
        }

        string asciiHost;
        try
        {
            asciiHost = Idn.GetAscii(hostPart).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            error = $"Allowed domain rule '{trimmed}' failed strict IDN/Punycode normalization.";
            return false;
        }

        if (asciiHost.Equals("localhost", StringComparison.Ordinal) ||
            asciiHost.EndsWith(".localhost", StringComparison.Ordinal) ||
            asciiHost.EndsWith(".local", StringComparison.Ordinal) ||
            asciiHost.EndsWith(".internal", StringComparison.Ordinal))
        {
            error = $"Allowed domain rule '{trimmed}' cannot allow loopback or local domains.";
            return false;
        }

        var labels = asciiHost.Split('.');
        if (labels.Any(static l => l.Length is 0 or > 63))
        {
            error = $"Allowed domain rule '{trimmed}' contains invalid DNS labels.";
            return false;
        }

        // 通配规则至少包含两级有效标签（拒绝 *.com / *.net / *.cn 等宽泛顶级域通配），并拒绝常见二级公共后缀通配。
        if (includeSubdomains && (labels.Length < 2 || IsCommonTwoLabelPublicSuffix(asciiHost)))
        {
            error = $"Wildcard allowed domain rule '{trimmed}' is too broad.";
            return false;
        }

        if (labels.Length < 2)
        {
            error = $"Allowed domain rule '{trimmed}' must contain at least a registrable domain (e.g. example.com).";
            return false;
        }

        rule = new AllowedDomainRule(asciiHost, includeSubdomains, explicitPort);
        return true;
    }

    /// <summary>
    /// 判断指定规范化 ASCII 主机与端口是否命中本规则。
    /// </summary>
    /// <param name="normalizedAsciiHost">小写 Punycode 主机名。</param>
    /// <param name="port">目标端口号。</param>
    /// <returns>命中返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    public bool Matches(string normalizedAsciiHost, int port)
    {
        if (ExplicitPort.HasValue)
        {
            if (port != ExplicitPort.Value)
            {
                return false;
            }
        }
        else if (port is not (80 or 443))
        {
            return false;
        }

        if (!IncludeSubdomains)
        {
            return string.Equals(normalizedAsciiHost, NormalizedHost, StringComparison.Ordinal);
        }

        return normalizedAsciiHost.Length > NormalizedHost.Length + 1 &&
               normalizedAsciiHost.EndsWith(NormalizedHost, StringComparison.Ordinal) &&
               normalizedAsciiHost[normalizedAsciiHost.Length - NormalizedHost.Length - 1] == '.';
    }

    /// <summary>
    /// 识别常见二级公共后缀（如 <c>co.uk</c>、<c>com.cn</c>），避免配置 <c>*.com.cn</c> 等宽泛通配。
    /// </summary>
    /// <param name="asciiHost">小写 ASCII 域。</param>
    /// <returns>属于常见二级公共后缀返回 <see langword="true"/>。</returns>
    private static bool IsCommonTwoLabelPublicSuffix(string asciiHost) =>
        asciiHost is
            "co.uk" or "org.uk" or "gov.uk" or "ac.uk" or
            "com.cn" or "net.cn" or "org.cn" or "gov.cn" or "edu.cn" or
            "com.au" or "net.au" or "org.au" or
            "co.jp" or "ne.jp" or "or.jp" or
            "com.hk" or "com.tw" or "com.sg" or "com.br" or "co.kr" or "co.in";
}
