using System.Globalization;
using AwA.Arc;
using AwAUI.Platform;
using AwAUI.UI;
using IslesBrowser.Core.Agent;
using ArcButton = AwA.Arc.Button;
using ArcDialog = AwA.Arc.Dialog;
using ArcDialogContent = AwA.Arc.DialogContent;
using ArcDialogDescription = AwA.Arc.DialogDescription;
using ArcDialogTitle = AwA.Arc.DialogTitle;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建 Agent 高危动作人工审批模态对话框：
/// 强制遵循默认拒绝原则（默认焦点落在“拒绝”按钮、Escape/关闭均按拒绝处理、按审批代次重建确认按钮并拦截长按重复键误批）。
/// </summary>
internal static class AgentApprovalDialogView
{
    /// <summary>
    /// 生成高危动作审批模态弹窗节点。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="pending">当前待审批动作快照；为空时弹窗关闭。</param>
    /// <param name="profileName">目标浏览器环境显示名称。</param>
    /// <param name="rejectButtonRef">默认拒绝按钮引用（用于打开与代次变更时强制聚焦安全按钮）。</param>
    /// <param name="onReject">用户拒绝或关闭弹窗回调（参数为 <c>RunId</c> 与审批代次）。</param>
    /// <param name="onApprove">用户针对当前快照代次明确批准回调（参数为 <c>RunId</c> 与审批代次）。</param>
    /// <returns>模态对话框节点。</returns>
    public static ArcDialog Build(
        string locale,
        AgentPendingApproval? pending,
        string profileName,
        Ref<Element>? rejectButtonRef,
        Action<Guid, long> onReject,
        Action<Guid, long> onApprove)
    {
        var open = pending is not null;
        var runId = pending?.RunId ?? Guid.Empty;
        var generation = pending?.ApprovalGeneration ?? 0L;

        Action<KeyEvent> suppressRepeatActivation = static e =>
        {
            if (e.IsRepeat && DeleteProxyDialogView.IsActivationKey(e))
            {
                e.PreventDefault();
            }
        };

        // 对“批准执行”按钮额外拦截未明确点击前的 Enter/Space 自动重复与误触，确保必须主动确认。
        Action<KeyEvent> suppressApproveEnter = static e =>
        {
            if (e.IsRepeat ||
                e.PhysicalKey is PhysicalKey.Enter or PhysicalKey.NumpadEnter ||
                string.Equals(e.Key, "Enter", StringComparison.OrdinalIgnoreCase))
            {
                e.PreventDefault();
            }
        };

        var detailChildren = new List<Node>();
        if (pending is not null)
        {
            detailChildren.Add(BuildDetailRow(ShellLocalization.T(locale, "agent.approval.profileLabel"), profileName));
            detailChildren.Add(BuildDetailRow(ShellLocalization.T(locale, "agent.approval.originLabel"), string.IsNullOrWhiteSpace(pending.InitialOrigin) ? "-" : pending.InitialOrigin, breakLongValue: true));
            detailChildren.Add(BuildDetailRow(ShellLocalization.T(locale, "agent.approval.toolLabel"), DescribeTool(locale, pending)));
            if (!string.IsNullOrWhiteSpace(pending.ActionDetail))
            {
                detailChildren.Add(BuildDetailRow(ShellLocalization.T(locale, "agent.approval.detailLabel"), pending.ActionDetail, breakLongValue: true));
            }

            if (!string.IsNullOrWhiteSpace(pending.DestinationUrl))
            {
                var destination = string.IsNullOrWhiteSpace(pending.HttpMethod)
                    ? pending.DestinationUrl
                    : $"{pending.HttpMethod.Trim().ToUpperInvariant()} {pending.DestinationUrl}";
                detailChildren.Add(BuildDetailRow(ShellLocalization.T(locale, "agent.approval.destinationLabel"), destination, breakLongValue: true));
            }
            else if (!string.IsNullOrWhiteSpace(pending.TargetDescription))
            {
                // 有实际请求地址时，“操作对象”就是同一个地址，不重复显示。
                detailChildren.Add(BuildDetailRow(ShellLocalization.T(locale, "agent.approval.targetLabel"), pending.TargetDescription, breakLongValue: true));
            }

            detailChildren.Add(new Text(DescribeReason(locale, pending)) { Class = "isles-dialog-error" });
            detailChildren.Add(new Text(ShellLocalization.T(locale, "agent.approval.defaultRejectHint")) { Class = "isles-field-hint" });
        }

        return new ArcDialog
        {
            Open = open,
            OpenChanged = nextOpen =>
            {
                if (!nextOpen && pending is not null)
                {
                    onReject(runId, generation);
                }
            },
            Modal = true,
            Children =
            [
                new ArcDialogContent
                {
                    ShowCloseButton = false,
                    Class = "isles-dialog-card p-0 gap-0 max-w-[520px] overflow-hidden",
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
                                        new ArcDialogTitle { Children = [new Text(ShellLocalization.T(locale, "agent.approval.title"))] },
                                        new ArcDialogDescription { Children = [new Text(ShellLocalization.T(locale, "agent.approval.desc"))] },
                                    ],
                                },
                                DialogCloseButton.Build(locale, () =>
                                {
                                    if (pending is not null)
                                    {
                                        onReject(runId, generation);
                                    }
                                }),
                            ],
                        },
                        new Div
                        {
                            Class = "isles-dialog-body isles-approval-body",
                            Children = [.. detailChildren],
                        },
                        new Div
                        {
                            Class = "isles-dialog-foot",
                            OnKeyDownCapture = suppressRepeatActivation,
                            Children =
                            [
                                new ArcButton
                                {
                                    Key = $"agent-reject-{generation.ToString(CultureInfo.InvariantCulture)}",
                                    Ref = rejectButtonRef,
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    Rest = new AttributeDictionary { ["onkeydown"] = suppressRepeatActivation },
                                    OnClick = _ =>
                                    {
                                        if (pending is not null)
                                        {
                                            onReject(runId, generation);
                                        }
                                    },
                                    Children = [new Text(ShellLocalization.T(locale, "agent.approval.rejectBtn"))],
                                },
                                new ArcButton
                                {
                                    Key = $"agent-approve-{generation.ToString(CultureInfo.InvariantCulture)}",
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    Rest = new AttributeDictionary { ["onkeydown"] = suppressApproveEnter },
                                    OnClick = _ =>
                                    {
                                        if (pending is not null)
                                        {
                                            onApprove(runId, generation);
                                        }
                                    },
                                    Children = [new Text(ShellLocalization.T(locale, "agent.approval.approveBtn"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>把工具名称换成用户看得懂的动作说明；没有对应说明时原样显示。</summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="pending">待审批动作。</param>
    /// <returns>动作说明。</returns>
    private static string DescribeTool(string locale, AgentPendingApproval pending)
    {
        var key = pending.ToolName switch
        {
            "click" => "agent.approval.tool.click",
            "double_click" => "agent.approval.tool.doubleClick",
            "submit_form" => "agent.approval.tool.submitForm",
            "type" => "agent.approval.tool.type",
            "press_key" => "agent.approval.tool.pressKey",
            "select_option" => "agent.approval.tool.selectOption",
            "handle_dialog" => "agent.approval.tool.handleDialog",
            "navigate" => "agent.approval.tool.navigate",
            "new_tab" => "agent.approval.tool.newTab",
            "network_fetch_recheck" => "agent.approval.tool.request",
            _ => null,
        };
        return key is null ? pending.ToolName : ShellLocalization.T(locale, key);
    }

    /// <summary>说明为什么要确认：已知规则用本地化说明，有任何一条不认识时改为显示引擎给出的原因，避免漏掉信息。</summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="pending">待审批动作。</param>
    /// <returns>需要确认的原因。</returns>
    private static string DescribeReason(string locale, AgentPendingApproval pending)
    {
        var reasons = new List<string>();
        foreach (var ruleId in pending.MatchedRuleIds)
        {
            var key = ruleId switch
            {
                RiskPolicyTable.PaymentRuleId => "agent.approval.reason.payment",
                "risk.destructive.action" => "agent.approval.reason.destructive",
                "risk.publish.submit" => "agent.approval.reason.publish",
                "risk.auth.credential" => "agent.approval.reason.credential",
                "post.cross_origin.non_idempotent" => "agent.approval.reason.crossSite",
                "post.sensitive.non_idempotent" => "agent.approval.reason.sensitiveRequest",
                "post.unexpected_download" => "agent.approval.reason.download",
                "focus.unidentified" => "agent.approval.reason.unknownTarget",
                "manifest.tier2.default" => "agent.approval.reason.always",
                _ => null,
            };
            if (key is null)
            {
                return pending.Reason;
            }

            reasons.Add(ShellLocalization.T(locale, key));
        }

        return reasons.Count == 0 ? pending.Reason : string.Join(' ', reasons);
    }

    /// <summary>构建单行键值审计摘要行。</summary>
    /// <param name="label">字段标题。</param>
    /// <param name="value">字段内容。</param>
    /// <param name="breakLongValue">是否允许在任意字符处折行（用于无空格的长 URL，避免溢出弹窗被裁掉关键路径）。</param>
    /// <returns>行节点。</returns>
    private static Div BuildDetailRow(string label, string value, bool breakLongValue = false) =>
        new()
        {
            Class = "isles-kv-row",
            Children =
            [
                new Text(label) { Class = "isles-kv-key" },
                new Text(value) { Class = breakLongValue ? "isles-kv-val isles-kv-val-break" : "isles-kv-val" },
            ],
        };
}
