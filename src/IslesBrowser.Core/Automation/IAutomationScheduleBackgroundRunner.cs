namespace IslesBrowser.Core.Automation;

/// <summary>
/// 轻量级本机自动化定时任务后台轮询调度器抽象（供工作区控制器启停与订阅完成事件）。
/// </summary>
public interface IAutomationScheduleBackgroundRunner : IDisposable
{
    /// <summary>
    /// 当任意定时任务执行完毕后触发（便于 UI 刷新任务列表与回执历史）。
    /// </summary>
    event EventHandler? ScheduleExecuted;

    /// <summary>
    /// 获取后台调度循环当前是否处于运行状态。
    /// </summary>
    bool IsRunning { get; }

    /// <summary>
    /// 启动后台周期轮询（幂等；若正在停机或已释放则拒绝发布新循环）。
    /// </summary>
    void Start();

    /// <summary>
    /// 在与定时轮询共享的按任务 ID 单飞闸门与停机追踪集合内立即执行指定定时任务，杜绝定时到期与手动触发重叠运行，并在关闭时统一取消等待。
    /// </summary>
    /// <param name="schedule">待执行的定时任务记录。</param>
    /// <param name="cancellationToken">调用方取消令牌。</param>
    /// <returns>执行是否成功、退出码与简短摘要。</returns>
    Task<(bool Succeeded, int ExitCode, string Summary)> RunScheduleNowAsync(
        AutomationSchedule schedule,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 在受停机追踪集合保护下立即对单个环境重跑自动化脚本，窗口关闭时自动取消并终止子进程树。
    /// </summary>
    /// <param name="scriptPath">脚本绝对路径。</param>
    /// <param name="profileId">目标环境唯一标识。</param>
    /// <param name="headless">是否无头运行。</param>
    /// <param name="cancellationToken">调用方取消令牌。</param>
    /// <returns>执行是否成功、退出码与简短摘要。</returns>
    Task<(bool Succeeded, int ExitCode, string Summary)> RunScriptForProfileAsync(
        string scriptPath,
        Guid profileId,
        bool headless = true,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 取消并等待后台轮询循环及全部在途定时/手动自动化任务安全退出（遵守 <paramref name="cancellationToken"/> 超时边界）。
    /// </summary>
    /// <param name="cancellationToken">等待停机的取消/超时令牌。</param>
    /// <returns>停机完成后的异步任务。</returns>
    Task StopAsync(CancellationToken cancellationToken = default);
}
