using AwA.Arc;
using AwAUI.UI;
using ArcButton = AwA.Arc.Button;
using ArcDialog = AwA.Arc.Dialog;
using ArcDialogContent = AwA.Arc.DialogContent;
using ArcDialogDescription = AwA.Arc.DialogDescription;
using ArcDialogTitle = AwA.Arc.DialogTitle;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建“永久删除浏览器环境”二次确认模态对话框，防止误点直接清空本地 <c>user-data</c> 与 DPAPI 密钥目录。
/// </summary>
internal static class DeleteProfileDialogView
{
    /// <summary>
    /// 生成删除浏览器环境的二次确认对话框节点。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="open">是否打开弹窗。</param>
    /// <param name="profileName">待删除环境名称。</param>
    /// <param name="onOpenChanged">弹窗开关状态变化回调。</param>
    /// <param name="onConfirm">用户确认永久删除后的回调。</param>
    /// <returns>模态对话框节点。</returns>
    public static ArcDialog Build(
        string locale,
        bool open,
        string profileName,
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
                                        new ArcDialogTitle { Children = [new Text(ShellLocalization.T(locale, "dialog.deleteProfile.title"))] },
                                        new ArcDialogDescription { Children = [new Text(ShellLocalization.T(locale, "dialog.deleteProfile.desc"))] },
                                    ],
                                },
                                new Div
                                {
                                    Class = "isles-dialog-close-btn",
                                    OnClick = _ => onOpenChanged(false),
                                    Children = [new Icon(ArcIcons.X) { Size = "16px" }],
                                },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-dialog-body",
                            Children =
                            [
                                new Text(ShellLocalization.Tf(locale, "dialog.deleteProfile.body", profileName))
                                {
                                    Class = "isles-dialog-error",
                                },
                            ],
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
                                    Children = [new Text(ShellLocalization.T(locale, "common.cancel"))],
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    OnClick = _ => onConfirm(),
                                    Children = [new Text(ShellLocalization.T(locale, "dialog.deleteProfile.submit"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }
}
