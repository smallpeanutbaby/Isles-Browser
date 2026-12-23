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
    /// 对错误提示中的原始代理行执行安全保守的凭据脱敏：任何可能含认证凭据或结构歧义（如 IPv6、多段冒号、残缺 URI）的错行均自动隐藏敏感段，绝不回显明文密码。
    /// </summary>
    /// <param name="line">
    /// 原始单行文本。
    /// </param>
    /// <returns>
    /// 脱敏后的展示片段。
    /// </returns>
    private static string RedactLine(string line)
    {
        var lastAtIdx = line.LastIndexOf('@');
        if (lastAtIdx >= 0)
        {
            var schemeIdx = line.IndexOf("://", StringComparison.Ordinal);
            var prefix = schemeIdx >= 0 && schemeIdx < lastAtIdx ? line[..(schemeIdx + 3)] : string.Empty;
            var hostPart = line[(lastAtIdx + 1)..];
            return IsSafeHostTailPreview(hostPart)
                ? $"{prefix}***@{hostPart}"
                : $"{prefix}***@[redacted]";
        }

        var colonCount = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == ':')
            {
                colonCount++;
            }
        }

        var schemePos = line.IndexOf("://", StringComparison.Ordinal);
        if (schemePos >= 0)
        {
            // 若协议后包含方括号、路径、多个冒号，或单个冒号后不是纯数字端口（例如漏写 @ 的 socks5://user:pass），保守隐藏整行内容。
            var afterScheme = line[(schemePos + 3)..];
            if (afterScheme.Contains('[', StringComparison.Ordinal) ||
                afterScheme.Contains(']', StringComparison.Ordinal) ||
                afterScheme.Contains('/', StringComparison.Ordinal))
            {
                return RedactedPlaceholder;
            }

            var colonsAfterScheme = CountChar(afterScheme, ':');
            if (colonsAfterScheme >= 2)
            {
                return RedactedPlaceholder;
            }

            if (colonsAfterScheme == 1)
            {
                var colonIdx = afterScheme.IndexOf(':', StringComparison.Ordinal);
                var afterColon = afterScheme[(colonIdx + 1)..];
                if (afterColon.Length == 0 || !ushort.TryParse(afterColon, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
                {
                    return RedactedPlaceholder;
                }
            }
        }
        else if (colonCount >= 2 || line.Contains('[', StringComparison.Ordinal) || line.Contains(']', StringComparison.Ordinal))
        {
            // 可能是 host:port:user:pass、密码含冒号、或含方括号的异常 IPv6 凭据行，一律隐藏原始内容以防泄密。
            return RedactedPlaceholder;
        }
        else if (colonCount == 1)
        {
            // 无协议单冒号行若右侧非纯数字端口（如误粘贴 user:pass），保守隐藏。
            var colonIdx = line.IndexOf(':', StringComparison.Ordinal);
            var afterColon = line[(colonIdx + 1)..];
            if (afterColon.Length == 0 || !ushort.TryParse(afterColon, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
            {
                return RedactedPlaceholder;
            }
        }

        return line.Length > 48 ? line[..48] + "..." : line;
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

            var afterBracket = tail[(closeIdx + 1)..];
            return afterBracket.Length == 0 || (afterBracket[0] == ':' && CountChar(afterBracket, ':') == 1);
        }

        return !tail.Contains('[', StringComparison.Ordinal)
            && !tail.Contains(']', StringComparison.Ordinal)
            && CountChar(tail, ':') <= 1;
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
