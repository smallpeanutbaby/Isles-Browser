using IslesBrowser.Infrastructure.Networking;
using Xunit;

namespace IslesBrowser.Tests.Networking;

/// <summary>
/// 验证 <see cref="EgressIpLookupService.ParsePayload"/> 对常见出口 IP 地理 JSON 报文的解析与异常回退。
/// </summary>
public sealed class EgressIpLookupTests
{
    /// <summary>
    /// 验证标准 <c>ipwho.is</c> 响应报文可正确提取 IPv4、国家码、IANA 时区与经纬度。
    /// </summary>
    [Fact]
    public void ParsePayload_ParsesIpWhoIsResponse()
    {
        const string json = """
            {
              "ip": "203.0.113.25",
              "success": true,
              "country_code": "JP",
              "latitude": 35.6894875,
              "longitude": 139.6917064,
              "timezone": { "id": "Asia/Tokyo" }
            }
            """;

        var info = EgressIpLookupService.ParsePayload(json);

        Assert.NotNull(info);
        Assert.Equal("203.0.113.25", info.PublicIp);
        Assert.Equal("JP", info.CountryCode);
        Assert.Equal("Asia/Tokyo", info.Timezone);
        Assert.Equal(35.6894875, info.Latitude);
        Assert.Equal(139.6917064, info.Longitude);
    }

    /// <summary>
    /// 验证 <c>success: false</c> 或 IPv6 地址均安全返回 <see langword="null"/>（内核要求点分 IPv4）。
    /// </summary>
    [Fact]
    public void ParsePayload_RejectsFailureOrIpv6()
    {
        Assert.Null(EgressIpLookupService.ParsePayload("""{"success":false,"ip":"203.0.113.1"}"""));
        Assert.Null(EgressIpLookupService.ParsePayload("""{"ip":"2001:db8::1","country_code":"US"}"""));
        Assert.Null(EgressIpLookupService.ParsePayload("not-json"));
    }
}
