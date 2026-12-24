using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Proxies;

namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 表示桌面端条件删除上游代理的结果（含最新绑定集合与刷新后的工作区列表）。
/// </summary>
/// <param name="Status">
/// 删除执行结果状态。
/// </param>
/// <param name="CurrentBoundProfileIds">
/// 当前绑定该代理的最新环境标识集合（发生并发变更时供二次确认使用）。
/// </param>
/// <param name="UpdatedProxies">
/// 刷新后的代理列表。
/// </param>
/// <param name="UpdatedProfiles">
/// 刷新后的环境列表。
/// </param>
public sealed record ProxyDeleteResult(
    ProxyDeleteStatus Status,
    IReadOnlyList<Guid> CurrentBoundProfileIds,
    IReadOnlyList<ProxyServer>? UpdatedProxies = null,
    IReadOnlyList<BrowserProfile>? UpdatedProfiles = null);
