using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Automation;

/// <summary>
/// 表示本地 CDP <c>/json/list</c> 返回的单个可调试目标（页面标签、Worker 或扩展页）。
/// </summary>
public sealed record CdpTargetInfo
{
    /// <summary>
    /// CDP 目标唯一标识。
    /// </summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    /// <summary>
    /// 目标类型（如 <c>page</c>、<c>background_page</c>、<c>service_worker</c>）。
    /// </summary>
    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    /// <summary>
    /// 当前页面标题。
    /// </summary>
    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    /// <summary>
    /// 当前页面 URL。
    /// </summary>
    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;

    /// <summary>
    /// 指向该目标的本地回环 CDP WebSocket 调试地址。
    /// </summary>
    [JsonPropertyName("webSocketDebuggerUrl")]
    public string? WebSocketDebuggerUrl { get; init; }
}
