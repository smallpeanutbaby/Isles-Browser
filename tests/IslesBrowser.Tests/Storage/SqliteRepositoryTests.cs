using System.Text;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Proxies;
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
