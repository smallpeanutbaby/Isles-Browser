using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Environments;

/// <summary>
/// 表示单个浏览器环境的预置书签条目，启动时可非破坏性写入 Chromium 隔离资料目录的 <c>Default/Bookmarks</c> 文件。
/// </summary>
/// <param name="Title">书签显示名称（必填，最长 200 字符）。</param>
/// <param name="Url">书签目标绝对 <c>http://</c> 或 <c>https://</c> URL（最长 2048 字符）。</param>
/// <param name="Folder">可选书签子目录名称（为空时默认归入书签栏 <c>Isles Presets</c> 文件夹，最长 60 字符）。</param>
public sealed record ProfileBookmark(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("folder")] string? Folder = null)
{
    /// <summary>书签标题最大字符数。</summary>
    public const int MaxTitleLength = 200;

    /// <summary>书签 URL 最大字符数。</summary>
    public const int MaxUrlLength = 2048;

    /// <summary>书签子目录名最大字符数。</summary>
    public const int MaxFolderLength = 60;

    /// <summary>
    /// 归一化并校验书签标题、URL 与可选子目录名称，严格拒绝非 <c>http(s)://</c> 协议或含控制字符的输入。
    /// </summary>
    /// <returns>归一化并通过校验的 <see cref="ProfileBookmark"/>。</returns>
    public ProfileBookmark NormalizeAndValidate()
    {
        var title = (Title ?? string.Empty).Trim();
        if (title.Length == 0)
        {
            throw new ArgumentException("Bookmark title cannot be empty.", nameof(Title));
        }

        if (title.Length > MaxTitleLength)
        {
            throw new ArgumentException($"Bookmark title cannot exceed {MaxTitleLength} characters.", nameof(Title));
        }

        var url = ProfileStartupValidator.ValidateHttpUrl(Url, nameof(Url));
        var folder = string.IsNullOrWhiteSpace(Folder) ? null : Folder.Trim();
        if (folder is not null && folder.Length > MaxFolderLength)
        {
            throw new ArgumentException($"Bookmark folder cannot exceed {MaxFolderLength} characters.", nameof(Folder));
        }

        return new ProfileBookmark(title, url, folder);
    }
}
