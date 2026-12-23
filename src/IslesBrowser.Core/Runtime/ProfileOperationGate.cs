using System.Collections.Concurrent;

namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 提供跨桌面界面与本地自动化 API 共享的按环境粒度互斥信号量，防止并发删除与启动同一环境产生竞态条件。
/// </summary>
public sealed class ProfileOperationGate
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    /// <summary>
    /// 获取或创建指定环境的互斥信号量。
    /// </summary>
    /// <param name="profileId">
    /// 浏览器环境唯一标识。
    /// </param>
    /// <returns>
    /// 该环境对应的串行信号量。
    /// </returns>
    public SemaphoreSlim GetLock(Guid profileId) =>
        _gates.GetOrAdd(profileId, static _ => new SemaphoreSlim(1, 1));
}
