using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Automation;

/// <summary>
/// 多窗口受控 CDP 同步器支持的广播动作类型。
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<WindowSyncActionKind>))]
public enum WindowSyncActionKind
{
    /// <summary>同步导航至指定绝对 URL。</summary>
    Navigate = 0,

    /// <summary>按 CSS 选择器同步点击元素。</summary>
    ClickSelector = 1,

    /// <summary>按归一化视口比例 <c>(ratioX, ratioY)</c> 同步点击，自动适配不同窗口尺寸。</summary>
    ClickRatio = 2,

    /// <summary>同步向目标选择器或焦点元素输入文本。</summary>
    Type = 3,

    /// <summary>同步派发滚轮滚动事件。</summary>
    Scroll = 4,

    /// <summary>在主控与全部从属窗口同步执行 JavaScript 表达式。</summary>
    Evaluate = 5,
}
