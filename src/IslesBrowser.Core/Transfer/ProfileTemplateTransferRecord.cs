using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;

namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 用于口令加密备份包跨机迁移的环境与指纹模板记录模型。
/// </summary>
/// <param name="Id">原始模板唯一标识。</param>
/// <param name="Name">模板名称。</param>
/// <param name="Description">可选说明。</param>
/// <param name="DefaultGroupName">可选默认分组名。</param>
/// <param name="FingerprintOverrides">可选细粒度指纹覆写配置。</param>
/// <param name="StartupUrls">可选默认启动页 URL 列表。</param>
/// <param name="Bookmarks">可选预置书签列表。</param>
/// <param name="ExtensionPaths">可选模板预置的本地已解压扩展目录列表。</param>
public sealed record ProfileTemplateTransferRecord(
    Guid Id,
    string Name,
    string? Description,
    string? DefaultGroupName,
    FingerprintOverrides? FingerprintOverrides = null,
    IReadOnlyList<string>? StartupUrls = null,
    IReadOnlyList<ProfileBookmark>? Bookmarks = null,
    IReadOnlyList<string>? ExtensionPaths = null);
