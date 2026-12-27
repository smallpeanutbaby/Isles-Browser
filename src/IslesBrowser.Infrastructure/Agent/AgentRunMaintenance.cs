using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 启动时整理 Agent 任务记录：收尾上次异常退出时没结束的任务，并清理过期的历史与截图。
/// </summary>
public static class AgentRunMaintenance
{
    private const long ArtifactPressureBytes = 384L * 1024 * 1024;
    private static readonly TimeSpan RunHistoryRetention = TimeSpan.FromDays(30);

    /// <summary>
    /// 执行一次整理。只能由持有宿主锁的进程在任何任务开始之前调用，否则会把正在进行的任务误标为失败。
    /// </summary>
    /// <param name="repository">Agent 仓储。</param>
    /// <param name="artifactStore">任务产物存储。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>整理完成后的异步任务。</returns>
    public static async Task RunAsync(
        IAgentRepository repository,
        IAgentArtifactStore artifactStore,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(artifactStore);

        await repository.MarkInterruptedRunsAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;
        await repository.PurgeExpiredRunsAsync(now - RunHistoryRetention, artifactStore, cancellationToken).ConfigureAwait(false);
        artifactStore.PurgeExpiredRuns(now - RunHistoryRetention);

        // 截图目录写满后新截图会失败：空间紧张时只删较早任务的截图，任务记录仍然保留。
        foreach (var days in new[] { 7, 1 })
        {
            if (GetArtifactBytes(artifactStore) < ArtifactPressureBytes)
            {
                break;
            }

            artifactStore.PurgeExpiredRuns(now - TimeSpan.FromDays(days));
        }
    }

    /// <summary>统计任务截图等产物当前占用的磁盘空间。</summary>
    /// <param name="artifactStore">任务产物存储。</param>
    /// <returns>总字节数；目录不存在时为 0。</returns>
    private static long GetArtifactBytes(IAgentArtifactStore artifactStore)
    {
        var root = new DirectoryInfo(artifactStore.ArtifactsRootDirectory);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return root.Exists ? root.EnumerateFiles("*", options).Sum(static f => f.Length) : 0;
    }
}
