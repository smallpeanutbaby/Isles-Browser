namespace IslesBrowser.Core.Agent;

/// <summary>
/// 独立于普通工作区备份的 Agent 敏感密钥存储接口（使用 <c>secret_ref</c> 间接引用，支持原子并发写、密钥轮换、吊销、崩溃恢复与纯内存会话模式）。
/// </summary>
public interface IAgentSecretStore
{
    /// <summary>
    /// 获取当前密钥存储是否处于不落盘的纯内存模式（高敏会话或环境变量注入场景）。
    /// </summary>
    bool IsMemoryOnly { get; }

    /// <summary>
    /// 保存一条新密钥并返回生成的唯一 <c>secret_ref</c>（不暴露明文给上层表结构）。
    /// </summary>
    /// <param name="plaintextSecret">待保护的明文密钥。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>生成的不可猜测 <c>secret_ref</c> 标识。</returns>
    Task<string> StoreAsync(string plaintextSecret, CancellationToken cancellationToken = default);

    /// <summary>
    /// 按 <c>secret_ref</c> 读取并解密密钥（调用方应仅在构造单次鉴权头时短暂持有，不得写入日志或持久化表）。
    /// </summary>
    /// <param name="secretRef">密钥引用标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在且未吊销时返回明文密钥，否则返回 <see langword="null"/>。</returns>
    Task<string?> ReadAsync(string secretRef, CancellationToken cancellationToken = default);

    /// <summary>
    /// 原子轮换既有密钥：生成新的 <c>secret_ref</c> 写入新密钥并立即吊销覆写旧引用。
    /// </summary>
    /// <param name="oldSecretRef">原密钥引用标识。</param>
    /// <param name="newPlaintextSecret">新明文密钥。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>轮换后的新 <c>secret_ref</c>。</returns>
    Task<string> RotateAsync(string oldSecretRef, string newPlaintextSecret, CancellationToken cancellationToken = default);

    /// <summary>
    /// 立即吊销并从加密存储中移除指定 <c>secret_ref</c>。
    /// </summary>
    /// <param name="secretRef">密钥引用标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>原存在并成功移除返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    Task<bool> RevokeAsync(string secretRef, CancellationToken cancellationToken = default);
}
