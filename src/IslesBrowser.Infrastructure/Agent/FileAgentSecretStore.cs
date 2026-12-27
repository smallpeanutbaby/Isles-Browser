using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Storage;
using IslesBrowser.Infrastructure.Security;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 独立于普通工作区备份的 Agent 密钥安全存储：
/// 落盘于 <c>&lt;dataDir&gt;\secrets\agent-secrets.bin</c>（经 <see cref="ISecretProtector"/> 加密），
/// 使用跨进程独占文件锁 + 临时文件 <c>File.Replace</c> 原子并发写 + 当前用户受限 NTFS/POSIX 权限 + 孤儿 <c>.tmp</c> 崩溃恢复 +
/// <see cref="CryptographicOperations.ZeroMemory"/> 内存清零，并支持纯内存模式（不落盘，供高敏会话使用）。
/// </summary>
public sealed class FileAgentSecretStore : IAgentSecretStore
{
    private const string StoreFileName = "agent-secrets.bin";
    private const string LockFileName = "agent-secrets.lock";
    private const string BackupFileName = "agent-secrets.bak";

    private readonly string _secretsDirectory;
    private readonly string _storePath;
    private readonly string _lockPath;
    private readonly ISecretProtector _protector;
    private readonly IAgentAuditSink? _auditSink;
    private readonly bool _memoryOnly;
    private readonly ConcurrentDictionary<string, byte[]> _memorySecrets = new(StringComparer.Ordinal);
    private readonly Lock _inProcessGate = new();

    /// <summary>
    /// 初始化独立 Agent 密钥存储（构造时自动执行孤儿临时文件清理）。
    /// </summary>
    /// <param name="paths">应用存储路径解析器。</param>
    /// <param name="protector">平台密钥保护器（Windows DPAPI / POSIX AES-GCM）。</param>
    /// <param name="memoryOnly">是否启用仅驻留内存、不落盘的高敏模式。</param>
    /// <param name="auditSink">可选脱敏审计接收器（记录受限 ACL 施加失败告警）。</param>
    public FileAgentSecretStore(
        IAppStoragePaths paths,
        ISecretProtector protector,
        bool memoryOnly = false,
        IAgentAuditSink? auditSink = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _auditSink = auditSink;
        _memoryOnly = memoryOnly;
        _secretsDirectory = Path.Combine(paths.DataDirectory, "secrets");
        _storePath = Path.Combine(_secretsDirectory, StoreFileName);
        _lockPath = Path.Combine(_secretsDirectory, LockFileName);

        if (!_memoryOnly && Directory.Exists(_secretsDirectory))
        {
            TryCleanupOrphanTempFiles();
        }
    }

    /// <inheritdoc />
    public bool IsMemoryOnly => _memoryOnly;

    /// <summary>
    /// 获取磁盘加密密钥库文件绝对路径（供回归测试核验与备份排除检查）。
    /// </summary>
    public string StoreFilePath => _storePath;

    /// <inheritdoc />
    public Task<string> StoreAsync(string plaintextSecret, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintextSecret);
        cancellationToken.ThrowIfCancellationRequested();

        var secretRef = $"agsec_{Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()}";
        if (_memoryOnly)
        {
            _memorySecrets[secretRef] = _protector.Protect(plaintextSecret);
            return Task.FromResult(secretRef);
        }

