namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 提供跨桌面界面与本地自动化 API 共享的按环境粒度引用计数互斥门，防止并发启动、更新、克隆、批量修改与删除同一环境产生竞态条件；
/// 当某个环境 ID 的引用计数归零时自动从字典移除并释放底层 <see cref="SemaphoreSlim"/>，防止长期运行后内存无界累积。
/// </summary>
public sealed class ProfileOperationGate
{
    private readonly Lock _sync = new();
    private readonly Dictionary<Guid, GateEntry> _entries = [];

    /// <summary>
    /// 获取当前活跃中的环境互斥条目数（供单元测试验证引用计数释放后零残留）。
    /// </summary>
    public int ActiveEntryCount
    {
        get
        {
            lock (_sync)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// 异步获取指定环境的独占操作门，释放返回句柄时自动释放信号量并在无等待者时清理条目。
    /// </summary>
    /// <param name="profileId">浏览器环境唯一标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>释放时自动解锁并回收条目的句柄。</returns>
    public async Task<IDisposable> AcquireAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        var entry = RentEntry(profileId);
        try
        {
            await entry.Semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new GateHandle(this, profileId, entry);
        }
        catch
        {
            ReturnEntry(profileId, entry);
            throw;
        }
    }

    /// <summary>
    /// 非阻塞尝试立即获取指定环境的独占操作门；若当前已被其他操作持有则返回 <see langword="null"/>。
    /// </summary>
    /// <param name="profileId">浏览器环境唯一标识。</param>
    /// <returns>获取成功返回释放句柄，否则返回 <see langword="null"/>。</returns>
    public IDisposable? TryAcquire(Guid profileId)
    {
        var entry = RentEntry(profileId);
        if (entry.Semaphore.Wait(0, CancellationToken.None))
        {
            return new GateHandle(this, profileId, entry);
        }

        ReturnEntry(profileId, entry);
        return null;
    }

    /// <summary>
    /// 按确定性升序 <see cref="Guid"/> 顺序无死锁获取多个去重环境的操作门（供批量换绑代理/改分组与启动删除互斥）。
    /// </summary>
    /// <param name="profileIds">环境标识集合。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>释放时按逆序统一解锁并回收全部条目的复合句柄。</returns>
    public async Task<IDisposable> AcquireManyAsync(
        IEnumerable<Guid> profileIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profileIds);
        var ordered = profileIds.Distinct().OrderBy(static id => id).ToArray();
        if (ordered.Length == 0)
        {
            return EmptyHandle.Instance;
        }

        var acquired = new List<IDisposable>(ordered.Length);
        try
        {
            foreach (var id in ordered)
            {
                acquired.Add(await AcquireAsync(id, cancellationToken).ConfigureAwait(false));
            }

            return new CompositeGateHandle(acquired);
        }
        catch
        {
            for (var i = acquired.Count - 1; i >= 0; i--)
            {
                acquired[i].Dispose();
            }

            throw;
        }
    }

    /// <summary>递增或新建指定环境的引用计数条目。</summary>
    /// <param name="profileId">环境标识。</param>
    /// <returns>引用计数已递增的条目。</returns>
    private GateEntry RentEntry(Guid profileId)
    {
        lock (_sync)
        {
            if (!_entries.TryGetValue(profileId, out var entry))
            {
                entry = new GateEntry();
                _entries[profileId] = entry;
            }

            entry.RefCount++;
            return entry;
        }
    }

    /// <summary>递减引用计数，归零时原子移出字典并释放底层信号量。</summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="entry">对应条目。</param>
    private void ReturnEntry(Guid profileId, GateEntry entry)
    {
        var shouldDispose = false;
        lock (_sync)
        {
            entry.RefCount--;
            if (entry.RefCount == 0 && _entries.TryGetValue(profileId, out var current) && ReferenceEquals(current, entry))
            {
                _entries.Remove(profileId);
                shouldDispose = true;
            }
        }

        if (shouldDispose)
        {
            entry.Semaphore.Dispose();
        }
    }

    /// <summary>引用计数的按环境信号量条目。</summary>
    private sealed class GateEntry
    {
        /// <summary>底层单槽互斥信号量。</summary>
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        /// <summary>当前持有或等待该信号量的调用方计数（受 <see cref="_sync"/> 保护）。</summary>
        public int RefCount { get; set; }
    }

    /// <summary>单环境互斥门释放句柄。</summary>
    private sealed class GateHandle(ProfileOperationGate owner, Guid profileId, GateEntry entry) : IDisposable
    {
        private int _disposed;

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            entry.Semaphore.Release();
            owner.ReturnEntry(profileId, entry);
        }
    }

    /// <summary>多环境有序互斥门复合释放句柄。</summary>
    private sealed class CompositeGateHandle(List<IDisposable> handles) : IDisposable
    {
        private int _disposed;

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            for (var i = handles.Count - 1; i >= 0; i--)
            {
                handles[i].Dispose();
            }
        }
    }

    /// <summary>空集合时的无操作句柄单例。</summary>
    private sealed class EmptyHandle : IDisposable
    {
        /// <summary>全局唯一无操作实例。</summary>
        public static EmptyHandle Instance { get; } = new();

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}
