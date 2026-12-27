using System.Collections.Concurrent;
using System.Security.Cryptography;
using IslesBrowser.Core.Storage;
using IslesBrowser.Infrastructure.Logging;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace IslesBrowser.Infrastructure.Security;

/// <summary>
/// 管理每个浏览器环境独立的 32 字节 <c>os_crypt</c> Cookie 加密密钥（经本机 DPAPI 保护落盘）及环境隔离目录生命周期。
/// 首次生成密钥时使用进程内按环境串行锁与跨进程无覆盖原子移动，确保并发启动或跨实例竞争下内存与磁盘密钥严格一致。
/// </summary>
public sealed class ProfileKeyStore : IProfileDataStore
{
    /// <summary>
    /// 内核 <c>fury_key.cc</c> 要求的固定加密密钥长度（32 字节 / 256-bit）。
    /// </summary>
    public const int KeySizeBytes = 32;

    private const string KeyFileName = ".isles-oscrypt.dpapi";
    private const string KeyInitLockFileName = ".isles-oscrypt.lock";
    private static readonly TimeSpan InitLockTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ReadRetryTimeout = TimeSpan.FromSeconds(2);

    private readonly AppPaths _paths;
    private readonly ISecretProtector _protector;
    private readonly ILogger<ProfileKeyStore> _logger;
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _profileGates = new();

    /// <summary>
    /// 初始化环境密钥存储器。
    /// </summary>
    /// <param name="paths">
    /// 本机路径解析器。
    /// </param>
    /// <param name="protector">
    /// 本机密钥保护器（Windows 下为 DPAPI）。
    /// </param>
    /// <param name="logger">
    /// 可选诊断日志记录器。
    /// </param>
    public ProfileKeyStore(
        AppPaths paths,
        ISecretProtector protector,
        ILogger<ProfileKeyStore>? logger = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _logger = logger ?? NullLogger<ProfileKeyStore>.Instance;
    }

