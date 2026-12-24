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
public sealed record BrowserProfile(
    Guid Id,
    string Name,
    string? GroupName,
    Guid? ProxyId,
    string? Notes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    FingerprintOverrides? FingerprintOverrides = null);
