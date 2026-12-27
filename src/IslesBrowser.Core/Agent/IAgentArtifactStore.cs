namespace IslesBrowser.Core.Agent;

/// <summary>
/// 沙箱化 Agent 运行产物存储接口（严格隔离于 <c>&lt;dataDir&gt;\agent-artifacts\&lt;runId&gt;\</c>，
/// 强制防路径穿越、防 symlink/reparse point、防硬链接并执行单任务与全局磁盘配额及保留期清理）。
/// </summary>
public interface IAgentArtifactStore
{
    /// <summary>
    /// 获取受控产物根目录绝对路径。
    /// </summary>
    string ArtifactsRootDirectory { get; }

    /// <summary>
    /// 将字节内容安全写入指定任务的产物沙箱目录，返回相对于 <see cref="ArtifactsRootDirectory"/> 的安全相对路径。
    /// </summary>
    /// <param name="runId">所属任务标识。</param>
    /// <param name="category">产物分类子目录（仅允许小写字母、数字与连字符，如 <c>screenshots</c>、<c>downloads</c>）。</param>
    /// <param name="extension">文件扩展名（如 <c>.png</c>、<c>.json</c>）。</param>
    /// <param name="content">待写入字节内容。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>相对于产物根目录的规范 POSIX 路径。</returns>
    Task<string> SaveArtifactAsync(
        Guid runId,
        string category,
        string extension,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 按安全相对路径读取产物内容（强制校验路径边界、禁止符号链接/重解析点与硬链接）。
    /// </summary>
    /// <param name="relativePath">相对于产物根目录的路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>文件字节数组；不存在返回 <see langword="null"/>。</returns>
    Task<byte[]?> ReadArtifactAsync(string relativePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// 删除单个任务的全部磁盘产物目录（在 retention 清理中须先于删除数据库记录执行）。
    /// </summary>
    /// <param name="runId">任务标识。</param>
    void DeleteRunArtifacts(Guid runId);

    /// <summary>
    /// 清理最后修改时间早于 <paramref name="cutoffUtc"/> 的过期任务产物目录并返回已清理的任务数。
    /// </summary>
    /// <param name="cutoffUtc">过期截止 UTC 时间。</param>
    /// <returns>已清理的任务目录数。</returns>
    int PurgeExpiredRuns(DateTimeOffset cutoffUtc);
}
