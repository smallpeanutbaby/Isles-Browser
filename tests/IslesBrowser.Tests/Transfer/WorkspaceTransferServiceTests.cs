using System.Text;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Infrastructure.Transfer;
using Xunit;

namespace IslesBrowser.Tests.Transfer;

/// <summary>
/// 验证 <see cref="WorkspaceTransferService"/> 在真实 SQLite 上的批量代理导入与跨机加密备份恢复（含代理外键重映射与新机密钥重加密）。
/// </summary>
public sealed class WorkspaceTransferServiceTests : IDisposable
{
    private readonly string _sourceDir = Path.Combine(Path.GetTempPath(), $"isles-xfer-src-{Guid.NewGuid():N}");
    private readonly string _destDir = Path.Combine(Path.GetTempPath(), $"isles-xfer-dst-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证从源机导出加密备份并在全新目标数据库（不同本地加密保护器）导入后，代理凭据与环境代理绑定均完整还原。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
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
        var srcTransfer = new WorkspaceTransferService(srcProfiles, srcProxies);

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

        // 在全新目标数据库 + 目标机独立保护器上还原（带密码）。
        var dstPaths = new AppPaths(_destDir);
        var dstDb = new SqliteDatabase(dstPaths);
        await dstDb.InitializeAsync(ct);
        var dstProtector = new TaggedSecretProtector("DST-MACHINE:");
        var dstProxies = new SqliteProxyRepository(dstDb, dstProtector);
        var dstProfiles = new SqliteProfileRepository(dstDb);
        var dstTransfer = new WorkspaceTransferService(dstProfiles, dstProxies);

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

        // 验证不含密码模式导出时不会写入代理密码。
        var noSecretPkg = Core.Transfer.BackupArchiveCrypto.Decrypt(archiveWithoutSecrets, "MigrationKey#2026");
        Assert.All(noSecretPkg.Proxies, p => Assert.Null(p.Password));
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
}
