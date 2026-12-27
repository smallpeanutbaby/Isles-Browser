using AwA.Arc;

namespace IslesBrowser.Desktop;

/// <summary>
/// 集中定义 Isles Browser 的 AwA.Arc 视觉主题与深浅双套语义令牌（深邃层级、透明度发丝边框与现代桌面密度）。
/// 启动初始化与运行时切换主题均复用此配置，确保深色与浅色模式下表面层级、文字对比度与留白节奏完全一致。
/// </summary>
public static class AppTheme
{
    /// <summary>
    /// 向 <see cref="ArcThemeBuilder"/> 写入完整的中性灰度体系、圆角与深浅双套表面/边框/交互令牌。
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
            .CssVariable("--arc-control-sm", "30px")
            .CssVariable("--arc-control-md", "34px")
            .CssVariable("--arc-radius-control", "8px")
            .CssVariable("--arc-radius-panel", "12px")
            .CssVariable("--arc-radius-surface", "12px")
            .CssVariable("--isles-radius-xs", "4px")
            .CssVariable("--isles-radius-sm", "6px")
            .CssVariable("--isles-radius-md", "8px")
            .CssVariable("--isles-radius-lg", "12px")
            .CssVariable("--isles-radius-xl", "18px")
            .CssVariable("--isles-radius-pill", "999px")
            .CssVariable("--isles-text-xs", "11px")
            .CssVariable("--isles-text-sm", "12px")
            .CssVariable("--isles-text-md", "13px")
            .CssVariable("--isles-text-lg", "14px")
            .CssVariable("--isles-text-title", "20px")
            .CssVariable("--isles-text-hero", "28px")
            .CssVariable("--isles-font-mono", "\"Cascadia Mono\", Consolas, Menlo, \"Courier New\", monospace");

