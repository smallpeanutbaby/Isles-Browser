namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 批量删除浏览器环境的逐项结果。
/// </summary>
/// <param name="Deleted">
/// 已从列表删除的环境数量（包含资料目录没能清理干净的环境）。
/// </param>
/// <param name="SkippedRunning">
/// 因正在运行或启动中而跳过的环境数量。
/// </param>
/// <param name="Failures">
/// 删除失败、仍保留在列表中的环境及其失败原因。
/// </param>
/// <param name="DiskCleanupErrors">
/// 已从列表删除但本地资料目录清理失败的环境及其失败原因，可逐个重试清理。
/// </param>
public sealed record BulkProfileDeleteResult(
    int Deleted,
    int SkippedRunning,
    IReadOnlyDictionary<Guid, string> Failures,
    IReadOnlyDictionary<Guid, string> DiskCleanupErrors);
