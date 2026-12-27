namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 受管浏览器内核进程的可测试抽象句柄，隔离底层 <see cref="System.Diagnostics.Process"/> 以便验证启动、取消、退出与强杀逻辑。
/// </summary>
public interface IKernelProcess : IDisposable
{
    /// <summary>
    /// 当受管进程自行退出时触发。
    /// </summary>
    event EventHandler? Exited;

    /// <summary>
    /// 获取操作系统进程标识（PID）。
    /// </summary>
    int ProcessId { get; }

    /// <summary>
    /// 获取进程是否已经退出。
    /// </summary>
    bool HasExited { get; }

    /// <summary>
    /// 获取已退出进程的退出码（仅在 <see cref="HasExited"/> 为 <see langword="true"/> 时可读）。
    /// </summary>
    int ExitCode { get; }

    /// <summary>
    /// 请求浏览器正常退出：Windows 上向其全部顶层窗口发送关闭消息，POSIX 上发送 <c>SIGTERM</c>。
    /// </summary>
    /// <returns>
    /// 成功投递关闭请求返回 <see langword="true"/>。
    /// </returns>
    bool CloseMainWindow();

    /// <summary>
    /// 异步等待进程退出直至完成或令牌取消。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 进程退出后的异步任务。
    /// </returns>
    Task WaitForExitAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 同步等待进程在指定超时内退出（供宿主同步释放阶段使用）。
    /// </summary>
    /// <param name="timeout">
    /// 最大等待时长。
    /// </param>
    /// <returns>
    /// 进程在超时前退出返回 <see langword="true"/>。
    /// </returns>
    bool WaitForExit(TimeSpan timeout);

    /// <summary>
    /// 强制终止目标进程及其子进程树。
    /// </summary>
    /// <param name="entireProcessTree">
    /// 为 <see langword="true"/> 时连同子进程树一并终止。
    /// </param>
    void Kill(bool entireProcessTree);
}
