namespace IslesBrowser.Core.Automation;

/// <summary>
/// 扫描并读取本地 <c>&lt;dataDir&gt;/artifacts/</c> 中自动化执行回执（<c>receipt.json</c> 与批量汇总报告）的只读存储接口。
/// </summary>
public interface IAutomationReceiptStore
{
    /// <summary>
    /// 按结束时间倒序返回最近若干条自动化执行回执记录。
    /// </summary>
    /// <param name="maxCount">最多返回的记录条数（默认 50）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>按时间倒序排列的回执只读列表。</returns>
    Task<IReadOnlyList<AutomationRunRecord>> ListRecentRunsAsync(
        int maxCount = 50,
        CancellationToken cancellationToken = default);
}
