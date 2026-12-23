using AwA.Arc;
using AwAUI.UI;
using ArcButton = AwA.Arc.Button;
using ArcDialog = AwA.Arc.Dialog;
using ArcDialogContent = AwA.Arc.DialogContent;
using ArcDialogDescription = AwA.Arc.DialogDescription;
using ArcDialogTitle = AwA.Arc.DialogTitle;
using ArcInput = AwA.Arc.Input;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建“加密备份与恢复”模态对话框（支持导出或原子恢复口令加密 <c>.islesbackup</c> 归档）。
/// </summary>
internal static class WorkspaceBackupDialogView
{
    /// <summary>
    /// 生成加密备份与恢复模态对话框节点。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="open">是否打开弹窗。</param>
    /// <param name="importMode">为 <see langword="true"/> 表示恢复模式，否则为导出模式。</param>
    /// <param name="filePath">备份文件路径。</param>
    /// <param name="passphrase">加密/解密口令。</param>
    /// <param name="includePasswords">导出时是否包含代理密码。</param>
    /// <param name="error">错误提示文本。</param>
    /// <param name="busy">是否正在执行加解密与磁盘读写。</param>
    /// <param name="onOpenChanged">弹窗开关状态变化回调。</param>
    /// <param name="onModeChanged">切换导出/导入模式回调。</param>
    /// <param name="onFilePathChanged">文件路径变更回调。</param>
    /// <param name="onPassphraseChanged">口令输入变更回调。</param>
    /// <param name="onIncludePasswordsChanged">是否含代理密码开关回调。</param>
    /// <param name="onSubmit">执行导出或恢复回调。</param>
    /// <returns>模态对话框节点。</returns>
    public static ArcDialog Build(
        string locale,
        bool open,
        bool importMode,
        string filePath,
        string passphrase,
        bool includePasswords,
        string? error,
        bool busy,
        Action<bool> onOpenChanged,
        Action<bool> onModeChanged,
        Action<string> onFilePathChanged,
        Action<string> onPassphraseChanged,
        Action<bool> onIncludePasswordsChanged,
        Action onSubmit)
    {
        var bodyChildren = new List<Node>();
        if (!string.IsNullOrWhiteSpace(error))
        {
            bodyChildren.Add(new Text(error) { Class = "isles-dialog-error" });
        }

        bodyChildren.Add(new Div
        {
            Class = "isles-segmented",
            Children =
            [
                new Div
                {
                    Class = !importMode ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                    OnClick = _ => onModeChanged(false),
                    Children =
                    [
                        new Icon(ArcIcons.Download) { Size = "13px" },
                        new Text(ShellLocalization.T(locale, "dialog.backup.tabExport")),
                    ],
                },
                new Div
                {
                    Class = importMode ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                    OnClick = _ => onModeChanged(true),
                    Children =
                    [
                        new Icon(ArcIcons.Upload) { Size = "13px" },
                        new Text(ShellLocalization.T(locale, "dialog.backup.tabImport")),
                    ],
                },
            ],
        });

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(ShellLocalization.T(locale, importMode ? "dialog.backup.pathLabelImport" : "dialog.backup.pathLabelExport")) { Class = "isles-field-label" },
                new ArcInput
                {
                    Size = ControlSize.Medium,
                    Placeholder = ShellLocalization.T(locale, "dialog.backup.pathPlaceholder"),
                    Value = filePath,
                    ValueChanged = onFilePathChanged,
                },
            ],
        });

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(ShellLocalization.T(locale, "dialog.backup.passphraseLabel")) { Class = "isles-field-label" },
                new ArcInput
                {
                    Size = ControlSize.Medium,
                    InputType = "password",
                    Placeholder = ShellLocalization.T(locale, "dialog.backup.passphrasePlaceholder"),
                    Value = passphrase,
                    ValueChanged = onPassphraseChanged,
                },
            ],
        });

        if (!importMode)
        {
            bodyChildren.Add(new Div
            {
                Class = "isles-field",
                Children =
                [
                    new Text(ShellLocalization.T(locale, "dialog.backup.includeSecretsLabel")) { Class = "isles-field-label" },
                    new Div
                    {
                        Class = "isles-segmented",
                        Children =
                        [
                            new Div
                            {
                                Class = includePasswords ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                OnClick = _ => onIncludePasswordsChanged(true),
                                Children = [new Text(ShellLocalization.T(locale, "dialog.backup.includeSecretsOn"))],
                            },
                            new Div
                            {
                                Class = !includePasswords ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                OnClick = _ => onIncludePasswordsChanged(false),
                                Children = [new Text(ShellLocalization.T(locale, "dialog.backup.includeSecretsOff"))],
                            },
                        ],
                    },
                ],
            });
        }

        bodyChildren.Add(new Text(ShellLocalization.T(locale, importMode ? "dialog.backup.hintImport" : "dialog.backup.hintExport")) { Class = "isles-field-hint" });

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
                                        new ArcDialogTitle { Children = [new Text(ShellLocalization.T(locale, "dialog.backup.title"))] },
                                        new ArcDialogDescription { Children = [new Text(ShellLocalization.T(locale, "dialog.backup.desc"))] },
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
                                    Children = [new Text(ShellLocalization.T(locale, importMode ? "dialog.backup.submitImport" : "dialog.backup.submitExport"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }
}
