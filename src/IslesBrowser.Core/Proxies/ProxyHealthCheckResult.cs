namespace IslesBrowser.Core.Proxies;

/// <summary>
/// 单次代理连通性测速与出口健康检查的完整执行结果。
/// </summary>
/// <param name="ProxyId">被检测代理的唯一标识。</param>
/// <param name="Ok">代理是否连通可用。</param>
/// <param name="LatencyMs">端到端往返延迟（毫秒）。</param>
/// <param name="EgressIp">探测到的出口公网 IP（离线纯连通性探测或失败时为空）。</param>
/// <param name="CountryCode">探测到的两位国家代码。</param>
/// <param name="Timezone">探测到的 IANA 时区。</param>
/// <param name="CheckedAtUtc">检测时间戳（UTC）。</param>
/// <param name="ErrorMessage">脱敏错误说明（成功时为空，绝不含代理密码）。</param>
public sealed record ProxyHealthCheckResult(
    Guid ProxyId,
    bool Ok,
    int? LatencyMs,
    string? EgressIp,
    string? CountryCode,
    string? Timezone,
    DateTimeOffset CheckedAtUtc,
    string? ErrorMessage = null)
{
    /// <summary>
    /// 转换为供代理列表持久化展示的 <see cref="ProxyHealthSnapshot"/>。
    /// </summary>
    /// <returns>对应的健康状态快照。</returns>
    public ProxyHealthSnapshot ToSnapshot() =>
        new(Ok, LatencyMs, EgressIp, CountryCode, Timezone, CheckedAtUtc, ErrorMessage);
}
