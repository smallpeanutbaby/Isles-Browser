namespace IslesBrowser.Core.Agent;

/// <summary>
/// 申请或 CAS 重获 <see cref="ProfileActionLease"/> 的操作结果。
/// </summary>
/// <param name="Succeeded">是否成功持有租约。</param>
/// <param name="Lease">成功时返回的活跃租约。</param>
/// <param name="CurrentGeneration">环境当前最新租约代次。</param>
/// <param name="ErrorCode">失败时的结构化错误码。</param>
/// <param name="ErrorMessage">失败说明。</param>
public sealed record ProfileActionLeaseResult(
    bool Succeeded,
    ProfileActionLease? Lease,
    long CurrentGeneration,
    string? ErrorCode,
    string? ErrorMessage)
{
    /// <summary>
    /// 构造获取成功结果。
    /// </summary>
    /// <param name="lease">活跃租约。</param>
    /// <returns>成功结果。</returns>
    public static ProfileActionLeaseResult Ok(ProfileActionLease lease) =>
        new(true, lease, lease.LeaseGeneration, null, null);

    /// <summary>
    /// 构造获取失败结果。
    /// </summary>
    /// <param name="currentGeneration">当前环境代次。</param>
    /// <param name="errorCode">错误码。</param>
    /// <param name="errorMessage">错误说明。</param>
    /// <returns>失败结果。</returns>
    public static ProfileActionLeaseResult Fail(long currentGeneration, string errorCode, string errorMessage) =>
        new(false, null, currentGeneration, errorCode, errorMessage);
}
