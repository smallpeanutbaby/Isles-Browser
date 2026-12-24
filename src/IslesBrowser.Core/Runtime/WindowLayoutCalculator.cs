namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 纯数学、跨平台可单测的多窗口布局矩形计算器：根据窗口数量、显示器工作区（已排除任务栏）与排布模式，
/// 计算无越界、按整像素对齐的每个受管浏览器窗口目标几何区域。
/// </summary>
public static class WindowLayoutCalculator
{
    /// <summary>
    /// 为 <paramref name="windowCount"/> 个窗口计算在 <paramref name="workArea"/> 内的排布目标矩形集合。
    /// </summary>
    /// <param name="windowCount">待排布窗口总数。</param>
    /// <param name="workArea">显示器可用工作区矩形。</param>
    /// <param name="mode">排布模式。</param>
    /// <param name="preferredColumns">可选指定网格列数（仅在 <see cref="WindowLayoutMode.Grid"/> 下生效，合法范围 <c>1..8</c>）。</param>
    /// <returns>按顺序对应的目标窗口矩形列表。</returns>
    public static IReadOnlyList<WindowRect> ComputeRects(
        int windowCount,
        WindowRect workArea,
        WindowLayoutMode mode = WindowLayoutMode.Grid,
        int? preferredColumns = null)
    {
        ArgumentNullException.ThrowIfNull(workArea);
        if (windowCount <= 0)
        {
            return [];
        }

        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            throw new ArgumentException("Work area dimensions must be positive.", nameof(workArea));
        }

        if (preferredColumns.HasValue && (preferredColumns.Value < 1 || preferredColumns.Value > 8))
        {
            throw new ArgumentOutOfRangeException(nameof(preferredColumns), preferredColumns.Value, "Columns must be between 1 and 8.");
        }

        return mode switch
        {
            WindowLayoutMode.Horizontal => ComputeGrid(windowCount, workArea, cols: windowCount, rows: 1),
            WindowLayoutMode.Vertical => ComputeGrid(windowCount, workArea, cols: 1, rows: windowCount),
            WindowLayoutMode.Cascade => ComputeCascade(windowCount, workArea),
            _ => ComputeAutoGrid(windowCount, workArea, preferredColumns),
        };
    }

    /// <summary>自动计算最接近 16:9 视觉比例的网格行列数。</summary>
    /// <param name="count">窗口数。</param>
    /// <param name="area">工作区。</param>
    /// <param name="preferredColumns">可选指定列数。</param>
    /// <returns>网格矩形列表。</returns>
    private static List<WindowRect> ComputeAutoGrid(int count, WindowRect area, int? preferredColumns)
    {
        var cols = preferredColumns ?? (int)Math.Ceiling(Math.Sqrt(count));
        cols = Math.Clamp(cols, 1, count);
        var rows = (int)Math.Ceiling(count / (double)cols);
        return ComputeGrid(count, area, cols, rows);
    }

    /// <summary>按给定行列数严格按整数比例分割工作区，确保每个窗口均位于工作区内且无重叠、无缝隙。</summary>
    /// <param name="count">窗口数。</param>
    /// <param name="area">工作区。</param>
    /// <param name="cols">列数。</param>
    /// <param name="rows">行数。</param>
    /// <returns>目标矩形列表。</returns>
    private static List<WindowRect> ComputeGrid(int count, WindowRect area, int cols, int rows)
    {
        if (cols > area.Width || rows > area.Height)
        {
            throw new ArgumentOutOfRangeException(
                nameof(count),
                count,
                $"Cannot tile {count} windows ({cols}x{rows}) inside a {area.Width}x{area.Height} work area without collapsing below 1px.");
        }

        var result = new List<WindowRect>(count);

        for (var i = 0; i < count; i++)
        {
            var r = i / cols;
            var c = i % cols;
            var isLastRow = r == rows - 1;
            var itemsInThisRow = isLastRow ? count - (r * cols) : cols;

            var x0 = area.X + (int)((long)c * area.Width / itemsInThisRow);
            var x1 = area.X + (int)((long)(c + 1) * area.Width / itemsInThisRow);
            var y0 = area.Y + (int)((long)r * area.Height / rows);
            var y1 = area.Y + (int)((long)(r + 1) * area.Height / rows);

            result.Add(new WindowRect(x0, y0, x1 - x0, y1 - y0));
        }

        return result;
    }

    /// <summary>阶梯层叠排布全部窗口，确保标题栏可点击且每个窗口保持舒适尺寸。</summary>
    /// <param name="count">窗口数。</param>
    /// <param name="area">工作区。</param>
    /// <returns>层叠矩形列表。</returns>
    private static List<WindowRect> ComputeCascade(int count, WindowRect area)
    {
        const int stepX = 36;
        const int stepY = 36;
        var winW = Math.Max(640, (int)(area.Width * 0.72));
        var winH = Math.Max(480, (int)(area.Height * 0.78));
        winW = Math.Min(winW, area.Width);
        winH = Math.Min(winH, area.Height);

        var maxStepsX = Math.Max(1, (area.Width - winW) / stepX + 1);
        var maxStepsY = Math.Max(1, (area.Height - winH) / stepY + 1);
        var wrapSteps = Math.Max(1, Math.Min(maxStepsX, maxStepsY));

        var result = new List<WindowRect>(count);
        for (var i = 0; i < count; i++)
        {
            var slot = i % wrapSteps;
            var x = area.X + (slot * stepX);
            var y = area.Y + (slot * stepY);
            result.Add(new WindowRect(x, y, winW, winH));
        }

        return result;
    }
}
