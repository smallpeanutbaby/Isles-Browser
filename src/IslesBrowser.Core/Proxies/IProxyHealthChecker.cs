namespace IslesBrowser.Core.Proxies;

/// <summary>
/// 上游代理连通性测速与出口地理健康检查服务接口。
/// </summary>
public interface IProxyHealthChecker
{
    /// <summary>
    /// 对单条已保存代理执行端到端连通性测速与可选出口 IP/地理探测，并将结果持久化到代理仓储。
    /// </summary>
    /// <param name="proxyId">目标代理唯一标识。</param>
    /// <param name="lookupUrl">可选出口查询地址（为空时自动执行纯 TCP 握手测速，不产生公网出口探测请求）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>本次健康检查结果。</returns>
    Task<ProxyHealthCheckResult> CheckAsync(
        Guid proxyId,
        string? lookupUrl = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 以受控并发度批量检测多条上游代理并持久化各自最新健康状态。
    /// </summary>
    /// <param name="proxyIds">待检测的代理标识集合。</param>
    /// <param name="lookupUrl">可选出口查询地址。</param>
    /// <param name="maxConcurrency">最大并发检测数（默认 4，上限 16）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>按输入顺序排列的检测结果列表。</returns>
    Task<IReadOnlyList<ProxyHealthCheckResult>> CheckManyAsync(
        IReadOnlyList<Guid> proxyIds,
        string? lookupUrl = null,
        int maxConcurrency = 4,
        CancellationToken cancellationToken = default);
}
