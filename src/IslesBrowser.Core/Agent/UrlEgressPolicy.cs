using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace IslesBrowser.Core.Agent;

/// <summary>
/// Agent 页面导航与出网连接的 SSRF 纵深校验引擎：严格限制协议、规范化 IDN 主机、拦截变形数值 IP、回环/私网/链路本地/云元数据/IPv4-mapped IPv6，
/// 并支持结合 <see cref="AllowedDomainSet"/> 执行默认拒绝的域名白名单校验。
/// </summary>
public static class UrlEgressPolicy
{
    private static readonly IdnMapping Idn = new()
    {
        AllowUnassigned = false,
        UseStd3AsciiRules = true,
    };

    /// <summary>
    /// 校验导航 URL 的协议、主机、端口及静态 SSRF 规则（不替代实际出网时的解析 IP 复检与 Pinned-IP 拨号）。
    /// </summary>
    /// <param name="rawUrl">待校验 URL 字符串。</param>
    /// <param name="allowedDomains">允许访问的域名集合（默认拒绝；不可为空）。</param>
    /// <param name="allowAboutBlank">是否允许 <c>about:blank</c>。</param>
    /// <param name="normalizedUri">校验通过时输出规范化 URI。</param>
    /// <param name="normalizedHost">校验通过时输出小写 ASCII 主机名（<c>about:blank</c> 时为空串）。</param>
    /// <param name="error">校验失败时输出明确拒绝原因。</param>
    /// <returns>允许返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    public static bool TryValidateNavigationUrl(
        string? rawUrl,
        AllowedDomainSet allowedDomains,
        bool allowAboutBlank,
        out Uri? normalizedUri,
        out string normalizedHost,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(allowedDomains);
        normalizedUri = null;
        normalizedHost = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            error = "Navigation URL must not be empty.";
            return false;
        }

        var trimmed = rawUrl.Trim();
        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
            {
                error = "Navigation URL must not contain control characters.";
                return false;
            }
        }

        if (allowAboutBlank && string.Equals(trimmed, "about:blank", StringComparison.OrdinalIgnoreCase))
        {
            normalizedUri = new Uri("about:blank", UriKind.Absolute);
            return true;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            error = "Navigation URL must be a valid absolute URL.";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = $"Blocked navigation scheme '{uri.Scheme}'. Only http:// and https:// are permitted.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || trimmed.Contains('@', StringComparison.Ordinal) && HasAtBeforePath(trimmed))
        {
            error = "Navigation URL must not embed credentials in authority.";
            return false;
        }

        if (uri.Port is < 1 or > 65535)
        {
            error = "Navigation URL port is out of range.";
            return false;
        }

        var rawHost = uri.DnsSafeHost;
        if (!TryValidateTargetHostAndPort(rawHost, uri.Port, allowedDomains, out normalizedHost, out error))
        {
            return false;
        }

        normalizedUri = uri;
        return true;
    }

    /// <summary>
    /// 校验 SOCKS5 / Relay 目标主机与端口（在 DNS 解析前执行静态拦截与白名单校验）。
    /// </summary>
    /// <param name="rawHost">原始目标主机名或 IP 字面量。</param>
    /// <param name="port">目标端口。</param>
    /// <param name="allowedDomains">允许访问的域名白名单集合。</param>
    /// <param name="normalizedHost">规范化后的小写 ASCII 主机名或规范 IP。</param>
    /// <param name="error">失败原因。</param>
    /// <returns>通过静态校验返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    public static bool TryValidateTargetHostAndPort(
        string? rawHost,
        int port,
        AllowedDomainSet allowedDomains,
        out string normalizedHost,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(allowedDomains);
        normalizedHost = string.Empty;
        error = null;

        if (port is < 1 or > 65535)
        {
            error = $"Blocked target port {port}.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(rawHost))
        {
            error = "Target host must not be empty.";
            return false;
        }

        var host = rawHost.Trim();
        if (host.Length > 253)
        {
            error = "Target host exceeds maximum DNS length.";
            return false;
        }

        foreach (var ch in host)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch) || ch is '/' or '\\' or '@' or '?' or '#')
            {
                error = "Target host contains illegal characters.";
                return false;
            }
        }

        // 剥离 IPv6 方括号
        if (host.StartsWith('[') && host.EndsWith(']') && host.Length > 2)
        {
            host = host[1..^1];
        }

        // 拒绝带 Zone/Scope ID 的 IPv6（如 fe80::1%eth0）
        if (host.Contains('%', StringComparison.Ordinal))
        {
            error = "Blocked IPv6 zone identifier in target host.";
            return false;
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            if (IsBlockedIpAddress(ip))
            {
                error = $"Blocked egress to restricted IP address '{ip}'.";
                return false;
            }

            // 严格白名单模式下默认拒绝裸 IP 访问（避免绕过域名白名单）。
            if (!allowedDomains.IsAllowAnyPublicDomain)
            {
                error = $"Blocked raw IP egress '{ip}' under explicit AllowedDomains policy.";
                return false;
            }

            normalizedHost = ip.ToString();
            return true;
        }

        if (IsObfuscatedNumericHost(host))
        {
            error = $"Blocked obfuscated numeric host '{host}'.";
            return false;
        }

        var stripped = host.TrimEnd('.');
        if (string.IsNullOrEmpty(stripped))
        {
            error = "Target host must not be empty.";
            return false;
        }

        string asciiHost;
        try
        {
            asciiHost = Idn.GetAscii(stripped).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            error = $"Target host '{host}' failed IDN/Punycode validation.";
            return false;
        }

        if (IsBlockedLocalHostName(asciiHost))
        {
            error = $"Blocked egress to local/internal host '{asciiHost}'.";
            return false;
        }

        if (!allowedDomains.IsAllowed(asciiHost, port))
        {
            error = $"Host '{asciiHost}:{port}' is not permitted by AllowedDomains policy.";
            return false;
        }

        normalizedHost = asciiHost;
        return true;
    }

    /// <summary>
    /// 校验 DNS 解析返回的全部目标 IP 地址；只要任一解析结果落入受限网段即整体拒绝（防御双栈/多记录 DNS Rebinding）。
    /// </summary>
    /// <param name="resolvedAddresses">DNS 解析得到的全部 IP 地址。</param>
    /// <param name="pinnedAddress">校验全部通过时选定的首个可安全直连的固定 IP。</param>
    /// <param name="error">拒绝原因。</param>
    /// <returns>全部解析 IP 均安全返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    public static bool TrySelectPinnedAddress(
        IReadOnlyList<IPAddress>? resolvedAddresses,
        out IPAddress? pinnedAddress,
        out string? error)
    {
        pinnedAddress = null;
        error = null;

        if (resolvedAddresses is null || resolvedAddresses.Count == 0)
        {
            error = "DNS resolution returned no addresses (fail-closed).";
            return false;
        }

        for (var i = 0; i < resolvedAddresses.Count; i++)
        {
            var candidate = resolvedAddresses[i];
            if (IsBlockedIpAddress(candidate))
            {
                error = $"DNS resolution included restricted IP address '{candidate}' (fail-closed).";
                return false;
            }
        }

        // 优先选择 IPv4（兼容性最佳），否则使用首个 IPv6。
        pinnedAddress = resolvedAddresses.FirstOrDefault(static ip => ip.AddressFamily == AddressFamily.InterNetwork)
            ?? resolvedAddresses[0];
        return true;
    }

    /// <summary>
    /// 判断指定 IP 地址是否属于回环、私网、链路本地、云元数据、CGNAT、未指定、多播/保留或 IPv4-mapped 私有地址。
    /// </summary>
    /// <param name="address">待检查的 IP 地址。</param>
    /// <returns>应拦截返回 <see langword="true"/>，可安全公网访问返回 <see langword="false"/>。</returns>
    public static bool IsBlockedIpAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.IsIPv4MappedToIPv6)
        {
            return IsBlockedIpAddress(address.MapToIPv4());
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            if (!address.TryWriteBytes(b, out _))
            {
                return true;
            }

            // 0.0.0.0/8 (This host)
            if (b[0] == 0)
            {
                return true;
            }

            // 10.0.0.0/8 (RFC 1918)
            if (b[0] == 10)
            {
                return true;
            }

            // 100.64.0.0/10 (CGNAT RFC 6598)
            if (b[0] == 100 && (b[1] & 0xC0) == 64)
            {
                return true;
            }

            // 127.0.0.0/8 (Loopback)
            if (b[0] == 127)
            {
                return true;
            }

            // 169.254.0.0/16 (Link-local & Cloud Metadata 169.254.169.254)
            if (b[0] == 169 && b[1] == 254)
            {
                return true;
            }

            // 172.16.0.0/12 (RFC 1918)
            if (b[0] == 172 && b[1] is >= 16 and <= 31)
            {
                return true;
            }

            // 192.0.0.0/24 (IETF protocol assignments) & 192.0.2.0/24 (TEST-NET-1)
            if (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2)
            {
                return true;
            }

            // 192.168.0.0/16 (RFC 1918)
            if (b[0] == 192 && b[1] == 168)
            {
                return true;
            }

            // 198.18.0.0/15 (Benchmarking)
            if (b[0] == 198 && b[1] is 18 or 19)
            {
                return true;
            }

            // 224.0.0.0/4 (Multicast) & 240.0.0.0/4 (Reserved / Broadcast 255.255.255.255)
            if (b[0] >= 224)
            {
                return true;
            }

            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(address) ||
                address.Equals(IPAddress.IPv6Any) ||
                address.Equals(IPAddress.IPv6None) ||
                address.IsIPv6LinkLocal ||
                address.IsIPv6SiteLocal ||
                address.IsIPv6Multicast ||
                address.IsIPv6Teredo)
            {
                return true;
            }

            Span<byte> b = stackalloc byte[16];
            if (!address.TryWriteBytes(b, out _))
            {
                return true;
            }

            // ::/96 兼容 IPv4 或 64:ff9b::/96 NAT64 / 64:ff9b:1::/48 私有 NAT64
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b)
            {
                var embeddedV4 = new IPAddress(b.Slice(12, 4));
                return IsBlockedIpAddress(embeddedV4);
            }

            // 2002::/16 (6to4 隧道内嵌 IPv4)
            if (b[0] == 0x20 && b[1] == 0x02)
            {
                var embeddedV4 = new IPAddress(b.Slice(2, 4));
                return IsBlockedIpAddress(embeddedV4);
            }

            // fc00::/7 (Unique Local Address)
            if ((b[0] & 0xFE) == 0xFC)
            {
                return true;
            }

            // fe80::/10 (Link-Local)
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80)
            {
                return true;
            }

            // ff00::/8 (Multicast)
            if (b[0] == 0xFF)
            {
                return true;
            }

            // ::1 与 ::/128 及未指定前缀 0000::/8
            if (b[0] == 0x00)
            {
                return true;
            }

            return false;
        }

        return true;
    }

    /// <summary>
    /// 判断主机名是否只在内网有意义（不带点的单段名称，或 <c>.lan</c>、<c>.home.arpa</c> 等内网后缀）。
    /// 域名交给上游代理解析时本机无法复检解析结果，用它拦下明显指向代理所在内网的目标。
    /// </summary>
    /// <param name="asciiHost">已规范化的小写 ASCII 主机名。</param>
    /// <returns>属于内网名称返回 <see langword="true"/>。</returns>
    public static bool IsPrivateNetworkHostName(string asciiHost)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(asciiHost);
        return !asciiHost.Contains('.', StringComparison.Ordinal) ||
               IsBlockedLocalHostName(asciiHost) ||
               asciiHost.EndsWith(".lan", StringComparison.Ordinal) ||
               asciiHost.EndsWith(".home", StringComparison.Ordinal) ||
               asciiHost.EndsWith(".home.arpa", StringComparison.Ordinal) ||
               asciiHost.EndsWith(".corp", StringComparison.Ordinal) ||
               asciiHost.EndsWith(".intranet", StringComparison.Ordinal) ||
               asciiHost.EndsWith(".localdomain", StringComparison.Ordinal);
    }

    /// <summary>
    /// 检测十进制整数、八进制或十六进制变形 IP 主机（如 <c>2130706433</c>、<c>0x7f000001</c>、<c>0177.0.0.1</c>、<c>127.1</c>）。
    /// </summary>
    /// <param name="host">待检查主机字符串。</param>
    /// <returns>疑似数值/变形 IP 返回 <see langword="true"/>。</returns>
    public static bool IsObfuscatedNumericHost(string host)
    {
        if (string.IsNullOrEmpty(host))
        {
            return false;
        }

        var parts = host.TrimEnd('.').Split('.');
        if (parts.Length is < 1 or > 4)
        {
            return false;
        }

        foreach (var part in parts)
        {
            if (string.IsNullOrEmpty(part))
            {
                return false;
            }

            var isHex = part.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                        part.Length > 2 &&
                        part[2..].All(Uri.IsHexDigit);
            var isDigits = part.All(char.IsAsciiDigit);
            if (!isHex && !isDigits)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 识别本机、内网后缀及常见云元数据主机名。
    /// </summary>
    /// <param name="asciiHost">规范化小写 ASCII 主机名。</param>
    /// <returns>应拦截返回 <see langword="true"/>。</returns>
    private static bool IsBlockedLocalHostName(string asciiHost) =>
        asciiHost.Equals("localhost", StringComparison.Ordinal) ||
        asciiHost.EndsWith(".localhost", StringComparison.Ordinal) ||
        asciiHost.EndsWith(".local", StringComparison.Ordinal) ||
        asciiHost.EndsWith(".internal", StringComparison.Ordinal) ||
        asciiHost.Equals("metadata.google.internal", StringComparison.Ordinal) ||
        asciiHost.Equals("metadata", StringComparison.Ordinal) ||
        asciiHost.Equals("instance-data", StringComparison.Ordinal);

    /// <summary>
    /// 检查 URL 的 authority 段在路径开始前是否包含 <c>@</c> 字符。
    /// </summary>
    /// <param name="rawUrl">原始 URL。</param>
    /// <returns>存在返回 <see langword="true"/>。</returns>
    private static bool HasAtBeforePath(string rawUrl)
    {
        var sep = rawUrl.IndexOf("://", StringComparison.Ordinal);
        if (sep < 0)
        {
            return false;
        }

        var rest = rawUrl[(sep + 3)..];
        var end = rest.IndexOfAny(['/', '?', '#']);
        var authority = end >= 0 ? rest[..end] : rest;
        return authority.Contains('@', StringComparison.Ordinal);
    }
}
