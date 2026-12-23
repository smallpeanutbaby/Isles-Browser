using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Automation;

/// <summary>
/// 保存在 <c>&lt;dataDir&gt;/automation-api.json</c> 中的本机自动化 API 运行时发现信息，供 CLI 与 MCP 客户端自动连接。
/// </summary>
public sealed record AutomationDiscoveryInfo
{
    /// <summary>
    /// 宿主进程操作系统 PID（用于客户端核验守护进程是否存活）。
    /// </summary>
    [JsonPropertyName("processId")]
    public int ProcessId { get; init; }

    /// <summary>
    /// 监听的回环端口（仅绑定 <c>127.0.0.1</c>）。
    /// </summary>
    [JsonPropertyName("port")]
    public int Port { get; init; }

    /// <summary>
    /// 完整本地回环 API 基础地址（如 <c>http://127.0.0.1:19422</c>）。
    /// </summary>
    [JsonPropertyName("baseUrl")]
    public string BaseUrl { get; init; } = string.Empty;

    /// <summary>
    /// 当前会话随机生成的 Bearer 鉴权令牌。
    /// </summary>
    [JsonPropertyName("token")]
    public string Token { get; init; } = string.Empty;

    /// <summary>
    /// 宿主模式（如 <c>desktop</c> 或 <c>daemon</c>）。
    /// </summary>
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = "desktop";

    /// <summary>
    /// 服务端启动 UTC 时间。
    /// </summary>
    [JsonPropertyName("startedAtUtc")]
    public DateTimeOffset StartedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}
