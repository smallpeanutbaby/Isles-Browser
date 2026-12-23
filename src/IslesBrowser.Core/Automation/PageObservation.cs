using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Automation;

/// <summary>
/// 表示通过 CDP 对隔离环境活动页面执行结构化观测后返回的快照（供 CLI、MCP 与 JS 自动化脚本使用）。
/// </summary>
public sealed record PageObservation
{
    /// <summary>
    /// 被观测的 CDP 目标标识。
    /// </summary>
    [JsonPropertyName("targetId")]
    public string TargetId { get; init; } = string.Empty;

    /// <summary>
    /// 当前页面地址。
    /// </summary>
    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;

    /// <summary>
    /// 当前页面标题。
    /// </summary>
    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    /// <summary>
    /// 文档加载状态（<c>loading</c> / <c>interactive</c> / <c>complete</c>）。
    /// </summary>
    [JsonPropertyName("readyState")]
    public string ReadyState { get; init; } = string.Empty;

    /// <summary>
    /// 视口宽度（CSS 像素）。
    /// </summary>
    [JsonPropertyName("viewportWidth")]
    public int ViewportWidth { get; init; }

    /// <summary>
    /// 视口高度（CSS 像素）。
    /// </summary>
    [JsonPropertyName("viewportHeight")]
    public int ViewportHeight { get; init; }

    /// <summary>
    /// 截断后的页面可见正文摘要。
    /// </summary>
    [JsonPropertyName("textSnippet")]
    public string TextSnippet { get; init; } = string.Empty;

    /// <summary>
    /// 提取的页面可交互元素列表（按钮、链接、输入框等）。
    /// </summary>
    [JsonPropertyName("elements")]
    public IReadOnlyList<PageInteractiveElement> Elements { get; init; } = [];

    /// <summary>
    /// 可选 Base64 编码的 PNG 页面截图。
    /// </summary>
    [JsonPropertyName("screenshotBase64")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScreenshotBase64 { get; init; }
}
