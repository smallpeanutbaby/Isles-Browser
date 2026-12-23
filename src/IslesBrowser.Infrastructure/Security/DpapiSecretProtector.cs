using System.Security.Cryptography;
using System.Text;

namespace IslesBrowser.Infrastructure.Security;

/// <summary>
/// 基于 Windows DPAPI（当前用户作用域）加密本机敏感凭据（如代理密码）。
/// 在非 Windows 平台上显式失败，绝不静默降级为明文落盘。
/// </summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("IslesBrowser.LocalSecret.v1");

    /// <inheritdoc />
    public byte[] Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI local secret protection is currently implemented for Windows only.");
        }

        var raw = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            return ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }
    }

    /// <inheritdoc />
    public string Unprotect(byte[] ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI local secret protection is currently implemented for Windows only.");
        }

        var raw = ProtectedData.Unprotect(ciphertext, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            return Encoding.UTF8.GetString(raw);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }
    }
}
