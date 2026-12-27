using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Infrastructure.Storage;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 把审计记录逐行写入日志目录的接收器，程序退出后仍可查阅。每行一条 JSON，写满后换新文件，只保留上一份。
/// 明细先经 <see cref="AgentObservationSanitizer.RedactSecrets"/> 脱敏；写盘失败不影响被审计的操作。
/// </summary>
public sealed class FileAgentAuditSink : IAgentAuditSink
{
    private const string FileName = "agent-audit.jsonl";
    private const string PreviousFileName = "agent-audit.1.jsonl";
    private const long MaxFileBytes = 8 * 1024 * 1024;
    private const int MaxReadCount = 10_000;
    private const int OpenAttempts = 5;

    private readonly AppPaths _paths;
    private readonly InMemoryAgentAuditSink _recent = new();
    private readonly Lock _writeGate = new();

    /// <summary>
    /// 初始化审计文件接收器。
    /// </summary>
    /// <param name="paths">应用数据路径。</param>
    public FileAgentAuditSink(AppPaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    /// <summary>
    /// 读取磁盘上最近的审计记录，包括之前运行时写入的。
    /// </summary>
    /// <param name="paths">应用数据路径。</param>
    /// <param name="count">最多返回条数。</param>
    /// <returns>按时间先后排列的记录，最新的在最后；没有记录时为空。</returns>
    public static IReadOnlyList<AgentAuditRecord> ReadRecent(AppPaths paths, int count)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var take = Math.Clamp(count, 1, MaxReadCount);
        var recent = new Queue<AgentAuditRecord>();
        string[] fileNames = [PreviousFileName, FileName];
        foreach (var fileName in fileNames)
        {
            var path = Path.Combine(paths.LogsDirectory, fileName);
            if (!File.Exists(path))
            {
                continue;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (TryParse(line) is not { } record)
                {
                    continue;
                }

                if (recent.Count == take)
                {
                    recent.Dequeue();
                }

                recent.Enqueue(record);
            }
        }

        return recent.ToArray();
    }

    /// <inheritdoc />
    public void Record(AgentAuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _recent.Record(record);
        var sanitized = record with { RedactedDetail = AgentObservationSanitizer.RedactSecrets(record.RedactedDetail) };
        var line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(sanitized, AgentCoreJsonContext.Default.AgentAuditRecord) + "\n");
        lock (_writeGate)
        {
            try
            {
                Directory.CreateDirectory(_paths.LogsDirectory);
                Append(line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<AgentAuditRecord> GetRecent(int maxCount = 200) => _recent.GetRecent(maxCount);

    /// <summary>
    /// 解析一行记录；程序中途退出时最后一行可能不完整，跳过即可。
    /// </summary>
    /// <param name="line">一行文本。</param>
    /// <returns>记录；无法解析时返回 <see langword="null"/>。</returns>
    private static AgentAuditRecord? TryParse(string line)
    {
        try
        {
            return string.IsNullOrWhiteSpace(line) ? null : JsonSerializer.Deserialize(line, AgentCoreJsonContext.Default.AgentAuditRecord);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 追加一行。桌面端与命令行可能同时在写，因此每次独占打开，被占用时稍后重试。
    /// </summary>
    /// <param name="line">已编码的一行。</param>
    private void Append(byte[] line)
    {
        var path = Path.Combine(_paths.LogsDirectory, FileName);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var current = new FileInfo(path);
                if (current.Exists && current.Length > MaxFileBytes)
                {
                    File.Move(path, Path.Combine(_paths.LogsDirectory, PreviousFileName), overwrite: true);
                }

                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                stream.Write(line);
                return;
            }
            catch (IOException) when (attempt < OpenAttempts)
            {
                Thread.Sleep(10);
            }
        }
    }
}
