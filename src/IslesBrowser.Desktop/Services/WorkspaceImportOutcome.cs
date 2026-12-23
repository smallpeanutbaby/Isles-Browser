using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Transfer;

namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 从加密备份文件导入工作区后的操作结果（显式区分已提交事务与后续列表刷新失败，防止误报失败导致重复导入）。
/// </summary>
/// <param name="Result">
/// 已提交事务的环境与代理导入计数。
/// </param>
/// <param name="UpdatedProfiles">
/// 刷新成功时的最新环境列表；刷新失败时为 <see langword="null"/>。
/// </param>
/// <param name="UpdatedProxies">
/// 刷新成功时的最新代理列表；刷新失败时为 <see langword="null"/>。
/// </param>
/// <param name="RefreshWarning">
/// 事务已提交但列表刷新失败时的提示文本；一切正常时为 <see langword="null"/>。
/// </param>
public sealed record WorkspaceImportOutcome(
    WorkspaceImportResult Result,
    IReadOnlyList<BrowserProfile>? UpdatedProfiles,
    IReadOnlyList<ProxyServer>? UpdatedProxies,
    string? RefreshWarning = null);
