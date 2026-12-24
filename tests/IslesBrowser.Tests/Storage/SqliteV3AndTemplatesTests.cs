using System.Text;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Infrastructure.Transfer;
using Xunit;

namespace IslesBrowser.Tests.Storage;

/// <summary>
/// 验证 SQLite v2→v3 原子结构迁移、启动页与预置书签校验与持久化、批量更新事务、
/// 环境预设模板 CRUD 以及加密备份导入导出完整往返的测试集合。
/// </summary>
public sealed class SqliteV3AndTemplatesTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-v3-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证面对旧版 v2 数据库时，<see cref="SqliteDatabase.InitializeAsync"/> 能够无损迁移至 v3，
    /// 保留原有环境与代理，并自动补充启动页/书签列、代理健康快照列及 <c>profile_templates</c> 表。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task InitializeAsync_MigratesLegacyV2DatabaseToV3WithoutDataLoss()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        var legacyProfileId = Guid.NewGuid();
        var legacyProxyId = Guid.NewGuid();
        var ts = DateTimeOffset.UtcNow.ToString("O");

        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE proxies (
                    id                 TEXT PRIMARY KEY,
                    name               TEXT NOT NULL,
                    protocol           INTEGER NOT NULL,
                    host               TEXT NOT NULL,
                    port               INTEGER NOT NULL,
                    username           TEXT NULL,
                    password_protected BLOB NULL,
                    notes              TEXT NULL,
                    created_at         TEXT NOT NULL,
                    updated_at         TEXT NOT NULL
                );
                CREATE TABLE profiles (
                    id                    TEXT PRIMARY KEY,
                    name                  TEXT NOT NULL,
                    group_name            TEXT NULL,
                    proxy_id              TEXT NULL REFERENCES proxies(id) ON DELETE SET NULL,
                    notes                 TEXT NULL,
                    created_at            TEXT NOT NULL,
                    updated_at            TEXT NOT NULL,
                    fingerprint_overrides TEXT NULL
                );
                INSERT INTO proxies (id, name, protocol, host, port, username, password_protected, notes, created_at, updated_at)
                VALUES ($pxId, 'Legacy-V2-Proxy', 0, '198.51.100.20', 1080, NULL, NULL, NULL, $ts, $ts);
                INSERT INTO profiles (id, name, group_name, proxy_id, notes, created_at, updated_at, fingerprint_overrides)
                VALUES ($pfId, 'Legacy-V2-Profile', 'TeamV2', $pxId, 'v2-note', $ts, $ts, NULL);
                PRAGMA user_version = 2;
                """;
            cmd.Parameters.AddWithValue("$pxId", legacyProxyId.ToString("D"));
            cmd.Parameters.AddWithValue("$pfId", legacyProfileId.ToString("D"));
            cmd.Parameters.AddWithValue("$ts", ts);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await db.InitializeAsync(ct);

        await using (var conn = await db.OpenConnectionAsync(ct))
        {
            Assert.Equal(SqliteDatabase.CurrentSchemaVersion, await SqliteDatabase.ReadSchemaVersionAsync(conn, ct));
        }

        var profiles = new SqliteProfileRepository(db);
        var proxies = new SqliteProxyRepository(db, new StubProtector());
        var templates = new SqliteProfileTemplateRepository(db);

        var loadedProfile = await profiles.GetByIdAsync(legacyProfileId, ct);
        Assert.NotNull(loadedProfile);
        Assert.Equal("Legacy-V2-Profile", loadedProfile.Name);
        Assert.Equal(legacyProxyId, loadedProfile.ProxyId);
        Assert.Null(loadedProfile.StartupUrls);
        Assert.Null(loadedProfile.Bookmarks);

        var loadedProxy = await proxies.GetByIdAsync(legacyProxyId, ct);
        Assert.NotNull(loadedProxy);
        Assert.Null(loadedProxy.LastHealth);

        var tpl = await templates.CreateAsync(new ProfileTemplateDraft("V3-Tpl", "desc", "Ops"), ct);
        Assert.Single(await templates.ListAsync(ct));
        Assert.Equal(tpl.Id, (await templates.GetByIdAsync(tpl.Id, ct))?.Id);
    }

    /// <summary>
    /// 验证 <see cref="ProfileStartupValidator"/> 对启动页与书签文本的解析、格式化往返与非法协议/开关注入拦截。
    /// </summary>
    [Fact]
    public void ProfileStartupValidator_RoundTripsValidEntriesAndRejectsUnsafeSchemes()
    {
        var urls = ProfileStartupValidator.ParseStartupUrlsText("# comment\nhttps://example.com\nhttp://127.0.0.1:8080/a\nhttps://example.com\n");
        Assert.NotNull(urls);
        Assert.Equal(["https://example.com", "http://127.0.0.1:8080/a"], urls);
        Assert.Equal("https://example.com\nhttp://127.0.0.1:8080/a", ProfileStartupValidator.FormatStartupUrlsText(urls));

        var bookmarks = ProfileStartupValidator.ParseBookmarksText("Seller | https://seller.example.com\nFX | https://xe.com | Tools\nhttps://docs.example.com\n");
        Assert.NotNull(bookmarks);
        Assert.Equal(3, bookmarks.Count);
        Assert.Equal("Seller", bookmarks[0].Title);
        Assert.Null(bookmarks[0].Folder);
        Assert.Equal("Tools", bookmarks[1].Folder);
        Assert.Equal("docs.example.com", bookmarks[2].Title);

        var formatted = ProfileStartupValidator.FormatBookmarksText(bookmarks);
        var reparsed = ProfileStartupValidator.ParseBookmarksText(formatted);
        Assert.Equal(bookmarks, reparsed);

        Assert.Throws<ArgumentException>(() => ProfileStartupValidator.ValidateHttpUrl("javascript:alert(1)"));
        Assert.Throws<ArgumentException>(() => ProfileStartupValidator.ValidateHttpUrl("file:///etc/passwd"));
        Assert.Throws<ArgumentException>(() => ProfileStartupValidator.ValidateHttpUrl("--remote-debugging-port=9222"));
        Assert.Throws<ArgumentException>(() => ProfileStartupValidator.ValidateHttpUrl("https://example.com/has space"));
    }

    /// <summary>
    /// 验证批量换绑代理、批量修改分组、模板完整 CRUD 与加密备份携带启动页/书签/模板的完整往返。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task BulkUpdatesTemplatesAndEncryptedBackup_RoundTripAllV3Fields()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new StubProtector();
        var proxies = new SqliteProxyRepository(db, protector);
        var profiles = new SqliteProfileRepository(db);
        var templates = new SqliteProfileTemplateRepository(db);
        var transfer = new WorkspaceTransferService(db, protector, profiles, proxies);

        var px = await proxies.CreateAsync(new ProxyDraft("PX-1", ProxyProtocol.Socks5, "198.51.100.11", 1080, "u", "p"), ct);
        var p1 = await profiles.CreateAsync(
            new ProfileDraft(
                "Alpha",
                "G1",
                null,
                "n1",
                new FingerprintOverrides { GpuPresetId = "rtx-4070", HardwareConcurrency = 12 },
                ["https://example.com", "https://status.example.com"],
                [new ProfileBookmark("Portal", "https://portal.example.com", "Work")]),
            ct);
        var p2 = await profiles.CreateAsync(new ProfileDraft("Beta", "G1"), ct);

        // 批量换绑代理与批量改分组
        var updatedProxyRows = await profiles.BulkUpdateProxyAsync([p1.Id, p2.Id], px.Id, ct);
        Assert.Equal(2, updatedProxyRows);
        Assert.Equal(px.Id, (await profiles.GetByIdAsync(p1.Id, ct))?.ProxyId);
        Assert.Equal(px.Id, (await profiles.GetByIdAsync(p2.Id, ct))?.ProxyId);

        // 传入不存在的代理 ID 必须整批拒绝（外键原子性）
        await Assert.ThrowsAsync<ProxyReferenceNotFoundException>(() =>
            profiles.BulkUpdateProxyAsync([p1.Id, p2.Id], Guid.NewGuid(), ct));

        var updatedGroupRows = await profiles.BulkUpdateGroupAsync([p1.Id, p2.Id], "BatchGroup", ct);
        Assert.Equal(2, updatedGroupRows);
        Assert.Equal("BatchGroup", (await profiles.GetByIdAsync(p1.Id, ct))?.GroupName);

        // 模板 CRUD
        var tpl = await templates.CreateAsync(
            new ProfileTemplateDraft(
                "Shop-Standard",
                "US workstation",
                "US-Shops",
                new FingerprintOverrides { GpuPresetId = "intel-uhd-770", DeviceMemory = 16 },
                ["https://seller.example.com"],
                [new ProfileBookmark("Help", "https://help.example.com")]),
            ct);
        var updatedTpl = await templates.UpdateAsync(
            tpl.Id,
            new ProfileTemplateDraft(
                "Shop-Standard-V2",
                "Updated desc",
                "US-Shops",
                tpl.FingerprintOverrides,
                tpl.StartupUrls,
                tpl.Bookmarks),
            ct);
        Assert.Equal("Shop-Standard-V2", updatedTpl.Name);

        // 加密备份导出并在全新空白库导入往返
        var archive = await transfer.ExportEncryptedBackupAsync("passphrase-1234", includeProxyPasswords: true, ct);
        var restoreDir = Path.Combine(_tempDir, "restored");
        var restoreDb = new SqliteDatabase(new AppPaths(restoreDir));
        await restoreDb.InitializeAsync(ct);

        var rProxies = new SqliteProxyRepository(restoreDb, protector);
        var rProfiles = new SqliteProfileRepository(restoreDb);
        var rTemplates = new SqliteProfileTemplateRepository(restoreDb);
        var rTransfer = new WorkspaceTransferService(restoreDb, protector, rProfiles, rProxies);

        var importRes = await rTransfer.ImportEncryptedBackupAsync(archive, "passphrase-1234", ct);
        Assert.Equal(2, importRes.ImportedProfiles);
        Assert.Equal(1, importRes.ImportedProxies);

        var restoredAlpha = (await rProfiles.ListAsync(ct)).Single(p => p.Name == "Alpha");
        Assert.Equal(["https://example.com", "https://status.example.com"], restoredAlpha.StartupUrls);
        Assert.NotNull(restoredAlpha.Bookmarks);
        Assert.Single(restoredAlpha.Bookmarks);
        Assert.Equal("Work", restoredAlpha.Bookmarks[0].Folder);

        var restoredTemplates = await rTemplates.ListAsync(ct);
        Assert.Single(restoredTemplates);
        Assert.Equal("Shop-Standard-V2", restoredTemplates[0].Name);
        Assert.Equal(["https://seller.example.com"], restoredTemplates[0].StartupUrls);

        Assert.True(await templates.DeleteAsync(tpl.Id, ct));
        Assert.Empty(await templates.ListAsync(ct));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>测试专用内存密钥保护桩。</summary>
    private sealed class StubProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => Encoding.UTF8.GetBytes("enc:" + plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] ciphertext) => Encoding.UTF8.GetString(ciphertext)[4..];
    }
}
