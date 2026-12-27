using IslesBrowser.Core.Proxies;
using Xunit;

namespace IslesBrowser.Tests.Proxies;

/// <summary>
/// <see cref="ProxyParser"/> 与 <see cref="ProxyDraft"/> 校验规则的单元测试。
/// </summary>
public sealed class ProxyParserTests
{
    /// <summary>
    /// 验证带百分号编码凭据的 SOCKS5 URI 能正确解析。
    /// </summary>
    [Fact]
    public void TryParse_ParsesSocks5UriWithCredentials()
    {
        var ok = ProxyParser.TryParse("socks5://alice:s%40cret@203.0.113.10:1080", out var draft, out var error);

        Assert.True(ok, error);
        Assert.NotNull(draft);
        Assert.Equal(ProxyProtocol.Socks5, draft.Protocol);
        Assert.Equal("203.0.113.10", draft.Host);
        Assert.Equal(1080, draft.Port);
        Assert.Equal("alice", draft.Username);
        Assert.Equal("s@cret", draft.Password);
    }

    /// <summary>
    /// 验证显式写明默认端口（如 <c>http://1.2.3.4:80</c>）的 URI 能正常通过。
    /// </summary>
    [Fact]
    public void TryParse_AcceptsExplicitDefaultPort()
    {
        var ok = ProxyParser.TryParse("http://203.0.113.10:80", out var draft, out var error);

        Assert.True(ok, error);
        Assert.NotNull(draft);
        Assert.Equal(ProxyProtocol.Http, draft.Protocol);
        Assert.Equal(80, draft.Port);
    }

    /// <summary>
    /// 验证常见的 <c>host:port:user:pass</c> 四段冒号格式默认解析为 SOCKS5。
    /// </summary>
    [Fact]
    public void TryParse_ParsesColonDelimitedCredentials()
    {
        var ok = ProxyParser.TryParse("proxy.example.com:8080:bob:pw123", out var draft, out var error);

        Assert.True(ok, error);
        Assert.NotNull(draft);
        Assert.Equal(ProxyProtocol.Socks5, draft.Protocol);
        Assert.Equal("proxy.example.com", draft.Host);
        Assert.Equal(8080, draft.Port);
        Assert.Equal("bob", draft.Username);
        Assert.Equal("pw123", draft.Password);
    }

    /// <summary>
    /// 验证带方括号的 IPv6 地址格式（含凭据后缀）能被剥离方括号并解析出端口。
    /// </summary>
    [Fact]
    public void TryParse_ParsesBracketedIpv6()
    {
        var ok = ProxyParser.TryParse("[2001:db8::1]:1080:user1:pass1", out var draft, out var error);

        Assert.True(ok, error);
        Assert.NotNull(draft);
        Assert.Equal("2001:db8::1", draft.Host);
        Assert.Equal(1080, draft.Port);
        Assert.Equal("user1", draft.Username);
        Assert.Equal("pass1", draft.Password);
    }

