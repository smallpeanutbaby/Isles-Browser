using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Proxies;
using ArcButton = AwA.Arc.Button;
using ArcDialog = AwA.Arc.Dialog;
using ArcDialogContent = AwA.Arc.DialogContent;
using ArcDialogDescription = AwA.Arc.DialogDescription;
using ArcDialogTitle = AwA.Arc.DialogTitle;
using ArcInput = AwA.Arc.Input;
using ArcStatusDot = AwA.Arc.StatusDot;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建“添加上游代理”模态对话框（支持实时解析预览与可选自定义名称）。
/// </summary>
internal static class CreateProxyDialogView
{
    /// <summary>
    /// 生成添加上游代理模态对话框节点。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="open">是否打开弹窗。</param>
    /// <param name="rawInput">用户粘贴的原始代理字符串。</param>
    /// <param name="customName">可选自定义备注名。</param>
    /// <param name="error">校验或保存错误信息。</param>
    /// <param name="busy">是否正在保存代理。</param>
    /// <param name="onOpenChanged">弹窗开关状态变化回调。</param>
    /// <param name="onRawInputChanged">代理字符串变更回调。</param>
    /// <param name="onCustomNameChanged">自定义名称变更回调。</param>
    /// <param name="onSubmit">保存提交回调。</param>
    /// <returns>模态对话框节点。</returns>
    public static ArcDialog Build(
        string locale,
        bool open,
        string rawInput,
        string customName,
        string? error,
        bool busy,
        Action<bool> onOpenChanged,
        Action<string> onRawInputChanged,
        Action<string> onCustomNameChanged,
        Action onSubmit)
    {
        ProxyDraft? previewDraft = null;
        var hasPreview = !string.IsNullOrWhiteSpace(rawInput)
            && ProxyParser.TryParse(rawInput, out previewDraft, out _)
            && previewDraft is not null;

        var bodyChildren = new List<Node>();
        if (!string.IsNullOrWhiteSpace(error))
        {
            bodyChildren.Add(new Text(error) { Class = "isles-dialog-error" });
        }

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(ShellLocalization.T(locale, "dialog.proxy.inputLabel")) { Class = "isles-field-label" },
                new ArcInput
                {
                    Size = ControlSize.Medium,
                    Placeholder = ShellLocalization.T(locale, "dialog.proxy.inputPlaceholder"),
                    Value = rawInput,
                    ValueChanged = onRawInputChanged,
                },
                new Text(ShellLocalization.T(locale, "dialog.proxy.inputHint")) { Class = "isles-field-hint" },
            ],
        });

        if (hasPreview && previewDraft is not null)
        {
            var hasAuth = !string.IsNullOrWhiteSpace(previewDraft.Username) || !string.IsNullOrWhiteSpace(previewDraft.Password);
            bodyChildren.Add(new Div
            {
                Class = "isles-proxy-preview",
                Children =
                [
                    new ArcStatusDot
                    {
                        Tone = StatusDotTone.Success,
                        Label = ShellLocalization.Tf(locale, "dialog.proxy.previewValid", previewDraft.Protocol.ToString().ToUpperInvariant(), previewDraft.Host, previewDraft.Port),
                        ShowLabel = true,
                    },
                    new Text(hasAuth ? ShellLocalization.T(locale, "dialog.proxy.previewAuth") : ShellLocalization.T(locale, "dialog.proxy.previewNoAuth")) { Class = "isles-inline-tag" },
                ],
            });
        }
        else
        {
            bodyChildren.Add(new Div
            {
                Class = "isles-proxy-formats",
                Children =
                [
                    new Text(ShellLocalization.T(locale, "dialog.proxy.formatsLabel")) { Class = "isles-field-hint" },
                    new Text("socks5://user:pass@host:port") { Class = "isles-format-chip" },
                    new Text("socks5://host:port:user:pass") { Class = "isles-format-chip" },
                    new Text("http://host:port") { Class = "isles-format-chip" },
                    new Text("host:port:user:pass") { Class = "isles-format-chip" },
                ],
            });
        }

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(ShellLocalization.T(locale, "dialog.proxy.nameLabel")) { Class = "isles-field-label" },
                new ArcInput
                {
                    Size = ControlSize.Medium,
                    Placeholder = ShellLocalization.T(locale, "dialog.proxy.namePlaceholder"),
                    Value = customName,
                    ValueChanged = onCustomNameChanged,
                },
            ],
        });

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
                    Class = "isles-dialog-card p-0 gap-0 max-w-[500px] overflow-hidden",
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
                                        new ArcDialogTitle { Children = [new Text(ShellLocalization.T(locale, "dialog.proxy.title"))] },
                                        new ArcDialogDescription { Children = [new Text(ShellLocalization.T(locale, "dialog.proxy.desc"))] },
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
                        new Div { Class = "isles-dialog-body isles-form", Children = [.. bodyChildren] },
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
                                    Disabled = busy,
                                    OnClick = _ => onSubmit(),
                                    Children = [new Text(ShellLocalization.T(locale, "dialog.proxy.submit"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }
}
