namespace IslesBrowser.Core.Agent;

/// <summary>
/// 标识抢占工作区唯一宿主锁（<c>workspace-host.lock</c>）的宿主运行模式。
/// </summary>
public enum WorkspaceHostMode
{
    /// <summary>
    /// 桌面 GUI 主程序托管宿主。
    /// </summary>
    Desktop = 0,

    /// <summary>
    /// 常驻 CLI 守护进程宿主（<c>isles serve</c>）。
    /// </summary>
    CliServe = 1,

    /// <summary>
    /// 显式请求独立托管模式（<c>--standalone</c>，仍须独占获取 <c>workspace-host.lock</c>）。
    /// </summary>
    ExplicitStandalone = 2,
}
