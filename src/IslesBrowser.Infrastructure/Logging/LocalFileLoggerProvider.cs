using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using IslesBrowser.Core.Storage;
using Microsoft.Extensions.Logging;

namespace IslesBrowser.Infrastructure.Logging;

/// <summary>
/// 零第三方依赖、NativeAOT 兼容的本地按日滚动文件日志提供程序。
/// 日志默认写入 <c>%LOCALAPPDATA%\IslesBrowser\logs\isles-yyyyMMdd.log</c>，自动保留最近 7 天日志，且写盘异常绝不阻断客户端运行。
/// </summary>
public sealed class LocalFileLoggerProvider : ILoggerProvider
{
    private const int RetentionDays = 7;

    private readonly string _logsDirectory;
    private readonly Lock _writeLock = new();
    private readonly ConcurrentDictionary<string, LocalFileLogger> _loggers = new(StringComparer.Ordinal);
    private string? _lastCleanupDate;
    private bool _disposed;

    /// <summary>
    /// 初始化本地文件日志提供程序。
    /// </summary>
    /// <param name="paths">
    /// 客户端存储路径接口。
    /// </param>
    public LocalFileLoggerProvider(IAppStoragePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _logsDirectory = paths.LogsDirectory;
    }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName)
    {
        ArgumentNullException.ThrowIfNull(categoryName);
        return _loggers.GetOrAdd(categoryName, name => new LocalFileLogger(name, WriteEntry));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _disposed = true;
        _loggers.Clear();
    }

    /// <summary>
    /// 将单条已格式化的日志记录线程安全地追加写入当日日志文件。
    /// </summary>
    /// <param name="timestamp">
    /// 日志产生的 UTC 时间戳。
    /// </param>
    /// <param name="level">
    /// 日志严重级别。
    /// </param>
    /// <param name="category">
    /// 日志分类名称。
    /// </param>
    /// <param name="message">
    /// 已脱敏的日志消息正文。
    /// </param>
    /// <param name="exception">
    /// 可选关联异常对象。
    /// </param>
    private void WriteEntry(DateTimeOffset timestamp, LogLevel level, string category, string message, Exception? exception)
    {
        if (_disposed)
        {
            return;
        }

        var dateStamp = timestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var line = FormatLine(timestamp, level, category, message, exception);

        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(_logsDirectory);
                if (!string.Equals(_lastCleanupDate, dateStamp, StringComparison.Ordinal))
                {
                    CleanupExpiredLogs(timestamp);
                    _lastCleanupDate = dateStamp;
                }

                var logPath = Path.Combine(_logsDirectory, $"isles-{dateStamp}.log");
                File.AppendAllText(logPath, line, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // 日志目录受限或磁盘满时静默忽略，确保不干扰桌面端与内核启动主流程。
            }
        }
    }

    /// <summary>
    /// 组装单条结构化文本日志行。
    /// </summary>
    /// <param name="timestamp">
    /// UTC 时间戳。
    /// </param>
    /// <param name="level">
    /// 日志级别。
    /// </param>
    /// <param name="category">
    /// 分类名称。
    /// </param>
    /// <param name="message">
    /// 日志消息文本。
    /// </param>
    /// <param name="exception">
    /// 可选异常对象。
    /// </param>
    /// <returns>
    /// 带换行符的完整日志文本。
    /// </returns>
    private static string FormatLine(DateTimeOffset timestamp, LogLevel level, string category, string message, Exception? exception)
    {
        var levelTag = level switch
        {
            LogLevel.Trace => "TRC",
            LogLevel.Debug => "DBG",
            LogLevel.Information => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            LogLevel.Critical => "CRT",
            _ => "NON",
        };

        var sb = new StringBuilder(160);
        sb.Append(timestamp.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
        sb.Append(" [").Append(levelTag).Append("] ");
        sb.Append(category).Append(": ");
        sb.Append(message.Replace('\r', ' ').Replace('\n', ' '));
        if (exception is not null)
        {
            sb.Append(" | ").Append(exception.GetType().Name).Append(": ").Append(exception.Message.Replace('\r', ' ').Replace('\n', ' '));
        }

        sb.Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// 清理超过保留天数的历史日志文件。
    /// </summary>
    /// <param name="now">
    /// 当前 UTC 时间。
    /// </param>
    private void CleanupExpiredLogs(DateTimeOffset now)
    {
        var cutoff = now.UtcDateTime.AddDays(-RetentionDays);
        foreach (var file in Directory.EnumerateFiles(_logsDirectory, "isles-*.log"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    File.Delete(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
