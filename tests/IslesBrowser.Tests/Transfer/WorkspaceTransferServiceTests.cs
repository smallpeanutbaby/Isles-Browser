using System.Security.Cryptography;
using System.Text;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Infrastructure.Transfer;
using Xunit;

namespace IslesBrowser.Tests.Transfer;

/// <summary>
/// 验证 <see cref="WorkspaceTransferService"/> 在真实 SQLite 上的批量代理导入、跨机加密备份恢复
/// （含代理外键重映射与新机密钥重加密），以及中途失败时的跨仓储原子事务回滚与干净重试。
/// </summary>
public sealed class WorkspaceTransferServiceTests : IDisposable
{
    private readonly string _sourceDir = Path.Combine(Path.GetTempPath(), $"isles-xfer-src-{Guid.NewGuid():N}");
    private readonly string _destDir = Path.Combine(Path.GetTempPath(), $"isles-xfer-dst-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证从源机导出加密备份并在全新目标数据库（不同本地加密保护器）导入后，代理凭据与环境代理绑定均完整还原。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ExportAndImport_CrossMachineRoundTrip_RemapsProxyBindingsAndReEncryptsSecrets()
    {
        var ct = TestContext.Current.CancellationToken;

        var srcPaths = new AppPaths(_sourceDir);
        var srcDb = new SqliteDatabase(srcPaths);
        await srcDb.InitializeAsync(ct);
        var srcProtector = new TaggedSecretProtector("SRC-MACHINE:");
        var srcProxies = new SqliteProxyRepository(srcDb, srcProtector);
        var srcProfiles = new SqliteProfileRepository(srcDb);
        var srcTransfer = new WorkspaceTransferService(srcDb, srcProtector, srcProfiles, srcProxies);

        var batchOutcome = await srcTransfer.ImportProxiesFromTextAsync(
            """
            # Demo batch
            socks5://u1:p1secret@198.51.100.11:1080
            http://198.51.100.12:8080
            invalid-line-here
            """,
            ct);
        Assert.Equal(2, batchOutcome.ImportedCount);
        Assert.Single(batchOutcome.Errors);

        var allSrcProxies = await srcProxies.ListAsync(ct);
        var boundProxy = allSrcProxies.Single(p => p.Host == "198.51.100.11");
        await srcProfiles.CreateAsync(new ProfileDraft("Shop-US-01", "US", boundProxy.Id, "migrated"), ct);
        await srcProfiles.CreateAsync(new ProfileDraft("Direct-Local", null, null, null), ct);

        var archiveWithSecrets = await srcTransfer.ExportEncryptedBackupAsync("MigrationKey#2026", includeProxyPasswords: true, ct);
        var archiveWithoutSecrets = await srcTransfer.ExportEncryptedBackupAsync("MigrationKey#2026", includeProxyPasswords: false, ct);

        var dstPaths = new AppPaths(_destDir);
        var dstDb = new SqliteDatabase(dstPaths);
        await dstDb.InitializeAsync(ct);
        var dstProtector = new TaggedSecretProtector("DST-MACHINE:");
        var dstProxies = new SqliteProxyRepository(dstDb, dstProtector);
        var dstProfiles = new SqliteProfileRepository(dstDb);
        var dstTransfer = new WorkspaceTransferService(dstDb, dstProtector, dstProfiles, dstProxies);

        var restored = await dstTransfer.ImportEncryptedBackupAsync(archiveWithSecrets, "MigrationKey#2026", ct);
        Assert.Equal(2, restored.ImportedProxies);
        Assert.Equal(2, restored.ImportedProfiles);

        var dstProxyList = await dstProxies.ListAsync(ct);
        var dstProfileList = await dstProfiles.ListAsync(ct);
        var restoredShop = dstProfileList.Single(p => p.Name == "Shop-US-01");
        var restoredDirect = dstProfileList.Single(p => p.Name == "Direct-Local");
        Assert.NotNull(restoredShop.ProxyId);
        Assert.NotEqual(boundProxy.Id, restoredShop.ProxyId);
        Assert.Null(restoredDirect.ProxyId);

        var restoredProxy = dstProxyList.Single(p => p.Id == restoredShop.ProxyId);
        Assert.Equal("198.51.100.11", restoredProxy.Host);
        var restoredCreds = await dstProxies.GetCredentialsByIdAsync(restoredProxy.Id, ct);
        Assert.NotNull(restoredCreds);
        Assert.Equal("p1secret", restoredCreds.Password);

        var noSecretPkg = Core.Transfer.BackupArchiveCrypto.Decrypt(archiveWithoutSecrets, "MigrationKey#2026");
        Assert.All(noSecretPkg.Proxies, p => Assert.Null(p.Password));
    }

    /// <summary>
    /// 验证导入中途发生加密异常时，已插入的代理会在同一 SQLite 事务内完整回滚（零残留脏记录），随后重试可无重复地完整导入。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ImportEncryptedBackupAsync_WhenFailsMidway_RollsBackAtomicallyAndAllowsCleanRetry()
    {
        var ct = TestContext.Current.CancellationToken;

        var srcDb = new SqliteDatabase(new AppPaths(_sourceDir));
        await srcDb.InitializeAsync(ct);
        var srcProtector = new TaggedSecretProtector("SRC:");
        var srcProxies = new SqliteProxyRepository(srcDb, srcProtector);
        var srcProfiles = new SqliteProfileRepository(srcDb);
        var srcTransfer = new WorkspaceTransferService(srcDb, srcProtector, srcProfiles, srcProxies);

        var p1 = await srcProxies.CreateAsync(new ProxyDraft("P1", ProxyProtocol.Socks5, "198.51.100.1", 1080, "u1", "pw1"), ct);
        _ = await srcProxies.CreateAsync(new ProxyDraft("P2", ProxyProtocol.Socks5, "198.51.100.2", 1080, "u2", "pw2"), ct);
        await srcProfiles.CreateAsync(new ProfileDraft("Env-1", "Ops", p1.Id, null), ct);

        var archive = await srcTransfer.ExportEncryptedBackupAsync("RetryPass#2026", includeProxyPasswords: true, ct);

        var dstDb = new SqliteDatabase(new AppPaths(_destDir));
        await dstDb.InitializeAsync(ct);
        var flakyProtector = new FailOnNthProtectProtector(failCallNumber: 2);
        var dstProxies = new SqliteProxyRepository(dstDb, flakyProtector);
        var dstProfiles = new SqliteProfileRepository(dstDb);
        var dstTransfer = new WorkspaceTransferService(dstDb, flakyProtector, dstProfiles, dstProxies);

        await Assert.ThrowsAsync<CryptographicException>(
            () => dstTransfer.ImportEncryptedBackupAsync(archive, "RetryPass#2026", ct));

        // 第一次中途失败后，SQLite 必须零残留记录。
        Assert.Empty(await dstProxies.ListAsync(ct));
        Assert.Empty(await dstProfiles.ListAsync(ct));

        // 解除故障后重试导入，结果精确无重复。
        flakyProtector.DisableFault();
        var retried = await dstTransfer.ImportEncryptedBackupAsync(archive, "RetryPass#2026", ct);
        Assert.Equal(2, retried.ImportedProxies);
        Assert.Equal(1, retried.ImportedProfiles);
        Assert.Equal(2, (await dstProxies.ListAsync(ct)).Count);
        Assert.Single(await dstProfiles.ListAsync(ct));
    }

    /// <summary>
    /// 验证导入预检会显式拒绝重复代理 ID 与悬挂的非空代理外键引用（绝不静默覆盖或降级为直连）。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ImportEncryptedBackupAsync_RejectsDuplicateProxyIdAndDanglingProxyReference()
    {
        var ct = TestContext.Current.CancellationToken;
        var dstDb = new SqliteDatabase(new AppPaths(_destDir));
        await dstDb.InitializeAsync(ct);
        var protector = new TaggedSecretProtector("DST:");
        var proxies = new SqliteProxyRepository(dstDb, protector);
        var profiles = new SqliteProfileRepository(dstDb);
        var transfer = new WorkspaceTransferService(dstDb, protector, profiles, proxies);

        var dupId = Guid.NewGuid();
        var dupPackage = new Core.Transfer.WorkspaceExportPackage(
            Core.Transfer.WorkspaceExportPackage.CurrentSchemaVersion,
            DateTimeOffset.UtcNow,
            [
                new Core.Transfer.ProxyTransferRecord(dupId, "A", ProxyProtocol.Socks5, "198.51.100.1", 1080, null, null, null),
                new Core.Transfer.ProxyTransferRecord(dupId, "B", ProxyProtocol.Http, "198.51.100.2", 8080, null, null, null),
            ],
            []);
        var dupArchive = Core.Transfer.BackupArchiveCrypto.Encrypt(dupPackage, "Integrity#2026");

        await Assert.ThrowsAsync<FormatException>(() => transfer.ImportEncryptedBackupAsync(dupArchive, "Integrity#2026", ct));

        var danglingPackage = new Core.Transfer.WorkspaceExportPackage(
            Core.Transfer.WorkspaceExportPackage.CurrentSchemaVersion,
            DateTimeOffset.UtcNow,
            [],
            [
                new Core.Transfer.ProfileTransferRecord(Guid.NewGuid(), "Dangling", null, Guid.NewGuid(), null),
            ]);
        var danglingArchive = Core.Transfer.BackupArchiveCrypto.Encrypt(danglingPackage, "Integrity#2026");

        await Assert.ThrowsAsync<FormatException>(() => transfer.ImportEncryptedBackupAsync(danglingArchive, "Integrity#2026", ct));

        Assert.Empty(await proxies.ListAsync(ct));
        Assert.Empty(await profiles.ListAsync(ct));
    }

    /// <summary>
    /// 验证批量代理导入在写入数据库/加密阶段失败时，错误明细保留原始 1-based 行号（而非报告 0）。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ImportProxiesFromTextAsync_PreservesOriginalLineNumberOnPersistenceFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        var db = new SqliteDatabase(new AppPaths(_destDir));
        await db.InitializeAsync(ct);
        var flakyProtector = new FailOnNthProtectProtector(failCallNumber: 2);
        var proxies = new SqliteProxyRepository(db, flakyProtector);
        var profiles = new SqliteProfileRepository(db);
        var transfer = new WorkspaceTransferService(db, flakyProtector, profiles, proxies);

        const string lines = """
            # comment line 1
            socks5://u1:p1@198.51.100.1:1080

            socks5://u2:p2@198.51.100.2:1080
            """;

        var outcome = await transfer.ImportProxiesFromTextAsync(lines, ct);
        Assert.Equal(1, outcome.ImportedCount);
        var err = Assert.Single(outcome.Errors);
        Assert.Equal(4, err.LineNumber);
    }