    /// <summary>
    /// 验证带协议前缀的四段冒号格式（如 <c>socks5://host:port:user:pass</c>、<c>http://host:port:user:pass</c>、
    /// <c>https://host:port:user:pass</c> 与 <c>socks5h://host:port:user:pass</c>）及含 <c>@</c> 密码均能正确解析。
    /// </summary>
    /// <param name="input">待测合法代理字符串。</param>
    /// <param name="expectedProtocol">期望映射的代理协议。</param>
    /// <param name="expectedHost">期望解析出的主机。</param>
    /// <param name="expectedPort">期望解析出的端口。</param>
    /// <param name="expectedUser">期望解析出的用户名。</param>
    /// <param name="expectedPass">期望解析出的密码。</param>
    [Theory]
    [InlineData("socks5://198.51.100.10:45001:demoUser:demoPass", ProxyProtocol.Socks5, "198.51.100.10", 45001, "demoUser", "demoPass")]
    [InlineData("socks5h://198.51.100.10:45001:demoUser:demoPass", ProxyProtocol.Socks5, "198.51.100.10", 45001, "demoUser", "demoPass")]
    [InlineData("SOCKS5://proxy.example.com:1080:demoUser:P@ss123", ProxyProtocol.Socks5, "proxy.example.com", 1080, "demoUser", "P@ss123")]
    [InlineData("proxy.example.com:1080:demoUser:P@ss123", ProxyProtocol.Socks5, "proxy.example.com", 1080, "demoUser", "P@ss123")]
    [InlineData("[2001:db8::3]:1080:demoUser:P@ss123", ProxyProtocol.Socks5, "2001:db8::3", 1080, "demoUser", "P@ss123")]
    [InlineData("demoUser:P@ss:1@proxy.example.com:1080", ProxyProtocol.Socks5, "proxy.example.com", 1080, "demoUser", "P@ss:1")]
    [InlineData("http://203.0.113.20:8080:alice:secret99", ProxyProtocol.Http, "203.0.113.20", 8080, "alice", "secret99")]
    [InlineData("https://proxy.example.com:8443:bob:pw%25raw", ProxyProtocol.Https, "proxy.example.com", 8443, "bob", "pw%25raw")]
    [InlineData("socks5://[2001:db8::1]:1080:ipv6User:ipv6Pass", ProxyProtocol.Socks5, "2001:db8::1", 1080, "ipv6User", "ipv6Pass")]
    [InlineData("http://[2001:db8::2]:8080:ipv6User:p@ssword", ProxyProtocol.Http, "2001:db8::2", 8080, "ipv6User", "p@ssword")]
    public void TryParse_ParsesSchemePrefixedColonDelimitedCredentials(
        string input,
        ProxyProtocol expectedProtocol,
        string expectedHost,
        int expectedPort,
        string expectedUser,
        string expectedPass)
    {
        var ok = ProxyParser.TryParse(input, out var draft, out var error);

        Assert.True(ok, error);
        Assert.NotNull(draft);
        Assert.Equal(expectedProtocol, draft.Protocol);
        Assert.Equal(expectedHost, draft.Host);
        Assert.Equal(expectedPort, draft.Port);
        Assert.Equal(expectedUser, draft.Username);
        Assert.Equal(expectedPass, draft.Password);
    }

