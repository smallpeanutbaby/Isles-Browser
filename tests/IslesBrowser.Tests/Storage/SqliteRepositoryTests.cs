using System.Text;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using Xunit;

namespace IslesBrowser.Tests.Storage;

/// <summary>
/// 本地 SQLite 环境与代理仓储的 CRUD、外键约束与 <c>PRAGMA user_version</c> 结构版本迁移集成测试。
/// </summary>
public sealed class SqliteRepositoryTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-db-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证代理与环境的增删改查流程、删除代理时外键自动置空，以及结构版本写入 <c>user_version = 1</c>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ProfileAndProxyRepositories_SupportCrudAndOnDeleteSetNull()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        await using (var conn = await db.OpenConnectionAsync(ct))
        {
            Assert.Equal(SqliteDatabase.CurrentSchemaVersion, await SqliteDatabase.ReadSchemaVersionAsync(conn, ct));
        }

        var proxyRepo = new SqliteProxyRepository(db, new StubSecretProtector());
        var profileRepo = new SqliteProfileRepository(db);

        var proxy = await proxyRepo.CreateAsync(new ProxyDraft(
            "US-ISP-1",
            ProxyProtocol.Socks5,
            "198.51.100.42",
            1080,
            "user1",
            "top-secret"), ct);

        Assert.True(proxy.HasPassword);
        Assert.Equal("socks5://198.51.100.42:1080", proxy.EndpointDisplay);

        var creds = await proxyRepo.GetCredentialsByIdAsync(proxy.Id, ct);
        Assert.NotNull(creds);
        Assert.Equal("user1", creds.Username);
        Assert.Equal("top-secret", creds.Password);

        var profile = await profileRepo.CreateAsync(new ProfileDraft("Research-01", "TeamA", proxy.Id, "Notes"), ct);
        Assert.Equal(proxy.Id, profile.ProxyId);

        var updated = await profileRepo.UpdateAsync(profile.Id, new ProfileDraft("Research-01-Updated", "TeamB", proxy.Id), ct);
        Assert.Equal("Research-01-Updated", updated.Name);
        Assert.Equal("TeamB", updated.GroupName);

        Assert.True(await proxyRepo.DeleteAsync(proxy.Id, ct));
        var afterProxyDelete = await profileRepo.GetByIdAsync(profile.Id, ct);
        Assert.NotNull(afterProxyDelete);
        Assert.Null(afterProxyDelete.ProxyId);

        Assert.True(await profileRepo.DeleteAsync(profile.Id, ct));
        Assert.Empty(await profileRepo.ListAsync(ct));
    }

    /// <summary>
    /// 验证面对更新版本客户端写入的数据库（<c>user_version</c> 高于当前支持版本）时，初始化显式拒绝以防破坏数据结构。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task InitializeAsync_RejectsFutureSchemaVersion()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA user_version = 99;";
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.InitializeAsync(ct));
    }

    /// <summary>
    /// 验证面对旧版 v1 数据库（不含 <c>fingerprint_overrides</c> 列且 <c>user_version = 1</c>）时，
    /// 初始化能够无损原子迁移至 v2，保留旧环境记录并支持持久化与读取细粒度指纹覆写。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task InitializeAsync_MigratesLegacyV1DatabaseToV2AndPersistsFingerprintOverrides()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        var legacyId = Guid.NewGuid();
        var createdAt = DateTimeOffset.UtcNow.ToString("O");

        // 手工构造纯 v1 旧库结构并写入一条历史环境记录。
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
                    id          TEXT PRIMARY KEY,
                    name        TEXT NOT NULL,
                    group_name  TEXT NULL,
                    proxy_id    TEXT NULL REFERENCES proxies(id) ON DELETE SET NULL,
                    notes       TEXT NULL,
                    created_at  TEXT NOT NULL,
                    updated_at  TEXT NOT NULL
                );
                INSERT INTO profiles (id, name, group_name, proxy_id, notes, created_at, updated_at)
                VALUES ($id, 'Legacy-V1', 'OldGroup', NULL, 'from-v1', $ts, $ts);
                PRAGMA user_version = 1;
                """;
            cmd.Parameters.AddWithValue("$id", legacyId.ToString("D"));
            cmd.Parameters.AddWithValue("$ts", createdAt);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await db.InitializeAsync(ct);

        await using (var conn = await db.OpenConnectionAsync(ct))
        {
            Assert.Equal(SqliteDatabase.CurrentSchemaVersion, await SqliteDatabase.ReadSchemaVersionAsync(conn, ct));
        }

        var repo = new SqliteProfileRepository(db);
        var migrated = await repo.GetByIdAsync(legacyId, ct);
        Assert.NotNull(migrated);
        Assert.Equal("Legacy-V1", migrated.Name);
        Assert.Null(migrated.FingerprintOverrides);

        var overrides = new FingerprintOverrides
        {
            GpuPresetId = "rtx-4070",
            NoWebGpuAdapter = true,
            HardwareConcurrency = 8,
            DeviceMemory = 16,
            Timezone = "Asia/Tokyo",
            CanvasSeed = 998877,
        };
        var updated = await repo.UpdateAsync(
            legacyId,
            new ProfileDraft("Legacy-V1", "OldGroup", null, "from-v1", overrides),
            ct);

        Assert.NotNull(updated.FingerprintOverrides);
        Assert.Equal("rtx-4070", updated.FingerprintOverrides.GpuPresetId);
        Assert.True(updated.FingerprintOverrides.NoWebGpuAdapter);
        Assert.Equal("Asia/Tokyo", updated.FingerprintOverrides.Timezone);
        Assert.Equal(998877, updated.FingerprintOverrides.CanvasSeed);

        var reloaded = await repo.GetByIdAsync(legacyId, ct);
        Assert.Equal(updated.FingerprintOverrides, reloaded?.FingerprintOverrides);
    }

    /// <summary>
    /// 回归测试（P1-3 / P1-4）：验证单条条件更新在 <c>expectedUpdatedAt</c> 过期时抛出 <see cref="ProfileConcurrencyException"/>
    /// 且不覆盖较新修改，已删除行准确抛出 <see cref="KeyNotFoundException"/>，并把并发缺失的代理外键映射为 <see cref="ProxyReferenceNotFoundException"/>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task UpdateAndCreate_EnforcesOptimisticConcurrencyAndMapsMissingProxyReference()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var profiles = new SqliteProfileRepository(db);
        var proxies = new SqliteProxyRepository(db, new StubSecretProtector());

        var proxy = await proxies.CreateAsync(new ProxyDraft("Race-Proxy", ProxyProtocol.Socks5, "198.51.100.10", 1080), ct);
        var created = await profiles.CreateAsync(new ProfileDraft("Initial", ProxyId: proxy.Id), ct);

        // 模拟 API 端率先改名并写入自定义指纹覆写。
        var apiOverrides = new FingerprintOverrides { HardwareConcurrency = 12, MaxTouchPoints = 4 };
        var newer = await profiles.UpdateAsync(
            created.Id,
            new ProfileDraft("Renamed-By-API", "G1", proxy.Id, "api", apiOverrides),
            created.UpdatedAt,
            ct);
        Assert.True(newer.UpdatedAt > created.UpdatedAt);

        // 旧 UI 草稿携带过期的 created.UpdatedAt 试图只改备注：必须拒绝并完整保留 API 写入的名称与覆写。
        await Assert.ThrowsAsync<ProfileConcurrencyException>(() => profiles.UpdateAsync(
            created.Id,
            new ProfileDraft("Initial", null, proxy.Id, "stale-ui-note"),
            created.UpdatedAt,
            ct));

        var current = await profiles.GetByIdAsync(created.Id, ct);
        Assert.NotNull(current);
        Assert.Equal("Renamed-By-API", current.Name);
        Assert.Equal(apiOverrides, current.FingerprintOverrides);

        // 删除代理后，新建或更新绑定该已删代理 ID 必须抛出领域异常 ProxyReferenceNotFoundException（而非裸 SqliteException）。
        Assert.True(await proxies.DeleteAsync(proxy.Id, ct));
        await Assert.ThrowsAsync<ProxyReferenceNotFoundException>(() => profiles.CreateAsync(
            new ProfileDraft("Dangling-Create", ProxyId: proxy.Id),
            ct));
        await Assert.ThrowsAsync<ProxyReferenceNotFoundException>(() => profiles.UpdateAsync(
            created.Id,
            new ProfileDraft("Dangling-Update", ProxyId: proxy.Id),
            newer.UpdatedAt,
            ct));

        // 删除环境后，携带旧版本更新必须区分报 KeyNotFoundException，且不得复活行。
        Assert.True(await profiles.DeleteAsync(created.Id, ct));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => profiles.UpdateAsync(
            created.Id,
            new ProfileDraft("Ghost"),
            newer.UpdatedAt,
            ct));
        Assert.Null(await profiles.GetByIdAsync(created.Id, ct));
    }

    /// <summary>
    /// 验证 v6 → v7 迁移：既有模型按“接口地址 + 密钥引用”归并为供应商，不同密钥不合并，模型自身的步数等设置保持不变；
    /// 删除供应商时级联删除其下模型。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task InitializeAsync_MigratesV6Models_IntoOperators()
    {
        var ct = TestContext.Current.CancellationToken;
        var db = new SqliteDatabase(new AppPaths(_tempDir));
        await db.InitializeAsync(ct);

        // 把库退回 v6：没有供应商表，模型表也没有 operator_id 列。
        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                DROP TABLE agent_providers;
                DROP TABLE agent_operators;
                CREATE TABLE agent_providers (
                    id                TEXT PRIMARY KEY,
                    name              TEXT NOT NULL,
                    protocol          TEXT NOT NULL,
                    base_url          TEXT NOT NULL,
                    model             TEXT NOT NULL,
                    secret_ref        TEXT NULL,
                    default_max_steps INTEGER NOT NULL DEFAULT 25,
                    timeout_seconds   INTEGER NOT NULL DEFAULT 60,
                    llm_proxy_url     TEXT NULL,
                    created_at        TEXT NOT NULL,
                    updated_at        TEXT NOT NULL
                );
                INSERT INTO agent_providers (id, name, protocol, base_url, model, secret_ref, default_max_steps, created_at, updated_at) VALUES
                    ('00000000-0000-0000-0000-000000000001', 'Cloud', 'openai-compatible', 'https://api.example/v1', 'cloud-a', 'ref-1', 40, $ts, $ts),
                    ('00000000-0000-0000-0000-000000000002', 'Cloud', 'openai-compatible', 'https://api.example/v1', 'cloud-b', 'ref-2', 25, $ts, $ts),
                    ('00000000-0000-0000-0000-000000000003', 'Local', 'openai-compatible', 'http://127.0.0.1:11434/v1', 'local-a', NULL, 25, $ts, $ts),
                    ('00000000-0000-0000-0000-000000000004', 'Local', 'openai-compatible', 'http://127.0.0.1:11434/v1', 'local-b', NULL, 25, $ts, $ts);
                PRAGMA user_version = 6;
                """;
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await db.InitializeAsync(ct);

        var repo = new SqliteAgentRepository(db);
        var operators = await repo.ListOperatorsAsync(ct);
        var models = await repo.ListProvidersAsync(ct);
        Assert.Equal(3, operators.Count);
        Assert.Equal(4, models.Count);
        Assert.All(models, m =>
        {
            var owner = Assert.Single(operators, o => o.Id == m.OperatorId);
            Assert.Equal(owner.BaseUrl, m.BaseUrl);
            Assert.Equal(owner.SecretRef, m.SecretRef);
        });
        Assert.Equal(40, Assert.Single(models, m => m.Model == "cloud-a").DefaultMaxSteps);

        var local = Assert.Single(operators, o => o.SecretRef is null);
        Assert.Equal(2, models.Count(m => m.OperatorId == local.Id));
        Assert.True(await repo.DeleteOperatorAsync(local.Id, ct));
        var remaining = await repo.ListProvidersAsync(ct);
        Assert.Equal(2, remaining.Count);
        Assert.DoesNotContain(remaining, m => m.OperatorId == local.Id);
    }

    /// <summary>
    /// 清理测试创建的临时目录。
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// 测试专用的确定性内存密钥保护桩，避免跨平台测试依赖系统 DPAPI。
    /// </summary>
    private sealed class StubSecretProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => Encoding.UTF8.GetBytes("enc:" + plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] ciphertext) => Encoding.UTF8.GetString(ciphertext)[4..];
    }
}
