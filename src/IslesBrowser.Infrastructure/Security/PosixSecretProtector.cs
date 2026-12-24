using System.Security.Cryptography;
using System.Text;
using IslesBrowser.Infrastructure.Storage;

namespace IslesBrowser.Infrastructure.Security;

/// <summary>
/// 面向 Linux / macOS 的本地认证加密密钥保护器（AES-256-GCM + 魔数头 <c>ISLSGCM1</c> + 关联数据校验）：
/// <list type="bullet">
/// <item><description>若设置了环境变量 <c>ISLES_MASTER_PASSPHRASE</c>，使用 PBKDF2-SHA256（310,000 次迭代）结合每目录随机 16 字节盐派生 32 字节密钥；</description></item>
/// <item><description>否则在数据目录内以无覆盖原子方式创建 32 字节随机主密钥文件（<c>.isles-master.key</c>）并在 POSIX 平台上强制收紧权限为 <c>0600</c>（仅当前用户可读写）。</description></item>
/// </list>
/// 严禁明文落盘；任何密文篡改或错误密钥均在 AES-GCM 认证标签校验阶段 Fail-Closed 抛出 <see cref="CryptographicException"/>。
/// </summary>
public sealed class PosixSecretProtector : ISecretProtector
{
    /// <summary>可选覆盖主密钥的环境变量名（适合无头 Linux/macOS 服务器注入主口令）。</summary>
    public const string MasterPassphraseEnvVar = "ISLES_MASTER_PASSPHRASE";

    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;
    private const int SaltSize = 16;
    private const int Pbkdf2Iterations = 310_000;

    private static readonly byte[] MagicHeader = "ISLSGCM1"u8.ToArray();
    private static readonly byte[] AssociatedData = "IslesBrowser.LocalSecret.v1"u8.ToArray();

    private readonly AppPaths _paths;
    private readonly Func<string, string?> _envReader;
    private readonly Lock _keyGate = new();
    private byte[]? _cachedKey;

    /// <summary>
    /// 初始化 POSIX AES-256-GCM 本机密钥保护器。
    /// </summary>
    /// <param name="paths">应用数据目录路径解析器。</param>
    /// <param name="envReader">可选环境变量读取委托（测试时可隔离宿主环境）。</param>
    public PosixSecretProtector(AppPaths paths, Func<string, string?>? envReader = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _envReader = envReader ?? Environment.GetEnvironmentVariable;
    }

    /// <inheritdoc />
    public byte[] Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var key = GetOrLoadKey();
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = new byte[NonceSize];
        var tag = new byte[TagSize];
        var cipher = new byte[plainBytes.Length];

        try
        {
            RandomNumberGenerator.Fill(nonce);
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plainBytes, cipher, tag, AssociatedData);

            var output = new byte[MagicHeader.Length + NonceSize + TagSize + cipher.Length];
            Buffer.BlockCopy(MagicHeader, 0, output, 0, MagicHeader.Length);
            Buffer.BlockCopy(nonce, 0, output, MagicHeader.Length, NonceSize);
            Buffer.BlockCopy(tag, 0, output, MagicHeader.Length + NonceSize, TagSize);
            Buffer.BlockCopy(cipher, 0, output, MagicHeader.Length + NonceSize + TagSize, cipher.Length);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    /// <inheritdoc />
    public string Unprotect(byte[] ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        var headerLen = MagicHeader.Length + NonceSize + TagSize;
        if (ciphertext.Length < headerLen ||
            !CryptographicOperations.FixedTimeEquals(ciphertext.AsSpan(0, MagicHeader.Length), MagicHeader))
        {
            throw new CryptographicException("Invalid or corrupted Isles Browser POSIX ciphertext header.");
        }

        var key = GetOrLoadKey();
        var nonce = ciphertext.AsSpan(MagicHeader.Length, NonceSize);
        var tag = ciphertext.AsSpan(MagicHeader.Length + NonceSize, TagSize);
        var cipher = ciphertext.AsSpan(headerLen);
        var plain = new byte[cipher.Length];

        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, cipher, tag, plain, AssociatedData);
            return Encoding.UTF8.GetString(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>按当前模式加载或原子初始化 32 字节主密钥。</summary>
    /// <returns>32 字节 AES-256 密钥。</returns>
    private byte[] GetOrLoadKey()
    {
        lock (_keyGate)
        {
            if (_cachedKey is not null)
            {
                return _cachedKey;
            }

            _paths.EnsureDirectories();
            var passphrase = _envReader(MasterPassphraseEnvVar);
            if (!string.IsNullOrEmpty(passphrase))
            {
                var salt = GetOrCreateAtomicRandomFile(_paths.MasterSaltPath, SaltSize);
                _cachedKey = Rfc2898DeriveBytes.Pbkdf2(
                    passphrase,
                    salt,
                    Pbkdf2Iterations,
                    HashAlgorithmName.SHA256,
                    KeySize);
                return _cachedKey;
            }

            _cachedKey = GetOrCreateAtomicRandomFile(_paths.MasterKeyPath, KeySize);
            return _cachedKey;
        }
    }

    /// <summary>无覆盖原子读取或生成固定长度密码学随机文件，并在 POSIX 上强制设定 <c>0600</c> 权限。</summary>
    /// <param name="filePath">目标文件路径。</param>
    /// <param name="expectedBytes">期望字节长度。</param>
    /// <returns>读取或新生成的字节数组。</returns>
    private static byte[] GetOrCreateAtomicRandomFile(string filePath, int expectedBytes)
    {
        if (File.Exists(filePath))
        {
            var existing = File.ReadAllBytes(filePath);
            if (existing.Length != expectedBytes)
            {
                throw new CryptographicException($"Secret key/salt file '{Path.GetFileName(filePath)}' has invalid length ({existing.Length} bytes; expected {expectedBytes}).");
            }

            return existing;
        }

        var generated = RandomNumberGenerator.GetBytes(expectedBytes);
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                var opts = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                };
                using var fs = new FileStream(filePath, opts);
                fs.Write(generated, 0, generated.Length);
                fs.Flush(flushToDisk: true);
            }
            else
            {
                using var fs = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                fs.Write(generated, 0, generated.Length);
                fs.Flush(flushToDisk: true);
            }

            return generated;
        }
        catch (IOException) when (File.Exists(filePath))
        {
            // 另一进程并发创建了密钥文件：安全回退读取磁盘上已落盘的权威副本。
            CryptographicOperations.ZeroMemory(generated);
            var existing = File.ReadAllBytes(filePath);
            if (existing.Length != expectedBytes)
            {
                throw new CryptographicException($"Concurrent secret key/salt file '{Path.GetFileName(filePath)}' has invalid length.");
            }

            return existing;
        }
    }
}
