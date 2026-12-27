using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 封装已抢占的工作区唯一宿主独占锁句柄与原子状态机（<c>ActiveHost → Draining → Released</c>）。
/// </summary>
public sealed class WorkspaceHostLockHandle : IDisposable
{
    private readonly string _recordPath;
    private FileStream? _stream;
    private int _state = (int)WorkspaceHostOwnershipState.ActiveHost;

    /// <summary>
    /// 初始化唯一宿主独占锁句柄。
    /// </summary>
    /// <param name="stream">贯穿生命周期持有的独占文件流。</param>
    /// <param name="recordPath">保存身份记录的文件绝对路径；Windows 上即锁文件本身。</param>
    /// <param name="record">已写入该文件的宿主强身份记录。</param>
    internal WorkspaceHostLockHandle(FileStream stream, string recordPath, WorkspaceHostLockRecord record)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _recordPath = recordPath ?? throw new ArgumentNullException(nameof(recordPath));
        Record = record ?? throw new ArgumentNullException(nameof(record));
    }

    /// <summary>
    /// 获取当前持锁宿主的强身份记录（含 PID、启动时间、实例 Nonce、归属与模式）。
    /// </summary>
    public WorkspaceHostLockRecord Record { get; }

    /// <summary>
    /// 获取当前宿主所有权状态机所处阶段。
    /// </summary>
    public WorkspaceHostOwnershipState State => (WorkspaceHostOwnershipState)Volatile.Read(ref _state);

    /// <summary>
    /// 原子推进宿主状态机至 <see cref="WorkspaceHostOwnershipState.Draining"/>（停机前先清发现文件与排空会话，再释放锁）。
    /// </summary>
    /// <returns>成功从 <c>ActiveHost</c> 切入 <c>Draining</c> 返回 <see langword="true"/>。</returns>
    public bool TryBeginDrain() =>
        Interlocked.CompareExchange(
            ref _state,
            (int)WorkspaceHostOwnershipState.Draining,
            (int)WorkspaceHostOwnershipState.ActiveHost) == (int)WorkspaceHostOwnershipState.ActiveHost;

    /// <inheritdoc />
    public void Dispose()
    {
        var current = Interlocked.Exchange(ref _stream, null);
        if (current is null)
        {
            return;
        }

        Interlocked.Exchange(ref _state, (int)WorkspaceHostOwnershipState.Draining);
        if (!OperatingSystem.IsWindows())
        {
            // 须在放锁之前删除，否则可能删掉下一个宿主刚写入的记录。锁文件本身保留：
            // 这些系统允许删除正被占用的文件，删掉后新旧两个文件可同时被两个宿主各自锁住。
            TryDeleteFile(_recordPath);
        }

        try
        {
            current.Dispose();
        }
        finally
        {
            Interlocked.Exchange(ref _state, (int)WorkspaceHostOwnershipState.Released);
            if (OperatingSystem.IsWindows())
            {
                // 若已被新宿主接管，Windows 会拒绝删除。
                TryDeleteFile(_recordPath);
            }
        }
    }

    /// <summary>
    /// 尽力删除文件，失败时忽略。
    /// </summary>
    /// <param name="path">文件路径。</param>
    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
