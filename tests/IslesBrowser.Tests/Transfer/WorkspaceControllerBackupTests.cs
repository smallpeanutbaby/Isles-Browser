using System.Text;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Desktop.Services;
using IslesBrowser.Infrastructure.Kernel;
using IslesBrowser.Infrastructure.Networking;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Settings;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Infrastructure.Transfer;
using Xunit;

namespace IslesBrowser.Tests.Transfer;

/// <summary>
/// 验证 <see cref="WorkspaceController.ExportBackupToFileAsync"/> 在导出超限或校验失败时绝不覆盖已有有效备份文件。
/// </summary>
public sealed class WorkspaceControllerBackupTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-ctrl-bkp-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证当目标路径已存在有效备份时，后续超限或损坏导出会在替换前失败，既有备份文件保持原样可读且无残留临时文件。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ExportBackupToFileAsync_PreservesExistingValidBackupWhenExportFailsValidation()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new PlainStubSecretProtector();
        var proxies = new SqliteProxyRepository(db, protector);
        var profiles = new SqliteProfileRepository(db);
        var settingsStore = new JsonSettingsStore(paths);
        var kernelLocator = new LocalKernelLocator(paths.DataDirectory);
        using var launcher = new NoopProfileLauncher();
        using var checkupServer = new LocalCheckupServer();
        var realTransfer = new WorkspaceTransferService(db, protector, profiles, proxies);
        var dataStore = new NoopProfileDataStore();

        _ = await proxies.CreateAsync(new ProxyDraft("US-01", ProxyProtocol.Socks5, "198.51.100.10", 1080, "alice", "secret"), ct);
        _ = await profiles.CreateAsync(new ProfileDraft("Store-01", "US", null, "original"), ct);

        var controller = new WorkspaceController(
            profiles,
            proxies,
            settingsStore,
            kernelLocator,
            launcher,
            checkupServer,
            realTransfer,
            paths,
            dataStore);

        var backupPath = Path.Combine(_tempDir, "workspace.islesbackup");
        var initialCounts = await controller.ExportBackupToFileAsync(backupPath, "StrongPass#2026", includeProxyPasswords: true, cancellationToken: ct);
        Assert.NotNull(initialCounts);
        Assert.Equal((1, 1), initialCounts.Value);
        var originalContent = await File.ReadAllTextAsync(backupPath, ct);

        // 同名备份已存在而用户尚未同意覆盖：不写入任何内容。
        Assert.Null(await controller.ExportBackupToFileAsync(backupPath, "OtherPass#2026", includeProxyPasswords: true, cancellationToken: ct));
        Assert.Equal(originalContent, await File.ReadAllTextAsync(backupPath, ct));

        // 模拟导出服务返回超过 16 MiB 上限或损坏的归档：控制器必须在替换前拒绝且完整保留原有备份文件。
        var oversizedStubTransfer = new FixedArchiveTransferService(new string('A', BackupArchiveCrypto.MaxArchiveBytes + 128));
        var failingController = new WorkspaceController(
            profiles,
            proxies,
            settingsStore,
            kernelLocator,
            launcher,
            checkupServer,
            oversizedStubTransfer,
            paths,
            dataStore);

        await Assert.ThrowsAsync<FormatException>(
            () => failingController.ExportBackupToFileAsync(backupPath, "StrongPass#2026", includeProxyPasswords: true, overwriteExisting: true, ct));

        var preservedContent = await File.ReadAllTextAsync(backupPath, ct);
        Assert.Equal(originalContent, preservedContent);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        var restored = BackupArchiveCrypto.Decrypt(preservedContent, "StrongPass#2026");
        Assert.Single(restored.Profiles);
        Assert.Single(restored.Proxies);
        Assert.Equal("Store-01", restored.Profiles[0].Name);

        // 用户同意后才覆盖。
        Assert.NotNull(await controller.ExportBackupToFileAsync(backupPath, "OtherPass#2026", includeProxyPasswords: true, overwriteExisting: true, ct));
        Assert.Single(BackupArchiveCrypto.Decrypt(await File.ReadAllTextAsync(backupPath, ct), "OtherPass#2026").Profiles);
    }

    /// <summary>
    /// 清理测试临时目录与 SQLite 连接池。
    /// </summary>
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// 仅返回固定归档字符串的传输服务测试桩。
    /// </summary>
    private sealed class FixedArchiveTransferService(string archivePayload) : IWorkspaceTransferService
    {
        /// <inheritdoc />
        public Task<BatchProxyImportOutcome> ImportProxiesFromTextAsync(string rawLines, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<string> ExportEncryptedBackupAsync(string passphrase, bool includeProxyPasswords, CancellationToken cancellationToken = default) =>
            Task.FromResult(archivePayload);

        /// <inheritdoc />
        public Task<WorkspaceImportResult> ImportEncryptedBackupAsync(string archiveJson, string passphrase, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>
    /// 测试用内存密钥保护器。
    /// </summary>
    private sealed class PlainStubSecretProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => Encoding.UTF8.GetBytes("p:" + plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] protectedBytes) => Encoding.UTF8.GetString(protectedBytes)[2..];
    }

    /// <summary>
    /// 空操作环境磁盘清理器测试桩。
    /// </summary>
    private sealed class NoopProfileDataStore : IProfileDataStore
    {
        /// <inheritdoc />
        public bool DeleteProfileData(Guid profileId) => false;
    }

    /// <summary>
    /// 空操作启动器测试桩。
    /// </summary>
    private sealed class NoopProfileLauncher : IProfileLauncher
    {
        /// <inheritdoc />
        public event EventHandler? SessionsChanged
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<Guid, ProfileSessionInfo> GetRunningSessions() =>
            new Dictionary<Guid, ProfileSessionInfo>();

        /// <inheritdoc />
        public bool IsRunning(Guid profileId) => false;

        /// <inheritdoc />
        public bool IsLaunching(Guid profileId) => false;

        /// <inheritdoc />
        public Task<ProfileLaunchResult> LaunchAsync(
            BrowserProfile profile,
            KernelInfo kernel,
            AppSettings settings,
            string? initialUrl = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProfileLaunchResult(false, null, "Not used"));

        /// <inheritdoc />
        public Task<ProfileLaunchResult> LaunchAsync(
            BrowserProfile profile,
            KernelInfo kernel,
            AppSettings settings,
            ProfileLaunchOptions? options,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProfileLaunchResult(false, null, "Not used"));

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, Guid? expectedSessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        /// <inheritdoc />
        public Task<bool> StopAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}
