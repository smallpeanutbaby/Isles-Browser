using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Proxies;
using ArcButton = AwA.Arc.Button;
using ArcDialog = AwA.Arc.Dialog;
using ArcDialogContent = AwA.Arc.DialogContent;
using ArcDialogDescription = AwA.Arc.DialogDescription;
using ArcDialogTitle = AwA.Arc.DialogTitle;
using ArcInput = AwA.Arc.Input;
using ArcSelect = AwA.Arc.Select;
using ArcSelectOption = AwA.Arc.SelectOption;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建“创建浏览器环境”模态对话框。
/// </summary>
internal static class CreateProfileDialogView
{
    /// <summary>
    /// 下拉框中表示“直连（不绑定代理）”的保留值。
    /// </summary>
    public const string DirectProxyOptionValue = "__direct__";

    /// <summary>
    /// 模板下拉框中表示“不使用模板（确定性自动指纹）”的保留值。
    /// </summary>
    public const string NoTemplateOptionValue = "__none__";

    /// <summary>
    /// 模板下拉框中表示“自动按市场权重抽选真实桌面硬件档案”的保留值。
    /// </summary>
    public const string RandomHardwareOptionValue = "__random_hw__";

    /// <summary>
    /// 生成创建浏览器环境模态对话框节点。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="open">是否打开弹窗。</param>
    /// <param name="proxies">可供绑定的上游代理列表。</param>
    /// <param name="templates">可选环境与指纹预设模板列表。</param>
    /// <param name="name">环境名称输入值。</param>
    /// <param name="group">分组输入值。</param>
    /// <param name="selectedProxyId">选中的代理标识或直连占位符。</param>
    /// <param name="selectedTemplateId">当前选中的模板值。</param>
    /// <param name="notes">备注输入值。</param>
    /// <param name="error">表单校验或提交错误文本。</param>
    /// <param name="busy">是否正在提交创建。</param>
    /// <param name="onOpenChanged">弹窗开关状态变化回调。</param>
    /// <param name="onNameChanged">名称变更回调。</param>
    /// <param name="onGroupChanged">分组变更回调。</param>
    /// <param name="onProxyChanged">代理选择变更回调。</param>
    /// <param name="onTemplateChanged">模板选择变更回调。</param>
    /// <param name="onQuickAddProxy">从当前弹窗快捷新增上游代理的回调。</param>
    /// <param name="onNotesChanged">备注变更回调。</param>
    /// <param name="onSubmit">提交创建回调。</param>
    /// <param name="onDeleteTemplate">删除当前选中模板的可选回调；仅在选中了用户自己保存的模板时显示入口。</param>
    /// <returns>模态对话框节点。</returns>
    public static ArcDialog Build(
        string locale,
        bool open,
        IReadOnlyList<ProxyServer> proxies,
        IReadOnlyList<ProfileTemplate> templates,
        string name,
        string group,
        string selectedProxyId,
        string selectedTemplateId,
        string notes,
        string? error,
        bool busy,
        Action<bool> onOpenChanged,
        Action<string> onNameChanged,
        Action<string> onGroupChanged,
        Action<string> onProxyChanged,
        Action<string> onTemplateChanged,
        Action onQuickAddProxy,
        Action<string> onNotesChanged,
        Action onSubmit,
        Action? onDeleteTemplate = null)
    {
        var templateOptions = new List<ArcSelectOption>
        {
            new(
                NoTemplateOptionValue,
                ShellLocalization.T(locale, "dialog.profile.templateNone"),
                ShellLocalization.T(locale, "dialog.profile.templateNoneDesc"),
                null,
                true),
            new(
                RandomHardwareOptionValue,
                ShellLocalization.T(locale, "dialog.profile.templateRandomHw"),
                ShellLocalization.T(locale, "dialog.profile.templateRandomHwDesc"),
                null,
                true),
        };
        foreach (var tpl in templates)
        {
            templateOptions.Add(new ArcSelectOption(
                tpl.Id.ToString("D"),
                tpl.Name,
                tpl.Description ?? tpl.DefaultGroupName,
                null,
                true));
        }

        var proxyOptions = new List<ArcSelectOption>
        {
            new(
                DirectProxyOptionValue,
                ShellLocalization.T(locale, "profiles.proxyDirect"),
                ShellLocalization.T(locale, "dialog.profile.proxyDirectDesc"),
                null,
                true),
        };
        foreach (var proxy in proxies)
        {
            proxyOptions.Add(new ArcSelectOption(
                proxy.Id.ToString("D"),
                $"{proxy.Name} ({proxy.Protocol.ToString().ToUpperInvariant()})",
                proxy.EndpointDisplay,
                null,
                true));
        }

        var bodyChildren = new List<Node>();
        if (!string.IsNullOrWhiteSpace(error))
        {
            bodyChildren.Add(new Text(error) { Class = "isles-dialog-error" });
        }

        bodyChildren.Add(new Div
        {
            Class = "isles-form-row",
            Children =
            [
                new Div
                {
                    Class = "isles-form-col-wide",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-field",
                            Children =
                            [
                                new Text(ShellLocalization.T(locale, "dialog.profile.nameLabel")) { Class = "isles-field-label" },
                                new ArcInput
                                {
                                    Size = ControlSize.Medium,
                                    Placeholder = ShellLocalization.T(locale, "dialog.profile.namePlaceholder"),
                                    Value = name,
                                    ValueChanged = onNameChanged,
                                },
                            ],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-field",
                            Children =
                            [
                                new Text(ShellLocalization.T(locale, "dialog.profile.groupLabel")) { Class = "isles-field-label" },
                                new ArcInput
                                {
                                    Size = ControlSize.Medium,
                                    Placeholder = ShellLocalization.T(locale, "dialog.profile.groupPlaceholder"),
                                    Value = group,
                                    ValueChanged = onGroupChanged,
                                },
                            ],
                        },
                    ],
                },
            ],
        });

        var proxyHintText = proxies.Count == 0
            ? ShellLocalization.T(locale, "dialog.profile.proxyEmptyHint")
            : ShellLocalization.Tf(locale, "dialog.profile.proxyPoolHint", proxies.Count);

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Div
                {
                    Class = "isles-field-label-row",
                    Children =
                    [
                        new Text(ShellLocalization.T(locale, "dialog.profile.proxyLabel")) { Class = "isles-field-label" },
                        new ArcButton
                        {
                            Variant = ButtonVariant.Text,
                            Size = ControlSize.Small,
                            Class = "isles-link-btn",
                            Disabled = busy,
                            OnClick = _ => onQuickAddProxy(),
                            Children =
                            [
                                new Icon(ArcIcons.Plus) { Size = "12px" },
                                new Text(ShellLocalization.T(locale, "dialog.profile.quickAddProxy")),
                            ],
                        },
                    ],
                },
                new ArcSelect
                {
                    Size = ControlSize.Medium,
                    Options = proxyOptions,
                    Value = selectedProxyId,
                    ValueChanged = onProxyChanged,
                    Placeholder = ShellLocalization.T(locale, "dialog.profile.proxyPlaceholder"),
                },
                new Text(proxyHintText) { Class = "isles-field-hint" },
            ],
        });

        var templateLabelRow = new List<Node>
        {
            new Text(ShellLocalization.T(locale, "dialog.profile.templateLabel")) { Class = "isles-field-label" },
        };
        if (onDeleteTemplate is not null && Guid.TryParse(selectedTemplateId, out _))
        {
            templateLabelRow.Add(new ArcButton
            {
                Variant = ButtonVariant.Text,
                Size = ControlSize.Small,
                Class = "isles-link-btn",
                Disabled = busy,
                OnClick = _ => onDeleteTemplate(),
                Children = [new Text(ShellLocalization.T(locale, "dialog.profile.deleteTemplate"))],
            });
        }

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Div { Class = "isles-field-label-row", Children = [.. templateLabelRow] },
                new ArcSelect
                {
                    Size = ControlSize.Medium,
                    Options = templateOptions,
                    Value = selectedTemplateId,
                    ValueChanged = onTemplateChanged,
                },
            ],
        });

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(ShellLocalization.T(locale, "dialog.profile.notesLabel")) { Class = "isles-field-label" },
                new ArcInput
                {
                    Size = ControlSize.Medium,
                    Placeholder = ShellLocalization.T(locale, "dialog.profile.notesPlaceholder"),
                    Value = notes,
                    ValueChanged = onNotesChanged,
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
                                        new ArcDialogTitle { Children = [new Text(ShellLocalization.T(locale, "dialog.profile.title"))] },
                                        new ArcDialogDescription { Children = [new Text(ShellLocalization.T(locale, "dialog.profile.desc"))] },
                                    ],
                                },
                                DialogCloseButton.Build(locale, () => onOpenChanged(false)),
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
                                    Children = [new Text(ShellLocalization.T(locale, "dialog.profile.submit"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }
}
