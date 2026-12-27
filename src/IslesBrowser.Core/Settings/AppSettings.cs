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
    /// 默认本地自动化控制 API 监听端口（<c>0</c> 表示由操作系统分配空闲回环端口）。
    /// </summary>
    public const int DefaultAutomationApiPort = 0;

    /// <summary>
    /// 自定义浏览器内核目录或 <c>chrome.exe</c> 路径；为空时按默认规则自动探测。
    /// </summary>
    public string? KernelPath { get; init; }

    /// <summary>
    /// 代理出口 IP 地理与运营商查询接口地址。
    /// </summary>
    public string IpLookupUrl { get; init; } = DefaultIpLookupUrl;

    /// <summary>
    /// 界面显示语言偏好（如 <c>auto</c>、<c>zh-CN</c>、<c>en-US</c>）。
    /// </summary>
    public string Language { get; init; } = DefaultLanguage;

    /// <summary>
    /// 是否默认启用深色主题。
    /// </summary>
    public bool PreferDarkTheme { get; init; }

    /// <summary>
    /// 启动隔离环境时是否默认开启仅绑定 <c>127.0.0.1</c> 的本地 CDP 远程调试接口（默认关闭）。
    /// </summary>
    public bool EnableRemoteDebugging { get; init; }

    /// <summary>
    /// 桌面客户端启动时是否同时开启仅绑定 <c>127.0.0.1</c> 且带 Bearer 鉴权的本地自动化控制 HTTP API（默认关闭）。
    /// </summary>
    public bool EnableAutomationApi { get; init; }

    /// <summary>
    /// 本地自动化控制 HTTP API 期望监听端口（<c>0</c> 表示自动选择随机空闲回环端口，范围为 <c>0..65535</c>）。
    /// </summary>
    public int AutomationApiPort { get; init; } = DefaultAutomationApiPort;

    /// <summary>
    /// 点击窗口关闭按钮时是否最小化隐藏到 Windows 系统托盘而非立即退出（默认关闭以保持优雅停机语义）。
    /// </summary>
    public bool MinimizeToTrayOnClose { get; init; }

    /// <summary>
    /// 新建 AI 任务时默认选用的模型标识；为空表示未指定。
    /// </summary>
    public Guid? DefaultAgentModelId { get; init; }
}
