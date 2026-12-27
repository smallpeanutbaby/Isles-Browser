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

    /// <summary>
    /// 允许加解密的备份归档最大字符/字节上限（16 MiB），防止异常超大文件耗尽内存。
    /// </summary>
    public const int MaxArchiveBytes = 16 * 1024 * 1024;

    /// <summary>
    /// 单个备份包允许包含的最大代理、环境与模板记录总数上限。
    /// </summary>
    public const int MaxRecordCount = 50_000;

    private const int DefaultIterations = 310_000;
    private const int MinAcceptedIterations = 100_000;
    private const int MaxAcceptedIterations = 2_000_000;
    private const int SaltSizeBytes = 16;
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;
    private const int KeySizeBytes = 32;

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

        if (CountRecords(package) > MaxRecordCount)
        {
            throw new InvalidDataException($"Backup package exceeds maximum supported record count ({MaxRecordCount}).");
        }

        var plaintext = JsonSerializer.SerializeToUtf8Bytes(package, BackupArchiveJsonContext.Default.WorkspaceExportPackage);
        byte[]? key = null;
        byte[] salt;
        byte[] nonce;
        byte[] ciphertext;
        byte[] tag;

        try
        {
            var estimatedBase64Chars = (((long)plaintext.Length + 2) / 3) * 4;
            if (plaintext.Length > MaxArchiveBytes || estimatedBase64Chars >= MaxArchiveBytes)
            {
                throw new InvalidDataException($"Backup payload exceeds maximum supported size ({MaxArchiveBytes} bytes).");
            }

            salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
            nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
            ciphertext = new byte[plaintext.Length];
            tag = new byte[TagSizeBytes];
            key = DeriveKey(passphrase, salt, DefaultIterations);
            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
        }
        finally
        {
            if (key is not null)
            {
                CryptographicOperations.ZeroMemory(key);
            }

            CryptographicOperations.ZeroMemory(plaintext);
        }

        var envelope = new BackupArchiveEnvelope(
            ArchiveFormat,
            "PBKDF2-SHA256",
            DefaultIterations,
            "AES-256-GCM",
            Convert.ToBase64String(salt),
            Convert.ToBase64String(nonce),
            Convert.ToBase64String(tag),
            Convert.ToBase64String(ciphertext));

        var archiveJson = JsonSerializer.Serialize(envelope, BackupArchiveJsonContext.Default.BackupArchiveEnvelope);
        if (archiveJson.Length > MaxArchiveBytes)
        {
            throw new InvalidDataException($"Encrypted backup archive exceeds maximum supported size ({MaxArchiveBytes} characters).");
        }

        return archiveJson;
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
        if (archiveJson.Length > MaxArchiveBytes)
        {
            throw new FormatException($"Backup archive exceeds maximum allowed size ({MaxArchiveBytes} characters).");
        }

        if (string.IsNullOrEmpty(passphrase))
        {
            throw new ArgumentException("Passphrase is required.", nameof(passphrase));
        }

        BackupArchiveEnvelope envelope;
        try
        {
            envelope = JsonSerializer.Deserialize(archiveJson, BackupArchiveJsonContext.Default.BackupArchiveEnvelope)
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
        if (ciphertext.Length > MaxArchiveBytes)
        {
            throw new FormatException($"Backup ciphertext exceeds maximum allowed size ({MaxArchiveBytes} bytes).");
        }

        var plaintext = new byte[ciphertext.Length];
        byte[]? key = null;
        try
        {
            key = DeriveKey(passphrase, salt, envelope.Iterations);
            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext);

            var package = JsonSerializer.Deserialize(plaintext, BackupArchiveJsonContext.Default.WorkspaceExportPackage)
                ?? throw new FormatException("Decrypted backup payload is empty.");

            if (package.SchemaVersion != WorkspaceExportPackage.CurrentSchemaVersion)
            {
                throw new FormatException($"Unsupported backup payload schema version {package.SchemaVersion}.");
            }

            if (CountRecords(package) > MaxRecordCount)
            {
                throw new FormatException($"Backup payload exceeds maximum supported record count ({MaxRecordCount}).");
            }

            return package;
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new CryptographicException("Invalid passphrase or corrupted backup archive.", ex);
        }
        catch (JsonException ex)
        {
            throw new FormatException("Backup payload contains unsupported or malformed fields; it may come from a newer version.", ex);
        }
        finally
        {
            if (key is not null)
            {
                CryptographicOperations.ZeroMemory(key);
            }

            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>
    /// 统计备份包内的全部记录数。
    /// </summary>
    /// <param name="package">工作区备份包。</param>
    /// <returns>代理、环境与模板记录总数。</returns>
    private static int CountRecords(WorkspaceExportPackage package) =>
        (package.Proxies?.Count ?? 0) + (package.Profiles?.Count ?? 0) + (package.Templates?.Count ?? 0);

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
    private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations)
    {
        var passphraseBytes = Encoding.UTF8.GetBytes(passphrase);
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(
                passphraseBytes,
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                KeySizeBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passphraseBytes);
        }
    }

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
}
