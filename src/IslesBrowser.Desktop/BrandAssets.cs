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
    /// 生成 32×32 像素的桌面窗口与任务栏位图图标，避免显示系统默认空白程序图标。
    /// </summary>
    /// <returns>
    /// 包含抗锯齿圆角方框与群岛几何剪影的 <see cref="Bitmap"/> 图标。
    /// </returns>
    public static Bitmap CreateWindowIcon()
    {
        const int size = 32;
        var rgba = new byte[size * size * 4];
        const double radius = 7.5;

        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var px = x + 0.5;
                var py = y + 0.5;

                // 计算圆角矩形有符号距离（带 1px 抗锯齿过渡）
                var dx = Math.Max(Math.Abs(px - 16.0) - (15.0 - radius), 0.0);
                var dy = Math.Max(Math.Abs(py - 16.0) - (15.0 - radius), 0.0);
                var dist = Math.Sqrt((dx * dx) + (dy * dy)) - radius;
                var alpha = Math.Clamp(0.5 - dist, 0.0, 1.0);
                if (alpha <= 0.0)
                {
                    continue;
                }

                byte r = 24;
                byte g = 24;
                byte b = 27;

                // 左上角太阳/岛标圆点
                var sunDist = Math.Sqrt(((px - 10.5) * (px - 10.5)) + ((py - 10.5) * (py - 10.5)));
                if (sunDist <= 2.3)
                {
                    r = 228;
                    g = 228;
                    b = 231;
                }

                // 远景右侧副岛
                if (py <= 21.5 && px is >= 13.0 and <= 25.0)
                {
                    var ridge2 = 12.0 + (0.095 * (px - 19.0) * (px - 19.0));
                    if (py >= ridge2 && py <= 18.0)
                    {
                        r = 161;
                        g = 161;
                        b = 170;
                    }
                }

                // 前景主岛剪影
                if (py <= 22.0 && px is >= 6.5 and <= 25.5)
                {
                    var ridge1 = 15.0 + (0.065 * (px - 13.0) * (px - 13.0));
                    if (py >= ridge1)
                    {
                        r = 255;
                        g = 255;
                        b = 255;
                    }
                }

                var offset = ((y * size) + x) * 4;
                rgba[offset] = r;
                rgba[offset + 1] = g;
                rgba[offset + 2] = b;
                rgba[offset + 3] = (byte)Math.Round(alpha * 255.0);
            }
        }

        return Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(size, size), PixelFormat.Rgba8888);
    }
}
