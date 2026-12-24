using System.Text;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using Xunit;

namespace IslesBrowser.Tests.Security;

/// <summary>
/// 验证 <see cref="ProfileKeyStore"/> 按环境生成并持久化 32 字节加密密钥的稳定性、并发首次创建一致性及磁盘目录清理能力。
/// </summary>
public sealed class ProfileKeyStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-keys-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证同一环境首次生成 32 字节密钥后多次读取完全一致，且不同环境使用独立密钥。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task GetOrCreateKeyAsync_Persists32ByteKeyPerProfile()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var store = new ProfileKeyStore(paths, new FakeSecretProtector());
        var profileA = Guid.NewGuid();
        var profileB = Guid.NewGuid();

        var keyA1 = await store.GetOrCreateKeyAsync(profileA, ct);
        var keyA2 = await store.GetOrCreateKeyAsync(profileA, ct);
        var keyB = await store.GetOrCreateKeyAsync(profileB, ct);

        Assert.Equal(ProfileKeyStore.KeySizeBytes, keyA1.Length);
        Assert.Equal(keyA1, keyA2);
        Assert.NotEqual(keyA1, keyB);
    }

    /// <summary>
    /// 并发回归测试：验证多个独立 <see cref="ProfileKeyStore"/> 实例跨多轮并发首次创建同一环境密钥时，
    /// 全部返回与落盘文件完全一致的 32 字节密钥（避免 POSIX <c>rename(2)</c> 并发覆盖），且在 POSIX 上严格具备 <c>0600</c> 权限。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task GetOrCreateKeyAsync_ConcurrentFirstCreationAcrossInstances_ReturnsIdenticalKey()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var protector = new FakeSecretProtector();

        for (var round = 0; round < 5; round++)
        {
            var profileId = Guid.NewGuid();

            // 模拟多实例并发竞争同一未初始化环境。
            var tasks = Enumerable.Range(0, 12)
                .Select(_ => Task.Run(
                    () => new ProfileKeyStore(paths, protector).GetOrCreateKeyAsync(profileId, ct),
                    ct))
                .ToArray();

            var keys = await Task.WhenAll(tasks);
            var authoritative = await new ProfileKeyStore(paths, protector).GetOrCreateKeyAsync(profileId, ct);

            Assert.All(keys, k => Assert.Equal(authoritative, k));

            if (!OperatingSystem.IsWindows())
            {
                var keyPath = Path.Combine(new ProfileKeyStore(paths, protector).GetProfileRootDirectory(profileId), ".isles-oscrypt.dpapi");
                var mode = File.GetUnixFileMode(keyPath);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
            }
        }
    }

    /// <summary>
    /// 验证 <see cref="ProfileKeyStore.DeleteProfileData"/> 可彻底移除环境密钥与 <c>user-data</c> 目录，目录不存在时安全返回 <see langword="false"/>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task DeleteProfileData_RemovesProfileRootDirectoryAndHandlesMissingGracefully()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var store = new ProfileKeyStore(paths, new FakeSecretProtector());
        var profileId = Guid.NewGuid();

        Assert.False(store.DeleteProfileData(profileId));

        _ = await store.GetOrCreateKeyAsync(profileId, ct);
        var userData = store.GetUserDataDirectory(profileId);
        Directory.CreateDirectory(userData);
        await File.WriteAllTextAsync(Path.Combine(userData, "Preferences"), "{}", ct);

        Assert.True(store.DeleteProfileData(profileId));
        Assert.False(Directory.Exists(store.GetProfileRootDirectory(profileId)));
        Assert.False(store.DeleteProfileData(profileId));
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

    /// <summary>
    /// 仅限单元测试使用的可逆字节反转保护器（隔离测试不依赖宿主机 DPAPI 上下文）。
    /// </summary>
    private sealed class FakeSecretProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) =>
            Encoding.UTF8.GetBytes(plaintext).Select(b => (byte)(b ^ 0x5A)).ToArray();

        /// <inheritdoc />
        public string Unprotect(byte[] ciphertext) =>
            Encoding.UTF8.GetString(ciphertext.Select(b => (byte)(b ^ 0x5A)).ToArray());
    }
}
