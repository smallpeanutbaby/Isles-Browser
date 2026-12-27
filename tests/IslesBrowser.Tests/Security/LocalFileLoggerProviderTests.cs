using IslesBrowser.Infrastructure.Logging;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.Logging;
using Xunit;

namespace IslesBrowser.Tests.Security;

/// <summary>
/// 验证 <see cref="LocalFileLoggerProvider"/> 记录完整异常、脱敏敏感值并容忍其他进程短暂占用日志文件。
/// </summary>
public sealed class LocalFileLoggerProviderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-log-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证内部异常与堆栈写入缩进续行、敏感值被脱敏，且异常文本中的换行无法伪造独立日志行。
    /// </summary>
    [Fact]
    public void Log_Exception_WritesInnerDetailsRedactedAndIndented()
    {
        var paths = new AppPaths(_tempDir);
        using var provider = new LocalFileLoggerProvider(paths);
        var logger = provider.CreateLogger("Test");

        try
        {
            throw new InvalidOperationException("outer\nforged line", new IOException("password=example-value-123"));
        }
        catch (InvalidOperationException ex)
        {
            logger.Log(LogLevel.Error, default, "operation failed", ex, static (state, _) => state);
        }

        var lines = File.ReadAllLines(Assert.Single(Directory.GetFiles(paths.LogsDirectory)));
        Assert.Contains("[ERR] Test: operation failed", lines[0], StringComparison.Ordinal);
        Assert.All(lines.Skip(1), line => Assert.StartsWith("    ", line, StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains(nameof(IOException), StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains(nameof(Log_Exception_WritesInnerDetailsRedactedAndIndented), StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains("example-value-123", StringComparison.Ordinal));
    }

    /// <summary>
    /// 验证日志文件被短暂独占时记录仍会在释放后写入。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Log_FileBrieflyLocked_IsWrittenAfterRelease()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        FileStream? holder = null;
        var retried = 0;
        using var provider = new LocalFileLoggerProvider(paths)
        {
            OnAppendRetry = () =>
            {
                Interlocked.Increment(ref retried);
                Interlocked.Exchange(ref holder, null)?.Dispose();
            },
        };
        var logger = provider.CreateLogger("Test");
        logger.Log(LogLevel.Information, default, "first", null, static (state, _) => state);
        var logPath = Assert.Single(Directory.GetFiles(paths.LogsDirectory));

        holder = new FileStream(logPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        try
        {
            logger.Log(LogLevel.Information, default, "second", null, static (state, _) => state);
        }
        finally
        {
            Interlocked.Exchange(ref holder, null)?.Dispose();
        }

        Assert.True(Volatile.Read(ref retried) >= 1);
        Assert.Contains("second", await File.ReadAllTextAsync(logPath, ct), StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