    /// <summary>
    /// 读取指定环境的 32 字节加密密钥；首次启动时生成高熵随机密钥并以无覆盖原子落盘（并发竞争时自动回读获胜方密钥）。
    /// </summary>
    /// <param name="profileId">
    /// 浏览器环境唯一标识。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 精确为 32 字节的原始密钥数组。
    /// </returns>
    public async Task<byte[]> GetOrCreateKeyAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        var gate = _profileGates.GetOrAdd(profileId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var profileRoot = GetProfileRootDirectory(profileId);
            Directory.CreateDirectory(profileRoot);
            var keyPath = Path.Combine(profileRoot, KeyFileName);

            if (File.Exists(keyPath))
            {
                return await ReadExistingKeyAsync(profileId, keyPath, cancellationToken).ConfigureAwait(false);
            }

            // POSIX rename(2)（File.Move overwrite:false 的底层实现）在并发竞争下会静默覆盖目标文件，
            // 故在首次初始化路径使用跨进程独占文件锁串行化“检查-落盘-原子移动”，确保同进程多实例与跨进程竞争均获得同一权威密钥。
            var lockPath = Path.Combine(profileRoot, KeyInitLockFileName);
            using var initLock = await AcquireInitLockAsync(lockPath, cancellationToken).ConfigureAwait(false);

            if (File.Exists(keyPath))
            {
                return await ReadExistingKeyAsync(profileId, keyPath, cancellationToken).ConfigureAwait(false);
            }

            var freshKey = RandomNumberGenerator.GetBytes(KeySizeBytes);
            var protectedBytes = _protector.Protect(Convert.ToBase64String(freshKey));
            var tempPath = $"{keyPath}.{Guid.NewGuid():N}.tmp";

            try
            {
                await WriteProtectedKeyTempFileAsync(tempPath, protectedBytes, cancellationToken).ConfigureAwait(false);
                File.Move(tempPath, keyPath, overwrite: false);
                return freshKey;
            }
            catch (IOException) when (File.Exists(keyPath))
            {
                // 跨进程并发首次创建时对方已先行落盘：清零临时密钥并回读磁盘权威密钥。
                CryptographicOperations.ZeroMemory(freshKey);
                TryDeleteFile(tempPath);
                return await ReadExistingKeyAsync(profileId, keyPath, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                CryptographicOperations.ZeroMemory(freshKey);
                TryDeleteFile(tempPath);
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public bool DeleteProfileData(Guid profileId)
    {
        var profileRoot = GetProfileRootDirectory(profileId);
        if (!Directory.Exists(profileRoot))
        {
            return false;
        }

        Directory.Delete(profileRoot, recursive: true);
        InfrastructureLog.ProfileDataDeleted(_logger, profileId);
        return true;
    }

    /// <summary>
    /// 获取跨进程互斥锁目录绝对路径（供会话管理器创建默认跨进程租约管理器）。
    /// </summary>
    public string LocksDirectory => _paths.LocksDirectory;

    /// <summary>
    /// 获取指定浏览器环境的隔离根目录路径。
    /// </summary>
    /// <param name="profileId">
    /// 浏览器环境唯一标识。
    /// </param>
    /// <returns>
    /// 环境根目录绝对路径。
    /// </returns>
    public string GetProfileRootDirectory(Guid profileId) =>
        Path.Combine(_paths.ProfilesDirectory, profileId.ToString("D"));

    /// <summary>
    /// 获取指定浏览器环境的 Chromium <c>--user-data-dir</c> 目录路径。
    /// </summary>
    /// <param name="profileId">
    /// 浏览器环境唯一标识。
    /// </param>
    /// <returns>
    /// Chromium 隔离资料目录绝对路径。
    /// </returns>
    public string GetUserDataDirectory(Guid profileId) =>
        Path.Combine(GetProfileRootDirectory(profileId), "user-data");

    /// <summary>
    /// 读取并解密已落盘的环境 32 字节密钥，校验长度合法性。
    /// </summary>
    /// <param name="profileId">
    /// 浏览器环境唯一标识。
    /// </param>
    /// <param name="keyPath">
    /// 密钥文件绝对路径。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 精确为 32 字节的密钥字节数组。
    /// </returns>
    private async Task<byte[]> ReadExistingKeyAsync(Guid profileId, string keyPath, CancellationToken cancellationToken)
    {
        var cipher = await ReadFileBytesSharedAsync(keyPath, cancellationToken).ConfigureAwait(false);
        var encoded = _protector.Unprotect(cipher);
        var raw = Convert.FromBase64String(encoded);
        if (raw.Length != KeySizeBytes)
        {
            CryptographicOperations.ZeroMemory(raw);
            throw new InvalidOperationException($"Stored os_crypt key for profile '{profileId}' had unexpected length {raw.Length}.");
        }

        return raw;
    }

    /// <summary>
    /// 以兼容并发原子重命名（<see cref="FileShare.Delete"/>）的共享模式读取密钥文件，并对 Windows <c>MoveFileExW</c> 句柄收尾或杀软瞬时扫描锁做有界重试。
    /// </summary>
    /// <param name="keyPath">密钥文件绝对路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完整密文字节数组。</returns>
    private static async Task<byte[]> ReadFileBytesSharedAsync(string keyPath, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + ReadRetryTimeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await using var fs = new FileStream(
                    keyPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 4096,
                    FileOptions.Asynchronous);
                var buffer = new byte[fs.Length];
                await fs.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
                return buffer;
            }
            catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 获取跨实例与跨进程独占的密钥初始化锁文件句柄；使用持久锁文件避免 POSIX <c>flock</c> 下删锁导致的 inode 分裂竞态。
    /// </summary>
    /// <param name="lockPath">
    /// 锁文件绝对路径。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 已获取的独占锁文件流。
    /// </returns>
    private static async Task<FileStream> AcquireInitLockAsync(string lockPath, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + InitLockTimeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!OperatingSystem.IsWindows())
                {
                    var options = new FileStreamOptions
                    {
                        Mode = FileMode.OpenOrCreate,
                        Access = FileAccess.ReadWrite,
                        Share = FileShare.None,
                        BufferSize = 1,
                        UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                    };
                    return new FileStream(lockPath, options);
                }

                return new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.None);
            }
            catch (IOException ex) when (ex is not DirectoryNotFoundException && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 将已保护的密钥密文以安全权限写入临时文件并强制刷盘，确保原子重命名后任意读取者都可见完整内容。
    /// </summary>
    /// <param name="tempPath">
    /// 临时文件绝对路径。
    /// </param>
    /// <param name="protectedBytes">
    /// 密文字节数组。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 写入并刷盘完成的异步任务。
    /// </returns>
    private static async Task WriteProtectedKeyTempFileAsync(
        string tempPath,
        byte[] protectedBytes,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            };
            using var posixFs = new FileStream(tempPath, options);
            await posixFs.WriteAsync(protectedBytes, cancellationToken).ConfigureAwait(false);
            posixFs.Flush(flushToDisk: true);
            return;
        }

        using var winFs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await winFs.WriteAsync(protectedBytes, cancellationToken).ConfigureAwait(false);
        winFs.Flush(flushToDisk: true);
    }

    /// <summary>
    /// 尝试删除临时密钥文件，忽略已不存在或暂时锁定错误。
    /// </summary>
    /// <param name="path">
    /// 临时文件绝对路径。
    /// </param>
    private void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            InfrastructureLog.TempKeyCleanupFailed(_logger, ex, path);
        }
    }
}
