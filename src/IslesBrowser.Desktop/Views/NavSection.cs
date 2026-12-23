namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 主界面左侧导航栏的一级功能分区。
/// </summary>
public enum NavSection
{
    /// <summary>
    /// 浏览器环境（Profiles）管理页。
    /// </summary>
    Profiles = 0,

    /// <summary>
    /// 本地代理池（Proxies）管理页。
    /// </summary>
    Proxies = 1,

    /// <summary>
    /// 内核路径、本地存储与开源合规设置页。
    /// </summary>
    Settings = 2,
}
