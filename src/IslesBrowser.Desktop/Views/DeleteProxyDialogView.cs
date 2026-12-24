using AwA.Arc;
using AwAUI.Platform;
using AwAUI.UI;
using ArcButton = AwA.Arc.Button;
using ArcDialog = AwA.Arc.Dialog;
using ArcDialogContent = AwA.Arc.DialogContent;
using ArcDialogDescription = AwA.Arc.DialogDescription;
using ArcDialogTitle = AwA.Arc.DialogTitle;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建“删除上游代理”二次确认模态对话框，防止误删导致已绑定环境静默切回本机直连。
/// </summary>
internal static class DeleteProxyDialogView
{
    /// <summary>
    /// 生成删除上游代理的二次确认对话框节点。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="open">是否打开弹窗。</param>
    /// <param name="proxyName">待删除代理名称。</param>
    /// <param name="boundProfileCount">当前绑定该代理的浏览器环境数量。</param>
    /// <param name="notice">可选并发变更告警提示（当绑定集合在确认前发生变化时展示）。</param>
    /// <param name="busy">是否正在执行删除。</param>
    /// <param name="confirmationGeneration">当前确认快照代次（用于重建确认按钮并阻断陈旧回调与长按重复键误触）。</param>
    /// <param name="cancelButtonRef">可选取消按钮元素引用（并发变更时用于将焦点迁回安全按钮）。</param>
    /// <param name="onOpenChanged">弹窗开关状态变化回调。</param>
    /// <param name="onConfirm">用户针对当前快照明确确认删除后的回调。</param>
    /// <returns>模态对话框节点。</returns>
    public static ArcDialog Build(
        string locale,
        bool open,
        string proxyName,
        int boundProfileCount,
        string? notice,
        bool busy,
        long confirmationGeneration,
        Ref<Element>? cancelButtonRef,
        Action<bool> onOpenChanged,
        Action onConfirm)
    {
        var bodyMessage = boundProfileCount > 0
            ? ShellLocalization.Tf(locale, "dialog.deleteProxy.bodyBound", proxyName, boundProfileCount)
            : ShellLocalization.Tf(locale, "dialog.deleteProxy.body", proxyName);

        var bodyChildren = new List<Node>();
        if (!string.IsNullOrWhiteSpace(notice))
        {
            bodyChildren.Add(new Text(notice) { Class = "isles-field-hint" });
        }

        bodyChildren.Add(new Text(bodyMessage)
        {
            Class = "isles-dialog-error",
        });

        Action<KeyEvent> suppressRepeatActivation = static e =>
        {
            if (e.IsRepeat && IsActivationKey(e))
            {
                e.PreventDefault();
            }
        };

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
                                        new ArcDialogTitle { Children = [new Text(ShellLocalization.T(locale, "dialog.deleteProxy.title"))] },
                                        new ArcDialogDescription { Children = [new Text(ShellLocalization.T(locale, "dialog.deleteProxy.desc"))] },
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
                            Children = [.. bodyChildren],
                        },
                        new Div
                        {
                            Class = "isles-dialog-foot",
                            OnKeyDownCapture = suppressRepeatActivation,
                            Children =
                            [
                                new ArcButton
                                {
                                    Ref = cancelButtonRef,
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    Rest = new AttributeDictionary { ["onkeydown"] = suppressRepeatActivation },
                                    OnClick = _ => onOpenChanged(false),
                                    Children = [new Text(ShellLocalization.T(locale, "common.cancel"))],
                                },
                                new ArcButton
                                {
                                    Key = $"delete-proxy-confirm-{confirmationGeneration}",
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    Disabled = busy,
                                    Rest = new AttributeDictionary { ["onkeydown"] = suppressRepeatActivation },
                                    OnClick = _ => onConfirm(),
                                    Children = [new Text(ShellLocalization.T(locale, "dialog.deleteProxy.submit"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 判断按键是否为按钮激活键（Enter、NumpadEnter 或 Space），用于拦截系统自动重复按键误触二次确认。
    /// </summary>
    /// <param name="keyEvent">键盘事件对象。</param>
    /// <returns>是激活键返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    internal static bool IsActivationKey(KeyEvent keyEvent) =>
        keyEvent.PhysicalKey is PhysicalKey.Enter or PhysicalKey.NumpadEnter or PhysicalKey.Space ||
        IsActivationKey(keyEvent.Key);

    /// <summary>
    /// 按逻辑键名判断是否为按钮激活键（Enter 或 Space）。
    /// </summary>
    /// <param name="key">按键名称。</param>
    /// <returns>是激活键返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    internal static bool IsActivationKey(string? key) =>
        string.Equals(key, "Enter", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, " ", StringComparison.Ordinal) ||
        string.Equals(key, "Space", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, "Spacebar", StringComparison.OrdinalIgnoreCase);
}
