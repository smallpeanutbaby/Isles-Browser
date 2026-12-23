namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 描述批量代理入库后的最终统计结果。
/// </summary>
/// <param name="ImportedCount">
/// 成功写入本地 SQLite 代理池的条目数量。
/// </param>
/// <param name="Errors">
/// 解析或入库失败的逐行明细。
/// </param>
public sealed record BatchProxyImportOutcome(int ImportedCount, IReadOnlyList<BatchProxyLineError> Errors);
