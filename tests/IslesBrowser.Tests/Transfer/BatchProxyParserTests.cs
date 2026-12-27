using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Transfer;
using Xunit;

namespace IslesBrowser.Tests.Transfer;

/// <summary>
/// 验证 <see cref="BatchProxyParser"/> 的多行解析、注释/空行跳过以及错误行凭据脱敏行为。
/// </summary>
public sealed class BatchProxyParserTests
{
    /// <summary>
    /// 验证混合有效格式、空行与注释行均可正确解析，且跳过数量统计准确。
    /// </summary>
    [Fact]
    public void ParseLines_ParsesMixedFormatsAndSkipsCommentsAndBlanks()
    {
        const string input = """
            # US residential proxies
            socks5://alice:secret1@198.51.100.10:1080

            http://203.0.113.5:8080
            192.0.2.15:3128:bob:secret2
            [::1]:9050
            socks5://198.51.100.20:45001:demoUser:demoPass
            """;

        var result = BatchProxyParser.ParseLines(input);

        Assert.Equal(5, result.ValidDrafts.Count);
        Assert.Empty(result.Errors);
        Assert.Equal(2, result.SkippedLines);
        Assert.Equal(ProxyProtocol.Socks5, result.ValidDrafts[0].Protocol);
        Assert.Equal("alice", result.ValidDrafts[0].Username);
        Assert.Equal("secret1", result.ValidDrafts[0].Password);
        Assert.Equal(ProxyProtocol.Http, result.ValidDrafts[1].Protocol);
        Assert.Equal("bob", result.ValidDrafts[2].Username);
        Assert.Equal("::1", result.ValidDrafts[3].Host);
        Assert.Equal(ProxyProtocol.Socks5, result.ValidDrafts[4].Protocol);
        Assert.Equal("198.51.100.20", result.ValidDrafts[4].Host);
        Assert.Equal(45001, result.ValidDrafts[4].Port);
        Assert.Equal("demoUser", result.ValidDrafts[4].Username);
        Assert.Equal("demoPass", result.ValidDrafts[4].Password);
    }

    /// <summary>
    /// 验证存在错误行时不阻断其余有效行解析，并且复杂冒号、漏写 <c>@</c>、密码含 <c>@</c> 或异常 IPv6 错行均不会回显明文密码。
    /// </summary>
    [Fact]
    public void ParseLines_CollectsErrorsWithRedactedCredentials()
    {
        const string input = """
            http://198.51.100.1:8080
            socks5://user:TopSecretPass99@bad host:99999
            198.51.100.2:notaport:user2:SuperSecret88
            198.51.100.3:1080:user3:Pass:WithColonSecret77
            socks5://user4:MissingAtSecret66:1080
            [2001:db8::1]:notport:user5:Ipv6Secret55
            socks5://alice:SingleColonSecret44
            bob:BareSingleColonSecret33
            socks5://198.51.100.4:99999:user6:AtPart@TailSecret22
            socks5://alice:OnlyPass@NoHostSecret11
            198.51.100.10:99999:demo:FakeMarker://part@tail
            198.51.100.10:99999:demo:FakeMarker://part
            http://198.51.100.10:8080/nested://FakeMarker
            socks5://demo:fake@tail:0
            socks5://demo:fake@[not-ipv6]:1080
            WrappedSecret00
            """;

        var result = BatchProxyParser.ParseLines(input);

        Assert.Single(result.ValidDrafts);
        Assert.Equal(15, result.Errors.Count);
        Assert.All(result.Errors, e =>
        {
            Assert.DoesNotContain("TopSecretPass99", e.RawLine, StringComparison.Ordinal);
            Assert.DoesNotContain("SuperSecret88", e.RawLine, StringComparison.Ordinal);
            Assert.DoesNotContain("WithColonSecret77", e.RawLine, StringComparison.Ordinal);
            Assert.DoesNotContain("MissingAtSecret66", e.RawLine, StringComparison.Ordinal);
            Assert.DoesNotContain("Ipv6Secret55", e.RawLine, StringComparison.Ordinal);
            Assert.DoesNotContain("SingleColonSecret44", e.RawLine, StringComparison.Ordinal);
            Assert.DoesNotContain("BareSingleColonSecret33", e.RawLine, StringComparison.Ordinal);
            Assert.DoesNotContain("TailSecret22", e.RawLine, StringComparison.Ordinal);
            Assert.DoesNotContain("AtPart", e.RawLine, StringComparison.Ordinal);
            Assert.DoesNotContain("NoHostSecret11", e.RawLine, StringComparison.Ordinal);
            Assert.DoesNotContain("FakeMarker", e.RawLine, StringComparison.Ordinal);
            Assert.DoesNotContain("part", e.RawLine, StringComparison.Ordinal);
            Assert.DoesNotContain("tail", e.RawLine, StringComparison.Ordinal);
            Assert.DoesNotContain("not-ipv6", e.RawLine, StringComparison.Ordinal);
        });
        Assert.Equal("[redacted malformed proxy]", result.Errors[9].RawLine);
        Assert.Equal("[redacted malformed proxy]", result.Errors[10].RawLine);
        Assert.Equal("[redacted malformed proxy]", result.Errors[11].RawLine);
        Assert.Equal("[redacted malformed proxy]", result.Errors[12].RawLine);
        Assert.Equal("[redacted malformed proxy]", result.Errors[13].RawLine);
        Assert.Equal("[redacted malformed proxy]", result.Errors[14].RawLine);
    }
}
