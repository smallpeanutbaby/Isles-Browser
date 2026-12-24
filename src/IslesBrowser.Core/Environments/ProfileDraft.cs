using IslesBrowser.Core.Fingerprints;

namespace IslesBrowser.Core.Environments;

/// <summary>
/// 创建或更新浏览器环境时的输入草稿，提供字段归一化、长度与细粒度指纹覆写强校验。
/// </summary>
/// <param name="Name">
/// 环境名称（必填，去除首尾空白后最长 120 字符）。
/// </param>
/// <param name="GroupName">
/// 可选分组名（最长 60 字符）。
/// </param>
/// <param name="ProxyId">
/// 可选关联代理标识。
/// </param>
/// <param name="Notes">
/// 可选备注内容（最长 1000 字符）。
/// </param>
/// <param name="FingerprintOverrides">
/// 可选细粒度指纹覆写配置（为 <see langword="null"/> 或全空时回退至默认确定性指纹）。
/// </param>
/// <param name="StartupUrls">
/// 可选默认启动页 <c>http(s)://</c> URL 列表（最多 16 条）。
/// </param>
/// <param name="Bookmarks">
/// 可选预置书签列表（最多 200 条）。
/// </param>
/// <param name="ExtensionPaths">
/// 可选本地已解压扩展目录绝对路径列表（最多 20 条，启动时校验 <c>manifest.json</c> 后隔离挂载）。
/// </param>
public sealed record ProfileDraft(
    string Name,
    string? GroupName = null,
    Guid? ProxyId = null,
    string? Notes = null,
    FingerprintOverrides? FingerprintOverrides = null,
    IReadOnlyList<string>? StartupUrls = null,
    IReadOnlyList<ProfileBookmark>? Bookmarks = null,
    IReadOnlyList<string>? ExtensionPaths = null)
{
    /// <summary>
    /// 环境名称允许的最大字符数。
    /// </summary>
    public const int MaxNameLength = 120;

    /// <summary>
    /// 分组名允许的最大字符数。
    /// </summary>
    public const int MaxGroupLength = 60;

    /// <summary>
    /// 备注允许的最大字符数。
    /// </summary>
    public const int MaxNotesLength = 1000;

    /// <summary>
    /// 去除字段首尾空白并校验必填项、长度上限以及细粒度指纹覆写合法性。
    /// </summary>
    /// <returns>
    /// 归一化且通过校验的 <see cref="ProfileDraft"/> 实例。
    /// </returns>
    public ProfileDraft NormalizeAndValidate()
    {
        var name = (Name ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            throw new ArgumentException("Profile name cannot be empty.", nameof(Name));
        }

        if (name.Length > MaxNameLength)
        {
            throw new ArgumentException($"Profile name cannot exceed {MaxNameLength} characters.", nameof(Name));
        }

        var group = string.IsNullOrWhiteSpace(GroupName) ? null : GroupName.Trim();
        if (group is not null && group.Length > MaxGroupLength)
        {
            throw new ArgumentException($"Group name cannot exceed {MaxGroupLength} characters.", nameof(GroupName));
        }

        var notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();
        if (notes is not null && notes.Length > MaxNotesLength)
        {
            throw new ArgumentException($"Notes cannot exceed {MaxNotesLength} characters.", nameof(Notes));
        }

        var overrides = FingerprintOverrides?.NormalizeAndValidate();
        var startupUrls = ProfileStartupValidator.NormalizeStartupUrls(StartupUrls);
        var bookmarks = ProfileStartupValidator.NormalizeBookmarks(Bookmarks);
        var extensionPaths = ProfileExtensionValidator.NormalizeExtensionPaths(ExtensionPaths);
        return new ProfileDraft(name, group, ProxyId, notes, overrides, startupUrls, bookmarks, extensionPaths);
    }
}
