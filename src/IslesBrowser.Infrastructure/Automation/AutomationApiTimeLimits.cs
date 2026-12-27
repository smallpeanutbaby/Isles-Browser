namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 自动化 API 服务端与客户端共用的请求时限，避免一方还在处理时另一方已经放弃。
/// </summary>
internal static class AutomationApiTimeLimits
{
    /// <summary>服务端处理普通请求的上限。</summary>
    public static readonly TimeSpan ServerRequest = TimeSpan.FromSeconds(25);

    /// <summary>客户端比服务端多等的时间，用来收到服务端自己写回的超时答复。</summary>
    public static readonly TimeSpan ClientGrace = TimeSpan.FromSeconds(15);

    // 单个代理检测自带 8 秒上限，其余留给建立和关闭中继。
    private static readonly TimeSpan ProxyCheckAllowance = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 计算等待元素请求的时限：普通上限之外再加上调用方要求的等待时长。
    /// </summary>
    /// <param name="baseLimit">普通请求上限。</param>
    /// <param name="timeoutMs">调用方要求的等待毫秒数。</param>
    /// <returns>该请求的时限。</returns>
    public static TimeSpan ForSelectorWait(TimeSpan baseLimit, int timeoutMs) =>
        baseLimit + TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs, 0, CdpClient.MaxSelectorWaitMilliseconds));

    /// <summary>
    /// 计算批量代理检测的时限：按全部代理都要等到超时的最坏情况估算。
    /// </summary>
    /// <param name="baseLimit">普通请求上限。</param>
    /// <param name="proxyCount">待检测代理数量。</param>
    /// <param name="maxConcurrency">请求的并发度。</param>
    /// <returns>该请求的时限。</returns>
    public static TimeSpan ForProxyChecks(TimeSpan baseLimit, int proxyCount, int maxConcurrency)
    {
        var rounds = Math.Ceiling(proxyCount / (double)Math.Clamp(maxConcurrency, 1, 16));
        return baseLimit + (ProxyCheckAllowance * rounds);
    }
}
