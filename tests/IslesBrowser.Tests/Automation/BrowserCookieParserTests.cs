using IslesBrowser.Core.Automation;
using Xunit;

namespace IslesBrowser.Tests.Automation;

/// <summary>
/// 验证 <see cref="BrowserCookieParser"/> 对 JSON 数组、Playwright <c>storageState</c>、Cookie-Editor 字段与 Netscape <c>cookies.txt</c>
/// 的多格式解析、策略归一化、脱敏错误处理与导出封套往返一致性。
/// </summary>
public sealed class BrowserCookieParserTests
{
    /// <summary>
    /// 验证支持 Cookie-Editor JSON 数组（含 <c>expirationDate</c> 与 <c>no_restriction</c>）并自动强制 <c>SameSite=None</c> 伴随 <c>Secure=true</c>。
    /// </summary>
    [Fact]
    public void Parse_JsonArrayWithCookieEditorFields_NormalizesCorrectly()
    {
        const string json = """
            [
              {
                "name": "sid",
                "value": "secret-session-value",
                "domain": ".example.com",
                "path": "/app",
                "expirationDate": 1893456000.5,
                "httpOnly": true,
                "secure": false,
                "sameSite": "no_restriction"
              },
              {
                "name": "prefs",
                "value": "dark",
                "url": "https://shop.example.org/",
                "sameSite": "lax"
              }
            ]
            """;

        var result = BrowserCookieParser.Parse(json);

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Cookies.Count);

        var first = result.Cookies[0];
        Assert.Equal("sid", first.Name);
        Assert.Equal(".example.com", first.Domain);
        Assert.Equal("/app", first.Path);
        Assert.Equal(1893456000.5, first.Expires);
        Assert.False(first.Session);
        Assert.True(first.HttpOnly);
        Assert.True(first.Secure);
        Assert.Equal("None", first.SameSite);

        var second = result.Cookies[1];
        Assert.Equal("https://shop.example.org/", second.Url);
        Assert.Equal("Lax", second.SameSite);
        Assert.True(second.Session);
        Assert.Null(second.Expires);
    }

    /// <summary>
    /// 验证支持 Playwright <c>storageState</c> 与导出封套往返（含 <c>cookies</c> 属性的包装 JSON 对象）。
    /// </summary>
    [Fact]
    public void SerializeEnvelope_AndParseRoundTrip_PreservesCookies()
    {
        var envelope = new CookieExportEnvelope
        {
            ProfileId = Guid.NewGuid(),
            Cookies =
            [
                new BrowserCookie
                {
                    Name = "token",
                    Value = "abc123",
                    Domain = "example.com",
                    Path = "/",
                    Expires = 1900000000,
                    HttpOnly = true,
                    Secure = true,
                    SameSite = "Strict",
                    Session = false,
                },
            ],
        };

        var json = BrowserCookieParser.SerializeEnvelope(envelope);
        var parsed = BrowserCookieParser.Parse(json);

        Assert.Empty(parsed.Errors);
        var item = Assert.Single(parsed.Cookies);
        Assert.Equal("token", item.Name);
        Assert.Equal("abc123", item.Value);
        Assert.Equal("Strict", item.SameSite);
        Assert.Equal(1900000000, item.Expires);
    }

    /// <summary>
    /// 验证支持 Netscape <c>cookies.txt</c>（含 <c>#HttpOnly_</c> 前缀、注释行及非法行跳过），且脱敏错误不泄露 Cookie 原始值。
    /// </summary>
    [Fact]
    public void Parse_NetscapeText_SupportsHttpOnlyPrefixAndRedactsErrors()
    {
        const string netscape = """
            # Netscape HTTP Cookie File
            #HttpOnly_.example.com	TRUE	/	TRUE	1893456000	auth	TOP_SECRET_VALUE_1
            example.org	FALSE	/store	FALSE	0	cart	item42
            malformed-row-with-secret	TOP_SECRET_LEAK_GUARD
            """;

        var result = BrowserCookieParser.Parse(netscape);

        Assert.Equal(2, result.Cookies.Count);
        Assert.True(result.Cookies[0].HttpOnly);
        Assert.True(result.Cookies[0].Secure);
        Assert.Equal(".example.com", result.Cookies[0].Domain);
        Assert.Equal("auth", result.Cookies[0].Name);
        Assert.False(result.Cookies[0].Session);

        Assert.False(result.Cookies[1].HttpOnly);
        Assert.True(result.Cookies[1].Session);
        Assert.Null(result.Cookies[1].Expires);

        var err = Assert.Single(result.Errors);
        Assert.Equal(4, err.Index);
        Assert.DoesNotContain("TOP_SECRET_LEAK_GUARD", err.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证非法 URL 协议与缺失域名/名称条目会被安全拒绝且错误消息不回显 Cookie 值。
    /// </summary>
    [Fact]
    public void Parse_InvalidEntries_AreRejectedWithoutLeakingValues()
    {
        const string badJson = """
            [
              { "name": "", "value": "DO_NOT_LEAK_1", "domain": "example.com" },
              { "name": "k", "value": "DO_NOT_LEAK_2", "url": "javascript:alert(1)" },
              { "name": "k2", "value": "DO_NOT_LEAK_3" }
            ]
            """;

        var result = BrowserCookieParser.Parse(badJson);

        Assert.Empty(result.Cookies);
        Assert.Equal(3, result.Errors.Count);
        foreach (var err in result.Errors)
        {
            Assert.DoesNotContain("DO_NOT_LEAK", err.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// 验证 Netscape <c>cookies.txt</c> 末行第七列（值字段）为空且无末尾换行符时不会被裁剪导致误报列数不足。
    /// </summary>
    [Fact]
    public void Parse_NetscapeLastLineWithEmptyValue_PreservesSeventhColumn()
    {
        const string netscape = "example.com\tFALSE\t/\tFALSE\t0\tempty_val\t";

        var result = BrowserCookieParser.Parse(netscape);

        Assert.Empty(result.Errors);
        var cookie = Assert.Single(result.Cookies);
        Assert.Equal("example.com", cookie.Domain);
        Assert.Equal("empty_val", cookie.Name);
        Assert.Equal(string.Empty, cookie.Value);
        Assert.True(cookie.Session);
    }
}
