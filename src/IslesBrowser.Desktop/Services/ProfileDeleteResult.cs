using IslesBrowser.Core.Environments;

namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 删除浏览器环境操作的返回结果。
/// </summary>
/// <param name="Status">
/// 删除结果状态。
/// </param>
/// <param name="UpdatedProfiles">
/// 删除成功后的最新环境列表；被拒绝时为 <see langword="null"/>。
/// </param>
/// <param name="DiskCleanupError">
/// 数据库记录已删但本地磁盘隔离目录清理失败时的错误详情（成功清理或目录不存在时为 <see langword="null"/>）。
/// </param>
public sealed record ProfileDeleteResult(
    ProfileDeleteStatus Status,
    IReadOnlyList<BrowserProfile>? UpdatedProfiles = null,
    string? DiskCleanupError = null);
