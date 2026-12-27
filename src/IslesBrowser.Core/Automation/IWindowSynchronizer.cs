namespace IslesBrowser.Core.Automation;

/// <summary>
/// 基于受控本地 CDP 的多窗口操作同步器接口（零 Win32 全局钩子，不污染宿主机其他进程），
/// 支持实时镜像主控窗口点击/输入/滚动/导航以及显式广播同步动作（可配置拟人随机延迟抖动）。
/// </summary>
public interface IWindowSynchronizer : IDisposable, IAsyncDisposable
{
    /// <summary>
    /// 读取当前多窗口同步器的实时状态快照。
    /// </summary>
    /// <returns>同步状态对象。</returns>
    WindowSyncStatus GetStatus();

    /// <summary>
    /// 启动主控与从属窗口组之间的实时受控 CDP 同步（自动在主控页面安装轻量事件采集并按拟人抖动镜像至从属窗口）。
    /// </summary>
    /// <param name="masterProfileId">主控环境唯一标识（须正在运行且开启本地 CDP）。</param>
    /// <param name="followerProfileIds">一个或多个从属环境标识（须不同于主控环境）。</param>
    /// <param name="jitterMinMs">拟人随机延迟下限（毫秒，<c>0..5000</c>）。</param>
    /// <param name="jitterMaxMs">拟人随机延迟上限（毫秒，<c>jitterMinMs..5000</c>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>启动后的同步状态快照。</returns>
    Task<WindowSyncStatus> StartAsync(
        Guid masterProfileId,
        IReadOnlyList<Guid> followerProfileIds,
        int jitterMinMs = 20,
        int jitterMaxMs = 120,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 与 <see cref="StartAsync(Guid, IReadOnlyList{Guid}, int, int, CancellationToken)"/> 相同，但镜像到从属窗口的每个动作都须先经过
    /// <paramref name="windowGate"/>；闸门抛出终止异常时同步随即停止。
    /// </summary>
    /// <param name="masterProfileId">主控环境唯一标识（须正在运行且开启本地 CDP）。</param>
    /// <param name="followerProfileIds">一个或多个从属环境标识（须不同于主控环境）。</param>
    /// <param name="jitterMinMs">拟人随机延迟下限（毫秒，<c>0..5000</c>）。</param>
    /// <param name="jitterMaxMs">拟人随机延迟上限（毫秒，<c>jitterMinMs..5000</c>）。</param>
    /// <param name="windowGate">逐窗口闸门。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>启动后的同步状态快照。</returns>
    Task<WindowSyncStatus> StartAsync(
        Guid masterProfileId,
        IReadOnlyList<Guid> followerProfileIds,
        int jitterMinMs,
        int jitterMaxMs,
        WindowSyncGate windowGate,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 停止当前多窗口同步会话并回收后台轮询任务。
    /// </summary>
    /// <returns>停止后的异步任务。</returns>
    Task StopAsync();

    /// <summary>
    /// 向当前同步组（可选先执行主控，再以拟人随机抖动并发重放至所有从属窗口）广播一条显式动作。
    /// </summary>
    /// <param name="action">待广播的动作描述。</param>
    /// <param name="includeMaster">是否同时在主控窗口执行该动作（默认 <see langword="true"/>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>主控与从属窗口执行结果统计。</returns>
    Task<WindowSyncBroadcastResult> BroadcastAsync(
        WindowSyncAction action,
        bool includeMaster = true,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 与 <see cref="BroadcastAsync(WindowSyncAction, bool, CancellationToken)"/> 相同，但每个窗口的动作都交由
    /// <paramref name="windowGate"/> 决定是否执行，供对外入口逐窗口核验权限、互斥与审计。
    /// </summary>
    /// <param name="action">待广播的动作描述。</param>
    /// <param name="includeMaster">是否同时在主控窗口执行该动作。</param>
    /// <param name="windowGate">逐窗口闸门；被单独拒绝的窗口计入失败列表，终止异常原样向调用方抛出。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>主控与从属窗口执行结果统计。</returns>
    Task<WindowSyncBroadcastResult> BroadcastAsync(
        WindowSyncAction action,
        bool includeMaster,
        WindowSyncGate windowGate,
        CancellationToken cancellationToken = default);
}
