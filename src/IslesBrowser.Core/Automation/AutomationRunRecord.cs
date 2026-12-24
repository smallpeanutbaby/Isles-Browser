namespace IslesBrowser.Core.Automation;

/// <summary>
/// 表示从本地 <c>&lt;dataDir&gt;/artifacts/</c> 扫描解析出的单次 <c>isles run</c> 或并发 <c>isles batch run</c> 自动化任务回执记录。
/// </summary>
/// <param name="RunId">回执唯一标识（通常为目录名或文件相对路径）。</param>
/// <param name="Kind">任务类型：<c>single</c> 或 <c>batch</c>。</param>
/// <param name="Succeeded">任务是否全部执行成功。</param>
/// <param name="ScriptPath">执行的自动化脚本路径。</param>
/// <param name="ProfileId">单环境任务的关联环境标识（批量任务为空）。</param>
/// <param name="ProfileName">可选环境名称或批量范围描述。</param>
/// <param name="Driver">驱动类型（<c>playwright</c> / <c>cdp-native</c> / <c>batch</c>）。</param>
/// <param name="StartedAtUtc">开始时间（UTC）。</param>
/// <param name="FinishedAtUtc">结束时间（UTC）。</param>
/// <param name="DurationMs">总耗时（毫秒）。</param>
/// <param name="ArtifactsDirectory">产物目录绝对路径。</param>
/// <param name="ReceiptPath">回执 JSON 文件绝对路径。</param>
/// <param name="ArtifactFiles">产物文件（含截图 PNG / 日志）列表。</param>
/// <param name="ErrorMessage">失败时的首行错误摘要。</param>
/// <param name="TotalProfiles">批量运行覆盖的环境总数（单环境为 1）。</param>
/// <param name="SucceededProfiles">执行成功的环境数量。</param>
/// <param name="FailedProfiles">执行失败的环境数量。</param>
public sealed record AutomationRunRecord(
    string RunId,
    string Kind,
    bool Succeeded,
    string ScriptPath,
    Guid? ProfileId,
    string? ProfileName,
    string Driver,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset FinishedAtUtc,
    long DurationMs,
    string ArtifactsDirectory,
    string ReceiptPath,
    IReadOnlyList<string> ArtifactFiles,
    string? ErrorMessage = null,
    int TotalProfiles = 1,
    int SucceededProfiles = 0,
    int FailedProfiles = 0);
