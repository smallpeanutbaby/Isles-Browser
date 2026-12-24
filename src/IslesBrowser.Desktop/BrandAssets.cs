using AwAUI;
using AwAUI.Graphics;
using AwAUI.Svg;

namespace IslesBrowser.Desktop;

/// <summary>
/// 提供 Isles Browser 原创几何群岛品牌矢量徽标与桌面窗口图标。
/// </summary>
public static class BrandAssets
{
    private const string LightEmblemSvgMarkup = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32" width="32" height="32">
          <rect x="1" y="1" width="30" height="30" rx="8" fill="#18181B"/>
          <path d="M6.5 21.5C9.2 15.8 13.4 13.5 17.5 16.5C19.8 18.2 22.3 18.5 25.5 21.5H6.5Z" fill="#FFFFFF"/>
          <path d="M13.5 15.2C15.8 10.6 19.6 9.5 24.5 15.8C22.2 16.3 20.1 16.0 18.2 14.7C16.6 13.6 15.0 13.9 13.5 15.2Z" fill="#A1A1AA"/>
          <circle cx="10.5" cy="10.5" r="2.1" fill="#E4E4E7"/>
        </svg>
        """;

    private const string DarkEmblemSvgMarkup = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32" width="32" height="32">
          <rect x="1" y="1" width="30" height="30" rx="8" fill="#F4F4F5"/>
          <path d="M6.5 21.5C9.2 15.8 13.4 13.5 17.5 16.5C19.8 18.2 22.3 18.5 25.5 21.5H6.5Z" fill="#18181B"/>
          <path d="M13.5 15.2C15.8 10.6 19.6 9.5 24.5 15.8C22.2 16.3 20.1 16.0 18.2 14.7C16.6 13.6 15.0 13.9 13.5 15.2Z" fill="#71717A"/>
          <circle cx="10.5" cy="10.5" r="2.1" fill="#3F3F46"/>
        </svg>
        """;

    /// <summary>
    /// 获取浅色主题下使用的深底白纹品牌 SVG 徽标。
    /// </summary>
    public static SvgDocument LightEmblem { get; } = SvgDocument.Parse(LightEmblemSvgMarkup);

    /// <summary>
    /// 获取深色主题下使用的浅底深纹品牌 SVG 徽标。
    /// </summary>
    public static SvgDocument DarkEmblem { get; } = SvgDocument.Parse(DarkEmblemSvgMarkup);

