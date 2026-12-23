using IslesBrowser.Core.Proxies;

namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 解析多行批量代理输入文本（每行一条代理，自动跳过空行与 <c>#</c> 注释行），不因单行错误中断整批解析。
/// </summary>
public static class BatchProxyParser
{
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
        if (string.IsNullOrEmpty(rawText))
        {
            return new BatchProxyParseResult([], [], 0);
        }

        var valid = new List<ProxyDraft>();
        var errors = new List<BatchProxyLineError>();
        var skipped = 0;

        var lines = rawText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                skipped++;
                continue;
            }

            if (ProxyParser.TryParse(trimmed, out var draft, out var error) && draft is not null)
            {
                valid.Add(draft);
            }
            else
            {
                errors.Add(new BatchProxyLineError(i + 1, RedactLine(trimmed), error ?? "Invalid proxy syntax."));
            }
        }

        return new BatchProxyParseResult(valid, errors, skipped);
    }

    /// <summary>
    /// 对错误提示中的原始代理行进行凭据脱敏，避免界面错误列表回显明文密码。
    /// </summary>
    /// <param name="line">
    /// 原始单行文本。
    /// </param>
    /// <returns>
    /// 脱敏后的展示片段。
    /// </returns>
    private static string RedactLine(string line)
    {
        var atIdx = line.IndexOf('@', StringComparison.Ordinal);
        if (atIdx > 0)
        {
            var schemeIdx = line.IndexOf("://", StringComparison.Ordinal);
            var prefix = schemeIdx >= 0 ? line[..(schemeIdx + 3)] : string.Empty;
            return $"{prefix}***@{line[(atIdx + 1)..]}";
        }

        var colonParts = line.Split(':');
        if (colonParts.Length == 4 && !line.Contains('[', StringComparison.Ordinal))
        {
            return $"{colonParts[0]}:{colonParts[1]}:{colonParts[2]}:***";
        }

        return line.Length > 64 ? line[..64] + "..." : line;
    }
}
