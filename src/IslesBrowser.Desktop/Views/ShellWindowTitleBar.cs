using AwA.Arc;
using AwAUI.UI;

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
    /// <returns>
    /// 顶部控制条容器节点。
    /// </returns>
    public static Div Build(
        bool maximized,
        Action onMinimize,
        Action onToggleMaximize,
        Action onClose)
    {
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
                        new Div
                        {
                            Class = "isles-win-btn",
                            Attributes = { ["data-window-region"] = "minimize" },
                            OnClick = _ => onMinimize(),
                            Children = [new Icon(ArcIcons.Minus) { Size = "14px" }],
                        },
                        new Div
                        {
                            Class = "isles-win-btn",
                            Attributes = { ["data-window-region"] = "maximize" },
                            OnClick = _ => onToggleMaximize(),
                            Children = [new Icon(maximized ? ArcIcons.Copy : ArcIcons.Square) { Size = "12px" }],
                        },
                        new Div
                        {
                            Class = "isles-win-btn isles-win-btn-close",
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
