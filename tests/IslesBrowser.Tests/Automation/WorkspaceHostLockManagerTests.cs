using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;
using IslesBrowser.Infrastructure.Automation;
using Xunit;

namespace IslesBrowser.Tests.Automation;

/// <summary>
/// 验证 <see cref="WorkspaceHostLockManager"/> 的互斥、身份记录与错误区分，以及 <see cref="AutomationDiscoveryStore"/> 写出文件的访问权限。
/// </summary>
public sealed class WorkspaceHostLockManagerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-hostlock-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证同一目录只能有一个宿主持锁：持锁期间他人只能读到身份记录，释放后记录消失且可重新获取。
    /// </summary>
    [Fact]
    public void TryAcquire_WhileHeld_IsRefusedUntilReleased()
    {
        using (var first = WorkspaceHostLockManager.TryAcquire(_tempDir, WorkspaceHostMode.Desktop, "first", publishesDiscovery: false))
        {
            Assert.NotNull(first);
            var second = WorkspaceHostLockManager.TryAcquire(_tempDir, WorkspaceHostMode.CliServe, "second", publishesDiscovery: false, out var fileError);
            Assert.Null(second);
            Assert.Null(fileError);
            Assert.Equal(first.Record.InstanceNonce, WorkspaceHostLockManager.TryReadActiveRecord(_tempDir)?.InstanceNonce);
        }

        Assert.Null(WorkspaceHostLockManager.TryReadActiveRecord(_tempDir));
        using var next = WorkspaceHostLockManager.TryAcquire(_tempDir, WorkspaceHostMode.CliServe, "next", publishesDiscovery: false);
        Assert.NotNull(next);
        Assert.Equal("next", WorkspaceHostLockManager.TryReadActiveRecord(_tempDir)?.OwnerId);
    }

    /// <summary>
    /// 验证锁文件无法读写时给出具体错误，而不是当成已有宿主在运行。
    /// </summary>
    [Fact]
    public void TryAcquire_LockFileUnusable_ReportsFileError()
    {
        // 同名目录在各系统上都无法作为文件打开。
        Directory.CreateDirectory(Path.Combine(_tempDir, WorkspaceHostLockManager.LockFileName));

        var handle = WorkspaceHostLockManager.TryAcquire(_tempDir, WorkspaceHostMode.Desktop, "desktop", publishesDiscovery: false, out var fileError);

        Assert.Null(handle);
        Assert.NotNull(fileError);
    }

    /// <summary>
    /// 验证 Linux / macOS 上释放后保留锁文件，避免新旧两个锁文件被两个宿主同时锁住。
    /// </summary>
    [Fact]
    public void Release_OnUnix_KeepsLockFile()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        WorkspaceHostLockManager.TryAcquire(_tempDir, WorkspaceHostMode.Desktop, "desktop", publishesDiscovery: false)?.Dispose();

        Assert.True(File.Exists(Path.Combine(_tempDir, WorkspaceHostLockManager.LockFileName)));
    }

    /// <summary>
    /// 验证 Linux / macOS 上含访问令牌的发现文件只允许当前用户读写，覆盖旧文件时也是如此。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task DiscoveryFile_OnUnix_IsReadableOnlyByOwner()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "automation-api.json");
        await File.WriteAllTextAsync(path, "{}", ct);

        await AutomationDiscoveryStore.WriteAsync(path, new AutomationDiscoveryInfo { Port = 19500, BaseUrl = "http://127.0.0.1:19500", Token = "test-token" }, ct);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Contains("test-token", await File.ReadAllTextAsync(path, ct), StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(_tempDir));
    }

    /// <summary>
    /// 清理测试临时目录。
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
