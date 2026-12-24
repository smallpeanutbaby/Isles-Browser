using IslesBrowser.Infrastructure.Storage;

namespace IslesBrowser.Infrastructure.Security;

/// <summary>
/// 按当前操作系统装配本机密钥保护器：Windows 使用 <see cref="DpapiSecretProtector"/>，
/// macOS 与 Linux 使用 <see cref="PosixSecretProtector"/>（AES-256-GCM + <c>0600</c> 主密钥/主口令派生）。
/// </summary>
public static class PlatformSecretProtectorFactory
{
    /// <summary>
    /// 创建适配当前运行平台的 <see cref="ISecretProtector"/> 实例。
    /// </summary>
    /// <param name="paths">本机存储路径解析器。</param>
    /// <returns>平台对应的密钥保护器。</returns>
    public static ISecretProtector Create(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return OperatingSystem.IsWindows()
            ? new DpapiSecretProtector()
            : new PosixSecretProtector(paths);
    }
}
