using System.Net;
using System.Net.Sockets;
using IslesBrowser.Core.Proxies;

namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 解析多行批量代理输入文本（每行一条代理，自动跳过空行与 <c>#</c> 注释行），不因单行错误中断整批解析。
/// 强制限制输入总长度、最大行数与单行长度，并在无法安全识别结构时自动隐藏原始内容以防止回显明文凭据。
/// </summary>
public static class BatchProxyParser
{
    /// <summary>
    /// 允许单次批量解析的最大输入字符数上限（2 MiB）。
    /// </summary>
    public const int MaxRawTextChars = 2 * 1024 * 1024;

    /// <summary>
    /// 允许单次批量解析的最大有效/非空行数上限。
    /// </summary>
    public const int MaxLineCount = 10_000;

    /// <summary>
    /// 单行代理文本的最大允许字符长度。
    /// </summary>
    public const int MaxLineLength = 2048;

    private const string RedactedPlaceholder = "[redacted malformed proxy]";

    /// <summary>
    /// 逐行解析代理文本并返回全部有效草稿与失败行明细。
    /// </summary>
    /// <param name="rawText">
    /// 多行代理输入文本。
    /// </param>
    /// <returns>
    /// 包含有效代理草稿、错误行与跳过行数的 <see cref="BatchProxyParseResult"/>。
    /// </returns>
    public static BatchProxyParseResult ParseLines(string? rawText)
    {
        var (entries, errors, skipped) = ParseEntries(rawText);
        var drafts = new List<ProxyDraft>(entries.Count);
        foreach (var entry in entries)
        {
            drafts.Add(entry.Draft);
        }

        return new BatchProxyParseResult(drafts, errors, skipped);
    }

    /// <summary>
    /// 逐行解析代理文本并返回携带原始 1-based 行号的有效条目、错误列表与跳过行数。
    /// </summary>
    /// <param name="rawText">
    /// 多行代理输入文本。
    /// </param>
    /// <returns>
    /// 包含带行号有效条目、错误行明细与跳过行数的元组。
    /// </returns>
    public static (IReadOnlyList<BatchProxyParsedEntry> ValidEntries, IReadOnlyList<BatchProxyLineError> Errors, int SkippedLines) ParseEntries(string? rawText)
    {
        if (string.IsNullOrEmpty(rawText))
        {
            return ([], [], 0);
        }

        if (rawText.Length > MaxRawTextChars)
        {
            return ([], [new BatchProxyLineError(1, RedactedPlaceholder, $"Batch input exceeds maximum allowed size ({MaxRawTextChars} characters).")], 0);
        }

        var valid = new List<BatchProxyParsedEntry>();
        var errors = new List<BatchProxyLineError>();
        var skipped = 0;
        var lineNumber = 0;
        var nonSkipped = 0;

        using var reader = new StringReader(rawText);
        while (reader.ReadLine() is string rawLine)
        {
            lineNumber++;
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                skipped++;
                continue;
            }

            nonSkipped++;
            if (nonSkipped > MaxLineCount)
            {
                errors.Add(new BatchProxyLineError(lineNumber, RedactedPlaceholder, $"Batch input exceeds maximum allowed line count ({MaxLineCount})."));
                break;
            }

            if (trimmed.Length > MaxLineLength)
            {
                errors.Add(new BatchProxyLineError(lineNumber, RedactedPlaceholder, $"Line exceeds maximum allowed length ({MaxLineLength} characters)."));
                continue;
            }

            if (ProxyParser.TryParse(trimmed, out var draft, out var error) && draft is not null)
            {
                valid.Add(new BatchProxyParsedEntry(lineNumber, draft));
            }
            else
            {
                errors.Add(new BatchProxyLineError(lineNumber, RedactLine(trimmed), error ?? "Invalid proxy syntax."));
            }
        }

