namespace IslesBrowser.Infrastructure.Security;

/// <summary>
/// 本机敏感凭据（如上游代理密码）的加解密保护接口。
/// </summary>
public interface ISecretProtector
{
    /// <summary>
    /// 将明文敏感字符串加密为适合持久化的密文字节数组。
    /// </summary>
    /// <param name="plaintext">
    /// 待加密的明文内容。
    /// </param>
    /// <returns>
    /// 加密后的密文字节数组。
    /// </returns>
    byte[] Protect(string plaintext);

    /// <summary>
    /// 将已加密的密文字节数组还原为明文字符串。
    /// </summary>
    /// <param name="ciphertext">
    /// 待解密的密文字节数组。
    /// </param>
    /// <returns>
    /// 还原后的明文字符串。
    /// </returns>
    string Unprotect(byte[] ciphertext);
}
