namespace IslesBrowser.Core.Automation;

/// <summary>
/// 本地定时自动化任务仓储接口（SQLite 持久化）。
/// </summary>
public interface IAutomationScheduleRepository
{
    /// <summary>列出全部已保存的本地定时自动化任务（按创建时间倒序）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务只读列表。</returns>
    Task<IReadOnlyList<AutomationSchedule>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>按唯一标识读取单条定时任务。</summary>
    /// <param name="id">任务标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务记录或 <see langword="null"/>。</returns>
    Task<AutomationSchedule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>创建新定时自动化任务。</summary>
    /// <param name="draft">任务输入草稿。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>持久化后的任务记录。</returns>
    Task<AutomationSchedule> CreateAsync(AutomationScheduleDraft draft, CancellationToken cancellationToken = default);

    /// <summary>更新定时自动化任务配置（名称、脚本、目标、间隔、无头或启停状态）。</summary>
    /// <param name="id">任务标识。</param>
    /// <param name="draft">新配置草稿。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>更新后的任务记录。</returns>
    Task<AutomationSchedule> UpdateAsync(Guid id, AutomationScheduleDraft draft, CancellationToken cancellationToken = default);

    /// <summary>回写最近一次调度执行的时间、成功状态与脱敏错误摘要。</summary>
    /// <param name="id">任务标识。</param>
    /// <param name="ranAtUtc">执行完成 UTC 时间。</param>
    /// <param name="succeeded">是否成功。</param>
    /// <param name="errorMessage">可选错误摘要。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task RecordRunResultAsync(
        Guid id,
        DateTimeOffset ranAtUtc,
        bool succeeded,
        string? errorMessage,
        CancellationToken cancellationToken = default);

    /// <summary>删除指定定时自动化任务。</summary>
    /// <param name="id">任务标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功删除返回 <see langword="true"/>。</returns>
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 跨进程原子抢占指定定时任务的执行租约（SQLite 实现须使用 <c>BEGIN IMMEDIATE</c> 条件更新，
    /// 仅当任务启用且当前无未过期租约时成功，崩溃超时后可被其他进程安全接管恢复）。
    /// </summary>
    /// <param name="id">任务标识。</param>
    /// <param name="ownerId">当前调度器实例标识。</param>
    /// <param name="leaseDuration">租约有效时长。</param>
    /// <param name="utcNow">当前 UTC 时间。</param>
    /// <param name="requireEnabled">是否要求任务当前处于启用状态（定期轮询为 <see langword="true"/>，人工“立即运行”可为 <see langword="false"/>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功抢占返回租约对象，已被其他进程占用或任务已停用返回 <see langword="null"/>。</returns>
    Task<AutomationScheduleClaim?> TryClaimScheduleAsync(
        Guid id,
        string ownerId,
        TimeSpan leaseDuration,
        DateTimeOffset utcNow,
        bool requireEnabled = true,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<AutomationScheduleClaim?>(new AutomationScheduleClaim(id, ownerId, Guid.NewGuid().ToString("N"), utcNow.Add(leaseDuration)));

    /// <summary>按精确匹配的 <paramref name="claimToken"/> 延长当前运行中定时任务的跨进程租约心跳。</summary>
    /// <param name="id">任务标识。</param>
    /// <param name="claimToken">抢占令牌。</param>
    /// <param name="leaseDuration">续租时长。</param>
    /// <param name="utcNow">当前 UTC 时间。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>仍持有该令牌并续租成功返回 <see langword="true"/>。</returns>
    Task<bool> RenewClaimHeartbeatAsync(
        Guid id,
        string claimToken,
        TimeSpan leaseDuration,
        DateTimeOffset utcNow,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(true);

    /// <summary>按精确匹配的 <paramref name="claimToken"/> 释放定时任务执行租约（防止已超时失效的旧进程误删新持有者租约）。</summary>
    /// <param name="id">任务标识。</param>
    /// <param name="claimToken">抢占令牌。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>令牌匹配并成功释放返回 <see langword="true"/>。</returns>
    Task<bool> ReleaseClaimAsync(
        Guid id,
        string claimToken,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(true);
}
