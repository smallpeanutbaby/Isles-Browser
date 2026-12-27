using System.Globalization;
using System.Text;
using System.Text.Json;

namespace IslesBrowser.Core.Agent;

/// <summary>
/// Coordinator 多环境并发批量执行的结构化汇总报告（支持零反射 JSON、防公式注入 CSV 与 Markdown 表格导出）。
/// </summary>
/// <param name="CoordinatorRunId">Coordinator 主任务 ID。</param>
/// <param name="Goal">任务目标。</param>
/// <param name="Depth">固定调度深度（恒为 <c>1</c>，严禁递归派发子 Worker）。</param>
/// <param name="RequestedConcurrency">请求并发上限。</param>
/// <param name="FinalEffectiveConcurrency">结束时的动态有效并发度（发生 429 或库锁竞争时降级）。</param>
/// <param name="DegradedDueToBackpressure">执行期间是否触发过动态限流降级。</param>
/// <param name="StartedAtUtc">开始 UTC 时间。</param>
/// <param name="FinishedAtUtc">结束 UTC 时间。</param>
/// <param name="Workers">各隔离环境 Worker 的独立执行结果。</param>
public sealed record MultiProfileBatchReport(
    Guid CoordinatorRunId,
    string Goal,
    int Depth,
    int RequestedConcurrency,
    int FinalEffectiveConcurrency,
    bool DegradedDueToBackpressure,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset FinishedAtUtc,
    IReadOnlyList<MultiProfileWorkerOutcome> Workers)
{
    /// <summary>成功完成的 Worker 数量。</summary>
    public int SucceededCount => Workers.Count(static w => w.Status == AgentRunStatus.Completed);

    /// <summary>失败或取消的 Worker 数量。</summary>
    public int FailedCount => Workers.Count(static w => w.Status != AgentRunStatus.Completed);

    /// <summary>序列化为 NativeAOT 兼容 JSON 文本。</summary>
    /// <returns>格式化 JSON 字符串。</returns>
    public string ToJson() =>
        JsonSerializer.Serialize(this, AgentCoreJsonContext.Default.MultiProfileBatchReport);

    /// <summary>导出为 RFC 4180 转义且防电子表格公式注入的 CSV 文本。</summary>
    /// <returns>CSV 文本。</returns>
    public string ToCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("profile_id,child_run_id,status,steps,tokens,duration_ms,summary,error");
        foreach (var w in Workers)
        {
            sb.Append(EscapeCsv(w.ProfileId.ToString("D"))).Append(',')
              .Append(EscapeCsv(w.ChildRunId.ToString("D"))).Append(',')
              .Append(EscapeCsv(w.Status.ToString())).Append(',')
              .Append(w.StepsExecuted.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(w.TotalTokens.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(w.DurationMs.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(EscapeCsv(w.Summary ?? string.Empty)).Append(',')
              .Append(EscapeCsv(w.ErrorMessage ?? string.Empty))
              .AppendLine();
        }

        return sb.ToString();
    }

    /// <summary>导出为结构化 Markdown 摘要表格。</summary>
    /// <returns>Markdown 文本。</returns>
    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Isles Multi-Profile Agent Report (`{CoordinatorRunId:D}`)");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Goal**: {EscapeMd(Goal)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Depth**: {Depth} (Per-Profile Worker isolation)");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Concurrency**: requested={RequestedConcurrency}, effective={FinalEffectiveConcurrency}, degraded={DegradedDueToBackpressure}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Outcome**: {SucceededCount}/{Workers.Count} succeeded");
        sb.AppendLine();
        sb.AppendLine("| Profile | Status | Steps | Tokens | Duration (ms) | Summary / Error |");
        sb.AppendLine("| --- | --- | ---: | ---: | ---: | --- |");
        foreach (var w in Workers)
        {
            var detail = !string.IsNullOrWhiteSpace(w.Summary) ? w.Summary : w.ErrorMessage ?? "-";
            sb.Append("| `").Append(w.ProfileId.ToString("D")).Append("` | ")
              .Append(w.Status).Append(" | ")
              .Append(w.StepsExecuted.ToString(CultureInfo.InvariantCulture)).Append(" | ")
              .Append(w.TotalTokens.ToString(CultureInfo.InvariantCulture)).Append(" | ")
              .Append(w.DurationMs.ToString(CultureInfo.InvariantCulture)).Append(" | ")
              .Append(EscapeMd(detail)).AppendLine(" |");
        }

        return sb.ToString();
    }

    /// <summary>对 CSV 单元格做公式前缀中和与 RFC 4180 引号转义。</summary>
    /// <param name="raw">原始文本。</param>
    /// <returns>安全 CSV 单元格文本。</returns>
    private static string EscapeCsv(string raw)
    {
        var text = AgentObservationSanitizer.RedactSecrets(raw)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            text = "'" + text;
        }

        return $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }

    /// <summary>对 Markdown 表格单元格做换行与竖线转义。</summary>
    /// <param name="raw">原始文本。</param>
    /// <returns>安全单元格文本。</returns>
    private static string EscapeMd(string raw) =>
        AgentObservationSanitizer.RedactSecrets(raw)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal);
}
