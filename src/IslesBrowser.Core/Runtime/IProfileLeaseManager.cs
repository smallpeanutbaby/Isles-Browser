namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 跨进程浏览器环境独占租约管理器，用于在多实例桌面端、CLI、MCP 与 API 间串行保护启动、运行、删除与磁盘目录清理。
/// </summary>
public interface IProfileLeaseManager
{
    /// <summary>
    /// 尝试为指定浏览器环境非阻塞获取跨进程独占租约；若环境正被当前或其它进程持有则返回 <see langword="null"/>。
    /// </summary>
    /// <param name="profileId">
    /// 目标浏览器环境唯一标识。
    /// </param>
    /// <returns>
    /// 获取成功返回独占租约句柄（由调用方负责释放），已被占用则返回 <see langword="null"/>。
    /// </returns>
    IProfileLease? TryAcquire(Guid profileId);
}
