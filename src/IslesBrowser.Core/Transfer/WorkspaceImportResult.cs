namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 描述口令加密备份包导入完成后的数量统计与身份变化。
/// </summary>
/// <param name="ImportedProfiles">
/// 本次成功导入的浏览器环境数量。
/// </param>
/// <param name="ImportedProxies">
/// 本次成功导入的上游代理数量。
/// </param>
/// <param name="ReidentifiedProfiles">
/// 因原标识已被占用而改用新标识的环境名称；这些环境未覆写的指纹值与备份前不同。没有时为 <see langword="null"/>。
/// </param>
public sealed record WorkspaceImportResult(
    int ImportedProfiles,
    int ImportedProxies,
    IReadOnlyList<string>? ReidentifiedProfiles = null);