    /// <summary>
    /// 验证空串、不支持协议、缺少显式端口（含自定义协议 socks5）、非法方括号主机、重复凭据与多余路径均被拒绝。
    /// </summary>
    /// <param name="input">
    /// 待测非法代理字符串。
    /// </param>
    [Theory]
    [InlineData("")]
    [InlineData("ftp://1.2.3.4:21")]
    [InlineData("ftp://198.51.100.10:21:demoUser:demoPass")]
    [InlineData("http://1.2.3.4")]
    [InlineData("socks5://1.2.3.4")]
    [InlineData("socks5://alice:pw@1.2.3.4")]
    [InlineData("socks5://@198.51.100.10:1080")]
    [InlineData("http://@198.51.100.10:8080")]
    [InlineData("@198.51.100.10:1080")]
    [InlineData("socks5://:demo@198.51.100.10:1080")]
    [InlineData("socks5://:@198.51.100.10:1080")]
    [InlineData("http://demo:fake%0Avalue@198.51.100.10:80")]
    [InlineData("socks5://demo%0D:pass@198.51.100.10:1080")]
    [InlineData("198.51.100.10:1080::demoPass")]
    [InlineData("socks5://user4:MissingAtSecret66:1080")]
    [InlineData("socks5://198.51.100.10:99999:demoUser:demoPass")]
    [InlineData("socks5://198.51.100.10:1080::demoPass")]
    [InlineData("socks5://198.51.100.10:1080:demoUser:pass:extra")]
    [InlineData("socks5://u1:p1@198.51.100.10:1080:u2:p2")]
    [InlineData("socks5://u1@198.51.100.10:1080:u2:p2")]
    [InlineData("socks5://198.51.100.10:1080:demoUser:demoPass/path")]
    [InlineData("socks5://198.51.100.10:1080:demoUser:demoPass?x=1")]
    [InlineData("socks5://198.51.100.10:1080:demoUser:demo\nPass")]
    [InlineData("socks5://[example.com]:1080:demoUser:demoPass")]
    [InlineData("socks5://[198.51.100.10]:1080:demoUser:demoPass")]
    [InlineData("http://1.2.3.4:8080/path")]
    [InlineData("http://1.2.3.4:8080/a:b:c")]
    [InlineData("http://1.2.3.4:8080/..")]
    [InlineData("http://1.2.3.4:8080/.")]
    [InlineData("http://1.2.3.4:8080/?")]
    [InlineData("http://1.2.3.4:8080/#")]
    [InlineData("http://1.2.3.4:8080?x=1")]
    [InlineData("[example.com]:1080")]
    [InlineData("[1.2.3.4]:1080")]
    [InlineData("u1:p1@[2001:db8::1]:1080:u2:p2")]
    [InlineData("u1:p1@1.2.3.4:1080:u2:p2")]
    [InlineData("1.2.3.4:99999")]
    [InlineData("not a proxy")]
    [InlineData("user@198.51.100.10")]
    [InlineData("user:pass@198.51.100.10")]
    [InlineData("u@198.51.100.10:1080:demoUser:p@ss")]
    public void TryParse_RejectsInvalidInputs(string input)
    {
        var ok = ProxyParser.TryParse(input, out var draft, out var error);

        Assert.False(ok);
        Assert.Null(draft);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    /// <summary>
    /// 验证 <see cref="ProxyDraft.NormalizeAndValidate"/> 拒绝未定义的 <see cref="ProxyProtocol"/> 枚举值。
    /// </summary>
    [Fact]
    public void ProxyDraft_RejectsUndefinedProtocolEnum()
    {
        var invalid = new ProxyDraft("bad", (ProxyProtocol)42, "198.51.100.1", 1080);

        Assert.Throws<ArgumentOutOfRangeException>(() => invalid.NormalizeAndValidate());
    }

    /// <summary>
    /// 验证直接构造 <see cref="ProxyDraft"/> 时同样拒绝非 IPv6 的方括号主机（如 <c>[example.com]</c>、<c>[127.0.0.1]</c>）。
    /// </summary>
    /// <param name="host">
    /// 非法方括号主机文本。
    /// </param>
    [Theory]
    [InlineData("[example.com]")]
    [InlineData("[127.0.0.1]")]
    [InlineData("[2001:db8::1")]
    public void ProxyDraft_RejectsNonIpv6BracketedHosts(string host)
    {
        var invalid = new ProxyDraft("bad", ProxyProtocol.Socks5, host, 1080);

        Assert.Throws<ArgumentException>(() => invalid.NormalizeAndValidate());
    }

    /// <summary>
    /// 验证直接构造 <see cref="ProxyDraft"/> 时同样拒绝“仅密码无用户名”及含控制字符的凭据或名称。
    /// </summary>
    [Fact]
    public void ProxyDraft_RejectsPasswordWithoutUsernameAndControlChars()
    {
        Assert.Throws<ArgumentException>(() =>
            new ProxyDraft("p1", ProxyProtocol.Socks5, "198.51.100.10", 1080, Username: null, Password: "secret").NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() =>
            new ProxyDraft("p1", ProxyProtocol.Socks5, "198.51.100.10", 1080, Username: "   ", Password: "secret").NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() =>
            new ProxyDraft("p1", ProxyProtocol.Socks5, "198.51.100.10", 1080, Username: "demo", Password: "bad\npass").NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() =>
            new ProxyDraft("p1", ProxyProtocol.Socks5, "198.51.100.10", 1080, Username: "de\rmo", Password: "pass").NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() =>
            new ProxyDraft("bad\nname", ProxyProtocol.Socks5, "198.51.100.10", 1080).NormalizeAndValidate());
    }
}
