using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Fingerprints;

namespace IslesBrowser.Infrastructure.Networking;

/// <summary>
/// 通过本地 SOCKS5 代理中继（或直连模式下的本机网络）查询出口公网 IP 与地理/时区元数据。
/// 禁用跨协议自动重定向并限制响应体读取上限（64 KiB），所有网络错误与超时均优雅回退为 <see langword="null"/>，
/// 绝不阻断离线或内网环境下的浏览器启动。
/// </summary>
public static class EgressIpLookupService
{
    private const int MaxResponseBytes = 64 * 1024;
    private static readonly TimeSpan DirectLookupTimeout = TimeSpan.FromSeconds(5);

    // 住宅代理的建连加 TLS 握手常超过 5 秒，超时会让地区人格与出口脱节。
    private static readonly TimeSpan ProxiedLookupTimeout = TimeSpan.FromSeconds(10);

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
    public static Task<EgressNetworkInfo?> LookupAsync(
        string lookupUrl,
        int? localSocks5Port,
        CancellationToken cancellationToken = default) =>
        LookupAsync(lookupUrl, localSocks5Port, localSocks5Port.HasValue ? ProxiedLookupTimeout : DirectLookupTimeout, cancellationToken);

    /// <summary>
    /// 使用指定端到端总超时时长发起一次出口 IP 与地理位置探测请求（总超时覆盖建连、响应头与完整响应体读取）。
    /// </summary>
    /// <param name="lookupUrl">
    /// 配置的出口查询接口地址（如 <c>https://ipwho.is/</c>）。
    /// </param>
    /// <param name="localSocks5Port">
    /// 可选本机 SOCKS5 中继端口。
    /// </param>
    /// <param name="overallTimeout">
    /// 覆盖请求头与响应体全流程的总超时时长。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 解析成功返回 <see cref="EgressNetworkInfo"/>，超时或失败时返回 <see langword="null"/>。
    /// </returns>
    internal static async Task<EgressNetworkInfo?> LookupAsync(
        string lookupUrl,
        int? localSocks5Port,
        TimeSpan overallTimeout,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(lookupUrl) ||
            !Uri.TryCreate(lookupUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        using var overallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        overallCts.CancelAfter(overallTimeout);
        var ct = overallCts.Token;

        using var handler = new SocketsHttpHandler
        {
            ConnectTimeout = overallTimeout,
            AllowAutoRedirect = false,
            UseProxy = localSocks5Port.HasValue,
            Proxy = localSocks5Port.HasValue
                ? new WebProxy($"socks5://127.0.0.1:{localSocks5Port.Value}")
                : null,
        };

        using var client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        try
        {
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is long contentLength && contentLength > MaxResponseBytes)
            {
                return null;
            }

            var json = await ReadBoundedUtf8Async(response.Content, MaxResponseBytes, ct).ConfigureAwait(false);
            return json is null ? null : ParsePayload(json);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 在指定最大字节上限内安全读取 HTTP 响应体 UTF-8 文本，超出上限时立即中止并返回 <see langword="null"/>。
    /// </summary>
    /// <param name="content">HTTP 响应内容。</param>
    /// <param name="maxBytes">允许读取的最大字节数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>读取到的文本；超过上限时返回 <see langword="null"/>。</returns>
    private static async Task<string?> ReadBoundedUtf8Async(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var ms = new MemoryStream(Math.Min(4096, maxBytes));
        var buffer = new byte[4096];
        var total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                return null;
            }

            ms.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    /// <summary>
    /// 解析常见出口 IP 地理查询服务（<c>ipwho.is</c>、<c>ip-api.com</c>、<c>ipinfo.io</c>）返回的 JSON 报文。
    /// </summary>
    /// <param name="json">
    /// 原始响应 JSON 文本。
    /// </param>
    /// <returns>
    /// 解析出的 <see cref="EgressNetworkInfo"/>；无法提取有效 IP 地址时返回 <see langword="null"/>。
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

            var ip = NormalizePublicIp(TryReadString(root, "ip") ?? TryReadString(root, "query"));
            if (ip is null)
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

            return new EgressNetworkInfo(ip, country, timezone, lat, lon);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 校验并归一化出口 IP 文本（IPv4 点分十进制或 IPv6）。
    /// </summary>
    /// <param name="raw">原始 IP 文本。</param>
    /// <returns>规范 IP 文本；非法时返回 <see langword="null"/>。</returns>
    private static string? NormalizePublicIp(string? raw)
    {
        if (raw is null || FingerprintPersonaGenerator.IsValidIpv4(raw))
        {
            return raw?.Trim();
        }

        if (!IPAddress.TryParse(raw, out var parsed) || parsed.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return null;
        }

        return (parsed.IsIPv4MappedToIPv6 ? parsed.MapToIPv4() : parsed).ToString();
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