    /// <summary>
    /// 验证加密工作区备份导出与跨机恢复完整保留环境的细粒度自定义指纹覆写配置。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ExportAndImport_PreservesCustomFingerprintOverrides()
    {
        var ct = TestContext.Current.CancellationToken;
        var srcDb = new SqliteDatabase(new AppPaths(_sourceDir));
        await srcDb.InitializeAsync(ct);
        var srcProtector = new TaggedSecretProtector("M1:");
        var srcProfiles = new SqliteProfileRepository(srcDb);
        var srcProxies = new SqliteProxyRepository(srcDb, srcProtector);
        var srcTransfer = new WorkspaceTransferService(srcDb, srcProtector, srcProfiles, srcProxies);

        var custom = new FingerprintOverrides
        {
            GpuPresetId = "iris-xe",
            HardwareConcurrency = 12,
            DeviceMemory = 16,
            ScreenWidth = 2560,
            ScreenHeight = 1440,
            DevicePixelRatio = 1.25,
            RegionCode = "GB",
            Timezone = "Europe/London",
            CanvasSeed = 54321,
        };
        await srcProfiles.CreateAsync(new ProfileDraft("UK-Custom", "EU", null, "tuned", custom), ct);

        var archive = await srcTransfer.ExportEncryptedBackupAsync("pass-123456", includeProxyPasswords: true, ct);

        var dstDb = new SqliteDatabase(new AppPaths(_destDir));
        await dstDb.InitializeAsync(ct);
        var dstProtector = new TaggedSecretProtector("M2:");
        var dstProfiles = new SqliteProfileRepository(dstDb);
        var dstProxies = new SqliteProxyRepository(dstDb, dstProtector);
        var dstTransfer = new WorkspaceTransferService(dstDb, dstProtector, dstProfiles, dstProxies);

        var res = await dstTransfer.ImportEncryptedBackupAsync(archive, "pass-123456", ct);
        Assert.Equal(1, res.ImportedProfiles);

        var imported = Assert.Single(await dstProfiles.ListAsync(ct));
        Assert.Equal("UK-Custom", imported.Name);
        Assert.Equal(custom, imported.FingerprintOverrides);
    }

