namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 表示单个浏览器环境的跨进程独占租约（基于操作系统独占文件锁，进程异常崩溃时由内核自动释放）。
/// </summary>
public interface IProfileLease : IDisposable
{
    /// <summary>
    /// 获取当前租约锁定的环境唯一标识。
    /// </summary>
    Guid ProfileId { get; }

    /// <summary>
    /// 在创建子进程前先将“正在启动中（尚未完成子进程登记）”状态持久化写入跨进程租约，
    /// 确保即便宿主在子进程已创建但尚未调用 <see cref="AttachProcess"/> 的瞬间异常退出，后续进程也能识别并保护该活跃子进程。
    /// </summary>
    void MarkLaunching()
    {
    }

    /// <summary>
    /// 将本次启动已创建的真实操作系统子进程标识登记到跨进程租约元数据中，
    /// 使宿主退出后仍存活的子进程继续受跨进程占用保护，直至操作系统可确认该子进程已退出。
    /// </summary>
    /// <param name="processId">
    /// 已启动子进程的操作系统 PID。
    /// </param>
    void AttachProcess(int processId)
    {
    }
}
