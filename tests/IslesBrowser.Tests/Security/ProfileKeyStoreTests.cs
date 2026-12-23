using System.Text;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using Xunit;

namespace IslesBrowser.Tests.Security;

/// <summary>
/// 验证 <see cref="ProfileKeyStore"/> 按环境生成并持久化 32 字节加密密钥的稳定性与隔离性。
/// </summary>
public sealed class ProfileKeyStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-keys-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证同一环境首次生成 32 字节密钥后多次读取完全一致，且不同环境使用独立密钥。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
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
