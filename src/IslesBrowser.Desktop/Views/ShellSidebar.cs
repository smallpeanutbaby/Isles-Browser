using System.Globalization;
using AwA.Arc;
using AwAUI.Svg;
using AwAUI.UI;
using IslesBrowser.Core;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Desktop.Localization;
using ArcStatusDot = AwA.Arc.StatusDot;
using ArcTooltip = AwA.Arc.Tooltip;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建桌面端左侧边栏（品牌几何徽标、一级导航、内核就绪胶囊以及语言/主题快切按钮）。
/// </summary>
internal static class ShellSidebar
{
    /// <summary>
    /// 生成左侧边栏容器节点。
    /// </summary>
    /// <param name="locale">
    /// 当前生效的界面语言代码。
    /// </param>
    /// <param name="activeSection">
    /// 当前激活的一级导航分区。
    /// </param>
    /// <param name="isDark">
    /// 当前是否为深色主题。
    /// </param>
    /// <param name="profileCount">
    /// 本地环境数量。
    /// </param>
    /// <param name="proxyCount">
    /// 本地代理数量。
    /// </param>
    /// <param name="activeScheduleCount">
    /// 已启用的自动化定时任务数量。
    /// </param>
    /// <param name="kernel">
    /// 当前探测到的内核元数据；未配置时为 <see langword="null"/>。
    /// </param>
    /// <param name="onNavigate">
    /// 切换导航分区的回调。
    /// </param>
    /// <param name="onCycleLanguage">
    /// 快捷切换语言的回调。
    /// </param>
    /// <param name="onToggleTheme">
    /// 切换深浅色主题的回调。
    /// </param>
    /// <returns>
    /// 侧边栏容器节点。
    /// </returns>
    public static Div Build(
        string locale,
        NavSection activeSection,
        bool isDark,
        int profileCount,
        int proxyCount,
        int activeScheduleCount,
        KernelInfo? kernel,
        Action<NavSection> onNavigate,
        Action<string> onCycleLanguage,
        Action<bool> onToggleTheme)
    {
        var descriptor = AppLocalizer.GetDescriptor(locale);

        return new Div
        {
            Class = "isles-sidebar",
            Children =
            [
                new Div
                {
                    Class = "isles-sidebar-top",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-brand",
                            Attributes = { ["data-window-region"] = "drag" },
                            Children =
                            [
                                new Svg(isDark ? BrandAssets.DarkEmblem : BrandAssets.LightEmblem)
                                {
                                    Width = 30,
                                    Height = 30,
                                },
                                new Div
                                {
                                    Class = "isles-brand-text",
                                    Children =
                                    [
                                        new Text("Isles Browser") { Class = "isles-brand-title" },
                                        new Text(ShellLocalization.T(locale, "brand.subtitle")) { Class = "isles-brand-sub" },
                                    ],
                                },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-nav",
                            Children =
                            [
                                BuildNavItem(ShellLocalization.T(locale, "nav.profiles"), ArcIcons.Globe, NavSection.Profiles, activeSection, profileCount > 0 ? profileCount.ToString(CultureInfo.InvariantCulture) : null, onNavigate),
                                BuildNavItem(ShellLocalization.T(locale, "nav.proxies"), ArcIcons.Server, NavSection.Proxies, activeSection, proxyCount > 0 ? proxyCount.ToString(CultureInfo.InvariantCulture) : null, onNavigate),
                                BuildNavItem(ShellLocalization.T(locale, "nav.automation"), ArcIcons.Terminal, NavSection.Automation, activeSection, activeScheduleCount > 0 ? activeScheduleCount.ToString(CultureInfo.InvariantCulture) : null, onNavigate),
                                BuildNavItem(ShellLocalization.T(locale, "nav.settings"), ArcIcons.Settings, NavSection.Settings, activeSection, null, onNavigate),
                            ],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-sidebar-footer",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-kernel-pill",
                            OnClick = _ => onNavigate(NavSection.Settings),
                            Children =
                            [
                                new ArcStatusDot
                                {
                                    Tone = kernel is not null ? StatusDotTone.Success : StatusDotTone.Warning,
                                    Label = kernel is not null ? ShellLocalization.Tf(locale, "kernel.status.ready", kernel.Version) : ShellLocalization.T(locale, "kernel.status.missing"),
                                    ShowLabel = true,
                                },
                                new Text(kernel is not null ? ShellLocalization.T(locale, "kernel.action.ready") : ShellLocalization.T(locale, "kernel.action.configure")) { Class = "isles-kernel-action" },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-footer-row",
                            Children =
                            [
                                new Text($"v{ProductVersion.Current} · MIT") { Class = "isles-version-text" },
                                new Div
                                {
                                    Class = "isles-footer-actions",
                                    Children =
                                    [
                                        new ArcTooltip
                                        {
                                            Content = ShellLocalization.T(locale, "sidebar.switchLanguage"),
                                            Children =
                                            [
                                                new Div
                                                {
                                                    Class = "isles-lang-btn",
                                                    OnClick = _ => onCycleLanguage(AppLocalizer.GetNextLocaleCode(locale)),
                                                    Children =
                                                    [
                                                        new Icon(ArcIcons.Languages) { Size = "13px" },
                                                        new Text(descriptor.ShortLabel),
                                                    ],
                                                },
                                            ],
                                        },
                                        new ArcTooltip
                                        {
                                            Content = ShellLocalization.T(locale, "sidebar.switchTheme"),
                                            Children =
                                            [
                                                new Div
                                                {
                                                    Class = "isles-theme-icon-btn",
                                                    OnClick = _ => onToggleTheme(!isDark),
                                                    Children = [new Icon(isDark ? ArcIcons.Sun : ArcIcons.Moon) { Size = "14px" }],
                                                },
                                            ],
                                        },
                                    ],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 构建单个侧边栏导航项。
    /// </summary>
    /// <param name="label">
    /// 导航项本地化名称。
    /// </param>
    /// <param name="icon">
    /// 16px Lucide 线条图标。
    /// </param>
    /// <param name="target">
    /// 目标导航分区。
    /// </param>
    /// <param name="active">
    /// 当前激活分区。
    /// </param>
    /// <param name="countBadge">
    /// 可选右侧计数徽标。
    /// </param>
    /// <param name="onNavigate">
    /// 点击导航项的回调。
    /// </param>
    /// <returns>
    /// 导航项节点。
    /// </returns>
    private static Div BuildNavItem(
        string label,
        SvgDocument icon,
        NavSection target,
        NavSection active,
        string? countBadge,
        Action<NavSection> onNavigate)
    {
        var isActive = target == active;
        var children = new List<Node>
        {
            new Div
            {
                Class = "isles-nav-left",
                Children =
                [
                    new Icon(icon) { Size = "16px" },
                    new Text(label) { Class = isActive ? "isles-nav-label-active" : "isles-nav-label" },
                ],
            },
        };

        if (!string.IsNullOrEmpty(countBadge))
        {
            children.Add(new Text(countBadge) { Class = "isles-nav-count" });
        }

        return new Div
        {
            Class = isActive ? "isles-nav-item isles-nav-item-active" : "isles-nav-item",
            OnClick = _ => onNavigate(target),
            Children = [.. children],
        };
    }
}
