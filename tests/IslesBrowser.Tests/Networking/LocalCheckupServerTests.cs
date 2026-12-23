using System.Net;
using IslesBrowser.Infrastructure.Networking;
using Xunit;

namespace IslesBrowser.Tests.Networking;

/// <summary>
/// 验证 <see cref="LocalCheckupServer"/> 本地回环离线指纹自检页的路由、响应头、安全策略与 404/405 处理。
/// </summary>
public sealed class LocalCheckupServerTests
{
    /// <summary>
    /// 验证自检主页面、Worker 探测脚本、同源 Iframe 探测页均可从 127.0.0.1 成功获取且附带严格离线 CSP 头。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
    [Fact]
    public async Task Endpoints_ServeOfflineCheckupAssetsWithStrictCsp()
    {
        var ct = TestContext.Current.CancellationToken;
        using var server = new LocalCheckupServer();
        Assert.Null(server.ListeningPort);

        var checkupUrl = server.GetCheckupUrl("zh-CN", "Store Demo 01", preferDarkTheme: true);
        Assert.NotNull(server.ListeningPort);
        Assert.StartsWith("http://127.0.0.1:", checkupUrl, StringComparison.Ordinal);
        Assert.Contains("lang=zh-CN", checkupUrl, StringComparison.Ordinal);
        Assert.Contains("theme=dark", checkupUrl, StringComparison.Ordinal);
        Assert.Contains("profile=Store%20Demo%2001", checkupUrl, StringComparison.Ordinal);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        using var htmlResp = await http.GetAsync(checkupUrl, ct);
        Assert.Equal(HttpStatusCode.OK, htmlResp.StatusCode);
        Assert.Equal("text/html", htmlResp.Content.Headers.ContentType?.MediaType);
        Assert.True(htmlResp.Headers.TryGetValues("Content-Security-Policy", out var cspValues));
        Assert.Contains("default-src 'self'", string.Join(';', cspValues), StringComparison.Ordinal);
        var html = await htmlResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("Isles Browser", html, StringComparison.Ordinal);
        Assert.Contains("/worker.js", html, StringComparison.Ordinal);
        Assert.Contains("/frame", html, StringComparison.Ordinal);

        var baseUri = $"http://127.0.0.1:{server.ListeningPort.Value}";

        using var workerResp = await http.GetAsync($"{baseUri}/worker.js", ct);
        Assert.Equal(HttpStatusCode.OK, workerResp.StatusCode);
        var workerJs = await workerResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("OffscreenCanvas", workerJs, StringComparison.Ordinal);

        using var frameResp = await http.GetAsync($"{baseUri}/frame", ct);
        Assert.Equal(HttpStatusCode.OK, frameResp.StatusCode);
        var frameHtml = await frameResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("isles-frame-probe", frameHtml, StringComparison.Ordinal);

        using var notFoundResp = await http.GetAsync($"{baseUri}/does-not-exist", ct);
        Assert.Equal(HttpStatusCode.NotFound, notFoundResp.StatusCode);

        using var postReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUri}/checkup");
        using var methodResp = await http.SendAsync(postReq, ct);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, methodResp.StatusCode);
    }
}
