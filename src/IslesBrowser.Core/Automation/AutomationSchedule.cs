namespace IslesBrowser.Core.Automation;

/// <summary>
/// 表示持久化于本地 SQLite 的轻量级本地定时自动化任务配置（支持按间隔自动执行 <c>.mjs</c> 自动化脚本）。
/// </summary>
/// <param name="Id">定时任务唯一标识。</param>
/// <param name="Name">任务显示名称。</param>
/// <param name="ScriptPath">待执行的 <c>.mjs</c> / <c>.js</c> 脚本绝对路径。</param>
/// <param name="TargetProfileId">目标单个环境标识（为空时按 <paramref name="TargetGroupName"/> 或全量环境执行）。</param>
/// <param name="TargetGroupName">目标分组名称（当 <paramref name="TargetProfileId"/> 为空且此字段非空时按分组执行）。</param>
/// <param name="IntervalMinutes">自动执行间隔分钟数（1..10080，即 1 分钟至 7 天）。</param>
/// <param name="Headless">执行时是否以无头模式（<c>--headless=new</c>）运行浏览器。</param>
/// <param name="Enabled">是否启用定时自动触发。</param>
/// <param name="LastRunAtUtc">最近一次执行的 UTC 时间戳。</param>
/// <param name="LastRunSucceeded">最近一次执行是否成功。</param>
/// <param name="LastError">最近一次失败时的脱敏错误摘要。</param>
/// <param name="CreatedAt">创建时间（UTC）。</param>
/// <param name="UpdatedAt">最后修改时间（UTC）。</param>
public sealed record AutomationSchedule(
    Guid Id,
    string Name,
    string ScriptPath,
    Guid? TargetProfileId,
    string? TargetGroupName,
    int IntervalMinutes,
    bool Headless,
    bool Enabled,
    DateTimeOffset? LastRunAtUtc,
    bool? LastRunSucceeded,
    string? LastError,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    /// <summary>
    /// 获取该任务指定的单个环境是否已被删除。此时 <see cref="TargetProfileId"/> 同样为空，
    /// 但含义是“目标丢失”而非“全部环境”，任务必须保持停用且禁止执行。
    /// </summary>
    public bool TargetDeleted { get; init; }
}
