namespace IslesBrowser.Core.Fingerprints;

/// <summary>
/// 表示单个浏览器环境在启动时由出口 IP 探测得到的网络与地理信息（可选）。
/// 当代理出口查询成功时，用于自动对齐时区、语言、经纬度与 WebRTC 合成公网 IP。
/// </summary>
/// <param name="PublicIp">
/// 代理出口或本机出口的公网 IP（IPv4 点分十进制或 IPv6；仅 IPv4 会写入 WebRTC 合成候选）。
/// </param>
/// <param name="CountryCode">
/// 两位 ISO 国家/地区代码（如 <c>US</c>、<c>JP</c>、<c>DE</c>）。
/// </param>
/// <param name="Timezone">
/// IANA 时区标识（如 <c>America/New_York</c>、<c>Asia/Tokyo</c>）。
/// </param>
/// <param name="Latitude">
/// 出口所在地理纬度（<c>-90..90</c>）。
/// </param>
/// <param name="Longitude">
/// 出口所在地理经度（<c>-180..180</c>）。
/// </param>
public sealed record EgressNetworkInfo(
    string PublicIp,
    string? CountryCode,
    string? Timezone,
    double? Latitude,
    double? Longitude);
