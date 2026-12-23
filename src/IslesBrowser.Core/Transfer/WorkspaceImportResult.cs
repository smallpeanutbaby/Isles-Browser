namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 描述口令加密备份包导入完成后的数量统计。
/// </summary>
/// <param name="ImportedProfiles">
/// 本次成功导入的浏览器环境数量。
/// </param>
/// <param name="ImportedProxies">
/// 本次成功导入的上游代理数量。
/// </param>
public sealed record WorkspaceImportResult(int ImportedProfiles, int ImportedProxies);
