namespace IslesBrowser.Core.Agent;

/// <summary>
/// 阶段 B 执行后导航/网络副作用实时复核输入参数（由 <c>Fetch.requestPaused</c> 与 <c>LocalSocks5Relay</c> 协同提供）。
/// </summary>
/// <param name="InitialCanonicalOrigin">触发动作前的页面规范来源。</param>
/// <param name="DestinationUrl">实际观测到的导航跳转或网络请求目标 URL。</param>
/// <param name="HttpMethod">HTTP 请求方法（如 <c>GET</c>、<c>POST</c>、<c>PUT</c>、<c>DELETE</c>）。</param>
/// <param name="IsMainFrameNavigation">是否为标签页主框架的导航（含跳转后的导航）；子帧与网页自身资源不算。</param>
/// <param name="IsDownload">是否触发文件下载。</param>
/// <param name="AllowedDomains">当前任务绑定的允许域名集合。</param>
public sealed record PostNavigationCheckRequest(
    string InitialCanonicalOrigin,
    string DestinationUrl,
    string HttpMethod,
    bool IsMainFrameNavigation,
    bool IsDownload,
    AllowedDomainSet AllowedDomains)
{
    /// <summary>
    /// 获取一个值，指示请求本身由另一次复核负责：回应阶段（请求发出前已复核过），或浏览器自动发出的 CORS 预检（正式请求随后单独复核）。
    /// 此时只检查目标地址与文件下载，避免同一次提交要求用户重复审批。
    /// </summary>
    public bool RequestCheckedSeparately { get; init; }

    /// <summary>
    /// 获取一个值，指示请求只是网页在加载自身的脚本、样式、图片等资源。这类请求只检查目标地址与文件下载，
    /// 否则打开一个已批准的结账页面，还要为页面里的每个脚本和图片各审批一次。
    /// </summary>
    public bool IsPageAsset { get; init; }

    /// <summary>
    /// 获取请求当前所处的阶段。
    /// </summary>
    public NetworkCheckStage Stage { get; init; }

    /// <summary>
    /// 获取请求编号，同一请求在各阶段保持不变；未知时为 <see langword="null"/>。
    /// </summary>
    public string? RequestId { get; init; }

    /// <summary>
    /// 获取本请求由哪个请求跳转而来；不是跳转时为 <see langword="null"/>。
    /// </summary>
    public string? RedirectedFromRequestId { get; init; }
}