    /// <summary>
    /// 验证恢复备份沿用原环境标识，未覆写的确定性指纹保持不变；标识已被占用时分配新标识并在结果中列出环境名称。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ImportEncryptedBackupAsync_KeepsProfileIdentityAndReportsReidentifiedProfiles()
    {
        var ct = TestContext.Current.CancellationToken;
        var db = new SqliteDatabase(new AppPaths(_sourceDir));
        await db.InitializeAsync(ct);
        var protector = new TaggedSecretProtector("M1:");
        var profiles = new SqliteProfileRepository(db);
        var transfer = new WorkspaceTransferService(db, protector, profiles, new SqliteProxyRepository(db, protector));

        var original = await profiles.CreateAsync(new ProfileDraft("Shop-01"), ct);
        var archive = await transfer.ExportEncryptedBackupAsync("pass-123456", includeProxyPasswords: true, ct);
        Assert.True(await profiles.DeleteAsync(original.Id, ct));

        var restored = await transfer.ImportEncryptedBackupAsync(archive, "pass-123456", ct);

        Assert.Null(restored.ReidentifiedProfiles);
        var reloaded = Assert.Single(await profiles.ListAsync(ct));
        Assert.Equal(original.Id, reloaded.Id);
        Assert.Equal(
            FingerprintPersonaGenerator.Generate(original, "159.0.8154.59").CanvasSeed,
            FingerprintPersonaGenerator.Generate(reloaded, "159.0.8154.59").CanvasSeed);

        var duplicated = await transfer.ImportEncryptedBackupAsync(archive, "pass-123456", ct);

        Assert.Equal(1, duplicated.ImportedProfiles);
        Assert.Equal("Shop-01", Assert.Single(duplicated.ReidentifiedProfiles!));
        var all = await profiles.ListAsync(ct);
        Assert.Equal(2, all.Count);
        Assert.Contains(all, p => p.Id == original.Id);
        Assert.Contains(all, p => p.Id != original.Id);
    }

