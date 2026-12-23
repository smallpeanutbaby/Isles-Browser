namespace IslesBrowser.Core.Environments;

/// <summary>
/// 浏览器环境的运行状态。
/// </summary>
public enum ProfileRunStatus
{
    /// <summary>
    /// 已停止，没有运行中的内核进程。
    /// </summary>
    Stopped = 0,

    /// <summary>
    /// 正在初始化代理中转与匿名管道并拉起内核进程。
    /// </summary>
    Starting = 1,

    /// <summary>
    /// 内核进程正在运行中。
    /// </summary>
    Running = 2,

    /// <summary>
    /// 正在关闭内核进程并回收本地中转资源。
    /// </summary>
    Stopping = 3,
}
