using IslesBrowser.Core.Runtime;
using Xunit;

namespace IslesBrowser.Tests.Runtime;

/// <summary>
/// 验证 <see cref="WindowLayoutCalculator"/> 在 Grid、Horizontal、Vertical 与 Cascade 四种模式下边界合法、
/// 无重叠平铺及列数约束的纯算法单元测试。
/// </summary>
public sealed class WindowLayoutCalculatorTests
{
    /// <summary>
    /// 验证空窗口数返回空列表，单窗口与多窗口在所有四种模式下均落在目标显示器工作区范围内。
    /// </summary>
    /// <param name="mode">排布模式。</param>
    /// <param name="count">窗口数量。</param>
    [Theory]
    [InlineData(WindowLayoutMode.Grid, 0)]
    [InlineData(WindowLayoutMode.Grid, 1)]
    [InlineData(WindowLayoutMode.Grid, 4)]
    [InlineData(WindowLayoutMode.Grid, 5)]
    [InlineData(WindowLayoutMode.Horizontal, 3)]
    [InlineData(WindowLayoutMode.Vertical, 3)]
    [InlineData(WindowLayoutMode.Cascade, 4)]
    public void Calculate_ProducesValidRectsInsideWorkArea(WindowLayoutMode mode, int count)
    {
        var workArea = new WindowRect(0, 0, 1920, 1040);
        var rects = WindowLayoutCalculator.ComputeRects(count, workArea, mode);

        Assert.Equal(count, rects.Count);
        foreach (var r in rects)
        {
            Assert.True(r.Width > 0 && r.Height > 0);
            Assert.True(r.X >= workArea.X && r.Y >= workArea.Y);
            Assert.True(r.X + r.Width <= workArea.X + workArea.Width);
            Assert.True(r.Y + r.Height <= workArea.Y + workArea.Height);
        }

        if (mode is WindowLayoutMode.Grid or WindowLayoutMode.Horizontal or WindowLayoutMode.Vertical)
        {
            for (var i = 0; i < rects.Count; i++)
            {
                for (var j = i + 1; j < rects.Count; j++)
                {
                    var a = rects[i];
                    var b = rects[j];
                    var overlaps = a.X < b.X + b.Width && a.X + a.Width > b.X &&
                                   a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
                    Assert.False(overlaps, $"Tiles {i} and {j} unexpectedly overlapped.");
                }
            }
        }
    }

    /// <summary>
    /// 验证网格模式遵循用户指定的列数（<c>preferredColumns</c>）并在非零工作区偏移下准确累加坐标。
    /// </summary>
    [Fact]
    public void Calculate_RespectsPreferredColumnsAndNonZeroOrigin()
    {
        var workArea = new WindowRect(100, 50, 1800, 900);
        var rects = WindowLayoutCalculator.ComputeRects(6, workArea, WindowLayoutMode.Grid, preferredColumns: 3);

        Assert.Equal(6, rects.Count);
        Assert.Equal(100, rects[0].X);
        Assert.Equal(50, rects[0].Y);
        Assert.Equal(600, rects[0].Width);
        Assert.Equal(450, rects[0].Height);
        Assert.Equal(1300, rects[2].X);
        Assert.Equal(500, rects[3].Y);
    }

    /// <summary>
    /// 回归测试（P1-3）：验证大窗口数量（如 Horizontal 20 个、Vertical 7/25 个、Grid 30 个）、
    /// 窄小工作区及负原点多显示器工作区下，所有平铺矩形均严格落在工作区边界内且零重叠，
    /// 无法在像素上容纳的极端窗口数必须显式抛出 <see cref="ArgumentOutOfRangeException"/>。
    /// </summary>
    /// <param name="mode">排布模式。</param>
    /// <param name="count">窗口数量。</param>
    /// <param name="x">工作区左偏移。</param>
    /// <param name="y">工作区顶偏移。</param>
    /// <param name="w">工作区宽度。</param>
    /// <param name="h">工作区高度。</param>
    [Theory]
    [InlineData(WindowLayoutMode.Horizontal, 20, 0, 0, 1920, 1040)]
    [InlineData(WindowLayoutMode.Vertical, 7, 0, 0, 1920, 1040)]
    [InlineData(WindowLayoutMode.Vertical, 25, 0, 0, 1920, 1040)]
    [InlineData(WindowLayoutMode.Grid, 30, -1920, -100, 1280, 720)]
    [InlineData(WindowLayoutMode.Grid, 12, 0, 0, 320, 240)]
    [InlineData(WindowLayoutMode.Horizontal, 16, -800, 120, 320, 240)]
    [InlineData(WindowLayoutMode.Vertical, 16, 40, -600, 240, 180)]
    public void Calculate_LargeCountSmallAreaAndNegativeOrigin_NeverExceedsWorkArea(
        WindowLayoutMode mode,
        int count,
        int x,
        int y,
        int w,
        int h)
    {
        var workArea = new WindowRect(x, y, w, h);
        var rects = WindowLayoutCalculator.ComputeRects(count, workArea, mode);

        Assert.Equal(count, rects.Count);
        foreach (var r in rects)
        {
            Assert.True(r.Width >= 1 && r.Height >= 1, $"Non-positive tile size: {r}");
            Assert.True(r.X >= workArea.X, $"Tile X={r.X} < WorkArea.X={workArea.X}");
            Assert.True(r.Y >= workArea.Y, $"Tile Y={r.Y} < WorkArea.Y={workArea.Y}");
            Assert.True(r.X + r.Width <= workArea.X + workArea.Width, $"Tile right {r.X + r.Width} exceeded {workArea.X + workArea.Width}");
            Assert.True(r.Y + r.Height <= workArea.Y + workArea.Height, $"Tile bottom {r.Y + r.Height} exceeded {workArea.Y + workArea.Height}");
        }

        for (var i = 0; i < rects.Count; i++)
        {
            for (var j = i + 1; j < rects.Count; j++)
            {
                var a = rects[i];
                var b = rects[j];
                var overlaps = a.X < b.X + b.Width && a.X + a.Width > b.X &&
                               a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
                Assert.False(overlaps, $"Tiles {i} ({a}) and {j} ({b}) overlapped.");
            }
        }
    }

    /// <summary>
    /// 回归测试（P1-3）：当请求的平铺列数或行数超过工作区像素尺寸时必须显式拒绝而非静默越界。
    /// </summary>
    [Fact]
    public void Calculate_WhenWindowCountExceedsWorkAreaPixels_ThrowsArgumentOutOfRange()
    {
        var tiny = new WindowRect(0, 0, 10, 10);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WindowLayoutCalculator.ComputeRects(11, tiny, WindowLayoutMode.Horizontal));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WindowLayoutCalculator.ComputeRects(11, tiny, WindowLayoutMode.Vertical));
    }
}
