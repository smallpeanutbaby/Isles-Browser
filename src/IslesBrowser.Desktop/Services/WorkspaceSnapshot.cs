using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Settings;

namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 桌面主窗口初始化时一次性拉取的本机工作区只读快照。
/// </summary>
/// <param name="Settings">
/// 归一化后的本机应用设置。
/// </param>
/// <param name="Profiles">
/// 本地浏览器环境列表。
/// </param>
/// <param name="Proxies">
/// 本地代理池列表。
/// </param>
/// <param name="Kernel">
/// 已探测到的本地内核元数据；未定位到时为 <see langword="null"/>。
/// </param>
public sealed record WorkspaceSnapshot(
    AppSettings Settings,
    IReadOnlyList<BrowserProfile> Profiles,
    IReadOnlyList<ProxyServer> Proxies,
    KernelInfo? Kernel);
