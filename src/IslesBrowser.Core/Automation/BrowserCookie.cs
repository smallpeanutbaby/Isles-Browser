using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Automation;

/// <summary>
/// 表示一条用于 CDP 导出与跨工具导入的标准浏览器 Cookie 记录（兼容 CDP、Playwright <c>storageState</c> 与常见 Cookie JSON 导出格式）。
/// </summary>
public sealed record BrowserCookie
{
    /// <summary>
    /// Cookie 名称（必填）。
    /// </summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// Cookie 值。
    /// </summary>
    [JsonPropertyName("value")]
    public string Value { get; init; } = string.Empty;

    /// <summary>
    /// 所属域名（如 <c>.example.com</c> 或 <c>example.com</c>）；若提供 <see cref="Url"/> 可省略。
    /// </summary>
    [JsonPropertyName("domain")]
    public string? Domain { get; init; }

    /// <summary>
    /// 生效路径（默认 <c>/</c>）。
    /// </summary>
    [JsonPropertyName("path")]
    public string Path { get; init; } = "/";

    /// <summary>
    /// 可选关联 URL（导入时若未显式提供 <see cref="Domain"/> 可由 CDP 从 URL 推导）。
    /// </summary>
    [JsonPropertyName("url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Url { get; init; }

    /// <summary>
    /// 过期时间戳（Unix 秒，浮点数）；会话 Cookie 为 <see langword="null"/> 或 <c>-1</c>。
    /// </summary>
    [JsonPropertyName("expires")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Expires { get; init; }

    /// <summary>
    /// 是否标记为 <c>HttpOnly</c>。
    /// </summary>
    [JsonPropertyName("httpOnly")]
    public bool HttpOnly { get; init; }

    /// <summary>
    /// 是否标记为仅 HTTPS 传输（<c>Secure</c>）。
    /// </summary>
    [JsonPropertyName("secure")]
    public bool Secure { get; init; }

    /// <summary>
    /// 归一化后的 <c>SameSite</c> 策略（<c>Strict</c>、<c>Lax</c>、<c>None</c> 或为空）。
    /// </summary>
    [JsonPropertyName("sameSite")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SameSite { get; init; }

    /// <summary>
    /// 是否为浏览器会话级 Cookie（关闭后失效）。
    /// </summary>
    [JsonPropertyName("session")]
    public bool Session { get; init; }
}
