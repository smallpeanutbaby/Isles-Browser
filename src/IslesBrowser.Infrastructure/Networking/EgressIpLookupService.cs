using System.Net;
using System.Text.Json;
using IslesBrowser.Core.Fingerprints;

namespace IslesBrowser.Infrastructure.Networking;

/// <summary>
/// 通过本地 SOCKS5 代理中继（或直连模式下的本机网络）查询出口公网 IP 与地理/时区元数据。
/// 所有网络错误与超时均优雅回退为 <see langword="null"/>，绝不阻断离线或内网环境下的浏览器启动。
/// </summary>
public static class EgressIpLookupService
{
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 发起一次出口 IP 与地理位置探测请求。
    /// </summary>
    /// <param name="lookupUrl">
    /// 配置的出口查询接口地址（如 <c>https://ipwho.is/</c>）。
    /// </param>
    /// <param name="localSocks5Port">
    /// 可选本机 SOCKS5 中继端口；非空时通过该代理访问查询接口，确保拿到上游代理的真实出口信息。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 解析成功返回 <see cref="EgressNetworkInfo"/>，超时或失败时返回 <see langword="null"/>。
    /// </returns>
    public static async Task<EgressNetworkInfo?> LookupAsync(
        string lookupUrl,
        int? localSocks5Port,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(lookupUrl) ||
            !Uri.TryCreate(lookupUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        using var handler = new SocketsHttpHandler
        {
            ConnectTimeout = LookupTimeout,
            AllowAutoRedirect = true,
            UseProxy = localSocks5Port.HasValue,
            Proxy = localSocks5Port.HasValue
                ? new WebProxy($"socks5://127.0.0.1:{localSocks5Port.Value}")
                : null,
        };

        using var client = new HttpClient(handler)
        {
            Timeout = LookupTimeout,
        };

        try
        {
            using var response = await client.GetAsync(uri, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParsePayload(json);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 解析常见出口 IP 地理查询服务（<c>ipwho.is</c>、<c>ip-api.com</c>、<c>ipinfo.io</c>）返回的 JSON 报文。
    /// </summary>
    /// <param name="json">
    /// 原始响应 JSON 文本。
    /// </param>
    /// <returns>
    /// 解析出的 <see cref="EgressNetworkInfo"/>；无法提取有效 IPv4 时返回 <see langword="null"/>。
    /// </returns>
    public static EgressNetworkInfo? ParsePayload(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("success", out var okProp) && okProp.ValueKind == JsonValueKind.False)
            {
                return null;
            }

            var ip = TryReadString(root, "ip") ?? TryReadString(root, "query");
            if (!FingerprintPersonaGenerator.IsValidIpv4(ip))
            {
                return null;
            }

            var country = TryReadString(root, "country_code")
                ?? TryReadString(root, "countryCode")
                ?? TryReadString(root, "country");
            if (country is not null && country.Length != 2)
            {
                country = null;
            }

            string? timezone = null;
            if (root.TryGetProperty("timezone", out var tzEl))
            {
                if (tzEl.ValueKind == JsonValueKind.String)
                {
                    timezone = tzEl.GetString();
                }
                else if (tzEl.ValueKind == JsonValueKind.Object)
                {
                    timezone = TryReadString(tzEl, "id");
                }
            }

            var lat = TryReadDouble(root, "latitude") ?? TryReadDouble(root, "lat");
            var lon = TryReadDouble(root, "longitude") ?? TryReadDouble(root, "lon");
            if ((lat is null || lon is null) && TryReadString(root, "loc") is string loc)
            {
                var parts = loc.Split(',');
                if (parts.Length == 2 &&
                    double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var parsedLat) &&
                    double.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var parsedLon))
                {
                    lat = parsedLat;
                    lon = parsedLon;
                }
            }

            return new EgressNetworkInfo(ip!.Trim(), country, timezone, lat, lon);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 尝试从 JSON 对象读取非空字符串属性。
    /// </summary>
    /// <param name="obj">
    /// JSON 对象元素。
    /// </param>
    /// <param name="name">
    /// 属性名。
    /// </param>
    /// <returns>
    /// 非空字符串值或 <see langword="null"/>。
    /// </returns>
    private static string? TryReadString(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString();
            return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        }

        return null;
    }

    /// <summary>
    /// 尝试从 JSON 对象读取有限浮点数值属性。
    /// </summary>
    /// <param name="obj">
    /// JSON 对象元素。
    /// </param>
    /// <param name="name">
    /// 属性名。
    /// </param>
    /// <returns>
    /// 有效有限浮点数或 <see langword="null"/>。
    /// </returns>
    private static double? TryReadDouble(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var val) && double.IsFinite(val))
        {
            return val;
        }

        return null;
    }
}
