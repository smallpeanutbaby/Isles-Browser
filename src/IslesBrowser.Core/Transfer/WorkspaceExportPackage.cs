namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 表示一次完整工作区备份（浏览器环境列表 + 代理池列表）的明文载荷结构（落盘前由 <see cref="BackupArchiveCrypto"/> 加密）。
/// </summary>
/// <param name="SchemaVersion">
/// 备份包格式版本号（当前固定为 1）。
/// </param>
/// <param name="ExportedAt">
/// 备份导出的 UTC 时间戳。
/// </param>
/// <param name="Proxies">
/// 导出的代理记录列表。
/// </param>
/// <param name="Profiles">
/// 导出的浏览器环境记录列表。
/// </param>
public sealed record WorkspaceExportPackage(
    int SchemaVersion,
    DateTimeOffset ExportedAt,
    IReadOnlyList<ProxyTransferRecord> Proxies,
    IReadOnlyList<ProfileTransferRecord> Profiles)
{
    /// <summary>
    /// 当前备份载荷格式版本号。
    /// </summary>
    public const int CurrentSchemaVersion = 1;
}
