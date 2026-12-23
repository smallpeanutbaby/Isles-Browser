namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 表示已就绪的本地回环 Chromium DevTools Protocol（CDP）调试端点信息。
/// </summary>
/// <param name="Port">
/// 监听在 <c>127.0.0.1</c> 上的实际 CDP 端口号。
/// </param>
/// <param name="HttpUrl">
/// 本地回环 HTTP 发现地址（如 <c>http://127.0.0.1:9222</c>）。
/// </param>
/// <param name="WebSocketUrl">
/// 浏览器级 CDP WebSocket 地址（如 <c>ws://127.0.0.1:9222/devtools/browser/...</c>）。
/// </param>
public sealed record CdpEndpointInfo(
    int Port,
    string HttpUrl,
    string WebSocketUrl);
