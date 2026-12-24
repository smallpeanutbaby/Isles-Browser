using IslesBrowser.Core.Fingerprints;

namespace IslesBrowser.Core.Environments;

/// <summary>
/// 表示持久化于本地 SQLite 的可复用环境与细粒度指纹预设模板，支持新建环境时一键套用（包含默认分组、自定义指纹覆写、启动页与预置书签）。
/// </summary>
/// <param name="Id">模板唯一标识。</param>
/// <param name="Name">模板名称。</param>
/// <param name="Description">可选模板用途说明。</param>
/// <param name="DefaultGroupName">套用模板时的可选默认分组名。</param>
/// <param name="FingerprintOverrides">可选细粒度指纹覆写配置。</param>
/// <param name="StartupUrls">可选默认启动页 URL 列表。</param>
/// <param name="Bookmarks">可选预置书签列表。</param>
/// <param name="CreatedAt">创建时间（UTC）。</param>
/// <param name="UpdatedAt">最后更新时间（UTC）。</param>
/// <param name="ExtensionPaths">可选模板预置的本地已解压扩展目录列表。</param>
public sealed record ProfileTemplate(
    Guid Id,
    string Name,
    string? Description,
    string? DefaultGroupName,
    FingerprintOverrides? FingerprintOverrides,
    IReadOnlyList<string>? StartupUrls,
    IReadOnlyList<ProfileBookmark>? Bookmarks,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string>? ExtensionPaths = null);