    /// <summary>
    /// 生成 64×64 高清抗锯齿桌面窗口与任务栏位图图标（与 <c>Assets\isles-browser.ico</c> 同源几何与细描边），
    /// 确保在高 DPI 缩放与深浅色任务栏下均清晰锐利。
    /// </summary>
    /// <returns>
    /// 包含抗锯齿圆角方框、微弱描边与群岛几何剪影的 <see cref="Bitmap"/> 图标。
    /// </returns>
    public static Bitmap CreateWindowIcon()
    {
        const int size = 64;
        const int samples = 3;
        const double invSamples = 1.0 / samples;
        const double invTotal = 1.0 / (samples * samples);
        const double scale = 32.0 / size;
        const double borderThickness = 0.85;

        var mainIsland = BuildMainIslandPolygon();
        var secondaryIsland = BuildSecondaryIslandPolygon();
        var rgba = new byte[size * size * 4];

        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                double rSum = 0;
                double gSum = 0;
                double bSum = 0;
                double aSum = 0;

                for (var sy = 0; sy < samples; sy++)
                {
                    var vy = (y + ((sy + 0.5) * invSamples)) * scale;
                    for (var sx = 0; sx < samples; sx++)
                    {
                        var vx = (x + ((sx + 0.5) * invSamples)) * scale;
                        var dx = Math.Max(Math.Abs(vx - 16.0) - 7.0, 0.0);
                        var dy = Math.Max(Math.Abs(vy - 16.0) - 7.0, 0.0);
                        var sdf = Math.Sqrt((dx * dx) + (dy * dy)) - 8.0;
                        if (sdf > 0.0)
                        {
                            continue;
                        }

                        aSum += 1.0;

                        byte r;
                        byte g;
                        byte b;
                        if (sdf >= -borderThickness)
                        {
                            r = 69;
                            g = 69;
                            b = 78;
                        }
                        else
                        {
                            r = 24;
                            g = 24;
                            b = 27;
                        }

                        if (IsPointInPolygon(vx, vy, mainIsland))
                        {
                            r = 255;
                            g = 255;
                            b = 255;
                        }

                        if (IsPointInPolygon(vx, vy, secondaryIsland))
                        {
                            r = 161;
                            g = 161;
                            b = 170;
                        }

                        var sunDx = vx - 10.5;
                        var sunDy = vy - 10.5;
                        if ((sunDx * sunDx) + (sunDy * sunDy) <= 2.1 * 2.1)
                        {
                            r = 228;
                            g = 228;
                            b = 231;
                        }

                        rSum += r;
                        gSum += g;
                        bSum += b;
                    }
                }

                if (aSum <= 0.0)
                {
                    continue;
                }

                var offset = ((y * size) + x) * 4;
                rgba[offset] = (byte)Math.Clamp((int)Math.Round(rSum / aSum), 0, 255);
                rgba[offset + 1] = (byte)Math.Clamp((int)Math.Round(gSum / aSum), 0, 255);
                rgba[offset + 2] = (byte)Math.Clamp((int)Math.Round(bSum / aSum), 0, 255);
                rgba[offset + 3] = (byte)Math.Clamp((int)Math.Round(aSum * invTotal * 255.0), 0, 255);
            }
        }

        return Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(size, size), PixelFormat.Rgba8888);
    }

    /// <summary>
    /// 采样主岛前景三次贝塞尔轮廓多边形（与 <see cref="LightEmblem"/> 路径一致）。
    /// </summary>
    /// <returns>闭合多边形顶点数组。</returns>
    private static (double X, double Y)[] BuildMainIslandPolygon()
    {
        var pts = new List<(double X, double Y)>(50) { (6.5, 21.5) };
        AppendCubicBezier(pts, (6.5, 21.5), (9.2, 15.8), (13.4, 13.5), (17.5, 16.5), 24);
        AppendCubicBezier(pts, (17.5, 16.5), (19.8, 18.2), (22.3, 18.5), (25.5, 21.5), 24);
        pts.Add((6.5, 21.5));
        return [.. pts];
    }

    /// <summary>
    /// 采样远景副岛三次贝塞尔轮廓多边形（与 <see cref="LightEmblem"/> 路径一致）。
    /// </summary>
    /// <returns>闭合多边形顶点数组。</returns>
    private static (double X, double Y)[] BuildSecondaryIslandPolygon()
    {
        var pts = new List<(double X, double Y)>(74) { (13.5, 15.2) };
        AppendCubicBezier(pts, (13.5, 15.2), (15.8, 10.6), (19.6, 9.5), (24.5, 15.8), 24);
        AppendCubicBezier(pts, (24.5, 15.8), (22.2, 16.3), (20.1, 16.0), (18.2, 14.7), 24);
        AppendCubicBezier(pts, (18.2, 14.7), (16.6, 13.6), (15.0, 13.9), (13.5, 15.2), 24);
        return [.. pts];
    }

    /// <summary>
    /// 将三次贝塞尔曲线离散采样后追加到多边形顶点列表。
    /// </summary>
    /// <param name="target">目标顶点列表。</param>
    /// <param name="p0">起点。</param>
    /// <param name="p1">控制点 1。</param>
    /// <param name="p2">控制点 2。</param>
    /// <param name="p3">终点。</param>
    /// <param name="steps">细分步数。</param>
    private static void AppendCubicBezier(
        List<(double X, double Y)> target,
        (double X, double Y) p0,
        (double X, double Y) p1,
        (double X, double Y) p2,
        (double X, double Y) p3,
        int steps)
    {
        for (var i = 1; i <= steps; i++)
        {
            var t = (double)i / steps;
            var mt = 1.0 - t;
            var mt2 = mt * mt;
            var t2 = t * t;
            var x = (mt2 * mt * p0.X) + (3.0 * mt2 * t * p1.X) + (3.0 * mt * t2 * p2.X) + (t2 * t * p3.X);
            var y = (mt2 * mt * p0.Y) + (3.0 * mt2 * t * p1.Y) + (3.0 * mt * t2 * p2.Y) + (t2 * t * p3.Y);
            target.Add((x, y));
        }
    }

    /// <summary>
    /// 使用射线奇偶法判断二维点是否位于闭合多边形内部。
    /// </summary>
    /// <param name="x">测试点 X 坐标。</param>
    /// <param name="y">测试点 Y 坐标。</param>
    /// <param name="polygon">闭合多边形顶点数组。</param>
    /// <returns>在内部返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    private static bool IsPointInPolygon(double x, double y, (double X, double Y)[] polygon)
    {
        var inside = false;
        for (var i = 0; i < polygon.Length - 1; i++)
        {
            var (x1, y1) = polygon[i];
            var (x2, y2) = polygon[i + 1];
            if ((y1 > y) != (y2 > y) && x < (((x2 - x1) * (y - y1)) / (y2 - y1)) + x1)
            {
                inside = !inside;
            }
        }

        return inside;
    }
}
