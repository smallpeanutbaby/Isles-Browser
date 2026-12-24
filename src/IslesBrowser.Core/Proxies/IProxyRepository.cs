namespace IslesBrowser.Core.Proxies;

/// <summary>
/// 本地代理池的持久化仓储接口。
/// </summary>
public interface IProxyRepository
{
    /// <summary>
    /// 读取全部已保存的上游代理，按创建时间倒序返回。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 代理只读列表（不含明文密码）。
    /// </returns>
    Task<IReadOnlyList<ProxyServer>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 按唯一标识读取单条代理信息。
    /// </summary>
    /// <param name="id">
    /// 代理唯一标识。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 找到时返回代理对象，否则返回 <see langword="null"/>。
    /// </returns>
    Task<ProxyServer?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 按唯一标识读取已解密的上游代理连接凭据（仅供本地中继启动瞬间在内存中短暂使用）。
    /// </summary>
    /// <param name="id">
    /// 代理唯一标识。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 找到时返回含已解密凭据的 <see cref="ProxyCredentials"/>，否则返回 <see langword="null"/>。
    /// </returns>
    Task<ProxyCredentials?> GetCredentialsByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 新增一条上游代理记录，并将密码加密后存储。
    /// </summary>
    /// <param name="draft">
    /// 代理创建草稿。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 已持久化的代理信息。
    /// </returns>
    Task<ProxyServer> CreateAsync(ProxyDraft draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// 删除指定代理记录（引用该代理的环境会自动解绑）。
    /// </summary>
    /// <param name="id">
    /// 代理唯一标识。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 存在并删除成功返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 查询当前直接绑定到指定代理的全部浏览器环境标识（从持久化存储读取最新状态）。
    /// </summary>
    /// <param name="proxyId">
    /// 代理唯一标识。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 按稳定顺序排列的绑定环境标识列表。
    /// </returns>
    Task<IReadOnlyList<Guid>> ListBoundProfileIdsAsync(Guid proxyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 在单个写事务内校验当前绑定到该代理的环境集合与调用方确认的快照完全一致后才执行删除；
    /// 若期间被其他客户端新增或调整了绑定，则中止删除并返回最新绑定集合。
    /// </summary>
    /// <param name="proxyId">
    /// 待删除的代理唯一标识。
    /// </param>
    /// <param name="expectedBoundProfileIds">
    /// 用户确认删除时看到的绑定环境标识集合。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 条件删除执行结果与事务内最新绑定环境快照。
    /// </returns>
    Task<ProxyDeleteCheckResult> DeleteIfBindingsMatchAsync(
        Guid proxyId,
        IReadOnlyCollection<Guid> expectedBoundProfileIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 持久化更新指定上游代理的最近一次健康检查快照。
    /// </summary>
    /// <param name="proxyId">代理唯一标识。</param>
    /// <param name="snapshot">最新健康检测快照。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>代理存在并更新成功返回 <see langword="true"/>。</returns>
    Task<bool> UpdateHealthAsync(
        Guid proxyId,
        ProxyHealthSnapshot snapshot,
        CancellationToken cancellationToken = default);
}
