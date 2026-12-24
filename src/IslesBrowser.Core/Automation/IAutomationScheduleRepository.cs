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
}
