using IslesBrowser.Core.Fingerprints;

namespace IslesBrowser.Infrastructure.Networking;

/// <summary>
/// 出口公网 IP 与地理/时区信息探测客户端接口（支持离线降级与测试替身替换）。
/// </summary>
public interface IEgressIpLookupClient
{
    /// <summary>
    /// 通过指定本机 SOCKS5 中继端口（或直连）探测出口公网 IP 与地理信息。
    /// </summary>
    /// <param name="lookupUrl">
    /// 出口查询接口地址。
    /// </param>
    /// <param name="localSocks5Port">
    /// 可选本机 SOCKS5 中继端口。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 解析成功返回 <see cref="EgressNetworkInfo"/>，失败或超时返回 <see langword="null"/>。
    /// </returns>
    Task<EgressNetworkInfo?> LookupAsync(
        string lookupUrl,
        int? localSocks5Port,
        CancellationToken cancellationToken = default);
}
