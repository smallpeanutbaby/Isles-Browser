using System.Text;
using System.Text.Json;
using IslesBrowser.Cli;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Kernel;
using IslesBrowser.Infrastructure.Networking;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Settings;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Infrastructure.Transfer;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IslesBrowser.Tests.Environments;

/// <summary>
/// 端到端验证按环境/模板隔离的本地未打包浏览器扩展管理（#4）：
/// 包含路径与 <c>manifest.json</c> Fail-Closed 校验、Windows/POSIX 隔离启动参数注入、SQLite v3→v4 迁移、
/// 批量扩展更新与加密备份往返、启动前预检拦截、HTTP <c>POST /api/v1/profiles/bulk-extensions</c> 及 MCP <c>extensionPaths</c> 契约。
/// </summary>
public sealed class ProfileExtensionManagementTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-ext-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证 <see cref="ProfileExtensionValidator"/> 归一化去重、拦截含逗号/引号/相对路径，并执行 Fail-Closed <c>manifest.json</c> 校验。
    /// </summary>
    [Fact]
    public void ProfileExtensionValidator_NormalizesRejectsUnsafePathsAndValidatesManifestJson()
    {
        var extValid = CreateExtensionDirectory("valid-mv3", """{"manifest_version":3,"name":"Helper","version":"1.0"}""");
        var extMissingManifest = Path.Combine(_tempDir, "no-manifest");
        Directory.CreateDirectory(extMissingManifest);
        var extCorruptManifest = CreateExtensionDirectory("corrupt", "{bad json");
        var extWrongVersion = CreateExtensionDirectory("bad-mv", """{"manifest_version":1,"name":"Legacy","version":"0.1"}""");

        // 归一化、注释过滤、去重与格式化往返
        var parsed = ProfileExtensionValidator.ParseExtensionPathsText($"# comment\n{extValid}\n{extValid}\n");
        Assert.NotNull(parsed);
        Assert.Single(parsed);
        Assert.Equal(Path.GetFullPath(extValid), parsed[0]);
        Assert.Equal(Path.GetFullPath(extValid), ProfileExtensionValidator.FormatExtensionPathsText(parsed));

        // 拒绝相对路径、逗号（破坏 Chromium --load-extension CSV 分隔）与引号
        Assert.Throws<ArgumentException>(() => ProfileExtensionValidator.ValidateSinglePath("relative/ext", "paths"));
        Assert.Throws<ArgumentException>(() => ProfileExtensionValidator.ValidateSinglePath(Path.Combine(_tempDir, "bad,comma"), "paths"));
        Assert.Throws<ArgumentException>(() => ProfileExtensionValidator.ValidateSinglePath(Path.Combine(_tempDir, "bad\"quote"), "paths"));

        // 启动前 Fail-Closed 校验
        Assert.True(ProfileExtensionValidator.ValidateExistingExtensionDirectories([extValid], out var validErr));
        Assert.Null(validErr);
        Assert.False(ProfileExtensionValidator.ValidateExistingExtensionDirectories([Path.Combine(_tempDir, "does-not-exist")], out var missingDirErr));
        Assert.False(string.IsNullOrWhiteSpace(missingDirErr));
        Assert.False(ProfileExtensionValidator.ValidateExistingExtensionDirectories([extMissingManifest], out var missingManifestErr));
        Assert.False(string.IsNullOrWhiteSpace(missingManifestErr));
        Assert.False(ProfileExtensionValidator.ValidateExistingExtensionDirectories([extCorruptManifest], out var corruptErr));
        Assert.False(string.IsNullOrWhiteSpace(corruptErr));
        Assert.False(ProfileExtensionValidator.ValidateExistingExtensionDirectories([extWrongVersion], out var badMvErr));
        Assert.False(string.IsNullOrWhiteSpace(badMvErr));
    }

    /// <summary>
    /// 验证 Windows 与 POSIX 进程启动器在提供扩展目录时同时注入 <c>--disable-extensions-except</c> 与 <c>--load-extension</c>。
    /// </summary>
    [Fact]
    public void ProcessLaunchers_EmitIsolatedExtensionAllowlistSwitchesOnWindowsAndPosix()
    {
        var ext1 = CreateExtensionDirectory("ext-one", """{"manifest_version":3,"name":"One","version":"1.0"}""");
        var ext2 = CreateExtensionDirectory("ext-two", """{"manifest_version":2,"name":"Two","version":"1.0"}""");
        var csv = $"{Path.GetFullPath(ext1)},{Path.GetFullPath(ext2)}";

        var winCmd = Win32PipeProcessLauncher.BuildCommandLine(
            @"D:\kernel\chrome.exe",
            @"D:\data\user-data",
            100,
            200,
            null,
            startupUrls: null,
            remoteDebuggingPort: null,
            headless: false,
            extensionPaths: [ext1, ext2]);

        Assert.Contains($"--disable-extensions-except={csv}", winCmd, StringComparison.Ordinal);
        Assert.Contains($"--load-extension={csv}", winCmd, StringComparison.Ordinal);

        var posixArgs = PosixPipeProcessLauncher.BuildArguments(
            "/tmp/isles/user-data",
            7,
            9,
            null,
            startupUrls: null,
            remoteDebuggingPort: null,
            headless: false,
            extensionPaths: [ext1, ext2]);

        Assert.Contains($"--disable-extensions-except={csv}", posixArgs);
        Assert.Contains($"--load-extension={csv}", posixArgs);
    }

    /// <summary>
    /// 验证 SQLite v3→v4 无损升级、环境/模板扩展目录 CRUD、<see cref="IProfileRepository.BulkUpdateExtensionsAsync"/> 及加密备份往返。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SqliteV4MigrationBulkExtensionsAndBackup_RoundTripExtensionPaths()
    {
        var ct = TestContext.Current.CancellationToken;
        var extA = CreateExtensionDirectory("ext-a", """{"manifest_version":3,"name":"ExtA","version":"1.0"}""");
        var extB = CreateExtensionDirectory("ext-b", """{"manifest_version":3,"name":"ExtB","version":"1.0"}""");

        var paths = new AppPaths(Path.Combine(_tempDir, "db-v4"));
        var db = new SqliteDatabase(paths);
        var legacyId = Guid.NewGuid();
        var ts = DateTimeOffset.UtcNow.ToString("O");

        // 构造纯 v3 旧库
        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE proxies (
                    id TEXT PRIMARY KEY, name TEXT NOT NULL, protocol INTEGER NOT NULL,
                    host TEXT NOT NULL, port INTEGER NOT NULL, username TEXT NULL,
                    password_protected BLOB NULL, notes TEXT NULL, created_at TEXT NOT NULL, updated_at TEXT NOT NULL,
                    last_check_ok INTEGER NULL, last_check_latency_ms INTEGER NULL, last_check_ip TEXT NULL,
                    last_check_country TEXT NULL, last_check_timezone TEXT NULL, last_checked_at TEXT NULL, last_check_error TEXT NULL
                );
                CREATE TABLE profiles (
                    id TEXT PRIMARY KEY, name TEXT NOT NULL, group_name TEXT NULL,
                    proxy_id TEXT NULL REFERENCES proxies(id) ON DELETE SET NULL,
                    notes TEXT NULL, created_at TEXT NOT NULL, updated_at TEXT NOT NULL,
                    fingerprint_overrides TEXT NULL, startup_urls TEXT NULL, bookmarks TEXT NULL
                );
                CREATE TABLE profile_templates (
                    id TEXT PRIMARY KEY, name TEXT NOT NULL, description TEXT NULL, default_group_name TEXT NULL,
                    fingerprint_overrides TEXT NULL, startup_urls TEXT NULL, bookmarks TEXT NULL,
                    created_at TEXT NOT NULL, updated_at TEXT NOT NULL
                );
                INSERT INTO profiles (id, name, created_at, updated_at) VALUES ($id, 'Legacy-V3', $ts, $ts);
                PRAGMA user_version = 3;
                """;
            cmd.Parameters.AddWithValue("$id", legacyId.ToString("D"));
            cmd.Parameters.AddWithValue("$ts", ts);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await db.InitializeAsync(ct);
        await using (var conn = await db.OpenConnectionAsync(ct))
        {
            Assert.Equal(4, await SqliteDatabase.ReadSchemaVersionAsync(conn, ct));
        }

        var protector = new StubProtector();
        var profiles = new SqliteProfileRepository(db);
        var proxies = new SqliteProxyRepository(db, protector);
        var templates = new SqliteProfileTemplateRepository(db);
        var transfer = new WorkspaceTransferService(db, protector, profiles, proxies);

        var legacy = await profiles.GetByIdAsync(legacyId, ct);
        Assert.NotNull(legacy);
        Assert.Null(legacy.ExtensionPaths);

        var p2 = await profiles.CreateAsync(new ProfileDraft("With-Ext", ExtensionPaths: [extA]), ct);
        Assert.Equal([Path.GetFullPath(extA)], p2.ExtensionPaths);

        var tpl = await templates.CreateAsync(new ProfileTemplateDraft("Ext-Tpl", ExtensionPaths: [extA, extB]), ct);
        Assert.Equal([Path.GetFullPath(extA), Path.GetFullPath(extB)], tpl.ExtensionPaths);

        var bulkRows = await profiles.BulkUpdateExtensionsAsync([legacyId, p2.Id], [extB], ct);
        Assert.Equal(2, bulkRows);
        Assert.Equal([Path.GetFullPath(extB)], (await profiles.GetByIdAsync(legacyId, ct))?.ExtensionPaths);

        // 加密备份往返验证环境与模板的 ExtensionPaths 均无损恢复
        var archive = await transfer.ExportEncryptedBackupAsync("ext-backup-pass", includeProxyPasswords: false, ct);
        var restoreDb = new SqliteDatabase(new AppPaths(Path.Combine(_tempDir, "db-restored")));
        await restoreDb.InitializeAsync(ct);
        var rProfiles = new SqliteProfileRepository(restoreDb);
        var rProxies = new SqliteProxyRepository(restoreDb, protector);
        var rTemplates = new SqliteProfileTemplateRepository(restoreDb);
        var rTransfer = new WorkspaceTransferService(restoreDb, protector, rProfiles, rProxies);

        var imported = await rTransfer.ImportEncryptedBackupAsync(archive, "ext-backup-pass", ct);
        Assert.Equal(2, imported.ImportedProfiles);

        var restoredLegacy = (await rProfiles.ListAsync(ct)).Single(p => p.Name == "Legacy-V3");
        Assert.Equal([Path.GetFullPath(extB)], restoredLegacy.ExtensionPaths);
        var restoredTpl = Assert.Single(await rTemplates.ListAsync(ct));
        Assert.Equal([Path.GetFullPath(extA), Path.GetFullPath(extB)], restoredTpl.ExtensionPaths);
    }

    /// <summary>
    /// 验证 <see cref="ProfileSessionManager"/> 在启动前检测到缺失或损坏 <c>manifest.json</c> 的扩展目录时立即 Fail-Closed 拒绝，绝不启动浏览器进程。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ProfileSessionManager_FailsClosedBeforeSpawnWhenExtensionManifestInvalid()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(Path.Combine(_tempDir, "launch-failclosed"));
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var missingExt = Path.Combine(_tempDir, "missing-ext-dir");
        var profiles = new SqliteProfileRepository(db);
        var proxies = new SqliteProxyRepository(db, new StubProtector());
        var profile = await profiles.CreateAsync(new ProfileDraft("Bad-Ext-Profile", ExtensionPaths: [missingExt]), ct);

        var neverCalledLauncher = new CountingProcessLauncher();
        using var manager = new ProfileSessionManager(
            proxies,
            new ProfileKeyStore(paths, new StubProtector()),
            neverCalledLauncher,
            new LocalSocks5RelayFactory(),
            new OfflineEgressStub(),
            profileRepository: profiles,
            leaseManager: new FileProfileLeaseManager(paths));

        var kernel = new KernelInfo(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings);
        var result = await manager.LaunchAsync(profile, kernel, new AppSettings { IpLookupUrl = string.Empty }, options: null, ct);

        Assert.False(result.Succeeded);
        Assert.Contains("Extension directory does not exist", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, neverCalledLauncher.LaunchCalls);
    }

    /// <summary>
    /// 验证 HTTP API <c>POST /api/v1/profiles/bulk-extensions</c> 与 MCP <c>isles_update_profile</c> 的 <c>extensionPaths</c> 联合 Schema 及清空行为。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task HttpApiBulkExtensionsAndMcpExtensionPaths_WorkEndToEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        var ext1 = CreateExtensionDirectory("api-ext-1", """{"manifest_version":3,"name":"ApiExt","version":"1.0"}""");

        using var sp = CliServices.Build(Path.Combine(_tempDir, "api-mcp"));
        await sp.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        var server = sp.GetRequiredService<LocalAutomationApiServer>();
        var discovery = await server.StartAsync(0, "test", writeDiscoveryFile: false, ct);
        try
        {
            using var client = new AutomationApiClient(discovery);
            var p1 = await client.CreateProfileAsync(new AutomationApiModels.CreateProfileRequest { Name = "P1", ExtensionPaths = [ext1] }, ct);
            var p2 = await client.CreateProfileAsync(new AutomationApiModels.CreateProfileRequest { Name = "P2" }, ct);
            Assert.Equal([Path.GetFullPath(ext1)], p1.ExtensionPaths);
            Assert.Null(p2.ExtensionPaths);

            var bulk = await client.BulkAssignExtensionsAsync([p1.Id, p2.Id], [ext1], ct);
            Assert.Equal(2, bulk.UpdatedCount);

            var list = await client.ListProfilesAsync(ct);
            Assert.All(list.Profiles, item => Assert.Equal([Path.GetFullPath(ext1)], item.Profile.ExtensionPaths));

            // 通过 MCP tools/list 与 tools/call 校验 extensionPaths oneOf schema 及清空
            var mcpLines = string.Join(
                '\n',
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}",
                $"{{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{{\"name\":\"isles_update_profile\",\"arguments\":{{\"profile\":\"{p1.Id:D}\",\"extensionPaths\":null}}}}}}");
            using var stdin = new StringReader(mcpLines);
            using var stdout = new StringWriter();
            var mcp = new McpServer(sp, stdin, stdout);
            await mcp.RunAsync(ct);

            var lines = stdout.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(2, lines.Length);
            using (var doc = JsonDocument.Parse(lines[0]))
            {
                var tool = doc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
                    .Single(t => t.GetProperty("name").GetString() == "isles_update_profile");
                var extOneOf = tool.GetProperty("inputSchema").GetProperty("properties").GetProperty("extensionPaths").GetProperty("oneOf").EnumerateArray().ToArray();
                Assert.Contains(extOneOf, e => e.GetProperty("type").GetString() == "string");
                Assert.Contains(extOneOf, e => e.GetProperty("type").GetString() == "array");
                Assert.Contains(extOneOf, e => e.GetProperty("type").GetString() == "null");
            }

            var cleared = await sp.GetRequiredService<IProfileRepository>().GetByIdAsync(p1.Id, ct);
            Assert.NotNull(cleared);
            Assert.Null(cleared.ExtensionPaths);
        }
        finally
        {
            await server.StopAsync(ct);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>创建测试用本地未打包扩展目录及清单文件。</summary>
    /// <param name="name">子目录名。</param>
    /// <param name="manifestJson">manifest.json 正文。</param>
    /// <returns>扩展目录路径。</returns>
    private string CreateExtensionDirectory(string name, string manifestJson)
    {
        var dir = Path.Combine(_tempDir, "exts", name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), manifestJson, Encoding.UTF8);
        return dir;
    }

    /// <summary>测试用内存密钥保护桩。</summary>
    private sealed class StubProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => Encoding.UTF8.GetBytes("p:" + plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] ciphertext) => Encoding.UTF8.GetString(ciphertext)[2..];
    }

    /// <summary>测试用离线出口探测桩。</summary>
    private sealed class OfflineEgressStub : IEgressIpLookupClient
    {
        /// <inheritdoc />
        public Task<EgressNetworkInfo?> LookupAsync(string lookupUrl, int? localSocks5Port, CancellationToken cancellationToken = default) =>
            Task.FromResult<EgressNetworkInfo?>(new EgressNetworkInfo("198.51.100.1", "US", "America/New_York", 40.71, -74.00));
    }

    /// <summary>记录进程拉起次数的测试启动器桩。</summary>
    private sealed class CountingProcessLauncher : IKernelProcessLauncher
    {
        /// <summary>获取实际调用拉起进程次数。</summary>
        public int LaunchCalls { get; private set; }

        /// <inheritdoc />
        public IKernelProcess StartWithPipes(
            string executablePath,
            string userDataDirectory,
            string fingerprintJson,
            byte[] osCryptKey,
            int? localSocks5Port,
            string? initialUrl = null,
            int? remoteDebuggingPort = null,
            bool headless = false)
        {
            LaunchCalls++;
            throw new NotSupportedException();
        }
    }
}
