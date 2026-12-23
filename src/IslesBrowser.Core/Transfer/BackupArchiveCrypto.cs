using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 基于 PBKDF2-SHA256（310,000 次迭代）与 AES-256-GCM 认证加密的跨机便携备份包加解密器。
/// 解决 Windows DPAPI 绑定本机用户无法跨机迁移的问题：导出时由用户口令加密，导入目标机后重新交由目标机 DPAPI 保护。
/// </summary>
public static class BackupArchiveCrypto
{
    /// <summary>
    /// 加密备份信封的格式标识符。
    /// </summary>
    public const string ArchiveFormat = "isles-backup-v1";

    /// <summary>
    /// 最小允许备份口令长度。
    /// </summary>
    public const int MinimumPassphraseLength = 6;

    private const int DefaultIterations = 310_000;
    private const int MinAcceptedIterations = 100_000;
    private const int MaxAcceptedIterations = 2_000_000;
    private const int SaltSizeBytes = 16;
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;
    private const int KeySizeBytes = 32;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    /// <summary>
    /// 将工作区备份载荷用用户口令加密为可跨机传输的 JSON 信封文本。
    /// </summary>
    /// <param name="package">
    /// 待加密的工作区导出包。
    /// </param>
    /// <param name="passphrase">
    /// 用户设置的加密口令（至少 6 个字符）。
    /// </param>
    /// <returns>
    /// 格式化的加密备份 JSON 文本（建议保存为 <c>.islesbackup</c>）。
    /// </returns>
    public static string Encrypt(WorkspaceExportPackage package, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(package);
        ValidatePassphrase(passphrase);

        var plaintext = JsonSerializer.SerializeToUtf8Bytes(package, JsonOptions);
        var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        var nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSizeBytes];
        var key = DeriveKey(passphrase, salt, DefaultIterations);

        try
        {
            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }

        var envelope = new EncryptedEnvelope(
            ArchiveFormat,
            "PBKDF2-SHA256",
            DefaultIterations,
            "AES-256-GCM",
            Convert.ToBase64String(salt),
            Convert.ToBase64String(nonce),
            Convert.ToBase64String(tag),
            Convert.ToBase64String(ciphertext));

