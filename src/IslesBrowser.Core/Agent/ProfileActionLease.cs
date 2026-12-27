namespace IslesBrowser.Core.Agent;

/// <summary>
/// 表示某隔离环境当前唯一有效的串行动作租约（单环境并发严格为 1，携带单调递增代次防悬空写入与暂停后抢占）。
/// </summary>
/// <param name="ProfileId">隔离环境唯一标识。</param>
/// <param name="SessionId">目标运行中浏览器会话标识。</param>
/// <param name="OwnerId">当前持有租约的调用方/任务标识。</param>
/// <param name="LeaseGeneration">单调递增的租约代次。</param>
/// <param name="DocumentEpoch">关联的页面快照代次（恢复后须递增刷新）。</param>
/// <param name="RequiresReObserve">恢复租约后是否强制先执行 <c>observe_page</c> 才能执行交互动作。</param>
/// <param name="AcquiredAtUtc">获取 UTC 时间。</param>
public sealed record ProfileActionLease(
    Guid ProfileId,
    string SessionId,
    string OwnerId,
    long LeaseGeneration,
    long DocumentEpoch,
    bool RequiresReObserve,
    DateTimeOffset AcquiredAtUtc);
