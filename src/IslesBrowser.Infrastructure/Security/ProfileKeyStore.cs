using System.Security.Cryptography;
using IslesBrowser.Infrastructure.Storage;

namespace IslesBrowser.Infrastructure.Security;

/// <summary>
/// 管理每个浏览器环境独立的 32 字节 <c>os_crypt</c> Cookie 加密密钥（经本机 DPAPI 保护落盘）。
/// 同一环境每次启动均通过匿名管道向内核注入相同的 32 字节密钥，确保隔离资料目录中的加密 Cookie 跨重启持久有效。
/// </summary>
public sealed class ProfileKeyStore
{
    /// <summary>
    /// 内核 <c>fury_key.cc</c> 要求的固定加密密钥长度（32 字节 / 256-bit）。
    /// </summary>
    public const int KeySizeBytes = 32;

    private const string KeyFileName = ".isles-oscrypt.dpapi";

    private readonly AppPaths _paths;
    private readonly ISecretProtector _protector;

    /// <summary>
    /// 初始化环境密钥存储器。
    /// </summary>
    /// <param name="paths">
    /// 本机路径解析器。
    /// </param>
    /// <param name="protector">
    /// 本机密钥保护器（Windows 下为 DPAPI）。
    /// </param>
    public ProfileKeyStore(AppPaths paths, ISecretProtector protector)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
    }

    /// <summary>
    /// 读取指定环境的 32 字节加密密钥；首次启动时生成高熵随机密钥并加密原子落盘。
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
        var profileRoot = GetProfileRootDirectory(profileId);
        Directory.CreateDirectory(profileRoot);
        var keyPath = Path.Combine(profileRoot, KeyFileName);

        if (File.Exists(keyPath))
        {
            var cipher = await File.ReadAllBytesAsync(keyPath, cancellationToken).ConfigureAwait(false);
            var encoded = _protector.Unprotect(cipher);
            var raw = Convert.FromBase64String(encoded);
            if (raw.Length != KeySizeBytes)
            {
                throw new InvalidOperationException($"Stored os_crypt key for profile '{profileId}' had unexpected length {raw.Length}.");
            }

            return raw;
        }

        var freshKey = RandomNumberGenerator.GetBytes(KeySizeBytes);
        var protectedBytes = _protector.Protect(Convert.ToBase64String(freshKey));
        var tempPath = $"{keyPath}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllBytesAsync(tempPath, protectedBytes, cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, keyPath, overwrite: true);
        return freshKey;
    }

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
}
