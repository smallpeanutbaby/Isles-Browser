using System.Security.Cryptography;
using System.Text;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Transfer;
using Xunit;

namespace IslesBrowser.Tests.Transfer;

/// <summary>
/// 验证 <see cref="BackupArchiveCrypto"/> 的 PBKDF2-SHA256 + AES-256-GCM 加解密往返、口令校验与防篡改完整性。
/// </summary>
public sealed class BackupArchiveCryptoTests
{
    /// <summary>
    /// 验证加密后再解密可完整还原代理凭据与环境绑定关系，且密文文本不泄露任何敏感明文。
    /// </summary>
    [Fact]
    public void EncryptThenDecrypt_RoundTripsPackageWithoutLeakingPlaintext()
    {
        var proxyId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var original = new WorkspaceExportPackage(
            WorkspaceExportPackage.CurrentSchemaVersion,
            new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero),
            [new ProxyTransferRecord(proxyId, "US-Res-01", ProxyProtocol.Socks5, "198.51.100.20", 1080, "alice", "MySuperSecretPwd!", "residential")],
            [new ProfileTransferRecord(profileId, "Store-Alpha", "US", proxyId, "sensitive-note")]);

        var archive = BackupArchiveCrypto.Encrypt(original, "CorrectHorseBattery99");

        Assert.Contains(BackupArchiveCrypto.ArchiveFormat, archive, StringComparison.Ordinal);
        Assert.DoesNotContain("MySuperSecretPwd!", archive, StringComparison.Ordinal);
        Assert.DoesNotContain("Store-Alpha", archive, StringComparison.Ordinal);

        var restored = BackupArchiveCrypto.Decrypt(archive, "CorrectHorseBattery99");

        Assert.Equal(original.SchemaVersion, restored.SchemaVersion);
        Assert.Single(restored.Proxies);
        Assert.Single(restored.Profiles);
        Assert.Equal("MySuperSecretPwd!", restored.Proxies[0].Password);
        Assert.Equal(proxyId, restored.Profiles[0].ProxyId);
    }

    /// <summary>
    /// 验证口令错误或密文被篡改时均会抛出 <see cref="CryptographicException"/>。
    /// </summary>
    [Fact]
    public void Decrypt_ThrowsOnWrongPassphraseOrTamperedCiphertext()
    {
        var pkg = new WorkspaceExportPackage(WorkspaceExportPackage.CurrentSchemaVersion, DateTimeOffset.UtcNow, [], []);
        var archive = BackupArchiveCrypto.Encrypt(pkg, "ValidPassphrase123");

        Assert.Throws<CryptographicException>(() => BackupArchiveCrypto.Decrypt(archive, "WrongPassphrase123"));

        // 篡改密文字段的首个字节以破坏 GCM 认证标签。
        var node = System.Text.Json.Nodes.JsonNode.Parse(archive)!.AsObject();
        var ctBytes = Convert.FromBase64String(node["ciphertext"]!.GetValue<string>());
        ctBytes[0] ^= 0xFF;
        node["ciphertext"] = Convert.ToBase64String(ctBytes);
        var tampered = node.ToJsonString();

        Assert.Throws<CryptographicException>(() => BackupArchiveCrypto.Decrypt(tampered, "ValidPassphrase123"));
    }

    /// <summary>
    /// 验证口令正确但载荷结构无法识别（如由更新版本导出）时报告格式错误，而不是抛出原始 JSON 异常。
    /// </summary>
    [Fact]
    public void Decrypt_UnreadablePayload_ThrowsFormatException()
    {
        const string passphrase = "ValidPassphrase123";
        const int iterations = 100_000;
        var plaintext = Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"profiles\":\"unexpected\"}");
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var ciphertext = new byte[plaintext.Length];
        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, iterations, HashAlgorithmName.SHA256, 32);
        using (var aes = new AesGcm(key, tag.Length))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
        }

        var archive = System.Text.Json.Nodes.JsonNode.Parse(BackupArchiveCrypto.Encrypt(
            new WorkspaceExportPackage(WorkspaceExportPackage.CurrentSchemaVersion, DateTimeOffset.UtcNow, [], []),
            passphrase))!.AsObject();
        archive["iterations"] = iterations;
        archive["salt"] = Convert.ToBase64String(salt);
        archive["nonce"] = Convert.ToBase64String(nonce);
        archive["tag"] = Convert.ToBase64String(tag);
        archive["ciphertext"] = Convert.ToBase64String(ciphertext);

        Assert.Throws<FormatException>(() => BackupArchiveCrypto.Decrypt(archive.ToJsonString(), passphrase));
    }

    /// <summary>
    /// 验证过短口令、非法备份格式与超过容量上限的超大归档会被明确拒绝。
    /// </summary>
    [Fact]
    public void EncryptAndDecrypt_RejectShortPassphraseInvalidFormatAndOversizedArchive()
    {
        var pkg = new WorkspaceExportPackage(WorkspaceExportPackage.CurrentSchemaVersion, DateTimeOffset.UtcNow, [], []);
        Assert.Throws<ArgumentException>(() => BackupArchiveCrypto.Encrypt(pkg, "12345"));
        Assert.Throws<FormatException>(() => BackupArchiveCrypto.Decrypt("{\"format\":\"unknown\"}", "ValidPassphrase123"));

        var oversized = new string('x', BackupArchiveCrypto.MaxArchiveBytes + 1);
        Assert.Throws<FormatException>(() => BackupArchiveCrypto.Decrypt(oversized, "ValidPassphrase123"));
    }

    /// <summary>
    /// 验证明文小于 16 MiB 但 Base64 信封膨胀后超过 <see cref="BackupArchiveCrypto.MaxArchiveBytes"/> 的导出包会被
    /// <see cref="BackupArchiveCrypto.Encrypt"/> 提前拒绝，不会产出无法被 <see cref="BackupArchiveCrypto.Decrypt"/> 解回的归档。
    /// </summary>
    [Fact]
    public void Encrypt_RejectsPayloadWhoseBase64EnvelopeExceedsMaxArchiveBytes()
    {
        // 每条环境备注约 12 KiB，1100 条明文约 13.2 MiB（低于 16 MiB 明文阈值），Base64 膨胀后约 17.6 MiB（高于 16 MiB 归档上限）。
        var note = new string('N', 12 * 1024);
        var profiles = Enumerable.Range(0, 1100)
            .Select(i => new ProfileTransferRecord(Guid.NewGuid(), $"Env-{i}", "Ops", null, note))
            .ToArray();
        var oversizedAfterBase64 = new WorkspaceExportPackage(
            WorkspaceExportPackage.CurrentSchemaVersion,
            DateTimeOffset.UtcNow,
            [],
            profiles);

        Assert.Throws<InvalidDataException>(() => BackupArchiveCrypto.Encrypt(oversizedAfterBase64, "ValidPassphrase123"));
    }
}
