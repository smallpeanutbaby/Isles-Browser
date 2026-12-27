using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace IslesBrowser.Core.Proxies;

/// <summary>
/// 解析常见代理字符串格式：
/// <c>socks5://user:pass@host:port</c>、<c>socks5://host:port:user:pass</c>、<c>http://host:port</c>、
/// <c>host:port:user:pass</c>、<c>host:port</c> 以及带方括号的 IPv6 地址 <c>[2001:db8::1]:1080</c>。
/// </summary>
public static class ProxyParser
{
    /// <summary>
    /// 尝试将代理字符串解析并校验为 <see cref="ProxyDraft"/>。
    /// </summary>
    /// <param name="raw">
    /// 用户粘贴或导入的原始代理字符串。
    /// </param>
    /// <param name="draft">
    /// 解析成功时输出归一化后的代理草稿；失败时为 <see langword="null"/>。
    /// </param>
    /// <param name="error">
    /// 解析失败时输出人类可读的错误原因；成功时为 <see langword="null"/>。
    /// </param>
    /// <returns>
    /// 解析并校验成功返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    public static bool TryParse(string? raw, out ProxyDraft? draft, out string? error)
    {
        draft = null;
        error = null;

        var input = (raw ?? string.Empty).Trim();
        if (input.Length == 0)
        {
            error = "Proxy string is empty.";
            return false;
        }

        try
        {
            if (input.Contains("://", StringComparison.Ordinal))
            {
                if (TryParseUri(input, out draft, out error))
                {
                    return true;
                }

                if (TryParseSchemeDelimited(input, out draft, out var delimitedError, out var recognizedDelimited))
                {
                    error = null;
                    return true;
                }

                if (recognizedDelimited && !string.IsNullOrWhiteSpace(delimitedError))
                {
                    error = delimitedError;
                }

                return false;
            }

            return TryParseDelimited(input, out draft, out error);
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 解析带协议前缀的冒号分隔代理格式（如 <c>socks5://host:port:user:pass</c> 或 <c>http://[ipv6]:port:user:pass</c>），
    /// 拒绝含路径/查询/片段或重复凭据的歧义输入。
    /// </summary>
    /// <param name="input">
    /// 已去首尾空白的原始代理字符串。
    /// </param>
    /// <param name="draft">
    /// 解析成功时输出归一化后的代理草稿。
    /// </param>
    /// <param name="error">
    /// 识别为协议冒号格式但校验失败时的错误原因。
    /// </param>
    /// <param name="recognized">
    /// 若输入结构属于协议冒号四段格式（无论最终是否通过校验）则输出 <see langword="true"/>。
    /// </param>
    /// <returns>
    /// 解析并校验成功返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    private static bool TryParseSchemeDelimited(
        string input,
        out ProxyDraft? draft,
        out string? error,
        out bool recognized)
    {
        draft = null;
        error = null;
        recognized = false;

        var schemeSep = input.IndexOf("://", StringComparison.Ordinal);
        if (schemeSep <= 0)
        {
            return false;
        }

        var scheme = input[..schemeSep];
        if (!TryMapScheme(scheme, out var protocol))
        {
            return false;
        }

        var afterScheme = input[(schemeSep + 3)..];
        if (afterScheme.Length == 0 || afterScheme.IndexOfAny(['/', '?', '#']) >= 0 || afterScheme.Any(char.IsControl))
        {
            return false;
        }

        if (afterScheme.StartsWith('['))
        {
            var close = afterScheme.IndexOf(']', StringComparison.Ordinal);
            if (close <= 1 || close + 2 >= afterScheme.Length || afterScheme[close + 1] != ':')
            {
                return false;
            }

            var remainder = afterScheme[(close + 2)..];
            var restParts = remainder.Split(':');
            if (restParts.Length != 3)
            {
                return false;
            }

            recognized = true;
            var ipv6Host = afterScheme[1..close];
            if (!IPAddress.TryParse(ipv6Host, out var parsedIpv6) || parsedIpv6.AddressFamily != AddressFamily.InterNetworkV6)
            {
                error = "Bracketed proxy host must be a valid IPv6 address.";
                return false;
            }

            var portText = restParts[0];
            if (!TryParseStrictPort(portText, out var ipv6Port))
            {
                error = "Proxy port must be an explicit integer between 1 and 65535.";
                return false;
            }

            var username = restParts[1];
            var password = restParts[2];
            if (string.IsNullOrWhiteSpace(username) || username.Contains('@', StringComparison.Ordinal))
            {
                error = "Invalid proxy credentials in scheme://[ipv6]:port:user:pass format.";
                return false;
            }

            draft = new ProxyDraft($"[{ipv6Host}]:{ipv6Port}", protocol, ipv6Host, ipv6Port, username, password)
                .NormalizeAndValidate();
            return true;
        }

        var parts = afterScheme.Split(':');
        if (parts.Length != 4)
        {
            return false;
        }

        var host = parts[0];
        if (host.Length == 0 || host.Contains('@', StringComparison.Ordinal) || host.Contains('[', StringComparison.Ordinal) || host.Contains(']', StringComparison.Ordinal))
        {
            return false;
        }

        recognized = true;
        if (!TryParseStrictPort(parts[1], out var port))
        {
            error = "Proxy port must be an explicit integer between 1 and 65535.";
            return false;
        }

        var user = parts[2];
        var pass = parts[3];
        if (string.IsNullOrWhiteSpace(user) || user.Contains('@', StringComparison.Ordinal))
        {
            error = "Invalid proxy credentials in scheme://host:port:user:pass format.";
            return false;
        }

        draft = new ProxyDraft($"{host}:{port}", protocol, host, port, user, pass).NormalizeAndValidate();
        return true;
    }

    /// <summary>
    /// 将协议前缀映射为受支持的 <see cref="ProxyProtocol"/> 枚举值。
    /// </summary>
    /// <param name="scheme">协议名称（大小写不敏感）。</param>
    /// <param name="protocol">映射成功的协议枚举。</param>
    /// <returns>受支持的协议返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    private static bool TryMapScheme(string scheme, out ProxyProtocol protocol)
    {
        switch (scheme.ToLowerInvariant())
        {
            case "socks5":
            case "socks5h":
                protocol = ProxyProtocol.Socks5;
                return true;
            case "http":
                protocol = ProxyProtocol.Http;
                return true;
            case "https":
                protocol = ProxyProtocol.Https;
                return true;
            default:
                protocol = default;
                return false;
        }
    }

    /// <summary>
    /// 严格校验并解析 1–65535 的纯 ASCII 数字端口号。
    /// </summary>
    /// <param name="portText">原始端口文本。</param>
    /// <param name="port">解析成功的端口号。</param>
    /// <returns>合法端口返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    private static bool TryParseStrictPort(string portText, out int port)
    {
        port = 0;
        return portText.Length > 0 &&
               portText.All(char.IsAsciiDigit) &&
               int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
               port is >= 1 and <= 65535;
    }

    /// <summary>
    /// 解析带协议前缀（<c>scheme://...</c>）的代理 URI，强制要求显式端口并拒绝多余路径或查询参数。
    /// </summary>
    /// <param name="input">
    /// 已去首尾空白的代理 URI 文本。
    /// </param>
    /// <param name="draft">
    /// 解析成功时输出代理草稿。
    /// </param>
    /// <param name="error">
    /// 解析失败时输出错误原因。
    /// </param>
    /// <returns>
    /// 成功返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    private static bool TryParseUri(string input, out ProxyDraft? draft, out string? error)
    {
        draft = null;
        error = null;

        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri))
        {
            error = "Invalid proxy URI syntax.";
            return false;
        }

