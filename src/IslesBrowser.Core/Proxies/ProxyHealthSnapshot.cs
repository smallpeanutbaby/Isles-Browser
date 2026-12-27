namespace IslesBrowser.Core.Proxies;

/// <summary>
/// 持久化于本地 SQLite 的上游代理最近一次连通性与出口健康检测快照。
/// </summary>
/// <param name="Ok">最近一次检测是否连通成功。</param>
/// <param name="LatencyMs">端到端往返耗时（毫秒；失败时可能为空）。</param>
/// <param name="EgressIp">最近一次探测到的出口公网 IP（本次为纯离线握手或失败时沿用上次已知值；从未探测成功时为空）。</param>
/// <param name="CountryCode">与 <paramref name="EgressIp"/> 同次探测的两位国家/地区代码（如 <c>US</c>、<c>JP</c>）。</param>
/// <param name="Timezone">与 <paramref name="EgressIp"/> 同次探测的 IANA 时区。</param>
/// <param name="CheckedAtUtc">检测完成的 UTC 时间戳。</param>
/// <param name="ErrorMessage">失败时的脱敏错误摘要（绝不含代理密码）。</param>
public sealed record ProxyHealthSnapshot(
    bool Ok,
    int? LatencyMs,
    string? EgressIp,
    string? CountryCode,
    string? Timezone,
    DateTimeOffset CheckedAtUtc,
    string? ErrorMessage = null);
