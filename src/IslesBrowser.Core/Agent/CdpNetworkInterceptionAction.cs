namespace IslesBrowser.Core.Agent;

/// <summary>
/// CDP <c>Fetch.requestPaused</c> 阶段 B 后置网络复核裁决动作。
/// </summary>
public enum CdpNetworkInterceptionAction
{
    /// <summary>校验通过或已消费一次性 <see cref="NetworkReleaseGrant"/>，放行请求/响应。</summary>
    Continue = 0,

    /// <summary>命中 SSRF、域名白名单或危险协议硬阻断，立即调用 <c>Fetch.failRequest(BlockedByClient)</c>。</summary>
    FailBlocked = 1,

    /// <summary>人工拒绝、审批超时或任务取消，立即调用 <c>Fetch.failRequest(Aborted)</c>。</summary>
    FailAborted = 2,
}
