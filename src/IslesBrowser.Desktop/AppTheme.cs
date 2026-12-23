using AwA.Arc;

namespace IslesBrowser.Desktop;

/// <summary>
/// 集中定义 Isles Browser 的 AwA.Arc 视觉主题参数（中性灰度体系、紧凑桌面密度与克制圆角）。
/// 启动初始化与运行时切换主题均复用此配置，确保浅色/深色模式下视觉比例一致。
/// </summary>
public static class AppTheme
{
    /// <summary>
    /// 向 <see cref="ArcThemeBuilder"/> 写入统一的中性色、紧凑密度与克制圆角令牌。
    /// </summary>
    /// <param name="builder">
    /// AwA.Arc 主题构建器。
    /// </param>
    /// <param name="isDark">
    /// 是否启用深色外观。
    /// </param>
    public static void Configure(ArcThemeBuilder builder, bool isDark)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder
            .Accent(ArcAccentPreset.Neutral)
            .Compact(true)
            .CornerScale(0.45)
            .CssVariable("--arc-control-sm", "32px")
            .CssVariable("--arc-control-md", "36px")
            .CssVariable("--arc-radius-control", "8px")
            .CssVariable("--arc-radius-panel", "12px")
            .CssVariable("--arc-radius-surface", "12px");

        if (isDark)
        {
            builder.Dark(true);
        }
        else
        {
            builder.Light();
        }
    }
}
