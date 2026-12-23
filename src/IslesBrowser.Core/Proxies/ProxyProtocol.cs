namespace IslesBrowser.Core.Proxies;

/// <summary>
/// 上游代理服务器协议类型。
/// </summary>
public enum ProxyProtocol
{
    /// <summary>
    /// SOCKS5 代理协议（推荐，支持远程域名解析以防 DNS 泄露）。
    /// </summary>
    Socks5 = 0,

    /// <summary>
    /// HTTP 代理协议（CONNECT 隧道）。
    /// </summary>
    Http = 1,

    /// <summary>
    /// HTTPS 加密隧道代理协议。
    /// </summary>
    Https = 2,
}
