namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 多浏览器窗口自动排布模式。
/// </summary>
public enum WindowLayoutMode
{
    /// <summary>自动按窗口数量计算最优行列数进行无重叠网格平铺。</summary>
    Grid = 0,

    /// <summary>水平等宽并排排列全部受管窗口。</summary>
    Horizontal = 1,

    /// <summary>垂直等高堆叠排列全部受管窗口。</summary>
    Vertical = 2,

    /// <summary>按固定偏移阶梯层叠排列全部受管窗口。</summary>
    Cascade = 3,
}
