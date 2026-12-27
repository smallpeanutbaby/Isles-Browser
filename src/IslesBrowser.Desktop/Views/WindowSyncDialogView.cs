using System.Globalization;
using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Runtime;
using ArcButton = AwA.Arc.Button;
using ArcDialog = AwA.Arc.Dialog;
using ArcDialogContent = AwA.Arc.DialogContent;
using ArcDialogDescription = AwA.Arc.DialogDescription;
using ArcDialogTitle = AwA.Arc.DialogTitle;
using ArcInput = AwA.Arc.Input;
using ArcSelect = AwA.Arc.Select;
using ArcSelectOption = AwA.Arc.SelectOption;
using ArcStatusDot = AwA.Arc.StatusDot;
using ClickArea = AwAUI.UI.Button;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建“多窗口受控 CDP 同步器”模态对话框：允许从当前运行中且启用本地 CDP 的环境里选定 1 个主控窗口与
/// 多个从属窗口，配置 CSPRNG 拟人随机抖动区间并启停多窗口动作广播（零全局 Win32 钩子）。
/// </summary>
internal static class WindowSyncDialogView
{
    /// <summary>
    /// 生成多窗口受控 CDP 同步模态对话框节点。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="open">是否打开弹窗。</param>
    /// <param name="profiles">全部环境列表（用于解析显示名）。</param>
    /// <param name="runningSessions">当前运行中会话字典。</param>
    /// <param name="status">同步器实时运行状态。</param>
    /// <param name="selectedMasterId">当前选中的主控环境 ID 文本。</param>
    /// <param name="selectedFollowerIds">当前勾选的从属环境 ID 集合。</param>
    /// <param name="jitterMinText">拟人抖动下限毫秒输入文本。</param>
    /// <param name="jitterMaxText">拟人抖动上限毫秒输入文本。</param>
    /// <param name="error">错误提示文本。</param>
    /// <param name="busy">是否正在执行启停操作。</param>
    /// <param name="onOpenChanged">弹窗开关状态变化回调。</param>
    /// <param name="onMasterChanged">主控环境选择变更回调。</param>
    /// <param name="onToggleFollower">切换单个从属环境勾选回调。</param>
    /// <param name="onJitterMinChanged">抖动下限输入变更回调。</param>
    /// <param name="onJitterMaxChanged">抖动上限输入变更回调。</param>
    /// <param name="onStart">启动同步回调。</param>
    /// <param name="onStop">停止同步回调。</param>
    /// <returns>模态对话框节点。</returns>
    public static ArcDialog Build(
        string locale,
        bool open,
        IReadOnlyList<BrowserProfile> profiles,
        IReadOnlyDictionary<Guid, ProfileSessionInfo> runningSessions,
        WindowSyncStatus status,
        string selectedMasterId,
        IReadOnlySet<Guid> selectedFollowerIds,
        string jitterMinText,
        string jitterMaxText,
        string? error,
        bool busy,
        Action<bool> onOpenChanged,
        Action<string> onMasterChanged,
        Action<Guid> onToggleFollower,
        Action<string> onJitterMinChanged,
        Action<string> onJitterMaxChanged,
        Action onStart,
        Action onStop)
    {
        var profileNames = profiles.ToDictionary(p => p.Id, p => p.Name);
        var cdpSessions = runningSessions.Values
            .Where(s => s.CdpPort.HasValue)
            .OrderBy(s => profileNames.GetValueOrDefault(s.ProfileId, s.ProfileId.ToString("N")[..8]), StringComparer.OrdinalIgnoreCase)
            .ToList();

        var masterOptions = new List<ArcSelectOption>(cdpSessions.Count);
        foreach (var s in cdpSessions)
        {
            var label = profileNames.GetValueOrDefault(s.ProfileId, s.ProfileId.ToString("N")[..8]);
            masterOptions.Add(new ArcSelectOption(
                s.ProfileId.ToString("D"),
                $"{label} (CDP :{s.CdpPort!.Value.ToString(CultureInfo.InvariantCulture)})",
                $"PID {s.ProcessId.ToString(CultureInfo.InvariantCulture)}",
                null,
                true));
        }

        var hasValidMaster = Guid.TryParse(selectedMasterId, out var parsedMasterId);
        if (!hasValidMaster)
        {
            parsedMasterId = Guid.Empty;
        }

        var bodyChildren = new List<Node>();
        if (!string.IsNullOrWhiteSpace(error))
        {
            bodyChildren.Add(new Text(error) { Class = "isles-dialog-error" });
        }

        bodyChildren.Add(new Div
        {
            Class = "isles-proxy-preview",
            Children =
            [
                new ArcStatusDot
                {
                    Tone = status.Active ? StatusDotTone.Success : StatusDotTone.Neutral,
                    Label = status.Active
                        ? ShellLocalization.Tf(locale, "dialog.sync.statusActive", status.FollowerProfileIds.Count, status.SyncedActionsCount)
                        : ShellLocalization.T(locale, "dialog.sync.statusIdle"),
                    ShowLabel = true,
                },
            ],
        });

        if (status.UnresponsiveProfileIds is { Count: > 0 } unresponsiveIds)
        {
            var names = string.Join(", ", unresponsiveIds.Select(id => profileNames.GetValueOrDefault(id, id.ToString("N")[..8])));
            bodyChildren.Add(new Text(ShellLocalization.Tf(locale, "dialog.sync.unresponsive", names)) { Class = "isles-field-hint" });
        }

        if (cdpSessions.Count < 2)
        {
            bodyChildren.Add(new Text(ShellLocalization.T(locale, "dialog.sync.needTwoCdp")) { Class = "isles-field-hint" });
        }
        else
        {
            bodyChildren.Add(new Div
            {
                Class = "isles-field",
                Children =
                [
                    new Text(ShellLocalization.T(locale, "dialog.sync.masterLabel")) { Class = "isles-field-label" },
                    new ArcSelect
                    {
                        Size = ControlSize.Medium,
                        Options = masterOptions,
                        Value = selectedMasterId,
                        ValueChanged = onMasterChanged,
                        Placeholder = ShellLocalization.T(locale, "dialog.sync.masterPlaceholder"),
                    },
                ],
            });

            var followerNodes = new List<Node>();
            foreach (var session in cdpSessions)
            {
                if (session.ProfileId == parsedMasterId)
                {
                    continue;
                }

                var fid = session.ProfileId;
                var isChecked = selectedFollowerIds.Contains(fid);
                var name = profileNames.GetValueOrDefault(fid, fid.ToString("N")[..8]);
                followerNodes.Add(new ClickArea
                {
                    Class = isChecked ? "isles-click isles-sync-follower-row isles-sync-follower-checked" : "isles-click isles-sync-follower-row",
                    OnClick = _ => onToggleFollower(fid),
                    Children =
                    [
                        new Div
                        {
                            Class = isChecked ? "isles-checkbox isles-checkbox-checked" : "isles-checkbox",
                            Children = isChecked ? [new Text("✓") { Class = "isles-checkbox-mark" }] : [],
                        },
                        new Text(name) { Class = "isles-row-title" },
                    ],
                });
            }

            bodyChildren.Add(new Div
            {
                Class = "isles-field",
                Children =
                [
                    new Text(ShellLocalization.T(locale, "dialog.sync.followersLabel")) { Class = "isles-field-label" },
                    new Div { Class = "isles-sync-followers-list", Children = [.. followerNodes] },
                ],
            });

            bodyChildren.Add(new Div
            {
                Class = "isles-form-row",
                Children =
                [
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
                                    new Text(ShellLocalization.T(locale, "dialog.sync.jitterMinLabel")) { Class = "isles-field-label" },
                                    new ArcInput
                                    {
                                        Size = ControlSize.Medium,
                                        Placeholder = "20",
                                        Value = jitterMinText,
                                        ValueChanged = onJitterMinChanged,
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
                                    new Text(ShellLocalization.T(locale, "dialog.sync.jitterMaxLabel")) { Class = "isles-field-label" },
                                    new ArcInput
                                    {
                                        Size = ControlSize.Medium,
                                        Placeholder = "120",
                                        Value = jitterMaxText,
                                        ValueChanged = onJitterMaxChanged,
                                    },
                                ],
                            },
                        ],
                    },
                ],
            });
        }

        var footButtons = new List<Node>
        {
            new ArcButton
            {
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                OnClick = _ => onOpenChanged(false),
                Children = [new Text(ShellLocalization.T(locale, "common.cancel"))],
            },
        };

        if (status.Active)
        {
            footButtons.Add(new ArcButton
            {
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                Disabled = busy,
                OnClick = _ => onStop(),
                Children = [new Text(ShellLocalization.T(locale, "dialog.sync.stopBtn"))],
            });
        }

        footButtons.Add(new ArcButton
        {
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Disabled = busy || cdpSessions.Count < 2 || parsedMasterId == Guid.Empty || selectedFollowerIds.Count == 0,
            OnClick = _ => onStart(),
            Children = [new Text(ShellLocalization.T(locale, "dialog.sync.startBtn"))],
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
                    Class = "isles-dialog-card p-0 gap-0 max-w-[540px] overflow-hidden",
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
                                        new ArcDialogTitle { Children = [new Text(ShellLocalization.T(locale, "dialog.sync.title"))] },
                                        new ArcDialogDescription { Children = [new Text(ShellLocalization.T(locale, "dialog.sync.desc"))] },
                                    ],
                                },
                                DialogCloseButton.Build(locale, () => onOpenChanged(false)),
                            ],
                        },
                        new Div { Class = "isles-dialog-body isles-form", Children = [.. bodyChildren] },
                        new Div { Class = "isles-dialog-foot", Children = [.. footButtons] },
                    ],
                },
            ],
        };
    }
}
