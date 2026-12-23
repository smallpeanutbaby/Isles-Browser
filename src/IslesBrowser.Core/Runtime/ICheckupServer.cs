namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 本地离线指纹自检页服务契约。通过 <c>http://127.0.0.1</c> 回环端口提供安全上下文（Secure Context）检测页面，
/// 支持零外网请求的 Main Frame / Worker / Iframe 一致性、WebGPU、Canvas、ClientRects 与 WebRTC 泄露自检。
/// </summary>
public interface ICheckupServer : IDisposable
{
    /// <summary>
    /// 获取当前回环 HTTP 服务器监听端口；尚未启动时为 <see langword="null"/>。
    /// </summary>
    int? ListeningPort { get; }

    /// <summary>
    /// 按需启动本地回环自检服务器，并返回指向离线指纹自检页的完整回环 URL。
    /// </summary>
    /// <param name="locale">
    /// 自检页初始语言代码（如 <c>zh-CN</c> 或 <c>en-US</c>）。
    /// </param>
    /// <param name="profileName">
    /// 可选浏览器环境名称（用于页面标题区展示，仅作本地显示）。
    /// </param>
    /// <param name="preferDarkTheme">
    /// 是否默认以深色外观呈现自检页。
    /// </param>
    /// <returns>
    /// 可直接传递给隔离浏览器内核的回环自检 URL（<c>http://127.0.0.1:&lt;port&gt;/checkup?...</c>）。
    /// </returns>
    string GetCheckupUrl(string locale, string? profileName = null, bool preferDarkTheme = false);
}
