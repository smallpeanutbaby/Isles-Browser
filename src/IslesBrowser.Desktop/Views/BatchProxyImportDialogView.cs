using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Transfer;
using ArcButton = AwA.Arc.Button;
using ArcDialog = AwA.Arc.Dialog;
using ArcDialogContent = AwA.Arc.DialogContent;
using ArcDialogDescription = AwA.Arc.DialogDescription;
using ArcDialogTitle = AwA.Arc.DialogTitle;
using ArcStatusDot = AwA.Arc.StatusDot;
using ArcTextarea = AwA.Arc.Textarea;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建“批量导入代理”模态对话框（支持多行代理实时统计与首条错误预览）。
/// </summary>
internal static class BatchProxyImportDialogView
{
    /// <summary>
    /// 生成批量导入代理模态对话框节点。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="open">是否打开弹窗。</param>
    /// <param name="rawText">多行代理原始输入文本。</param>
    /// <param name="error">错误提示文本。</param>
    /// <param name="busy">是否正在执行导入。</param>
    /// <param name="onOpenChanged">弹窗开关状态变化回调。</param>
    /// <param name="onRawTextChanged">多行文本变更回调。</param>
    /// <param name="onSubmit">确认导入回调。</param>
    /// <returns>模态对话框节点。</returns>
    public static ArcDialog Build(
        string locale,
        bool open,
        string rawText,
        string? error,
        bool busy,
        Action<bool> onOpenChanged,
        Action<string> onRawTextChanged,
        Action onSubmit)
    {
        var parsed = open && !string.IsNullOrEmpty(rawText)
            ? BatchProxyParser.ParseLines(rawText)
            : new BatchProxyParseResult([], [], 0);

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
                new Text(ShellLocalization.T(locale, "dialog.batchProxy.inputLabel")) { Class = "isles-field-label" },
                new ArcTextarea
                {
                    Rows = 7,
                    Placeholder = ShellLocalization.T(locale, "dialog.batchProxy.inputPlaceholder"),
                    Value = rawText,
                    ValueChanged = onRawTextChanged,
                },
            ],
        });

        if (parsed.ValidDrafts.Count > 0 || parsed.Errors.Count > 0)
        {
            var previewChildren = new List<Node>
            {
                new ArcStatusDot
                {
                    Tone = parsed.ValidDrafts.Count > 0 ? StatusDotTone.Success : StatusDotTone.Warning,
                    Label = ShellLocalization.Tf(locale, "dialog.batchProxy.previewSummary", parsed.ValidDrafts.Count),
                    ShowLabel = true,
                },
            };

            if (parsed.Errors.Count > 0)
            {
                previewChildren.Add(new Text(ShellLocalization.Tf(locale, "dialog.batchProxy.previewErrors", parsed.Errors.Count)) { Class = "isles-inline-tag" });
            }

            bodyChildren.Add(new Div { Class = "isles-proxy-preview", Children = [.. previewChildren] });

            if (parsed.Errors.Count > 0)
            {
                var first = parsed.Errors[0];
                bodyChildren.Add(new Text(ShellLocalization.Tf(locale, "dialog.batchProxy.firstError", first.LineNumber, first.RawLine)) { Class = "isles-batch-error-line" });
            }
        }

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
                                        new ArcDialogTitle { Children = [new Text(ShellLocalization.T(locale, "dialog.batchProxy.title"))] },
                                        new ArcDialogDescription { Children = [new Text(ShellLocalization.T(locale, "dialog.batchProxy.desc"))] },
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
                                    Disabled = busy || parsed.ValidDrafts.Count == 0,
                                    OnClick = _ => onSubmit(),
                                    Children = [new Text(ShellLocalization.T(locale, "dialog.batchProxy.submit"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }
}
