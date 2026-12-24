namespace IslesBrowser.Core.Proxies;

/// <summary>
/// 表示代理仓储条件删除检查的结果快照（含事务内读取到的最新绑定环境标识列表）。
/// </summary>
/// <param name="Status">
/// 删除结果状态。
/// </param>
/// <param name="CurrentBoundProfileIds">
/// 在写事务内观测到的当前绑定该代理的环境唯一标识列表（按稳定顺序排列）。
/// </param>
public sealed record ProxyDeleteCheckResult(
    ProxyDeleteStatus Status,
    IReadOnlyList<Guid> CurrentBoundProfileIds);