    /// <summary>
    /// 清理测试创建的源与目标临时目录。
    /// </summary>
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_sourceDir))
        {
            Directory.Delete(_sourceDir, recursive: true);
        }

        if (Directory.Exists(_destDir))
        {
            Directory.Delete(_destDir, recursive: true);
        }
    }

    /// <summary>
    /// 模拟不同主机 DPAPI 密钥域的确定性内存加密保护器。
    /// </summary>
    private sealed class TaggedSecretProtector(string machineTag) : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => Encoding.UTF8.GetBytes(machineTag + plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] protectedBytes)
        {
            var raw = Encoding.UTF8.GetString(protectedBytes);
            if (!raw.StartsWith(machineTag, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Protected blob belongs to another machine.");
            }

            return raw[machineTag.Length..];
        }
    }

    /// <summary>
    /// 在第 N 次调用 <see cref="Protect"/> 时注入加密故障以验证跨仓储事务回滚的测试保护器。
    /// </summary>
    private sealed class FailOnNthProtectProtector(int failCallNumber) : ISecretProtector
    {
        private int _calls;
        private bool _faultEnabled = true;

        /// <summary>
        /// 关闭故障注入以允许重试成功。
        /// </summary>
        public void DisableFault() => _faultEnabled = false;

        /// <inheritdoc />
        public byte[] Protect(string plaintext)
        {
            _calls++;
            if (_faultEnabled && _calls == failCallNumber)
            {
                throw new CryptographicException("Simulated DPAPI failure midway through import.");
            }

            return Encoding.UTF8.GetBytes("DST:" + plaintext);
        }

        /// <inheritdoc />
        public string Unprotect(byte[] protectedBytes) =>
            Encoding.UTF8.GetString(protectedBytes)[4..];
    }
}
