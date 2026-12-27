namespace IslesBrowser.Core.Agent;

/// <summary>
/// 协调每个运行中隔离环境的串行动作租约（单环境并发 = 1），支持立即撤销、代次推进与暂停恢复时的 CAS 原子重获。
/// </summary>
public interface IProfileActionLeaseCoordinator
{
    /// <summary>
    /// 为指定环境与运行会话获取独占动作租约（单环境串行，支持超时与取消）。
    /// </summary>
    /// <param name="profileId">隔离环境标识。</param>
    /// <param name="sessionId">运行中浏览器会话标识。</param>
    /// <param name="ownerId">请求持有者标识（如任务 ID 或通道会话 ID）。</param>
    /// <param name="timeout">等待超时时长。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>获取结果。</returns>
    Task<ProfileActionLeaseResult> TryAcquireAsync(
        Guid profileId,
        string sessionId,
        string ownerId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 暂停或人工审批后通过 CAS（Compare-And-Swap）原子重获动作租约：仅当当前无活跃持有者且环境代次等于 <paramref name="expectedRevokedGeneration"/> 时成功，
    /// 并强制将返回租约标记为 <see cref="ProfileActionLease.RequiresReObserve"/> = <see langword="true"/> 且递增 <c>DocumentEpoch</c>。
    /// </summary>
    /// <param name="profileId">隔离环境标识。</param>
    /// <param name="sessionId">当前存活浏览器会话标识（若浏览器已重启换号则拒绝）。</param>
    /// <param name="ownerId">原任务持有者标识。</param>
    /// <param name="expectedRevokedGeneration">暂停/撤销后记录的期望代次。</param>
    /// <returns>CAS 重获结果。</returns>
    ProfileActionLeaseResult TryReacquireCas(
        Guid profileId,
        string sessionId,
        string ownerId,
        long expectedRevokedGeneration);

    /// <summary>
    /// 校验指定租约在当前时刻是否仍为该环境的唯一合法活跃租约（含 <c>SessionId</c> 与 <c>LeaseGeneration</c> 精确比对）。
    /// </summary>
    /// <param name="lease">待校验租约。</param>
    /// <returns>仍有效返回 <see langword="true"/>，已过期/撤销或被替换返回 <see langword="false"/>。</returns>
    bool IsLeaseActive(ProfileActionLease? lease);

    /// <summary>
    /// 在完成一次新的 <c>observe_page</c> 后刷新指定活跃租约的 <c>DocumentEpoch</c> 并清除 <c>RequiresReObserve</c> 标志。
    /// </summary>
    /// <param name="lease">当前活跃租约。</param>
    /// <param name="newDocumentEpoch">最新生成的页面快照代次。</param>
    /// <returns>更新后的租约快照；若原租约已失效返回 <see langword="null"/>。</returns>
    ProfileActionLease? MarkObserved(ProfileActionLease lease, long newDocumentEpoch);

    /// <summary>
    /// 立即撤销指定环境的当前活跃租约并单调递增代次（暂停、进入审批、断线重连或浏览器退出时调用），令任何旧飞行中请求立刻失效。
    /// </summary>
    /// <param name="profileId">隔离环境标识。</param>
    /// <param name="reason">撤销原因（用于诊断审计）。</param>
    /// <returns>递增后的最新代次（用于后续 CAS 恢复校验）。</returns>
    long RevokeAndAdvanceGeneration(Guid profileId, string reason);

    /// <summary>
    /// 正常释放已持有的租约（仅当仍为当前活跃租约时释放）。
    /// </summary>
    /// <param name="lease">要释放的租约。</param>
    void Release(ProfileActionLease lease);
}
