using System.Globalization;
using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using ArcBadge = AwA.Arc.Badge;
using ArcButton = AwA.Arc.Button;
using ArcInput = AwA.Arc.Input;
using ArcSelect = AwA.Arc.Select;
using ArcSelectOption = AwA.Arc.SelectOption;
using ArcTooltip = AwA.Arc.Tooltip;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建桌面端“自动化任务中心”工作区视图（概览指标、轻量级本机定时任务列表与新建表单、历史运行回执列表及一键重跑）。
/// </summary>
internal static class AutomationPageView
{
    /// <summary>定时任务目标环境选择中表示“不限定默认环境（由脚本自行决定）”的占位值。</summary>
    public const string NoTargetProfileOptionValue = "__none__";

    /// <summary>
    /// 生成自动化任务中心页面节点树。
    /// </summary>
    /// <param name="locale">当前生效界面语言代码。</param>
    /// <param name="profiles">本地全部浏览器环境列表（用于定时任务目标选择与名称映射）。</param>
    /// <param name="schedules">已保存的本地定时任务列表。</param>
    /// <param name="runs">按时间倒序排列的最近运行回执列表。</param>
    /// <param name="showCreateForm">是否展开新建定时任务内联表单。</param>
    /// <param name="newName">新建任务名称输入值。</param>
    /// <param name="newScriptPath">新建任务脚本路径输入值。</param>
    /// <param name="newProfileId">新建任务目标环境选择值。</param>
    /// <param name="newTargetGroup">新建任务可选目标分组输入值（未选单环境时按分组或全量批量执行）。</param>
    /// <param name="newIntervalMinutes">新建任务轮询间隔分钟文本。</param>
    /// <param name="newHeadless">新建任务是否无头执行。</param>
    /// <param name="createError">新建表单校验或提交错误信息。</param>
    /// <param name="busy">是否正在执行保存、重跑或触发操作。</param>
    /// <param name="onRefresh">刷新任务与回执历史回调。</param>
    /// <param name="onToggleCreateForm">展开或收起新建定时任务表单回调。</param>
    /// <param name="onNewNameChanged">新建任务名称变更回调。</param>
    /// <param name="onNewScriptPathChanged">新建任务脚本路径变更回调。</param>
    /// <param name="onNewProfileChanged">新建任务目标环境变更回调。</param>
    /// <param name="onNewTargetGroupChanged">新建任务目标分组变更回调。</param>
    /// <param name="onNewIntervalChanged">新建任务间隔分钟变更回调。</param>
    /// <param name="onNewHeadlessChanged">新建任务无头开关变更回调。</param>
    /// <param name="onSubmitCreateSchedule">提交创建定时任务回调。</param>
    /// <param name="onRunScheduleNow">立即执行指定定时任务回调。</param>
    /// <param name="onToggleScheduleEnabled">启用或暂停定时任务回调。</param>
    /// <param name="onDeleteSchedule">删除定时任务回调。</param>
    /// <param name="onRerunReceipt">从历史回执一键重跑脚本回调。</param>
    /// <returns>自动化任务中心页面容器节点。</returns>
    public static Div Build(
        string locale,
        IReadOnlyList<BrowserProfile> profiles,
        IReadOnlyList<AutomationSchedule> schedules,
        IReadOnlyList<AutomationRunRecord> runs,
        bool showCreateForm,
        string newName,
        string newScriptPath,
        string newProfileId,
        string newTargetGroup,
        string newIntervalMinutes,
        bool newHeadless,
        string? createError,
        bool busy,
        Action onRefresh,
        Action<bool> onToggleCreateForm,
        Action<string> onNewNameChanged,
        Action<string> onNewScriptPathChanged,
        Action<string> onNewProfileChanged,
        Action<string> onNewTargetGroupChanged,
        Action<string> onNewIntervalChanged,
        Action<bool> onNewHeadlessChanged,
        Action onSubmitCreateSchedule,
        Action<AutomationSchedule> onRunScheduleNow,
        Action<AutomationSchedule, bool> onToggleScheduleEnabled,
        Action<AutomationSchedule> onDeleteSchedule,
        Action<AutomationRunRecord> onRerunReceipt)
    {
        var profileNameLookup = profiles.ToDictionary(p => p.Id, p => p.Name);
        var activeSchedules = schedules.Count(s => s.Enabled);
        var succeededRuns = runs.Count(r => r.Succeeded);
        var successRateText = runs.Count == 0
            ? "—"
            : $"{Math.Round((double)succeededRuns * 100.0 / runs.Count, 0).ToString("0", CultureInfo.InvariantCulture)}%";

        var pageChildren = new List<Node>
        {
            new Div
            {
                Class = "isles-page-header",
                Children =
                [
                    new Div
                    {
                        Class = "isles-page-title-group",
                        Children =
                        [
                            new Text(ShellLocalization.T(locale, "automation.title")) { Class = "isles-page-title" },
                            new Text(ShellLocalization.T(locale, "automation.subtitle")) { Class = "isles-page-subtitle" },
                        ],
                    },
                    new Div
                    {
                        Class = "isles-header-actions",
                        Children =
                        [
                            new ArcButton
                            {
                                Variant = ButtonVariant.Secondary,
                                Size = ControlSize.Small,
                                Disabled = busy,
                                OnClick = _ => onRefresh(),
                                Children =
                                [
                                    new Div
                                    {
                                        Class = "isles-btn-content",
                                        Children =
                                        [
                                            new Icon(ArcIcons.RefreshCw) { Size = "14px" },
                                            new Text(ShellLocalization.T(locale, "common.refresh")),
                                        ],
                                    },
                                ],
                            },
                            new ArcButton
                            {
                                Variant = ButtonVariant.Primary,
                                Size = ControlSize.Small,
                                Disabled = busy,
                                OnClick = _ => onToggleCreateForm(!showCreateForm),
                                Children =
                                [
                                    new Div
                                    {
                                        Class = "isles-btn-content",
                                        Children =
                                        [
                                            new Icon(ArcIcons.Plus) { Size = "15px" },
                                            new Text(ShellLocalization.T(locale, "automation.newScheduleBtn")),
                                        ],
                                    },
                                ],
                            },
                        ],
                    },
                ],
            },
            new Div
            {
                Class = "isles-metrics-row",
                Children =
                [
                    BuildMetricCard(ShellLocalization.T(locale, "automation.metric.runs"), runs.Count.ToString(CultureInfo.InvariantCulture)),
                    BuildMetricCard(ShellLocalization.T(locale, "automation.metric.successRate"), successRateText),
                    BuildMetricCard(ShellLocalization.T(locale, "automation.metric.activeSchedules"), $"{activeSchedules.ToString(CultureInfo.InvariantCulture)} / {schedules.Count.ToString(CultureInfo.InvariantCulture)}"),
                ],
            },
        };

        if (showCreateForm)
        {
            pageChildren.Add(BuildCreateScheduleCard(
                locale,
                profiles,
                newName,
                newScriptPath,
                newProfileId,
                newTargetGroup,
                newIntervalMinutes,
                newHeadless,
                createError,
                busy,
                () => onToggleCreateForm(false),
                onNewNameChanged,
                onNewScriptPathChanged,
                onNewProfileChanged,
                onNewTargetGroupChanged,
                onNewIntervalChanged,
                onNewHeadlessChanged,
                onSubmitCreateSchedule));
        }

        pageChildren.Add(BuildSchedulesCard(
            locale,
            schedules,
            profileNameLookup,
            busy,
            onRunScheduleNow,
            onToggleScheduleEnabled,
            onDeleteSchedule));

        pageChildren.Add(BuildReceiptsCard(
            locale,
            runs,
            busy,
            onRerunReceipt));

        return new Div
        {
            Class = "isles-page",
            Children = [.. pageChildren],
        };
    }

