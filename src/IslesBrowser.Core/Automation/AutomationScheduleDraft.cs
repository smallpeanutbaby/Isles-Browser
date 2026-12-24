namespace IslesBrowser.Core.Automation;

/// <summary>
/// 创建或更新本地定时自动化任务时的输入草稿，提供脚本路径、名称、目标互斥与间隔范围的 Fail-Closed 校验。
/// </summary>
/// <param name="Name">任务名称（必填，最长 120 字符）。</param>
/// <param name="ScriptPath">自动化脚本绝对路径（须为 <c>.mjs</c> 或 <c>.js</c>）。</param>
/// <param name="TargetProfileId">可选目标单环境标识（与 <paramref name="TargetGroupName"/> 二选一，均为空表示全部环境）。</param>
/// <param name="TargetGroupName">可选目标分组名称。</param>
/// <param name="IntervalMinutes">执行间隔分钟数（1..10080）。</param>
/// <param name="Headless">是否以无头模式执行。</param>
/// <param name="Enabled">是否启用自动调度。</param>
public sealed record AutomationScheduleDraft(
    string Name,
    string ScriptPath,
    Guid? TargetProfileId = null,
    string? TargetGroupName = null,
    int IntervalMinutes = 60,
    bool Headless = true,
    bool Enabled = true)
{
    /// <summary>任务名称最大字符数。</summary>
    public const int MaxNameLength = 120;

    /// <summary>脚本路径最大字符数。</summary>
    public const int MaxScriptPathLength = 400;

    /// <summary>最小调度间隔（1 分钟）。</summary>
    public const int MinIntervalMinutes = 1;

    /// <summary>最大调度间隔（7 天 = 10080 分钟）。</summary>
    public const int MaxIntervalMinutes = 10080;

    /// <summary>归一化并强校验全部字段。</summary>
    /// <returns>归一化后的合法定时任务草稿。</returns>
    public AutomationScheduleDraft NormalizeAndValidate()
    {
        var name = (Name ?? string.Empty).Trim();
        if (name.Length == 0 || name.Length > MaxNameLength)
        {
            throw new ArgumentException($"Schedule name must be between 1 and {MaxNameLength} characters.", nameof(Name));
        }

        var script = (ScriptPath ?? string.Empty).Trim();
        if (script.Length == 0 || script.Length > MaxScriptPathLength)
        {
            throw new ArgumentException($"Script path must be between 1 and {MaxScriptPathLength} characters.", nameof(ScriptPath));
        }

        if (script.Any(ch => char.IsControl(ch) || ch is '"' or '\''))
        {
            throw new ArgumentException("Script path must not contain quotes or control characters.", nameof(ScriptPath));
        }

        if (!Path.IsPathFullyQualified(script))
        {
            throw new ArgumentException("Script path must be an absolute path.", nameof(ScriptPath));
        }

        var fullScript = Path.GetFullPath(script);
        var ext = Path.GetExtension(fullScript);
        if (!string.Equals(ext, ".mjs", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".js", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Automation script must use the .mjs or .js extension.", nameof(ScriptPath));
        }

        var group = string.IsNullOrWhiteSpace(TargetGroupName) ? null : TargetGroupName.Trim();
        if (TargetProfileId.HasValue && TargetProfileId.Value == Guid.Empty)
        {
            throw new ArgumentException("TargetProfileId cannot be an empty GUID.", nameof(TargetProfileId));
        }

        if (TargetProfileId.HasValue && group is not null)
        {
            throw new ArgumentException("Specify either TargetProfileId or TargetGroupName, not both.", nameof(TargetGroupName));
        }

        if (group is not null && group.Length > 60)
        {
            throw new ArgumentException("TargetGroupName cannot exceed 60 characters.", nameof(TargetGroupName));
        }

        if (IntervalMinutes < MinIntervalMinutes || IntervalMinutes > MaxIntervalMinutes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(IntervalMinutes),
                IntervalMinutes,
                $"IntervalMinutes must be between {MinIntervalMinutes} and {MaxIntervalMinutes}.");
        }

        return new AutomationScheduleDraft(
            name,
            fullScript,
            TargetProfileId,
            group,
            IntervalMinutes,
            Headless,
            Enabled);
    }
}