        return (valid, errors, skipped);
    }

    /// <summary>
    /// 对错误提示中的原始代理行执行严格 Fail-Closed 的凭据脱敏：仅在能无歧义识别合法协议头与主机端口结构时保留非敏感骨架，
    /// 其余任意可能包含凭据片段（如密码中含 <c>://</c>、<c>@</c>、多段冒号或异常 IPv6）的错行一律整行替换为占位文本。
    /// </summary>
    /// <param name="line">
    /// 原始单行文本。
    /// </param>
    /// <returns>
    /// 脱敏后的展示片段。
    /// </returns>
    private static string RedactLine(string line)
    {
        var schemePrefix = string.Empty;
        var body = line;
        var schemePos = line.IndexOf("://", StringComparison.Ordinal);
        if (schemePos >= 0)
        {
            var scheme = line[..schemePos];
            var rest = line[(schemePos + 3)..];

            // 仅接受位于行首且严格满足 RFC 3986 语法的简短协议名，并禁止剩余部分再次出现 "://"（防止密码含 "://" 时泄露前缀）。
            if (!IsSafeSchemeToken(scheme) || rest.Contains("://", StringComparison.Ordinal))
            {
                return RedactedPlaceholder;
            }

            schemePrefix = line[..(schemePos + 3)];
            body = rest;
        }

        var lastAtIdx = body.LastIndexOf('@');
        if (lastAtIdx >= 0)
        {
            var credsPart = body[..lastAtIdx];
            var hostPart = body[(lastAtIdx + 1)..];

            // 若 @ 之前已包含多个冒号、另一个 @、方括号或 URI 分隔符，或尾部不是干净的 host:port，整行脱敏防止泄露半截密码。
            if (CountChar(credsPart, ':') >= 2 ||
                credsPart.Contains('@', StringComparison.Ordinal) ||
                credsPart.Contains('[', StringComparison.Ordinal) ||
                credsPart.Contains(']', StringComparison.Ordinal) ||
                credsPart.Contains('/', StringComparison.Ordinal) ||
                credsPart.Contains('?', StringComparison.Ordinal) ||
                credsPart.Contains('#', StringComparison.Ordinal) ||
                !IsSafeHostTailPreview(hostPart))
            {
                return RedactedPlaceholder;
            }

            return $"{schemePrefix}***@{hostPart}";
        }

        if (body.Contains('[', StringComparison.Ordinal) ||
            body.Contains(']', StringComparison.Ordinal) ||
            body.Contains('/', StringComparison.Ordinal) ||
            body.Contains('?', StringComparison.Ordinal) ||
            body.Contains('#', StringComparison.Ordinal))
        {
            return RedactedPlaceholder;
        }

        var colonCount = CountChar(body, ':');
        if (colonCount >= 2)
        {
            return RedactedPlaceholder;
        }

        if (colonCount == 1)
        {
            var colonIdx = body.IndexOf(':', StringComparison.Ordinal);
            var hostSegment = body[..colonIdx];
            var afterColon = body[(colonIdx + 1)..];
            if (hostSegment.Length == 0 ||
                hostSegment.Any(char.IsWhiteSpace) ||
                afterColon.Length == 0 ||
                !ushort.TryParse(afterColon, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsedPort) ||
                parsedPort == 0)
            {
                return RedactedPlaceholder;
            }
        }

        var display = $"{schemePrefix}{body}";
        return display.Length > 48 ? display[..48] + "..." : display;
    }

    /// <summary>
    /// 严格判断协议头前缀是否符合 <c>[A-Za-z][A-Za-z0-9+.-]{0,15}</c>（不含冒号、空白、斜杠或凭据字符）。
    /// </summary>
    /// <param name="scheme">待检协议前缀。</param>
    /// <returns>满足严格协议名语法返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    private static bool IsSafeSchemeToken(string scheme)
    {
        if (scheme.Length is 0 or > 16 || !char.IsAsciiLetter(scheme[0]))
        {
            return false;
        }

        for (var i = 1; i < scheme.Length; i++)
        {
            var ch = scheme[i];
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('+' or '-' or '.'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 判断 <c>@</c> 之后的主机端口片段是否不含空白、路径或可疑额外凭据分隔符，适合作为安全预览展示。
    /// </summary>
    /// <param name="tail">
    /// <c>@</c> 之后的尾部片段。
    /// </param>
    /// <returns>
    /// 可安全展示返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    private static bool IsSafeHostTailPreview(string tail)
    {
        if (string.IsNullOrEmpty(tail) || tail.Length > 64)
        {
            return false;
        }

        foreach (var ch in tail)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch) || ch == '@' || ch == '/' || ch == '?' || ch == '#')
            {
                return false;
            }
        }

        if (tail.StartsWith('['))
        {
            var closeIdx = tail.IndexOf(']');
            if (closeIdx <= 1)
            {
                return false;
            }

            var bracketedHost = tail[1..closeIdx];
            if (!IPAddress.TryParse(bracketedHost, out var ipv6) || ipv6.AddressFamily != AddressFamily.InterNetworkV6)
            {
                return false;
            }

            var afterBracket = tail[(closeIdx + 1)..];
            if (afterBracket.Length < 2 || afterBracket[0] != ':' || CountChar(afterBracket, ':') != 1)
            {
                return false;
            }

            var ipv6PortText = afterBracket[1..];
            return ipv6PortText.All(char.IsAsciiDigit) &&
                   int.TryParse(ipv6PortText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ipv6Port) &&
                   ipv6Port is >= 1 and <= 65535;
        }

        if (tail.Contains('[', StringComparison.Ordinal) ||
            tail.Contains(']', StringComparison.Ordinal) ||
            CountChar(tail, ':') != 1)
        {
            return false;
        }

        var tailColon = tail.IndexOf(':', StringComparison.Ordinal);
        if (tailColon <= 0 || tailColon + 1 >= tail.Length)
        {
            return false;
        }

        var hostSegment = tail[..tailColon];
        if (!IPAddress.TryParse(hostSegment, out _) && Uri.CheckHostName(hostSegment) == UriHostNameType.Unknown)
        {
            return false;
        }

        var portText = tail[(tailColon + 1)..];
        return portText.All(char.IsAsciiDigit) &&
               int.TryParse(portText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port) &&
               port is >= 1 and <= 65535;
    }

    /// <summary>
    /// 统计字符串中指定字符的出现次数。
    /// </summary>
    /// <param name="text">目标字符串。</param>
    /// <param name="target">目标字符。</param>
    /// <returns>出现次数。</returns>
    private static int CountChar(string text, char target)
    {
        var count = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == target)
            {
                count++;
            }
        }

        return count;
    }
}
