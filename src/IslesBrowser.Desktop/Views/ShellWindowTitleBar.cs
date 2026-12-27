using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Desktop.Localization;
using ClickArea = AwAUI.UI.Button;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建无边框主窗口顶部拖拽区域与最小化/最大化/关闭控制按钮。
/// </summary>
internal static class ShellWindowTitleBar
{
    /// <summary>
    /// 生成窗口顶部标题栏节点树，通过 <c>data-window-region</c> 接入 Win32 原生非客户区命中测试。
    /// </summary>
    /// <param name="maximized">
    /// 当前窗口是否处于最大化状态。
    /// </param>
    /// <param name="onMinimize">
    /// 点击最小化按钮的回调。
    /// </param>
    /// <param name="onToggleMaximize">
    /// 点击最大化/还原按钮的回调。
    /// </param>
    /// <param name="onClose">
    /// 点击关闭按钮的回调。
    /// </param>
    /// <param name="locale">
    /// 当前语言代码（用于按钮的无障碍名称）。
    /// </param>
    /// <returns>
    /// 顶部控制条容器节点。
    /// </returns>
    public static Div Build(
        bool maximized,
        Action onMinimize,
        Action onToggleMaximize,
        Action onClose,
        string locale = AppLocalizer.EnUsCode)
    {
        // 与系统窗口按钮一致：读屏可识别，但不占用 Tab 顺序（键盘可用 Alt+F4 与 Win+方向键）。
        return new Div
        {
            Class = "isles-titlebar",
            Children =
            [
                new Div
                {
                    Class = "isles-titlebar-drag",
                    Attributes = { ["data-window-region"] = "drag" },
                },
                new Div
                {
                    Class = "isles-win-controls",
                    Children =
                    [
                        new ClickArea
                        {
                            Class = "isles-click isles-win-btn",
                            AriaLabel = ShellLocalization.T(locale, "window.minimize"),
                            TabIndex = -1,
                            Attributes = { ["data-window-region"] = "minimize" },
                            OnClick = _ => onMinimize(),
                            Children = [new Icon(ArcIcons.Minus) { Size = "14px" }],
                        },
                        new ClickArea
                        {
                            Class = "isles-click isles-win-btn",
                            AriaLabel = ShellLocalization.T(locale, maximized ? "window.restore" : "window.maximize"),
                            TabIndex = -1,
                            Attributes = { ["data-window-region"] = "maximize" },
                            OnClick = _ => onToggleMaximize(),
                            Children = [new Icon(maximized ? ArcIcons.Copy : ArcIcons.Square) { Size = "12px" }],
                        },
                        new ClickArea
                        {
                            Class = "isles-click isles-win-btn isles-win-btn-close",
                            AriaLabel = ShellLocalization.T(locale, "window.close"),
                            TabIndex = -1,
                            Attributes = { ["data-window-region"] = "close" },
                            OnClick = _ => onClose(),
                            Children = [new Icon(ArcIcons.X) { Size = "14px" }],
                        },
                    ],
                },
            ],
        };
    }
}