        if (!TryMapScheme(uri.Scheme, out var protocol))
        {
            error = $"Unsupported proxy scheme '{uri.Scheme}'. Use socks5, http, or https.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
            (uri.AbsolutePath.Length > 0 && uri.AbsolutePath != "/"))
        {
            error = "Proxy URI must not include a path, query string, or fragment.";
            return false;
        }

        if (!TryExtractExplicitPort(input, out var explicitPort, out var hasExplicitAt) || uri.Port != explicitPort)
        {
            error = "Proxy port must be specified explicitly (1-65535), with no extra path or query.";
            return false;
        }

        if (hasExplicitAt && string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "Proxy username must not be empty when '@' is present.";
            return false;
        }

        string? username = null;
        string? password = null;
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            try
            {
                var sep = uri.UserInfo.IndexOf(':', StringComparison.Ordinal);
                if (sep >= 0)
                {
                    username = Uri.UnescapeDataString(uri.UserInfo[..sep]);
                    password = Uri.UnescapeDataString(uri.UserInfo[(sep + 1)..]);
                }
                else
                {
                    username = Uri.UnescapeDataString(uri.UserInfo);
                }
            }
            catch (UriFormatException)
            {
                error = "Invalid percent-encoding in proxy credentials.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(username))
            {
                error = "Proxy username must not be empty when credentials are present.";
                return false;
            }
        }

