using IslesBrowser.Core.Fingerprints;

namespace IslesBrowser.Core.Environments;

/// <summary>
/// 表示一个本地隔离的浏览器环境（Profile）。
/// </summary>
/// <param name="Id">
/// 环境唯一标识，同时用作本机资料目录名。
/// </param>
/// <param name="Name">
/// 环境显示名称。
/// </param>
/// <param name="GroupName">
/// 可选分组名，用于列表归类与筛选。
/// </param>
/// <param name="ProxyId">
/// 关联的代理服务器标识；为 <see langword="null"/> 时表示直连。
/// </param>
/// <param name="Notes">
/// 可选备注说明。
/// </param>
/// <param name="CreatedAt">
/// 环境创建时间（UTC）。
/// </param>
/// <param name="UpdatedAt">
/// 环境最后修改时间（UTC）。
/// </param>
/// <param name="FingerprintOverrides">
/// 可选细粒度指纹微调覆写配置；为 <see langword="null"/> 时完全使用基于环境 ID 的确定性默认指纹。
/// </param>
/// <param name="StartupUrls">
/// 可选每次启动时自动打开的默认 <c>http(s)://</c> 启动页 URL 列表。
/// </param>
/// <param name="Bookmarks">
/// 可选预置书签列表（启动前非破坏性同步至该环境隔离目录的 Chromium <c>Default/Bookmarks</c>）。
/// </param>
/// <param name="ExtensionPaths">
/// 可选该环境专属的本地已解压浏览器扩展目录列表（启动时通过 <c>--disable-extensions-except</c> 与 <c>--load-extension</c> 隔离挂载）。
/// </param>
public sealed record BrowserProfile(
    Guid Id,
    string Name,
    string? GroupName,
    Guid? ProxyId,
    string? Notes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    FingerprintOverrides? FingerprintOverrides = null,
    IReadOnlyList<string>? StartupUrls = null,
    IReadOnlyList<ProfileBookmark>? Bookmarks = null,
    IReadOnlyList<string>? ExtensionPaths = null);