        return JsonSerializer.Serialize(envelope, JsonOptions);
    }

    /// <summary>
    /// 使用用户口令解密并校验认证标签，还原 <see cref="WorkspaceExportPackage"/>。
    /// 口令错误、格式非法或密文被篡改时抛出 <see cref="CryptographicException"/> 或 <see cref="FormatException"/>。
    /// </summary>
    /// <param name="archiveJson">
    /// 加密备份信封 JSON 文本。
    /// </param>
    /// <param name="passphrase">
    /// 导出时设置的口令。
    /// </param>
    /// <returns>
    /// 校验通过并还原的工作区备份包。
    /// </returns>
    public static WorkspaceExportPackage Decrypt(string archiveJson, string passphrase)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveJson);
        if (string.IsNullOrEmpty(passphrase))
        {
            throw new ArgumentException("Passphrase is required.", nameof(passphrase));
        }

        EncryptedEnvelope envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<EncryptedEnvelope>(archiveJson, JsonOptions)
                ?? throw new FormatException("Backup archive JSON is empty.");
        }
        catch (JsonException ex)
        {
            throw new FormatException("Backup file is not a valid Isles Browser archive.", ex);
        }

        if (!string.Equals(envelope.Format, ArchiveFormat, StringComparison.Ordinal) ||
            !string.Equals(envelope.Kdf, "PBKDF2-SHA256", StringComparison.Ordinal) ||
            !string.Equals(envelope.Cipher, "AES-256-GCM", StringComparison.Ordinal))
        {
            throw new FormatException("Unsupported backup archive format or cipher suite.");
        }

        if (envelope.Iterations is < MinAcceptedIterations or > MaxAcceptedIterations)
        {
            throw new FormatException("Backup archive KDF iteration count is outside the safe range.");
        }

        var salt = DecodeBase64Field(envelope.Salt, SaltSizeBytes, "salt");
        var nonce = DecodeBase64Field(envelope.Nonce, NonceSizeBytes, "nonce");
        var tag = DecodeBase64Field(envelope.Tag, TagSizeBytes, "tag");
        var ciphertext = DecodeBase64Field(envelope.Ciphertext, null, "ciphertext");

        var plaintext = new byte[ciphertext.Length];
        var key = DeriveKey(passphrase, salt, envelope.Iterations);
        try
        {
            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext);

            var package = JsonSerializer.Deserialize<WorkspaceExportPackage>(plaintext, JsonOptions)
                ?? throw new FormatException("Decrypted backup payload is empty.");

            if (package.SchemaVersion != WorkspaceExportPackage.CurrentSchemaVersion)
            {
                throw new FormatException($"Unsupported backup payload schema version {package.SchemaVersion}.");
            }

            return package;
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new CryptographicException("Invalid passphrase or corrupted backup archive.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>
    /// 校验用户口令满足最小长度要求。
    /// </summary>
    /// <param name="passphrase">
    /// 待校验口令。
    /// </param>
    private static void ValidatePassphrase(string passphrase)
    {
        if (string.IsNullOrWhiteSpace(passphrase) || passphrase.Length < MinimumPassphraseLength)
        {
            throw new ArgumentException($"Passphrase must be at least {MinimumPassphraseLength} characters.", nameof(passphrase));
        }
    }

    /// <summary>
    /// 使用 PBKDF2-SHA256 从口令与随机盐派生 256-bit AES 密钥。
    /// </summary>
    /// <param name="passphrase">
    /// 用户口令。
    /// </param>
    /// <param name="salt">
    /// 随机盐字节数组。
    /// </param>
    /// <param name="iterations">
    /// PBKDF2 迭代次数。
    /// </param>
    /// <returns>
    /// 32 字节派生密钥。
    /// </returns>
    private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            KeySizeBytes);

    /// <summary>
    /// 解码并按需验证固定长度的 Base64 信封字段。
    /// </summary>
    /// <param name="encoded">
    /// Base64 文本。
    /// </param>
    /// <param name="expectedLength">
    /// 期望字节长度；为空时不校验固定长度。
    /// </param>
    /// <param name="fieldName">
    /// 字段名（用于错误提示）。
    /// </param>
    /// <returns>
    /// 解码后的字节数组。
    /// </returns>
    private static byte[] DecodeBase64Field(string? encoded, int? expectedLength, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(encoded))
        {
            throw new FormatException($"Backup archive is missing '{fieldName}'.");
        }

        byte[] raw;
        try
        {
            raw = Convert.FromBase64String(encoded);
        }
        catch (FormatException ex)
        {
            throw new FormatException($"Backup archive has invalid Base64 in '{fieldName}'.", ex);
        }

        if (expectedLength.HasValue && raw.Length != expectedLength.Value)
        {
            throw new FormatException($"Backup archive field '{fieldName}' must be {expectedLength.Value} bytes.");
        }

        return raw;
    }

    /// <summary>
    /// 加密备份信封的 JSON 序列化载体。
    /// </summary>
    /// <param name="Format">格式标识。</param>
    /// <param name="Kdf">密钥派生算法。</param>
    /// <param name="Iterations">迭代次数。</param>
    /// <param name="Cipher">对称认证加密算法。</param>
    /// <param name="Salt">Base64 编码随机盐。</param>
    /// <param name="Nonce">Base64 编码随机 Nonce。</param>
    /// <param name="Tag">Base64 编码 GCM 认证标签。</param>
    /// <param name="Ciphertext">Base64 编码密文载荷。</param>
    private sealed record EncryptedEnvelope(
        string Format,
        string Kdf,
        int Iterations,
        string Cipher,
        string Salt,
        string Nonce,
        string Tag,
        string Ciphertext);
}
