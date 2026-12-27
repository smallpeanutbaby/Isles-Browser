namespace IslesBrowser.Core.Agent;

/// <summary>
/// 管理阶段 A（<see cref="PreActionGrant"/>）与阶段 B（<see cref="NetworkReleaseGrant"/>）一次性审批授权的签发、原子消费与撤销。
/// </summary>
public interface IApprovalGrantStore
{
    /// <summary>
    /// 登记一条阶段 A 执行前一次性审批授权。
    /// </summary>
    /// <param name="grant">待登记的预授权记录。</param>
    void RegisterPreActionGrant(PreActionGrant grant);

    /// <summary>
    /// 原子核验并一次性消费指定 <see cref="PreActionGrant"/>；任一绑定字段失配、已过期或已消费均拒绝。
    /// </summary>
    /// <param name="grantId">授权唯一标识。</param>
    /// <param name="expected">当前即将执行动作的真实上下文（用于逐字段强比对）。</param>
    /// <param name="nowUtc">可选当前 UTC 时间（测试注入用）。</param>
    /// <returns>消费结果。</returns>
    ApprovalConsumptionResult TryConsumePreActionGrant(
        string? grantId,
        PreActionGrant expected,
        DateTimeOffset? nowUtc = null);

    /// <summary>
    /// 登记一条阶段 B 后置导航/网络副作用一次性放行授权。
    /// </summary>
    /// <param name="grant">待登记的网络放行授权。</param>
    void RegisterNetworkReleaseGrant(NetworkReleaseGrant grant);

    /// <summary>
    /// 原子核验并一次性消费指定 <see cref="NetworkReleaseGrant"/>。
    /// </summary>
    /// <param name="grantId">授权唯一标识。</param>
    /// <param name="expected">实际截获导航/请求的真实目标上下文。</param>
    /// <param name="nowUtc">可选当前 UTC 时间。</param>
    /// <returns>消费结果。</returns>
    ApprovalConsumptionResult TryConsumeNetworkReleaseGrant(
        string? grantId,
        NetworkReleaseGrant expected,
        DateTimeOffset? nowUtc = null);

    /// <summary>
    /// 立即作废指定任务下尚未消费的全部授权（暂停、取消或租约撤销时调用）。
    /// </summary>
    /// <param name="runId">任务标识。</param>
    void RevokeAllForRun(Guid runId);
}