        if (isDark)
        {
            builder
                .Dark(true)
                .CssVariable("--isles-sidebar-bg", "#0f0f10")
                .CssVariable("--arc-background", "#141416")
                .CssVariable("--arc-surface-muted", "#18181b")
                .CssVariable("--arc-surface", "#1b1b1f")
                .CssVariable("--arc-surface-raised", "#232328")
                .CssVariable("--arc-control-track", "#27272c")
                .CssVariable("--isles-hover-bg", "rgba(255, 255, 255, 0.055)")
                .CssVariable("--isles-active-bg", "rgba(255, 255, 255, 0.09)")
                .CssVariable("--isles-newtask-bg", "#1e1e22")
                .CssVariable("--isles-newtask-hover", "#26262b")
                .CssVariable("--isles-newtask-active", "#2a2a30")
                .CssVariable("--arc-border-subtle", "rgba(255, 255, 255, 0.065)")
                .CssVariable("--arc-border", "rgba(255, 255, 255, 0.10)")
                .CssVariable("--arc-border-strong", "rgba(255, 255, 255, 0.18)")
                .CssVariable("--arc-foreground", "#f4f4f5")
                .CssVariable("--arc-text-secondary", "#b4b4bd")
                .CssVariable("--arc-text-muted", "#a0a0ab")
                .CssVariable("--arc-primary", "#ededf0")
                .CssVariable("--arc-primary-foreground", "#111113")
                .CssVariable("--isles-avatar-bg", "#18181c")
                .CssVariable("--isles-avatar-tile", "#222227")
                .CssVariable("--isles-send-idle-bg", "#27272c")
                .CssVariable("--isles-send-idle-fg", "#a0a0ab")
                .CssVariable("--isles-send-ready-bg", "#f4f4f5")
                .CssVariable("--isles-send-ready-fg", "#111113")
                .CssVariable("--isles-ok-bg", "rgba(74, 222, 128, 0.12)")
                .CssVariable("--isles-ok-fg", "#4ade80")
                .CssVariable("--isles-ok-border", "rgba(74, 222, 128, 0.24)")
                .CssVariable("--isles-warn-bg", "rgba(242, 184, 75, 0.11)")
                .CssVariable("--isles-warn-fg", "#f2b84b")
                .CssVariable("--isles-warn-border", "rgba(242, 184, 75, 0.24)")
                .CssVariable("--isles-danger-bg", "rgba(248, 113, 113, 0.12)")
                .CssVariable("--isles-danger-fg", "#fa8a8a")
                .CssVariable("--isles-danger-border", "rgba(248, 113, 113, 0.26)")
                .CssVariable("--isles-control-border", "#70707b")
                .CssVariable("--arc-focus-ring", "#8ab4ff")
                .CssVariable("--arc-success", "#4ade80")
                .CssVariable("--arc-success-subtle", "rgba(74, 222, 128, 0.12)")
                .CssVariable("--arc-warning", "#f2b84b")
                .CssVariable("--arc-warning-subtle", "rgba(242, 184, 75, 0.11)")
                .CssVariable("--arc-danger", "#fa8a8a")
                .CssVariable("--arc-danger-subtle", "rgba(248, 113, 113, 0.12)");
        }
        else
        {
            builder
                .Light()
                .CssVariable("--isles-sidebar-bg", "#f3f3f6")
                .CssVariable("--arc-background", "#fafafb")
                .CssVariable("--arc-surface-muted", "#f1f1f4")
                .CssVariable("--arc-surface", "#ffffff")
                .CssVariable("--arc-surface-raised", "#ffffff")
                .CssVariable("--arc-control-track", "#e7e7ec")
                .CssVariable("--isles-hover-bg", "rgba(24, 24, 27, 0.045)")
                .CssVariable("--isles-active-bg", "rgba(24, 24, 27, 0.08)")
                .CssVariable("--isles-newtask-bg", "#eaeaf0")
                .CssVariable("--isles-newtask-hover", "#e2e2e9")
                .CssVariable("--isles-newtask-active", "#dcdce5")
                .CssVariable("--arc-border-subtle", "rgba(24, 24, 27, 0.07)")
                .CssVariable("--arc-border", "rgba(24, 24, 27, 0.11)")
                .CssVariable("--arc-border-strong", "rgba(24, 24, 27, 0.20)")
                .CssVariable("--arc-foreground", "#141418")
                .CssVariable("--arc-text-secondary", "#52525c")
                .CssVariable("--arc-text-muted", "#60606b")
                .CssVariable("--arc-primary", "#18181b")
                .CssVariable("--arc-primary-foreground", "#ffffff")
                .CssVariable("--isles-avatar-bg", "#ffffff")
                .CssVariable("--isles-avatar-tile", "#f3f3f6")
                .CssVariable("--isles-send-idle-bg", "#e4e4ea")
                .CssVariable("--isles-send-idle-fg", "#60606b")
                .CssVariable("--isles-send-ready-bg", "#18181b")
                .CssVariable("--isles-send-ready-fg", "#ffffff")
                .CssVariable("--isles-ok-bg", "rgba(22, 163, 74, 0.10)")
                .CssVariable("--isles-ok-fg", "#126d34")
                .CssVariable("--isles-ok-border", "rgba(22, 163, 74, 0.24)")
                .CssVariable("--isles-warn-bg", "rgba(183, 121, 31, 0.10)")
                .CssVariable("--isles-warn-fg", "#9a4607")
                .CssVariable("--isles-warn-border", "rgba(183, 121, 31, 0.25)")
                .CssVariable("--isles-danger-bg", "rgba(220, 38, 38, 0.09)")
                .CssVariable("--isles-danger-fg", "#b51f1f")
                .CssVariable("--isles-danger-border", "rgba(220, 38, 38, 0.24)")
                .CssVariable("--isles-control-border", "#898994")
                .CssVariable("--arc-focus-ring", "#2563eb")
                .CssVariable("--arc-success", "#126d34")
                .CssVariable("--arc-success-subtle", "rgba(22, 163, 74, 0.10)")
                .CssVariable("--arc-warning", "#9a4607")
                .CssVariable("--arc-warning-subtle", "rgba(183, 121, 31, 0.10)")
                .CssVariable("--arc-danger", "#b51f1f")
                .CssVariable("--arc-danger-subtle", "rgba(220, 38, 38, 0.09)");
        }
    }
}
