namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 加密备份信封的 JSON 序列化载体（供源生成序列化器直接处理，满足 NativeAOT 零反射要求）。
/// </summary>
/// <param name="Format">
/// 格式标识。
/// </param>
/// <param name="Kdf">
/// 密钥派生算法。
/// </param>
/// <param name="Iterations">
/// PBKDF2 迭代次数。
/// </param>
/// <param name="Cipher">
/// 对称认证加密算法。
/// </param>
/// <param name="Salt">
/// Base64 编码随机盐。
/// </param>
/// <param name="Nonce">
/// Base64 编码随机 Nonce。
/// </param>
/// <param name="Tag">
/// Base64 编码 GCM 认证标签。
/// </param>
/// <param name="Ciphertext">
/// Base64 编码密文载荷。
/// </param>
internal sealed record BackupArchiveEnvelope(
    string Format,
    string Kdf,
    int Iterations,
    string Cipher,
    string Salt,
    string Nonce,
    string Tag,
    string Ciphertext);
