using AwA.Arc;
using AwAUI.UI;
using ArcButton = AwA.Arc.Button;
using ArcDialog = AwA.Arc.Dialog;
using ArcDialogContent = AwA.Arc.DialogContent;
using ArcDialogDescription = AwA.Arc.DialogDescription;
using ArcDialogTitle = AwA.Arc.DialogTitle;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建不可撤销操作的统一确认对话框（标题、说明、正文、取消与危险确认按钮）。
/// </summary>
internal static class ConfirmDialogView
{
    /// <summary>
    /// 生成 <see cref="ConfirmRequest"/> 对应的确认对话框节点。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="request">待确认的操作；为 <see langword="null"/> 时弹窗关闭。</param>
    /// <param name="onOpenChanged">弹窗开关状态变化回调。</param>
    /// <param name="onConfirm">用户确认后的回调。</param>
    /// <returns>模态对话框节点。</returns>
    public static ArcDialog Build(
        string locale,
        ConfirmRequest? request,
        Action<bool> onOpenChanged,
        Action onConfirm) =>
        BuildCore(
            locale,
            request is not null,
            request?.Title ?? string.Empty,
            [new Text(request?.Body ?? string.Empty) { Class = "isles-dialog-error" }],
            request?.ConfirmText ?? string.Empty,
            busy: false,
            onOpenChanged,
            onConfirm);

    /// <summary>
    /// 组装确认对话框骨架。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="open">是否打开弹窗。</param>
    /// <param name="title">弹窗标题文本。</param>
    /// <param name="bodyNodes">正文节点列表。</param>
    /// <param name="confirmText">确认按钮文本。</param>
    /// <param name="busy">操作是否正在执行；执行中不能再次确认。</param>
    /// <param name="onOpenChanged">弹窗开关状态变化回调。</param>
    /// <param name="onConfirm">用户确认后的回调。</param>
    /// <returns>模态对话框节点。</returns>
    public static ArcDialog BuildCore(
        string locale,
        bool open,
        string title,
        IReadOnlyList<Node> bodyNodes,
        string confirmText,
        bool busy,
        Action<bool> onOpenChanged,
        Action onConfirm)
    {
        return new ArcDialog
        {
            Open = open,
            OpenChanged = onOpenChanged,
            Modal = true,
            Children =
            [
                new ArcDialogContent
                {
                    ShowCloseButton = false,
                    Class = "isles-dialog-card p-0 gap-0 max-w-[460px] overflow-hidden",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-dialog-head",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-dialog-head-text",
                                    Children =
                                    [
                                        new ArcDialogTitle { Children = [new Text(title)] },
                                        new ArcDialogDescription { Children = [new Text(ShellLocalization.T(locale, "dialog.deleteProfile.desc"))] },
                                    ],
                                },
                                DialogCloseButton.Build(locale, () => onOpenChanged(false)),
                            ],
                        },
                        new Div
                        {
                            Class = "isles-dialog-body",
                            Children = [.. bodyNodes],
                        },
                        new Div
                        {
                            Class = "isles-dialog-foot",
                            Children =
                            [
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    OnClick = _ => onOpenChanged(false),
                                    Children = [new Text(ShellLocalization.T(locale, busy ? "common.close" : "common.cancel"))],
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Danger,
                                    Size = ControlSize.Small,
                                    Disabled = busy,
                                    OnClick = _ => onConfirm(),
                                    Children = [new Text(confirmText)],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }
}
