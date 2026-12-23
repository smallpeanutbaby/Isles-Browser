namespace IslesBrowser.Core.Settings;

/// <summary>
/// 保存在本机 <c>settings.json</c> 中的客户端应用配置。
/// </summary>
public sealed record AppSettings
{
    /// <summary>
    /// 默认的出口 IP 查询服务地址。
    /// </summary>
    public const string DefaultIpLookupUrl = "https://ipwho.is/";

    /// <summary>
    /// 默认界面语言偏好（<c>auto</c> 表示自动跟随操作系统显示语言）。
    /// </summary>
    public const string DefaultLanguage = "auto";

    /// <summary>
    /// 自定义浏览器内核目录或 <c>chrome.exe</c> 路径；为空时按默认规则自动探测。
    /// </summary>
    public string? KernelPath { get; init; }

    /// <summary>
    /// 可选自定义本机数据目录。
    /// </summary>
    public string? DataDirectory { get; init; }

    /// <summary>
    /// 代理出口 IP 地理与运营商查询接口地址。
    /// </summary>
    public string IpLookupUrl { get; init; } = DefaultIpLookupUrl;

    /// <summary>
    /// 界面显示语言偏好（如 <c>auto</c>、<c>zh-CN</c>、<c>zh-TW</c>、<c>en-US</c>、<c>ja-JP</c>）。
    /// </summary>
    public string Language { get; init; } = DefaultLanguage;

    /// <summary>
    /// 是否默认启用深色主题。
    /// </summary>
    public bool PreferDarkTheme { get; init; }

    /// <summary>
    /// 可选本机已安装官方 Chrome 的 Widevine CDM 路径（仅本机读取，永不随项目分发）。
    /// </summary>
    public string? LocalChromeWidevinePath { get; init; }
}
