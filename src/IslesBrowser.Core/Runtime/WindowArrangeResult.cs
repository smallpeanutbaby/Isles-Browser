namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 一键窗口平铺/网格排布的执行结果摘要。
/// </summary>
/// <param name="ArrangedCount">实际找到顶层窗口并完成排布的浏览器窗口数。</param>
/// <param name="SkippedCount">未找到可见顶层窗口（如无头模式或正在启动中）而跳过的会话数。</param>
/// <param name="Mode">实际应用的排布模式。</param>
/// <param name="WorkAreaWidth">目标显示器工作区宽度（像素）。</param>
/// <param name="WorkAreaHeight">目标显示器工作区高度（像素）。</param>
public sealed record WindowArrangeResult(
    int ArrangedCount,
    int SkippedCount,
    WindowLayoutMode Mode,
    int WorkAreaWidth,
    int WorkAreaHeight);
