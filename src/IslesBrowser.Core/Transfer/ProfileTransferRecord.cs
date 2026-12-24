using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;

namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 用于口令加密备份包序列化与跨机迁移的浏览器环境记录模型。
/// </summary>
/// <param name="Id">
/// 原始环境唯一标识。
/// </param>
/// <param name="Name">
/// 环境显示名称。
/// </param>
/// <param name="GroupName">
/// 可选分组名。
/// </param>
/// <param name="ProxyId">
/// 可选绑定的原始代理标识（导入时会映射为新入库代理的新 ID）。
/// </param>
/// <param name="Notes">
/// 可选备注信息。
/// </param>
/// <param name="FingerprintOverrides">
/// 可选细粒度指纹覆写配置（兼容旧版未包含该字段的备份归档）。
/// </param>
/// <param name="StartupUrls">
/// 可选默认启动页 URL 列表（兼容旧版未包含该字段的备份归档）。
/// </param>
/// <param name="Bookmarks">
/// 可选预置书签列表（兼容旧版未包含该字段的备份归档）。
/// </param>
/// <param name="ExtensionPaths">
/// 可选本地已解压扩展目录列表（兼容旧版未包含该字段的备份归档）。
/// </param>
public sealed record ProfileTransferRecord(
    Guid Id,
    string Name,
    string? GroupName,
    Guid? ProxyId,
    string? Notes,
    FingerprintOverrides? FingerprintOverrides = null,
    IReadOnlyList<string>? StartupUrls = null,
    IReadOnlyList<ProfileBookmark>? Bookmarks = null,
    IReadOnlyList<string>? ExtensionPaths = null);
