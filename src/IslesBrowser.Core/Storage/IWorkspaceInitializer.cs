namespace IslesBrowser.Core.Storage;

/// <summary>
/// 客户端本地持久化存储的幂等初始化契约（供启动入口在呈现界面前准备本地表结构与迁移）。
/// </summary>
public interface IWorkspaceInitializer
{
    /// <summary>
    /// 幂等初始化并迁移本地工作区存储结构。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 初始化完成后的异步任务。
    /// </returns>
    Task InitializeAsync(CancellationToken cancellationToken = default);
}
