namespace IslesBrowser.Core.Agent;

/// <summary>
/// 记录长连接 <c>CdpSessionHub</c> 连接或重连后探测到的目标内核 CDP 域能力快照（用于受控版本降级而非静默崩溃）。
/// </summary>
/// <param name="BrowserProduct">浏览器内核产品与版本标识。</param>
/// <param name="SupportsAutoAttach">是否支持 <c>Target.setAutoAttach(flatten:true)</c>。</param>
/// <param name="SupportsFetchInterception">是否支持 <c>Fetch.enable</c> 网络每跳复核。</param>
/// <param name="SupportsDownloadBehavior">是否支持 <c>Browser.setDownloadBehavior</c> 受控下载目录。</param>
/// <param name="DegradedDomains">因目标内核不支持而降级的域/方法清单。</param>
public sealed record CdpCapabilitiesSnapshot(
    string BrowserProduct,
    bool SupportsAutoAttach,
    bool SupportsFetchInterception,
    bool SupportsDownloadBehavior,
    IReadOnlyList<string> DegradedDomains);