        ExecuteUnderExclusiveLock(map =>
        {
            map[secretRef] = Convert.ToBase64String(_protector.Protect(plaintextSecret));
        });
        return Task.FromResult(secretRef);
    }

    /// <inheritdoc />
    public Task<string?> ReadAsync(string secretRef, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(secretRef))
        {
            return Task.FromResult<string?>(null);
        }

        var key = secretRef.Trim();
        if (_memoryOnly)
        {
            return Task.FromResult(_memorySecrets.TryGetValue(key, out var cipher)
                ? _protector.Unprotect(cipher)
                : null);
        }

        string? result = null;
        ExecuteUnderExclusiveLock(map =>
        {
            if (map.TryGetValue(key, out var b64))
            {
                var cipher = Convert.FromBase64String(b64);
                try
                {
                    result = _protector.Unprotect(cipher);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(cipher);
                }
            }
        }, persistChanges: false);

        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<string> RotateAsync(string oldSecretRef, string newPlaintextSecret, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldSecretRef);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPlaintextSecret);
        cancellationToken.ThrowIfCancellationRequested();

        var oldKey = oldSecretRef.Trim();
        var newRef = $"agsec_{Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()}";

        if (_memoryOnly)
        {
            if (_memorySecrets.TryRemove(oldKey, out var oldBytes))
            {
                CryptographicOperations.ZeroMemory(oldBytes);
            }

            _memorySecrets[newRef] = _protector.Protect(newPlaintextSecret);
            return Task.FromResult(newRef);
        }

        ExecuteUnderExclusiveLock(map =>
        {
            map.Remove(oldKey);
            map[newRef] = Convert.ToBase64String(_protector.Protect(newPlaintextSecret));
        });
        return Task.FromResult(newRef);
    }

    /// <inheritdoc />
    public Task<bool> RevokeAsync(string secretRef, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(secretRef))
        {
            return Task.FromResult(false);
        }

        var key = secretRef.Trim();
        if (_memoryOnly)
        {
            if (_memorySecrets.TryRemove(key, out var oldBytes))
            {
                CryptographicOperations.ZeroMemory(oldBytes);
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }

        var removed = false;
        ExecuteUnderExclusiveLock(map =>
        {
            removed = map.Remove(key);
        });
        return Task.FromResult(removed);
    }

    /// <summary>
    /// 启动时清理临时文件。另一个进程正在读写密钥时跳过：那时的临时文件不是残留，删掉会让它保存失败。
    /// </summary>
    private void TryCleanupOrphanTempFiles()
    {
        try
        {
            using var lockStream = AcquireFileLockWithRetry(_lockPath, TimeSpan.Zero);
            DeleteOrphanTempFiles();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// 清理因上次进程崩溃遗留的孤儿 <c>.tmp</c> / <c>.bak</c> 文件。调用方必须持有跨进程锁。
    /// </summary>
    private void DeleteOrphanTempFiles()
    {
        try
        {
            if (!Directory.Exists(_secretsDirectory))
            {
                return;
            }

            foreach (var tmp in Directory.EnumerateFiles(_secretsDirectory, $"{StoreFileName}.*.tmp"))
            {
                TryDeleteFile(tmp);
            }

            var bak = Path.Combine(_secretsDirectory, BackupFileName);
            if (File.Exists(_storePath) && File.Exists(bak))
            {
                TryDeleteFile(bak);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// 在进程内锁与跨进程独占锁双重保护下读取、变更并原子写回加密密钥映射表。
    /// </summary>
    /// <param name="action">对内存字典执行的操作。</param>
    /// <param name="persistChanges">是否需要原子写回磁盘。</param>
    private void ExecuteUnderExclusiveLock(Action<Dictionary<string, string>> action, bool persistChanges = true)
    {
        lock (_inProcessGate)
        {
            Directory.CreateDirectory(_secretsDirectory);
            ApplyDirectoryRestrictedPermissions(_secretsDirectory);

            using var lockStream = AcquireFileLockWithRetry(_lockPath, TimeSpan.FromSeconds(5));
            DeleteOrphanTempFiles();

            var map = ReadMapCore(replaceUnreadable: persistChanges);
            action(map);

            if (persistChanges)
            {
                WriteMapAtomicCore(map);
            }
        }
    }

    /// <summary>
    /// 从磁盘读取并解密整个外层信封字典（文件不存在时返回空字典；若主文件缺失但备份文件存在则自动从备份恢复）。
    /// </summary>
    /// <param name="replaceUnreadable">文件已损坏时是否改名保留并从空字典开始；否则说明原因并失败。</param>
    /// <returns>密钥引用到加密值的字典。</returns>
    /// <exception cref="InvalidOperationException">文件已损坏，且本次只是读取。</exception>
    private Dictionary<string, string> ReadMapCore(bool replaceUnreadable)
    {
        var bakPath = Path.Combine(_secretsDirectory, BackupFileName);
        if (!File.Exists(_storePath) && File.Exists(bakPath))
        {
            File.Move(bakPath, _storePath, overwrite: true);
        }

        if (!File.Exists(_storePath))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            return DecryptMap();
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            if (!replaceUnreadable)
            {
                throw new InvalidOperationException("The saved API keys cannot be read: the key file is damaged or belongs to another user account. Enter the API key again to replace it.", ex);
            }

            // 里面的密钥已经读不出来：保留原文件备查，让用户能重新保存密钥、删除模型。
            File.Move(_storePath, $"{_storePath}.unreadable-{DateTime.UtcNow:yyyyMMddHHmmssfff}");
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    /// <summary>读取并解密密钥库文件。</summary>
    /// <returns>密钥引用到加密值的字典。</returns>
    private Dictionary<string, string> DecryptMap()
    {
        var envelopeCipher = File.ReadAllBytes(_storePath);
        string json;
        try
        {
            json = _protector.Unprotect(envelopeCipher);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(envelopeCipher);
        }

        var parsed = JsonSerializer.Deserialize(json, AgentCoreJsonContext.Default.DictionaryStringString);
        return parsed is not null
            ? new Dictionary<string, string>(parsed, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// 通过临时文件写入 + 权限收紧 + <see cref="File.Replace(string, string, string)"/> 原子落盘并立即清理备份与明文字节。
    /// </summary>
    /// <param name="map">待持久化的密钥字典。</param>
    private void WriteMapAtomicCore(Dictionary<string, string> map)
    {
        var json = JsonSerializer.Serialize(map, AgentCoreJsonContext.Default.DictionaryStringString);
        var envelopeCipher = _protector.Protect(json);
        var tempPath = $"{_storePath}.{Guid.NewGuid():N}.tmp";
        var bakPath = Path.Combine(_secretsDirectory, BackupFileName);

        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(envelopeCipher, 0, envelopeCipher.Length);
                fs.Flush(flushToDisk: true);
            }

            ApplyFileRestrictedPermissions(tempPath);

            if (File.Exists(_storePath))
            {
                File.Replace(tempPath, _storePath, bakPath, ignoreMetadataErrors: true);
                TryDeleteFile(bakPath);
            }
            else
            {
                File.Move(tempPath, _storePath, overwrite: true);
            }

            ApplyFileRestrictedPermissions(_storePath);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(envelopeCipher);
        }
    }

    /// <summary>
    /// 带短退避重试获取跨进程独占文件锁，防范多进程并发写冲突。
    /// </summary>
    /// <param name="lockPath">锁文件路径。</param>
    /// <param name="timeout">等待超时时长。</param>
    /// <returns>独占锁流句柄。</returns>
    private static FileStream AcquireFileLockWithRetry(string lockPath, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow.Add(timeout);
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 64, FileOptions.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(15);
            }
        }
    }

    /// <summary>
    /// 收紧密钥目录权限为仅当前登录用户可读写（Windows NTFS ACL / POSIX 0700）。
    /// </summary>
    /// <param name="dirPath">目录路径。</param>
    private void ApplyDirectoryRestrictedPermissions(string dirPath)
    {
        if (OperatingSystem.IsWindows())
        {
            ApplyWindowsCurrentUserDirectoryAcl(dirPath);
        }
        else
        {
            try
            {
                File.SetUnixFileMode(dirPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                RecordAclAuditFailure("apply_directory_acl", ex);
            }
        }
    }

    /// <summary>
    /// 收紧密钥文件权限为仅当前登录用户可读写（Windows NTFS ACL / POSIX 0600）。
    /// </summary>
    /// <param name="filePath">文件路径。</param>
    private void ApplyFileRestrictedPermissions(string filePath)
    {
        if (OperatingSystem.IsWindows())
        {
            ApplyWindowsCurrentUserFileAcl(filePath);
        }
        else
        {
            try
            {
                File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                RecordAclAuditFailure("apply_file_acl", ex);
            }
        }
    }

    /// <summary>
    /// 为 Windows 目录应用仅当前登录用户的受限 NTFS ACL。
    /// </summary>
    /// <param name="dirPath">目录绝对路径。</param>
    [SupportedOSPlatform("windows")]
    private void ApplyWindowsCurrentUserDirectoryAcl(string dirPath)
    {
        try
        {
            var identity = WindowsIdentity.GetCurrent().User;
            if (identity is null)
            {
                return;
            }

            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                identity,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            new DirectoryInfo(dirPath).SetAccessControl(security);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PrivilegeNotHeldException)
        {
            RecordAclAuditFailure("apply_directory_acl", ex);
        }
    }

    /// <summary>
    /// 为 Windows 密钥文件应用仅当前登录用户的受限 NTFS ACL。
    /// </summary>
    /// <param name="filePath">文件绝对路径。</param>
    [SupportedOSPlatform("windows")]
    private void ApplyWindowsCurrentUserFileAcl(string filePath)
    {
        try
        {
            var identity = WindowsIdentity.GetCurrent().User;
            if (identity is null)
            {
                return;
            }

            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                identity,
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            new FileInfo(filePath).SetAccessControl(security);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PrivilegeNotHeldException)
        {
            RecordAclAuditFailure("apply_file_acl", ex);
        }
    }

    /// <summary>记录受限 ACL 设置失败的脱敏审计事件。</summary>
    /// <param name="action">操作名。</param>
    /// <param name="ex">异常对象。</param>
    private void RecordAclAuditFailure(string action, Exception ex) =>
        _auditSink?.Record(new AgentAuditRecord(
            DateTimeOffset.UtcNow,
            Guid.Empty,
            0,
            null,
            AgentCapabilityAudience.AgentRuntime,
            "secret-store",
            action,
            AgentToolTier.Tier3AdminOnly,
            "error",
            "acl_apply_failed",
            [],
            $"Failed to enforce restricted secret ACL: {ex.GetType().Name}"));

    /// <summary>
    /// 静默删除临时或备份文件。
    /// </summary>
    /// <param name="path">文件路径。</param>
    private static void TryDeleteFile(string path)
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
        }
    }
}
