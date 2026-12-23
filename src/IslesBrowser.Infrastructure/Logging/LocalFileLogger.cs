using Microsoft.Extensions.Logging;

namespace IslesBrowser.Infrastructure.Logging;

/// <summary>
/// 由 <see cref="LocalFileLoggerProvider"/> 创建的分类日志记录器。
/// </summary>
internal sealed class LocalFileLogger : ILogger
{
    private readonly string _category;
    private readonly Action<DateTimeOffset, LogLevel, string, string, Exception?> _sink;

    /// <summary>
    /// 初始化分类日志记录器。
    /// </summary>
    /// <param name="category">
    /// 日志分类名。
    /// </param>
    /// <param name="sink">
    /// 实际执行文件追加写入的回调函数。
    /// </param>
    public LocalFileLogger(string category, Action<DateTimeOffset, LogLevel, string, string, Exception?> sink)
    {
        _category = category;
        _sink = sink;
    }

    /// <inheritdoc />
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    /// <inheritdoc />
    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var message = formatter(state, exception);
        if (string.IsNullOrEmpty(message) && exception is null)
        {
            return;
        }

        _sink(DateTimeOffset.UtcNow, logLevel, _category, message, exception);
    }
}
