namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 提供代理批量导入以及基于用户口令加密的工作区环境/代理导出与导入服务契约。
/// </summary>
public interface IWorkspaceTransferService
{
    /// <summary>
    /// 解析多行代理文本并将全部有效代理批量写入本地 SQLite 代理池（密码自动通过本机 DPAPI 加密）。
    /// </summary>
    /// <param name="rawLines">
    /// 多行代理输入文本（每行一条，自动忽略空行与 <c>#</c> 注释）。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 包含成功导入数量与失败行明细的结果对象。
    /// </returns>
    Task<BatchProxyImportOutcome> ImportProxiesFromTextAsync(string rawLines, CancellationToken cancellationToken = default);

    /// <summary>
    /// 将本机全部浏览器环境与代理池打包并使用口令通过 PBKDF2-SHA256 + AES-256-GCM 加密导出为文本。
    /// </summary>
    /// <param name="passphrase">
    /// 用户设置的备份口令（至少 6 位）。
    /// </param>
    /// <param name="includeProxyPasswords">
    /// 是否在密文包中包含已解密的上游代理密码以便跨机恢复。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 加密备份包 JSON 文本。
    /// </returns>
    Task<string> ExportEncryptedBackupAsync(
        string passphrase,
        bool includeProxyPasswords = true,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 使用用户口令解密备份包并将其中的代理与浏览器环境导入本机 SQLite（自动重映射代理外键并由目标机 DPAPI 重新加密密码）。
    /// 环境沿用备份中的标识以保持确定性指纹不变；标识已被占用时改用新标识并在结果中列出。
    /// </summary>
    /// <param name="archiveJson">
    /// 加密备份包 JSON 文本。
    /// </param>
    /// <param name="passphrase">
    /// 导出时设置的口令。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 导入的环境与代理数量统计，以及获得新标识的环境名称。
    /// </returns>
    Task<WorkspaceImportResult> ImportEncryptedBackupAsync(
        string archiveJson,
        string passphrase,
        CancellationToken cancellationToken = default);
}