    /// <summary>构建单个概览指标卡片。</summary>
    /// <param name="label">指标标题。</param>
    /// <param name="value">指标数值文本。</param>
    /// <returns>卡片节点。</returns>
    private static Div BuildMetricCard(string label, string value) =>
        new()
        {
            Class = "isles-metric-card",
            Children =
            [
                new Text(label) { Class = "isles-metric-label" },
                new Text(value) { Class = "isles-metric-value" },
            ],
        };

    /// <summary>构建新建定时任务内联卡片表单。</summary>
    /// <param name="locale">界面语言代码。</param>
    /// <param name="profiles">可选环境列表。</param>
    /// <param name="name">任务名称。</param>
    /// <param name="scriptPath">脚本路径。</param>
    /// <param name="profileId">目标环境选择值。</param>
    /// <param name="targetGroup">目标分组名称。</param>
    /// <param name="intervalMinutes">间隔分钟文本。</param>
    /// <param name="headless">是否无头运行。</param>
    /// <param name="error">校验错误文本。</param>
    /// <param name="busy">是否繁忙。</param>
    /// <param name="onCancel">取消回调。</param>
    /// <param name="onNameChanged">名称变更回调。</param>
    /// <param name="onScriptPathChanged">脚本路径变更回调。</param>
    /// <param name="onProfileChanged">目标环境变更回调。</param>
    /// <param name="onTargetGroupChanged">目标分组变更回调。</param>
    /// <param name="onIntervalChanged">间隔变更回调。</param>
    /// <param name="onHeadlessChanged">无头开关变更回调。</param>
    /// <param name="onSubmit">保存提交回调。</param>
    /// <returns>新建任务卡片节点。</returns>
    private static Div BuildCreateScheduleCard(
        string locale,
        IReadOnlyList<BrowserProfile> profiles,
        string name,
        string scriptPath,
        string profileId,
        string targetGroup,
        string intervalMinutes,
        bool headless,
        string? error,
        bool busy,
        Action onCancel,
        Action<string> onNameChanged,
        Action<string> onScriptPathChanged,
        Action<string> onProfileChanged,
        Action<string> onTargetGroupChanged,
        Action<string> onIntervalChanged,
        Action<bool> onHeadlessChanged,
        Action onSubmit)
    {
        var profileOptions = new List<ArcSelectOption>
        {
            new(NoTargetProfileOptionValue, ShellLocalization.T(locale, "automation.schedule.noProfile"), null, null, true),
        };
        foreach (var p in profiles)
        {
            profileOptions.Add(new ArcSelectOption(p.Id.ToString("D"), p.Name, p.GroupName, null, true));
        }

        var fields = new List<Node>();
        if (!string.IsNullOrWhiteSpace(error))
        {
            fields.Add(new Text(error) { Class = "isles-dialog-error" });
        }

        fields.Add(new Div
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
                                new Text(ShellLocalization.T(locale, "automation.schedule.nameLabel")) { Class = "isles-field-label" },
                                new ArcInput
                                {
                                    Size = ControlSize.Medium,
                                    Placeholder = ShellLocalization.T(locale, "automation.schedule.namePlaceholder"),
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
                                new Text(ShellLocalization.T(locale, "automation.schedule.profileLabel")) { Class = "isles-field-label" },
                                new ArcSelect
                                {
                                    Size = ControlSize.Medium,
                                    Options = profileOptions,
                                    Value = string.IsNullOrWhiteSpace(profileId) ? NoTargetProfileOptionValue : profileId,
                                    ValueChanged = onProfileChanged,
                                },
                            ],
                        },
                    ],
                },
            ],
        });

        fields.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(ShellLocalization.T(locale, "automation.schedule.scriptLabel")) { Class = "isles-field-label" },
                new ArcInput
                {
                    Size = ControlSize.Medium,
                    Placeholder = ShellLocalization.T(locale, "automation.schedule.scriptPlaceholder"),
                    Value = scriptPath,
                    ValueChanged = onScriptPathChanged,
                },
            ],
        });

        fields.Add(new Div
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
                                new Text(ShellLocalization.T(locale, "automation.schedule.groupLabel")) { Class = "isles-field-label" },
                                new ArcInput
                                {
                                    Size = ControlSize.Medium,
                                    Placeholder = ShellLocalization.T(locale, "automation.schedule.groupPlaceholder"),
                                    Value = targetGroup,
                                    ValueChanged = onTargetGroupChanged,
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
                                new Text(ShellLocalization.T(locale, "automation.schedule.intervalLabel")) { Class = "isles-field-label" },
                                new ArcInput
                                {
                                    Size = ControlSize.Medium,
                                    Placeholder = "60",
                                    Value = intervalMinutes,
                                    ValueChanged = onIntervalChanged,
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
                                new Text(ShellLocalization.T(locale, "automation.schedule.headlessLabel")) { Class = "isles-field-label" },
                                new Div
                                {
                                    Class = "isles-segmented",
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = !headless ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                            OnClick = _ => onHeadlessChanged(false),
                                            Children = [new Text(ShellLocalization.T(locale, "automation.schedule.headed"))],
                                        },
                                        new Div
                                        {
                                            Class = headless ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                            OnClick = _ => onHeadlessChanged(true),
                                            Children = [new Text(ShellLocalization.T(locale, "automation.schedule.headless"))],
                                        },
                                    ],
                                },
                            ],
                        },
                    ],
                },
            ],
        });

        return new Div
        {
            Class = "isles-card",
            Children =
            [
                new Div
                {
                    Class = "isles-card-head",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-panel-title-wrap",
                            Children =
                            [
                                new Text(ShellLocalization.T(locale, "automation.schedule.createTitle")) { Class = "isles-panel-title" },
                                new Text(ShellLocalization.T(locale, "automation.schedule.createDesc")) { Class = "isles-panel-desc" },
                            ],
                        },
                    ],
                },
                new Div { Class = "isles-card-body isles-form", Children = [.. fields] },
                new Div
                {
                    Class = "isles-card-foot",
                    Children =
                    [
                        new Text(ShellLocalization.T(locale, "automation.schedule.createHint")) { Class = "isles-field-hint" },
                        new Div
                        {
                            Class = "isles-header-actions",
                            Children =
                            [
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    Disabled = busy,
                                    OnClick = _ => onCancel(),
                                    Children = [new Text(ShellLocalization.T(locale, "common.cancel"))],
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    Disabled = busy,
                                    OnClick = _ => onSubmit(),
                                    Children = [new Text(ShellLocalization.T(locale, "automation.schedule.saveBtn"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>构建本机定时任务列表卡片。</summary>
    /// <param name="locale">界面语言代码。</param>
    /// <param name="schedules">定时任务列表。</param>
    /// <param name="profileNames">环境 ID 到名称映射表。</param>
    /// <param name="busy">是否繁忙。</param>
    /// <param name="onRunNow">立即执行回调。</param>
    /// <param name="onToggleEnabled">启停切换回调。</param>
    /// <param name="onDelete">删除任务回调。</param>
    /// <returns>定时任务卡片节点。</returns>
    private static Div BuildSchedulesCard(
        string locale,
        IReadOnlyList<AutomationSchedule> schedules,
        Dictionary<Guid, string> profileNames,
        bool busy,
        Action<AutomationSchedule> onRunNow,
        Action<AutomationSchedule, bool> onToggleEnabled,
        Action<AutomationSchedule> onDelete)
    {
        var bodyChildren = new List<Node>();
        if (schedules.Count == 0)
        {
            bodyChildren.Add(new Text(ShellLocalization.T(locale, "automation.schedules.empty")) { Class = "isles-field-hint" });
        }
        else
        {
            foreach (var schedule in schedules)
            {
                var item = schedule;
                var profileDisplay = item.TargetProfileId is Guid pid && profileNames.TryGetValue(pid, out var pName)
                    ? pName
                    : (!string.IsNullOrWhiteSpace(item.TargetGroupName)
                        ? $"[{item.TargetGroupName}]"
                        : ShellLocalization.T(locale, "automation.schedule.noProfile"));
                var scriptDisplay = Path.GetFileName(item.ScriptPath);
                var lastRunDisplay = item.LastRunAtUtc is { } lastAt
                    ? lastAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                    : ShellLocalization.T(locale, "automation.schedule.neverRun");

                var titleBadges = new List<Node>
                {
                    new Text(item.Name) { Class = "isles-row-title" },
                    new ArcBadge
                    {
                        Variant = item.Enabled ? BadgeVariant.Success : BadgeVariant.Default,
                        ShowDot = true,
                        Children = [new Text(item.Enabled
                            ? ShellLocalization.Tf(locale, "automation.schedule.everyMin", item.IntervalMinutes)
                            : ShellLocalization.T(locale, "automation.schedule.paused"))],
                    },
                };

                if (item.LastRunSucceeded is bool lastOk)
                {
                    titleBadges.Add(new Text(lastOk
                        ? ShellLocalization.T(locale, "automation.status.ok")
                        : ShellLocalization.T(locale, "automation.status.fail"))
                    {
                        Class = lastOk ? "isles-health-ok" : "isles-health-fail",
                    });
                }

                var leftChildren = new List<Node>
                {
                    new Div { Class = "isles-row-title-line", Children = [.. titleBadges] },
                    new Text($"{scriptDisplay} · {profileDisplay} · {lastRunDisplay}") { Class = "isles-row-sub" },
                };

                if (!string.IsNullOrWhiteSpace(item.LastError) && item.LastRunSucceeded == false)
                {
                    leftChildren.Add(new Text(item.LastError) { Class = "isles-auto-error" });
                }

                bodyChildren.Add(new Div
                {
                    Class = "isles-auto-row",
                    Children =
                    [
                        new Div { Class = "isles-auto-meta", Children = [.. leftChildren] },
                        new Div
                        {
                            Class = "isles-auto-actions",
                            Children =
                            [
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    Disabled = busy,
                                    OnClick = _ => onRunNow(item),
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-btn-content",
                                            Children =
                                            [
                                                new Icon(ArcIcons.Play) { Size = "13px" },
                                                new Text(ShellLocalization.T(locale, "automation.schedule.runNow")),
                                            ],
                                        },
                                    ],
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    Disabled = busy,
                                    OnClick = _ => onToggleEnabled(item, !item.Enabled),
                                    Children = [new Text(item.Enabled
                                        ? ShellLocalization.T(locale, "automation.schedule.disableBtn")
                                        : ShellLocalization.T(locale, "automation.schedule.enableBtn"))],
                                },
                                new ArcTooltip
                                {
                                    Content = ShellLocalization.T(locale, "common.delete"),
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-icon-btn isles-icon-btn-danger",
                                            OnClick = _ =>
                                            {
                                                if (!busy)
                                                {
                                                    onDelete(item);
                                                }
                                            },
                                            Children = [new Icon(ArcIcons.Trash2) { Size = "14px" }],
                                        },
                                    ],
                                },
                            ],
                        },
                    ],
                });
            }
        }

        return new Div
        {
            Class = "isles-card",
            Children =
            [
                new Div
                {
                    Class = "isles-card-head",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-panel-title-wrap",
                            Children =
                            [
                                new Text(ShellLocalization.T(locale, "automation.schedules.title")) { Class = "isles-panel-title" },
                                new Text(ShellLocalization.T(locale, "automation.schedules.desc")) { Class = "isles-panel-desc" },
                            ],
                        },
                    ],
                },
                new Div { Class = "isles-card-body isles-form", Children = [.. bodyChildren] },
            ],
        };
    }

    /// <summary>构建最近自动化运行回执历史卡片。</summary>
    /// <param name="locale">界面语言代码。</param>
    /// <param name="runs">运行回执列表。</param>
    /// <param name="busy">是否繁忙。</param>
    /// <param name="onRerun">一键重跑回调。</param>
    /// <returns>回执历史卡片节点。</returns>
    private static Div BuildReceiptsCard(
        string locale,
        IReadOnlyList<AutomationRunRecord> runs,
        bool busy,
        Action<AutomationRunRecord> onRerun)
    {
        var bodyChildren = new List<Node>();
        if (runs.Count == 0)
        {
            bodyChildren.Add(new Text(ShellLocalization.T(locale, "automation.history.empty")) { Class = "isles-field-hint" });
        }
        else
        {
            foreach (var run in runs)
            {
                var r = run;
                var scriptDisplay = string.IsNullOrWhiteSpace(r.ScriptPath)
                    ? r.RunId
                    : Path.GetFileName(r.ScriptPath);
                var kindLabel = string.Equals(r.Kind, "batch", StringComparison.OrdinalIgnoreCase)
                    ? ShellLocalization.T(locale, "automation.kind.batch")
                    : ShellLocalization.T(locale, "automation.kind.single");
                var timeDisplay = r.StartedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

                var badges = new List<Node>
                {
                    new Text(scriptDisplay) { Class = "isles-row-title" },
                    new Text(r.Succeeded
                        ? ShellLocalization.T(locale, "automation.status.ok")
                        : ShellLocalization.T(locale, "automation.status.fail"))
                    {
                        Class = r.Succeeded ? "isles-health-ok" : "isles-health-fail",
                    },
                    new Text(kindLabel) { Class = "isles-inline-tag" },
                };

                if (!string.IsNullOrWhiteSpace(r.Driver))
                {
                    badges.Add(new Text(r.Driver) { Class = "isles-inline-tag" });
                }

                if (r.ArtifactFiles.Count > 0)
                {
                    badges.Add(new Text(ShellLocalization.Tf(locale, "automation.history.artifacts", r.ArtifactFiles.Count)) { Class = "isles-inline-tag" });
                }

                var targetSummary = string.Equals(r.Kind, "batch", StringComparison.OrdinalIgnoreCase)
                    ? ShellLocalization.Tf(locale, "automation.history.batchSummary", r.SucceededProfiles, r.TotalProfiles)
                    : (r.ProfileName ?? r.ProfileId?.ToString("N")[..8] ?? "—");
                var metaText = $"{targetSummary} · {r.DurationMs.ToString(CultureInfo.InvariantCulture)} ms · {timeDisplay}";

                var leftChildren = new List<Node>
                {
                    new Div { Class = "isles-row-title-line", Children = [.. badges] },
                    new Text(metaText) { Class = "isles-row-sub" },
                };

                if (!string.IsNullOrWhiteSpace(r.ErrorMessage))
                {
                    leftChildren.Add(new Text(r.ErrorMessage) { Class = "isles-auto-error" });
                }

                var actionNodes = new List<Node>();
                var canRerun = !string.Equals(r.Kind, "batch", StringComparison.OrdinalIgnoreCase) &&
                    r.ProfileId.HasValue &&
                    !string.IsNullOrWhiteSpace(r.ScriptPath);
                if (canRerun)
                {
                    actionNodes.Add(new ArcButton
                    {
                        Variant = ButtonVariant.Secondary,
                        Size = ControlSize.Small,
                        Disabled = busy,
                        OnClick = _ => onRerun(r),
                        Children =
                        [
                            new Div
                            {
                                Class = "isles-btn-content",
                                Children =
                                [
                                    new Icon(ArcIcons.Play) { Size = "13px" },
                                    new Text(ShellLocalization.T(locale, "automation.history.rerunBtn")),
                                ],
                            },
                        ],
                    });
                }

                bodyChildren.Add(new Div
                {
                    Class = "isles-auto-row",
                    Children =
                    [
                        new Div { Class = "isles-auto-meta", Children = [.. leftChildren] },
                        new Div { Class = "isles-auto-actions", Children = [.. actionNodes] },
                    ],
                });
            }
        }

        return new Div
        {
            Class = "isles-card",
            Children =
            [
                new Div
                {
                    Class = "isles-card-head",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-panel-title-wrap",
                            Children =
                            [
                                new Text(ShellLocalization.T(locale, "automation.history.title")) { Class = "isles-panel-title" },
                                new Text(ShellLocalization.T(locale, "automation.history.desc")) { Class = "isles-panel-desc" },
                            ],
                        },
                    ],
                },
                new Div { Class = "isles-card-body isles-form", Children = [.. bodyChildren] },
            ],
        };
    }
}
