using System.Globalization;
using System.Text.Json;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Storage;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 扫描本地 <c>&lt;dataDir&gt;/artifacts/</c> 目录下的 <c>receipt.json</c> 与批量运行 <c>batch-report.json</c>（NativeAOT 零反射 <see cref="JsonDocument"/> 解析），
/// 供桌面端「自动化任务中心」按结束时间倒序展示执行历史、失败摘要与产物/截图清单。
/// </summary>
public sealed class FileAutomationReceiptStore : IAutomationReceiptStore
{
    private const long MaxReceiptBytes = 512 * 1024;
    private readonly IAppStoragePaths _paths;

    /// <summary>初始化自动化回执扫描存储。</summary>
    /// <param name="paths">客户端本机存储路径接口。</param>
    public FileAutomationReceiptStore(IAppStoragePaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<AutomationRunRecord>> ListRecentRunsAsync(
        int maxCount = 50,
        CancellationToken cancellationToken = default)
    {
        var limit = Math.Clamp(maxCount, 1, 500);
        return Task.Run<IReadOnlyList<AutomationRunRecord>>(
            () => ScanReceiptsSync(limit, cancellationToken),
            cancellationToken);
    }

    /// <summary>同步扫描产物目录并按时间倒序返回合法回执列表（跳过损坏或超限文件，绝不抛出未处理异常）。</summary>
    /// <param name="limit">最大条数。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>回执只读列表。</returns>
    private List<AutomationRunRecord> ScanReceiptsSync(int limit, CancellationToken ct)
    {
        var artifactsRoot = Path.Combine(_paths.DataDirectory, "artifacts");
        if (!Directory.Exists(artifactsRoot))
        {
            return [];
        }

        var records = new List<AutomationRunRecord>();
        var files = new List<FileInfo>();
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                MaxRecursionDepth = 3,
                IgnoreInaccessible = true,
            };
            foreach (var file in new DirectoryInfo(artifactsRoot).EnumerateFiles("*.json", opts))
            {
                ct.ThrowIfCancellationRequested();
                if (file.Name.Equals("receipt.json", StringComparison.OrdinalIgnoreCase) ||
                    file.Name.Equals("batch-report.json", StringComparison.OrdinalIgnoreCase))
                {
                    if (file.Length is > 0 and <= MaxReceiptBytes)
                    {
                        files.Add(file);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 扫描中途有文件被删除等情况：仍列出已找到的部分。
        }

        foreach (var file in files.OrderByDescending(f => f.LastWriteTimeUtc))
        {
            ct.ThrowIfCancellationRequested();
            if (records.Count >= limit)
            {
                break;
            }

            var parsed = TryParseReceiptFile(artifactsRoot, file);
            if (parsed is not null)
            {
                records.Add(parsed);
            }
        }

        records.Sort((a, b) => b.FinishedAtUtc.CompareTo(a.FinishedAtUtc));
        return records;
    }

    /// <summary>尝试将单个 JSON 回执或批量报告解析为 <see cref="AutomationRunRecord"/>。</summary>
    /// <param name="artifactsRoot">产物根目录。</param>
    /// <param name="file">候选 JSON 文件。</param>
    /// <returns>合法回执记录或 <see langword="null"/>。</returns>
    private static AutomationRunRecord? TryParseReceiptFile(string artifactsRoot, FileInfo file)
    {
        try
        {
            var raw = File.ReadAllText(file.FullName);
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var root = doc.RootElement;
            var dir = file.DirectoryName ?? artifactsRoot;
            var runId = Path.GetRelativePath(artifactsRoot, file.FullName).Replace('\\', '/');

            if (file.Name.Equals("batch-report.json", StringComparison.OrdinalIgnoreCase) ||
                root.TryGetProperty("TotalProfiles", out _) ||
                root.TryGetProperty("totalProfiles", out _))
            {
                var script = GetStringProp(root, "ScriptPath", "scriptPath") ?? string.Empty;
                var total = GetIntProp(root, "TotalProfiles", "totalProfiles") ?? 0;
                var succeeded = GetIntProp(root, "SucceededCount", "succeededCount") ?? 0;
                var failed = GetIntProp(root, "FailedCount", "failedCount") ?? Math.Max(0, total - succeeded);
                var duration = GetLongProp(root, "TotalDurationMs", "totalDurationMs") ?? 0;
                var started = GetDateProp(root, "StartedAtUtc", "startedAtUtc") ?? file.CreationTimeUtc;
                var finished = GetDateProp(root, "FinishedAtUtc", "finishedAtUtc") ?? file.LastWriteTimeUtc;

                string? firstErr = null;
                if (TryGetProp(root, "Results", "results", out var resultsEl) && resultsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in resultsEl.EnumerateArray())
                    {
                        var err = GetStringProp(item, "Error", "error");
                        if (!string.IsNullOrWhiteSpace(err))
                        {
                            firstErr = err;
                            break;
                        }
                    }
                }

                return new AutomationRunRecord(
                    RunId: runId,
                    Kind: "batch",
                    Succeeded: failed == 0 && total > 0,
                    ScriptPath: script,
                    ProfileId: null,
                    ProfileName: $"{succeeded}/{total}",
                    Driver: "batch",
                    StartedAtUtc: started,
                    FinishedAtUtc: finished,
                    DurationMs: duration,
                    ArtifactsDirectory: dir,
                    ReceiptPath: file.FullName,
                    ArtifactFiles: CollectSiblingArtifacts(dir),
                    ErrorMessage: firstErr,
                    TotalProfiles: total,
                    SucceededProfiles: succeeded,
                    FailedProfiles: failed);
            }

            if (!root.TryGetProperty("ok", out var okEl) ||
                (okEl.ValueKind != JsonValueKind.True && okEl.ValueKind != JsonValueKind.False))
            {
                return null;
            }

            var ok = okEl.GetBoolean();
            var scriptPath = GetStringProp(root, "script", "Script") ?? string.Empty;
            var rawProfileId = GetStringProp(root, "profileId", "ProfileId");
            Guid? profileId = Guid.TryParse(rawProfileId, out var parsedId) ? parsedId : null;
            var driver = GetStringProp(root, "driver", "Driver") ?? "cdp-native";
            var startedAt = GetDateProp(root, "startedAt", "StartedAt") ?? file.CreationTimeUtc;
            var finishedAt = GetDateProp(root, "finishedAt", "FinishedAt") ?? file.LastWriteTimeUtc;
            var durationMs = GetLongProp(root, "durationMs", "DurationMs") ?? 0;
            string? errorMsg = null;
            if (root.TryGetProperty("error", out var errEl))
            {
                if (errEl.ValueKind == JsonValueKind.String)
                {
                    errorMsg = errEl.GetString();
                }
                else if (errEl.ValueKind == JsonValueKind.Object)
                {
                    errorMsg = GetStringProp(errEl, "message", "Message") ?? errEl.GetRawText();
                }
            }

            var artifacts = new List<string>();
            if (root.TryGetProperty("artifacts", out var artEl) && artEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in artEl.EnumerateArray())
                {
                    if (a.ValueKind == JsonValueKind.String)
                    {
                        var val = a.GetString();
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            artifacts.Add(val);
                        }
                    }
                }
            }

            if (artifacts.Count == 0)
            {
                artifacts.AddRange(CollectSiblingArtifacts(dir));
            }

            return new AutomationRunRecord(
                RunId: runId,
                Kind: "single",
                Succeeded: ok,
                ScriptPath: scriptPath,
                ProfileId: profileId,
                ProfileName: null,
                Driver: driver,
                StartedAtUtc: startedAt,
                FinishedAtUtc: finishedAt,
                DurationMs: durationMs,
                ArtifactsDirectory: dir,
                ReceiptPath: file.FullName,
                ArtifactFiles: artifacts,
                ErrorMessage: errorMsg,
                TotalProfiles: 1,
                SucceededProfiles: ok ? 1 : 0,
                FailedProfiles: ok ? 0 : 1);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // 字符串含无效字符时 JsonElement 抛出 InvalidOperationException；单个坏文件只跳过自己。
            return null;
        }
    }

    /// <summary>收集产物目录内的截图与日志文件（最多 16 个）。</summary>
    /// <param name="dir">产物目录。</param>
    /// <returns>文件路径列表。</returns>
    private static List<string> CollectSiblingArtifacts(string dir)
    {
        var list = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                var ext = Path.GetExtension(f);
                if (ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".log", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(f);
                    if (list.Count >= 16)
                    {
                        break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return list;
    }

    /// <summary>按备选属性名尝试读取 JSON 元素。</summary>
    /// <param name="obj">JSON 对象。</param>
    /// <param name="a">首选键名。</param>
    /// <param name="b">备选键名。</param>
    /// <param name="value">输出元素。</param>
    /// <returns>命中返回 <see langword="true"/>。</returns>
    private static bool TryGetProp(JsonElement obj, string a, string b, out JsonElement value)
    {
        value = default;
        return obj.ValueKind == JsonValueKind.Object && (obj.TryGetProperty(a, out value) || obj.TryGetProperty(b, out value));
    }

    /// <summary>按备选键名读取字符串属性。</summary>
    /// <param name="obj">JSON 对象。</param>
    /// <param name="a">首选键名。</param>
    /// <param name="b">备选键名。</param>
    /// <returns>字符串值或 <see langword="null"/>。</returns>
    private static string? GetStringProp(JsonElement obj, string a, string b) =>
        TryGetProp(obj, a, b, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    /// <summary>按备选键名读取 32 位整数属性。</summary>
    /// <param name="obj">JSON 对象。</param>
    /// <param name="a">首选键名。</param>
    /// <param name="b">备选键名。</param>
    /// <returns>整数值或 <see langword="null"/>。</returns>
    private static int? GetIntProp(JsonElement obj, string a, string b) =>
        TryGetProp(obj, a, b, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v) ? v : null;

    /// <summary>按备选键名读取 64 位整数属性。</summary>
    /// <param name="obj">JSON 对象。</param>
    /// <param name="a">首选键名。</param>
    /// <param name="b">备选键名。</param>
    /// <returns>长整型值或 <see langword="null"/>。</returns>
    private static long? GetLongProp(JsonElement obj, string a, string b) =>
        TryGetProp(obj, a, b, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var v) ? v : null;

    /// <summary>按备选键名解析 ISO-8601 时间戳属性。</summary>
    /// <param name="obj">JSON 对象。</param>
    /// <param name="a">首选键名。</param>
    /// <param name="b">备选键名。</param>
    /// <returns>解析后的 UTC 时间戳或 <see langword="null"/>。</returns>
    private static DateTimeOffset? GetDateProp(JsonElement obj, string a, string b)
    {
        var raw = GetStringProp(obj, a, b);
        return !string.IsNullOrWhiteSpace(raw) &&
               DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto)
            ? dto.ToUniversalTime()
            : null;
    }
}