        var host = uri.Host;
        draft = new ProxyDraft($"{host}:{explicitPort}", protocol, host, explicitPort, username, password).NormalizeAndValidate();
        return true;
    }

    /// <summary>
    /// 从代理 URI 的 authority 段严格提取显式端口号，拒绝省略端口（含自定义协议 <c>socks5://host</c> 与默认端口 <c>http://host</c>）。
    /// </summary>
    /// <param name="input">
    /// 原始 URI 文本。
    /// </param>
    /// <param name="port">
    /// 解析成功时输出显式端口号（1–65535）。
    /// </param>
    /// <param name="hasExplicitAt">
    /// 若 authority 段显式包含 <c>@</c> 分隔符（用于拦截 <c>scheme://@host:port</c> 空凭据），则输出 <see langword="true"/>。
    /// </param>
    /// <returns>
    /// 存在合法显式端口返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    private static bool TryExtractExplicitPort(string input, out int port, out bool hasExplicitAt)
    {
        port = 0;
        hasExplicitAt = false;
        var schemeSep = input.IndexOf("://", StringComparison.Ordinal);
        if (schemeSep < 0)
        {
            return false;
        }

        var afterScheme = input[(schemeSep + 3)..];
        var authorityEnd = afterScheme.IndexOfAny(['/', '?', '#']);
        if (authorityEnd >= 0)
        {
            var trailing = afterScheme[authorityEnd..];
            if (trailing != "/")
            {
                return false;
            }
        }

        var authority = authorityEnd >= 0 ? afterScheme[..authorityEnd] : afterScheme;

        var at = authority.LastIndexOf('@');
        hasExplicitAt = at >= 0;
        var hostPort = at >= 0 ? authority[(at + 1)..] : authority;
        if (hostPort.Length == 0)
        {
            return false;
        }

        string portText;
        if (hostPort.StartsWith('['))
        {
            var close = hostPort.IndexOf(']', StringComparison.Ordinal);
            if (close <= 1 || close + 2 > hostPort.Length || hostPort[close + 1] != ':')
            {
                return false;
            }

            var bracketed = hostPort[1..close];
            if (!IPAddress.TryParse(bracketed, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6)
            {
                return false;
            }

            portText = hostPort[(close + 2)..];
        }
        else
        {
            var firstColon = hostPort.IndexOf(':', StringComparison.Ordinal);
            var lastColon = hostPort.LastIndexOf(':');
            if (firstColon <= 0 || firstColon != lastColon || lastColon + 1 >= hostPort.Length)
            {
                return false;
            }

            portText = hostPort[(lastColon + 1)..];
        }

        return portText.Length > 0 &&
               portText.All(char.IsAsciiDigit) &&
               int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
               port is >= 1 and <= 65535;
    }

    /// <summary>
    /// 解析无协议前缀的冒号分隔代理格式（默认按 SOCKS5 协议处理）。
    /// </summary>
    /// <param name="input">
    /// 已去首尾空白的代理文本。
    /// </param>
    /// <param name="draft">
    /// 解析成功时输出代理草稿。
    /// </param>
    /// <param name="error">
    /// 解析失败时输出错误原因。
    /// </param>
    /// <returns>
    /// 成功返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    private static bool TryParseDelimited(string input, out ProxyDraft? draft, out string? error)
    {
        draft = null;
        error = null;

        string? username = null;
        string? password = null;
        var at = input.LastIndexOf('@');
        var endpoint = input;

        // user:pass@host:port 的 @ 之后必有端口冒号；没有时该 @ 属于 host:port:user:pass 中的密码。
        if (at > 0 && input.IndexOf(':', at) >= 0)
        {
            var creds = input[..at];
            endpoint = input[(at + 1)..];
            var sep = creds.IndexOf(':', StringComparison.Ordinal);
            if (sep >= 0)
            {
                username = creds[..sep];
                password = creds[(sep + 1)..];
            }
            else
            {
                username = creds;
            }
        }

        if (endpoint.StartsWith('['))
        {
            var close = endpoint.IndexOf(']', StringComparison.Ordinal);
            if (close <= 1 || close + 2 >= endpoint.Length || endpoint[close + 1] != ':')
            {
                error = "Invalid bracketed IPv6 proxy endpoint.";
                return false;
            }

            var ipv6Host = endpoint[1..close];
            if (!IPAddress.TryParse(ipv6Host, out var parsedIpv6) || parsedIpv6.AddressFamily != AddressFamily.InterNetworkV6)
            {
                error = "Bracketed proxy host must be a valid IPv6 address.";
                return false;
            }

            var remainder = endpoint[(close + 2)..];
            var restParts = remainder.Split(':');
            if (!int.TryParse(restParts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ipv6Port))
            {
                error = "Invalid proxy port.";
                return false;
            }

            if (restParts.Length == 3)
            {
                if (username is not null)
                {
                    error = "Proxy credentials specified twice.";
                    return false;
                }

                username = restParts[1];
                password = restParts[2];
            }
            else if (restParts.Length != 1)
            {
                error = "Expected [ipv6]:port or [ipv6]:port:user:pass.";
                return false;
            }

            draft = new ProxyDraft($"[{ipv6Host}]:{ipv6Port}", ProxyProtocol.Socks5, ipv6Host, ipv6Port, username, password)
                .NormalizeAndValidate();
            return true;
        }

        var parts = endpoint.Split(':');
        if (parts.Length is not (2 or 4))
        {
            error = "Expected host:port, host:port:user:pass, or scheme://[user:pass@]host:port.";
            return false;
        }

        var host = parts[0];
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            error = "Invalid proxy port.";
            return false;
        }

        if (parts.Length == 4)
        {
            if (username is not null)
            {
                error = "Proxy credentials specified twice.";
                return false;
            }

            username = parts[2];
            password = parts[3];
            if (username.Contains('@', StringComparison.Ordinal))
            {
                error = "Invalid proxy credentials in host:port:user:pass format.";
                return false;
            }
        }

        draft = new ProxyDraft($"{host}:{port}", ProxyProtocol.Socks5, host, port, username, password).NormalizeAndValidate();
        return true;
    }
}
