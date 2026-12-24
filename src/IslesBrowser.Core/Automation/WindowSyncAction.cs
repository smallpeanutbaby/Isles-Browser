using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Automation;

/// <summary>
/// 描述一条经受控本地 CDP 广播至同步窗口组的操作指令。
/// </summary>
public sealed record WindowSyncAction
{
    /// <summary>同步动作类型。</summary>
    [JsonPropertyName("kind")]
    public WindowSyncActionKind Kind { get; init; }

    /// <summary>导航目标地址（用于 <see cref="WindowSyncActionKind.Navigate"/>）。</summary>
    [JsonPropertyName("url")]
    public string? Url { get; init; }

    /// <summary>CSS 选择器（用于点击、输入或元素滚动）。</summary>
    [JsonPropertyName("selector")]
    public string? Selector { get; init; }

    /// <summary>归一化视口 X 比例（<c>0.0..1.0</c>，用于 <see cref="WindowSyncActionKind.ClickRatio"/>）。</summary>
    [JsonPropertyName("ratioX")]
    public double? RatioX { get; init; }

    /// <summary>归一化视口 Y 比例（<c>0.0..1.0</c>，用于 <see cref="WindowSyncActionKind.ClickRatio"/>）。</summary>
    [JsonPropertyName("ratioY")]
    public double? RatioY { get; init; }

    /// <summary>待输入文本（用于 <see cref="WindowSyncActionKind.Type"/>）。</summary>
    [JsonPropertyName("text")]
    public string? Text { get; init; }

    /// <summary>输入前是否清空既有内容。</summary>
    [JsonPropertyName("clearFirst")]
    public bool ClearFirst { get; init; }

    /// <summary>输入结束后是否派发回车键。</summary>
    [JsonPropertyName("pressEnter")]
    public bool PressEnter { get; init; }

    /// <summary>水平滚动增量（用于 <see cref="WindowSyncActionKind.Scroll"/>）。</summary>
    [JsonPropertyName("deltaX")]
    public double DeltaX { get; init; }

    /// <summary>垂直滚动增量（用于 <see cref="WindowSyncActionKind.Scroll"/>）。</summary>
    [JsonPropertyName("deltaY")]
    public double DeltaY { get; init; }

    /// <summary>待执行的 JavaScript 表达式（用于 <see cref="WindowSyncActionKind.Evaluate"/>）。</summary>
    [JsonPropertyName("expression")]
    public string? Expression { get; init; }
}
