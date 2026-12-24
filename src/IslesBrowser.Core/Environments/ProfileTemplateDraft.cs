using IslesBrowser.Core.Fingerprints;

namespace IslesBrowser.Core.Environments;

/// <summary>
/// 创建或更新环境指纹模板时的输入草稿，负责长度、指纹覆写、启动页与书签的 Fail-Closed 校验。
/// </summary>
/// <param name="Name">模板名称（必填，最长 120 字符）。</param>
/// <param name="Description">可选说明（最长 500 字符）。</param>
/// <param name="DefaultGroupName">可选默认分组名（最长 60 字符）。</param>
/// <param name="FingerprintOverrides">可选细粒度指纹覆写配置。</param>
/// <param name="StartupUrls">可选默认启动页 URL 列表。</param>
/// <param name="Bookmarks">可选预置书签列表。</param>
/// <param name="ExtensionPaths">可选模板预置的本地已解压扩展目录绝对路径列表。</param>
public sealed record ProfileTemplateDraft(
    string Name,
    string? Description = null,
    string? DefaultGroupName = null,
    FingerprintOverrides? FingerprintOverrides = null,
    IReadOnlyList<string>? StartupUrls = null,
    IReadOnlyList<ProfileBookmark>? Bookmarks = null,
    IReadOnlyList<string>? ExtensionPaths = null)
{
    /// <summary>模板说明允许的最大字符数。</summary>
    public const int MaxDescriptionLength = 500;

    /// <summary>
    /// 归一化并强校验模板全部字段。
    /// </summary>
    /// <returns>归一化后的合法模板草稿。</returns>
    public ProfileTemplateDraft NormalizeAndValidate()
    {
        var name = (Name ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            throw new ArgumentException("Template name cannot be empty.", nameof(Name));
        }

        if (name.Length > ProfileDraft.MaxNameLength)
        {
            throw new ArgumentException($"Template name cannot exceed {ProfileDraft.MaxNameLength} characters.", nameof(Name));
        }

        var desc = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim();
        if (desc is not null && desc.Length > MaxDescriptionLength)
        {
            throw new ArgumentException($"Template description cannot exceed {MaxDescriptionLength} characters.", nameof(Description));
        }

        var group = string.IsNullOrWhiteSpace(DefaultGroupName) ? null : DefaultGroupName.Trim();
        if (group is not null && group.Length > ProfileDraft.MaxGroupLength)
        {
            throw new ArgumentException($"Default group name cannot exceed {ProfileDraft.MaxGroupLength} characters.", nameof(DefaultGroupName));
        }

        var overrides = FingerprintOverrides?.NormalizeAndValidate();
        var startupUrls = ProfileStartupValidator.NormalizeStartupUrls(StartupUrls);
        var bookmarks = ProfileStartupValidator.NormalizeBookmarks(Bookmarks);
        var extensionPaths = ProfileExtensionValidator.NormalizeExtensionPaths(ExtensionPaths);
        return new ProfileTemplateDraft(name, desc, group, overrides, startupUrls, bookmarks, extensionPaths);
    }
}
