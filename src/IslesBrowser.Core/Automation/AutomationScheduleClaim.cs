namespace IslesBrowser.Core.Automation;

/// <summary>
/// 表示某调度器实例通过 SQLite <c>BEGIN IMMEDIATE</c> 条件更新原子抢占到的定时任务跨进程执行租约。
/// </summary>
/// <param name="ScheduleId">定时任务 ID。</param>
/// <param name="OwnerId">持有租约的调度器实例标识。</param>
/// <param name="ClaimToken">本次抢占生成的随机唯一令牌（续租与释放须精确匹配，防陈旧实例误释放）。</param>
/// <param name="ExpiresAtUtc">当前租约到期 UTC 时间（崩溃超时后其他实例可原子接管恢复）。</param>
public sealed record AutomationScheduleClaim(
    Guid ScheduleId,
    string OwnerId,
    string ClaimToken,
    DateTimeOffset ExpiresAtUtc);
