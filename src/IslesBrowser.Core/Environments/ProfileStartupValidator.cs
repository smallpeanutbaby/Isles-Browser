using System.Text;
using System.Text.Json;

namespace IslesBrowser.Core.Environments;

/// <summary>
/// 提供浏览器环境默认启动页 URL 列表与预置书签列表的统一归一化、安全校验及 NativeAOT 源生成序列化辅助方法。
/// 严格仅放行绝对 <c>http://</c> 与 <c>https://</c> 地址，拒绝控制字符与命令行开关注入。
/// </summary>
public static class ProfileStartupValidator
{
    /// <summary>单个环境允许配置的最大默认启动页数量。</summary>
    public const int MaxStartupUrls = 16;

    /// <summary>单个环境允许配置的最大预置书签数量。</summary>
    public const int MaxBookmarks = 200;

    /// <summary>单个启动 URL 允许的最大长度。</summary>
    public const int MaxUrlLength = 2048;

    /// <summary>
    /// 校验单个 URL 是否为无控制字符、不以 <c>-</c> 开头的合法绝对 <c>http://</c> 或 <c>https://</c> 地址。
    /// </summary>
    /// <param name="rawUrl">原始 URL 字符串。</param>
    /// <param name="paramName">参数名（用于异常信息）。</param>
    /// <returns>去首尾空白后的合法 URL。</returns>
    public static string ValidateHttpUrl(string? rawUrl, string paramName = "url")
    {
        var trimmed = (rawUrl ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("URL cannot be empty.", paramName);
        }

        if (trimmed.Length > MaxUrlLength)
        {
            throw new ArgumentException($"URL cannot exceed {MaxUrlLength} characters.", paramName);
        }

        if (trimmed.StartsWith('-'))
        {
            throw new ArgumentException("URL must not start with '-'.", paramName);
        }

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                throw new ArgumentException("URL must not contain whitespace or control characters.", paramName);
            }
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"URL '{trimmed}' must be an absolute http:// or https:// address.", paramName);
        }

        return trimmed;
    }

    /// <summary>
    /// 归一化、去重并校验启动页 URL 列表；空列表返回 <see langword="null"/>。
    /// </summary>
    /// <param name="urls">原始 URL 集合。</param>
    /// <returns>归一化后的只读 URL 列表，为空时返回 <see langword="null"/>。</returns>
    public static IReadOnlyList<string>? NormalizeStartupUrls(IReadOnlyList<string>? urls)
    {
        if (urls is null || urls.Count == 0)
        {
            return null;
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in urls)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var clean = ValidateHttpUrl(raw, nameof(urls));
            if (seen.Add(clean))
            {
                result.Add(clean);
                if (result.Count > MaxStartupUrls)
                {
                    throw new ArgumentException($"At most {MaxStartupUrls} startup URLs are allowed per profile.", nameof(urls));
                }
            }
        }

        return result.Count == 0 ? null : result;
    }

    /// <summary>
    /// 解析多行文本输入（每行一条 URL，忽略空行与 <c>#</c> 注释）为规范启动页 URL 列表。
    /// </summary>
    /// <param name="multilineText">多行 URL 文本。</param>
    /// <returns>归一化后的启动页列表，空文本返回 <see langword="null"/>。</returns>
    public static IReadOnlyList<string>? ParseStartupUrlsText(string? multilineText)
    {
        if (string.IsNullOrWhiteSpace(multilineText))
        {
            return null;
        }

        var lines = multilineText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var list = new List<string>();
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            list.Add(trimmed);
        }

        return NormalizeStartupUrls(list);
    }

    /// <summary>
    /// 归一化并校验预置书签列表；空列表返回 <see langword="null"/>。
    /// </summary>
    /// <param name="bookmarks">原始书签集合。</param>
    /// <returns>归一化后的只读书签列表，为空时返回 <see langword="null"/>。</returns>
    public static IReadOnlyList<ProfileBookmark>? NormalizeBookmarks(IReadOnlyList<ProfileBookmark>? bookmarks)
    {
        if (bookmarks is null || bookmarks.Count == 0)
        {
            return null;
        }

        if (bookmarks.Count > MaxBookmarks)
        {
            throw new ArgumentException($"At most {MaxBookmarks} bookmarks are allowed per profile.", nameof(bookmarks));
        }

        var result = new List<ProfileBookmark>(bookmarks.Count);
        foreach (var item in bookmarks)
        {
            if (item is null)
            {
                throw new ArgumentException("Bookmark entry cannot be null.", nameof(bookmarks));
            }

            result.Add(item.NormalizeAndValidate());
        }

        return result.Count == 0 ? null : result;
    }

    /// <summary>
    /// 解析多行书签文本（支持 <c>标题 | https://...</c> 或纯 <c>https://...</c> 格式，忽略空行与 <c>#</c> 注释）；
    /// 标题或分组中的 <c>|</c>、行首 <c>#</c> 与反斜杠可写作 <c>\|</c>、<c>\#</c>、<c>\\</c>。
    /// </summary>
    /// <param name="multilineText">多行书签文本。</param>
    /// <returns>归一化后的书签列表，空文本返回 <see langword="null"/>。</returns>
    public static IReadOnlyList<ProfileBookmark>? ParseBookmarksText(string? multilineText)
    {
        if (string.IsNullOrWhiteSpace(multilineText))
        {
            return null;
        }

        var lines = multilineText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var list = new List<ProfileBookmark>();
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var fields = SplitBookmarkFields(trimmed);
            if (fields.Count > 1)
            {
                list.Add(new ProfileBookmark(fields[0], fields[1], fields.Count > 2 ? fields[2] : null));
            }
            else
            {
                var validUrl = ValidateHttpUrl(fields[0], nameof(multilineText));
                var hostTitle = new Uri(validUrl).Host;
                list.Add(new ProfileBookmark(hostTitle, validUrl));
            }
        }

        return NormalizeBookmarks(list);
    }

    /// <summary>
    /// 将启动页 URL 列表格式化为每行一条的文本（供桌面表单无损回显）。
    /// </summary>
    /// <param name="urls">启动页列表。</param>
    /// <returns>换行分隔的文本，空列表返回空字符串。</returns>
    public static string FormatStartupUrlsText(IReadOnlyList<string>? urls) =>
        urls is null || urls.Count == 0 ? string.Empty : string.Join("\n", urls);

    /// <summary>
    /// 将预置书签列表格式化为每行一条 <c>标题 | URL</c>（或 <c>标题 | URL | 分组</c>）文本（供桌面表单无损回显）。
    /// </summary>
    /// <param name="bookmarks">书签列表。</param>
    /// <returns>换行分隔的书签文本，空列表返回空字符串。</returns>
    public static string FormatBookmarksText(IReadOnlyList<ProfileBookmark>? bookmarks)
    {
        if (bookmarks is null || bookmarks.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(
            "\n",
            bookmarks.Select(b => string.IsNullOrWhiteSpace(b.Folder)
                ? $"{EscapeBookmarkField(b.Title)} | {EscapeBookmarkField(b.Url)}"
                : $"{EscapeBookmarkField(b.Title)} | {EscapeBookmarkField(b.Url)} | {EscapeBookmarkField(b.Folder)}"));
    }

    /// <summary>
    /// 按未转义的 <c>|</c> 将书签行拆分为至多三个字段并还原转义字符；其余位置的反斜杠按原文保留。
    /// </summary>
    /// <param name="line">已去除首尾空白的非空书签行。</param>
    /// <returns>一至三个已去除首尾空白的字段。</returns>
    private static List<string> SplitBookmarkFields(string line)
    {
        var fields = new List<string>(3);
        var current = new StringBuilder(line.Length);
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '\\' && i + 1 < line.Length && (line[i + 1] is '\\' or '|' or '#'))
            {
                i++;
                current.Append(line[i]);
            }
            else if (ch == '|' && fields.Count < 2)
            {
                fields.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }

        fields.Add(current.ToString().Trim());
        return fields;
    }

    /// <summary>
    /// 转义书签字段中会被解析为分隔符、注释或换行的字符。
    /// </summary>
    /// <param name="value">字段原文。</param>
    /// <returns>可安全写入单行书签文本的字段。</returns>
    private static string EscapeBookmarkField(string value)
    {
        var escaped = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal)
            .ReplaceLineEndings(" ");
        return escaped.StartsWith('#') ? "\\" + escaped : escaped;
    }

    /// <summary>将启动页列表序列化为紧凑 JSON（为空时返回 <see langword="null"/>）。</summary>
    /// <param name="urls">启动页列表。</param>
    /// <returns>JSON 字符串或 <see langword="null"/>。</returns>
    public static string? SerializeStartupUrls(IReadOnlyList<string>? urls)
    {
        var clean = NormalizeStartupUrls(urls);
        return clean is null ? null : JsonSerializer.Serialize(clean.ToList(), ProfileExtrasJsonContext.Default.ListString);
    }

    /// <summary>从 JSON 文本反序列化并校验启动页列表。</summary>
    /// <param name="json">数据库存储的 JSON 文本。</param>
    /// <returns>启动页列表或 <see langword="null"/>。</returns>
    public static IReadOnlyList<string>? DeserializeStartupUrls(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        var parsed = JsonSerializer.Deserialize(json, ProfileExtrasJsonContext.Default.ListString);
        return NormalizeStartupUrls(parsed);
    }

    /// <summary>将书签列表序列化为紧凑 JSON（为空时返回 <see langword="null"/>）。</summary>
    /// <param name="bookmarks">书签列表。</param>
    /// <returns>JSON 字符串或 <see langword="null"/>。</returns>
    public static string? SerializeBookmarks(IReadOnlyList<ProfileBookmark>? bookmarks)
    {
        var clean = NormalizeBookmarks(bookmarks);
        return clean is null ? null : JsonSerializer.Serialize(clean.ToList(), ProfileExtrasJsonContext.Default.ListProfileBookmark);
    }

    /// <summary>从 JSON 文本反序列化并校验书签列表。</summary>
    /// <param name="json">数据库存储的 JSON 文本。</param>
    /// <returns>书签列表或 <see langword="null"/>。</returns>
    public static IReadOnlyList<ProfileBookmark>? DeserializeBookmarks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        var parsed = JsonSerializer.Deserialize(json, ProfileExtrasJsonContext.Default.ListProfileBookmark);
        return NormalizeBookmarks(parsed);
    }
}
