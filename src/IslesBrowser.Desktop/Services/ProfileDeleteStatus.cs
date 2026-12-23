namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 表示删除单个浏览器环境时的业务校验与执行状态。
/// </summary>
public enum ProfileDeleteStatus
{
    /// <summary>
    /// 数据库记录与本地隔离目录均已删除。
    /// </summary>
    Deleted = 0,

    /// <summary>
    /// 目标环境不存在于本地数据库中。
    /// </summary>
    NotFound = 1,

    /// <summary>
    /// 目标环境当前正在运行，已阻止删除。
    /// </summary>
    Running = 2,

    /// <summary>
    /// 目标环境当前正处于启动握手阶段，已阻止删除。
    /// </summary>
    Launching = 3,
}
