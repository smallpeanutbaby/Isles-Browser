namespace IslesBrowser.Core.Agent;

/// <summary>
/// CDP <c>Fetch.requestPaused</c> 拦截器返回的网络裁决结果。
/// </summary>
/// <param name="Action">放行或失败中断动作。</param>
/// <param name="ErrorReason">中断时传给 <c>Fetch.failRequest</c> 的 Chromium 错误码（如 <c>BlockedByClient</c> 或 <c>Aborted</c>）。</param>
public sealed record CdpNetworkInterceptionDecision(
    CdpNetworkInterceptionAction Action,
    string? ErrorReason = null);
