namespace IslesBrowser.Infrastructure.Storage;

/// <summary>
/// 用独占打开的锁文件让桌面端与 CLI 等多个进程轮流执行同一操作；进程崩溃时由操作系统自动放锁。
/// </summary>
internal static class CrossProcessFileLock
{
    /// <summary>
    /// 等待并取得锁；等待超时后抛出打开锁文件时的 <see cref="IOException"/>。
    /// </summary>
    /// <param name="lockPath">锁文件绝对路径，所在目录须已存在。</param>
    /// <param name="timeout">最长等待时间。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>释放后即放锁的句柄。</returns>
    public static async Task<IDisposable> AcquireAsync(string lockPath, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.Add(timeout);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 64, FileOptions.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
