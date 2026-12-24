namespace IslesBrowser.Core.Environments;

/// <summary>
/// 当使用乐观并发版本号更新浏览器环境时，检测到数据库中的记录已被其他客户端或操作抢先修改所抛出的领域异常。
/// </summary>
public sealed class ProfileConcurrencyException : InvalidOperationException
{
    /// <summary>
    /// 初始化乐观并发冲突异常实例。
    /// </summary>
    /// <param name="profileId">发生并发冲突的环境标识。</param>
    /// <param name="expectedUpdatedAt">调用方提交时持有的旧更新时间令牌。</param>
    /// <param name="currentUpdatedAt">数据库中当前最新的更新时间令牌。</param>
    public ProfileConcurrencyException(Guid profileId, DateTimeOffset expectedUpdatedAt, DateTimeOffset currentUpdatedAt)
        : base($"Profile '{profileId}' was modified concurrently (expected updated_at '{expectedUpdatedAt:O}', current '{currentUpdatedAt:O}'). Reload and retry.")
    {
        ProfileId = profileId;
        ExpectedUpdatedAt = expectedUpdatedAt;
        CurrentUpdatedAt = currentUpdatedAt;
    }

    /// <summary>
    /// 获取发生冲突的环境唯一标识。
    /// </summary>
    public Guid ProfileId { get; }

    /// <summary>
    /// 获取调用方期望匹配的旧更新时间。
    /// </summary>
    public DateTimeOffset ExpectedUpdatedAt { get; }

    /// <summary>
    /// 获取数据库当前最新的更新时间。
    /// </summary>
    public DateTimeOffset CurrentUpdatedAt { get; }
}
