using System.Text;
using IslesBrowser.Infrastructure.Security;
using Xunit;

namespace IslesBrowser.Tests.Security;

/// <summary>
/// 针对真实 Windows DPAPI 保护器 <see cref="DpapiSecretProtector"/> 的加解密往返与密文隔离单元测试。
/// </summary>
public sealed class DpapiSecretProtectorTests
{
    /// <summary>
    /// 验证在 Windows 环境下真实 DPAPI 加解密可无损还原含非 ASCII 字符的敏感密码，且密文不包含明文字节。
    /// </summary>
    [Fact]
    public void ProtectAndUnprotect_RoundTripsSecretOnWindowsWithoutPlaintextLeak()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var protector = new DpapiSecretProtector();
        const string secret = "P@ssw0rd-密码#2026!";

        var cipher = protector.Protect(secret);
        var restored = protector.Unprotect(cipher);

        Assert.NotEmpty(cipher);
        Assert.Equal(secret, restored);
        Assert.DoesNotContain(secret, Encoding.UTF8.GetString(cipher), StringComparison.Ordinal);
    }
}
