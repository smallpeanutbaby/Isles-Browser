using System.Globalization;
using AwA.Arc;
using AwAUI.Svg;
using AwAUI.UI;
using IslesBrowser.Core;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Desktop.Localization;
using ArcStatusDot = AwA.Arc.StatusDot;
using ArcTooltip = AwA.Arc.Tooltip;
using ClickArea = AwAUI.UI.Button;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建桌面端左侧边栏（低噪深邃纵向锚点）：
/// 顶部品牌标识 + 无白框「+ 新增任务 (Ctrl+N)」按钮、层级清晰的导航菜单（自动化、环境管理、代理池、
/// 带缩进导轨线的可折叠「AI 配置」子菜单、设置）、近期任务历史列表以及轻量无框底部状态栏。
/// </summary>
internal static class ShellSidebar
{
    /// <summary>任务列表收起时显示的最近任务条数。</summary>
    private const int CollapsedRunCount = 12;

    /// <summary>悬停提示中任务目标的最大字符数。</summary>
    private const int TooltipGoalLength = 200;

    /// <summary>
    /// 生成左侧边栏容器节点。
    /// </summary>
    /// <param name="locale">当前生效的界面语言代码。</param>
    /// <param name="activeSection">当前激活的导航分区。</param>
    /// <param name="isDark">当前是否为深色主题。</param>
    /// <param name="profileCount">本地环境数量。</param>
    /// <param name="proxyCount">本地代理数量。</param>
    /// <param name="activeScheduleCount">已启用的自动化定时任务数量。</param>
    /// <param name="activeAgentRunCount">当前运行或待审批的 Agent 任务数量。</param>
    /// <param name="kernel">当前探测到的内核元数据；未配置时为 <see langword="null"/>。</param>
    /// <param name="onNavigate">切换导航分区的回调。</param>
    /// <param name="onCycleLanguage">快捷切换语言的回调。</param>
    /// <param name="onToggleTheme">切换深浅色主题的回调。</param>
    /// <param name="modelCount">已配置 AI 模型数量。</param>
    /// <param name="skillCount">已保存技能数量。</param>
    /// <param name="aiMenuExpanded">「AI 配置」子菜单是否展开。</param>
    /// <param name="recentRuns">近期 Agent 任务历史列表（展示在侧栏底部「任务」区域）。</param>
    /// <param name="activeRunId">当前选中的历史任务 ID。</param>
    /// <param name="onNewTask">点击「+ 新增任务」回调。</param>
    /// <param name="onToggleAiMenu">展开/折叠「AI 配置」子菜单回调。</param>
    /// <param name="onSelectRun">点击侧栏历史任务回调。</param>
    /// <param name="onOpenKernelSettings">点击底部内核状态条直达内核设置页回调。</param>
    /// <param name="operatorCount">已配置 AI 供应商数量。</param>
    /// <param name="showAllRuns">任务列表是否显示全部记录；否则只显示最近若干条。</param>
    /// <param name="onToggleShowAllRuns">点击「查看全部 / 收起」回调；为空时不显示该入口。</param>
    /// <param name="onClearRuns">点击「清除历史任务」回调；为空或没有已结束任务时不显示该入口。</param>
    /// <returns>侧边栏容器节点。</returns>
    public static Div Build(
        string locale,
        NavSection activeSection,
        bool isDark,
        int profileCount,
        int proxyCount,
        int activeScheduleCount,
        int activeAgentRunCount,
        KernelInfo? kernel,
        Action<NavSection> onNavigate,
        Action<string> onCycleLanguage,
        Action<bool> onToggleTheme,
        int modelCount = 0,
        int skillCount = 0,
        bool aiMenuExpanded = true,
        IReadOnlyList<AgentRun>? recentRuns = null,
        Guid? activeRunId = null,
        Action? onNewTask = null,
        Action? onToggleAiMenu = null,
        Action<AgentRun>? onSelectRun = null,
        Action? onOpenKernelSettings = null,
        int operatorCount = 0,
        bool showAllRuns = false,
        Action? onToggleShowAllRuns = null,
        Action? onClearRuns = null)
    {
        var descriptor = AppLocalizer.GetDescriptor(locale);
        var isNewTaskActive = activeSection == NavSection.Agent && !activeRunId.HasValue;
        var runsList = recentRuns ?? [];

        var navItems = new List<Node>
        {
            BuildNavItem(ShellLocalization.T(locale, "nav.automation"), ArcIcons.Clock, NavSection.Automation, activeSection, activeScheduleCount > 0 ? activeScheduleCount.ToString(CultureInfo.InvariantCulture) : null, onNavigate),
            BuildNavItem(ShellLocalization.T(locale, "nav.profiles"), ArcIcons.Globe, NavSection.Profiles, activeSection, profileCount > 0 ? profileCount.ToString(CultureInfo.InvariantCulture) : null, onNavigate),
            BuildNavItem(ShellLocalization.T(locale, "nav.proxies"), ArcIcons.Server, NavSection.Proxies, activeSection, proxyCount > 0 ? proxyCount.ToString(CultureInfo.InvariantCulture) : null, onNavigate),
            new ClickArea
            {
                Class = activeSection is NavSection.AgentOperators or NavSection.AgentModels or NavSection.AgentSkills or NavSection.AgentPlugins
                    ? "isles-click isles-nav-item isles-nav-group-active"
                    : "isles-click isles-nav-item",
                Attributes = { ["aria-expanded"] = aiMenuExpanded ? "true" : "false" },
                OnClick = _ =>
                {
                    if (onToggleAiMenu is not null)
                    {
                        onToggleAiMenu();
                    }
                    else
                    {
                        onNavigate(NavSection.AgentOperators);
                    }
                },
                Children =
                [
                    new Div
                    {
                        Class = "isles-nav-left",
                        Children =
                        [
                            new Icon(ArcIcons.Layers) { Size = "15px" },
                            new Text(ShellLocalization.T(locale, "nav.aiConfigGroup")) { Class = "isles-nav-label" },
                        ],
                    },
                    new Div
                    {
                        Class = "isles-nav-chevron",
                        Children = [new Icon(aiMenuExpanded ? ArcIcons.ChevronDown : ArcIcons.ChevronRight) { Size = "13px" }],
                    },
                ],
            },
        };

        if (aiMenuExpanded)
        {
            navItems.Add(new Div
            {
                Class = "isles-nav-sublist",
                Children =
                [
                    BuildSubNavItem(
                        ShellLocalization.T(locale, "nav.agentOperators"),
                        NavSection.AgentOperators,
                        activeSection,
                        operatorCount > 0 ? operatorCount.ToString(CultureInfo.InvariantCulture) : null,
                        onNavigate),
                    BuildSubNavItem(
                        ShellLocalization.T(locale, "nav.agentModels"),
                        NavSection.AgentModels,
                        activeSection,
                        modelCount > 0 ? modelCount.ToString(CultureInfo.InvariantCulture) : null,
                        onNavigate),
                    BuildSubNavItem(
                        ShellLocalization.T(locale, "nav.agentSkills"),
                        NavSection.AgentSkills,
                        activeSection,
                        skillCount > 0 ? skillCount.ToString(CultureInfo.InvariantCulture) : null,
                        onNavigate),
                    BuildSubNavItem(
                        ShellLocalization.T(locale, "nav.agentPlugins"),
                        NavSection.AgentPlugins,
                        activeSection,
                        null,
                        onNavigate),
                ],
            });
        }

        navItems.Add(BuildNavItem(ShellLocalization.T(locale, "nav.settings"), ArcIcons.Settings, NavSection.Settings, activeSection, null, onNavigate));

        var taskNodes = new List<Node>();
        if (runsList.Count == 0)
        {
            taskNodes.Add(new Text(ShellLocalization.T(locale, "sidebar.tasksEmpty")) { Class = "isles-sidebar-task-empty" });
        }
        else
        {
            // 收起时也保留仍在进行的旧任务，否则待审批的任务可能被藏起来。
            var visibleRuns = showAllRuns ? runsList : [.. runsList.Where((r, i) => i < CollapsedRunCount || IsActive(r.Status))];
            foreach (var run in visibleRuns)
            {
                var isSelected = activeSection == NavSection.Agent && activeRunId == run.Id;
                taskNodes.Add(BuildRunItem(locale, run, isSelected, () =>
                {
                    if (onSelectRun is not null)
                    {
                        onSelectRun(run);
                    }
                    else
                    {
                        onNavigate(NavSection.Agent);
                    }
                }));
            }
        }

        var taskHeadNodes = new List<Node>
        {
            new Text(ShellLocalization.T(locale, "sidebar.tasksTitle")) { Class = "isles-sidebar-section-label" },
        };
        if (onClearRuns is not null && runsList.Any(r => r.Status is AgentRunStatus.Completed or AgentRunStatus.Failed or AgentRunStatus.Cancelled))
        {
            taskHeadNodes.Add(new ArcTooltip
            {
                Content = ShellLocalization.T(locale, "sidebar.clearTasks"),
                Children =
                [
                    new ClickArea
                    {
                        Class = "isles-click isles-icon-btn",
                        AriaLabel = ShellLocalization.T(locale, "sidebar.clearTasks"),
                        OnClick = _ => onClearRuns(),
                        Children = [new Icon(ArcIcons.Trash2) { Size = "13px" }],
                    },
                ],
            });
        }

        var taskSectionNodes = new List<Node>
        {
            new Div { Class = "isles-sidebar-tasks-head", Children = [.. taskHeadNodes] },
            new Div
            {
                Class = "isles-sidebar-tasks-scroll",
                Children = [.. taskNodes],
            },
        };
        if (runsList.Count > CollapsedRunCount && onToggleShowAllRuns is not null)
        {
            taskSectionNodes.Add(new ClickArea
            {
                Class = "isles-click isles-sidebar-task-more",
                Attributes = { ["aria-expanded"] = showAllRuns ? "true" : "false" },
                OnClick = _ => onToggleShowAllRuns(),
                Children =
                [
                    new Text(showAllRuns
                        ? ShellLocalization.T(locale, "sidebar.tasksCollapse")
                        : ShellLocalization.Tf(locale, "sidebar.tasksShowAll", runsList.Count)),
                ],
            });
        }

        var newTaskHints = new List<Node>();
        if (activeAgentRunCount > 0)
        {
            newTaskHints.Add(new Text(activeAgentRunCount.ToString(CultureInfo.InvariantCulture))
            {
                Class = "isles-count-pill",
                AriaLabel = ShellLocalization.Tf(locale, "sidebar.activeRuns", activeAgentRunCount),
            });
        }

        newTaskHints.Add(new Text("Ctrl+N") { Class = "isles-shortcut-cap" });

        return new Div
        {
            Class = "isles-sidebar",
            Children =
            [
                new Div
                {
                    Class = "isles-sidebar-top",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-brand",
                            Attributes = { ["data-window-region"] = "drag" },
                            Children =
                            [
                                new Svg(isDark ? BrandAssets.DarkEmblem : BrandAssets.LightEmblem)
                                {
                                    Width = 28,
                                    Height = 28,
                                },
                                new Div
                                {
                                    Class = "isles-brand-text",
                                    Children =
                                    [
                                        new Text("Isles Browser") { Class = "isles-brand-title" },
                                        new Text(ShellLocalization.T(locale, "brand.subtitle")) { Class = "isles-brand-sub" },
                                    ],
                                },
                            ],
                        },
                        new ClickArea
                        {
                            Class = isNewTaskActive ? "isles-click isles-new-task-btn isles-new-task-btn-active" : "isles-click isles-new-task-btn",
                            OnClick = _ =>
                            {
                                if (onNewTask is not null)
                                {
                                    onNewTask();
                                }
                                else
                                {
                                    onNavigate(NavSection.Agent);
                                }
                            },
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-nav-left",
                                    Children =
                                    [
                                        new Icon(ArcIcons.Plus) { Size = "15px" },
                                        new Text(ShellLocalization.T(locale, "nav.newTask")) { Class = "isles-nav-label-active" },
                                    ],
                                },
                                new Div { Class = "isles-btn-content", Children = [.. newTaskHints] },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-nav",
                            Children = [.. navItems],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-sidebar-tasks",
                    Children = [.. taskSectionNodes],
                },
                new Div
                {
                    Class = "isles-sidebar-footer",
                    Children =
                    [
                        new ClickArea
                        {
                            Class = "isles-click isles-kernel-pill",
                            OnClick = _ =>
                            {
                                if (onOpenKernelSettings is not null)
                                {
                                    onOpenKernelSettings();
                                }
                                else
                                {
                                    onNavigate(NavSection.Settings);
                                }
                            },
                            Children =
                            [
                                new ArcStatusDot
                                {
                                    Tone = kernel is not null ? StatusDotTone.Success : StatusDotTone.Warning,
                                    Label = kernel is not null ? ShellLocalization.Tf(locale, "kernel.status.ready", kernel.Version) : ShellLocalization.T(locale, "kernel.status.missing"),
                                    ShowLabel = true,
                                },
                                new Text(kernel is not null ? ShellLocalization.T(locale, "kernel.action.ready") : ShellLocalization.T(locale, "kernel.action.configure")) { Class = "isles-kernel-action" },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-footer-row",
                            Children =
                            [
                                new Text($"v{ProductVersion.Current} · MIT") { Class = "isles-version-text" },
                                new Div
                                {
                                    Class = "isles-footer-actions",
                                    Children =
                                    [
                                        new ArcTooltip
                                        {
                                            Content = ShellLocalization.T(locale, "sidebar.switchLanguage"),
                                            Children =
                                            [
                                                new ClickArea
                                                {
                                                    Class = "isles-click isles-lang-btn",
                                                    AriaLabel = ShellLocalization.T(locale, "sidebar.switchLanguage"),
                                                    OnClick = _ => onCycleLanguage(AppLocalizer.GetNextLocaleCode(locale)),
                                                    Children =
                                                    [
                                                        new Icon(ArcIcons.Languages) { Size = "13px" },
                                                        new Text(descriptor.ShortLabel),
                                                    ],
                                                },
                                            ],
                                        },
                                        new ArcTooltip
                                        {
                                            Content = ShellLocalization.T(locale, "sidebar.switchTheme"),
                                            Children =
                                            [
                                                new ClickArea
                                                {
                                                    Class = "isles-click isles-theme-icon-btn",
                                                    AriaLabel = ShellLocalization.T(locale, "sidebar.switchTheme"),
                                                    OnClick = _ => onToggleTheme(!isDark),
                                                    Children = [new Icon(isDark ? ArcIcons.Sun : ArcIcons.Moon) { Size = "14px" }],
                                                },
                                            ],
                                        },
                                    ],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>判断任务是否仍在进行（含等待审批与已暂停）。</summary>
    /// <param name="status">任务状态。</param>
    /// <returns>仍在进行返回 <see langword="true"/>。</returns>
    private static bool IsActive(AgentRunStatus status) =>
        status is AgentRunStatus.Running or AgentRunStatus.WaitingApproval or AgentRunStatus.Paused;

    /// <summary>构建任务列表中的一行：进行中的任务除圆点外还写出状态，待审批最醒目。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="run">任务记录。</param>
    /// <param name="isSelected">是否为当前查看的任务。</param>
    /// <param name="onSelect">点击回调。</param>
    /// <returns>带悬停提示的任务行节点。</returns>
    private static ArcTooltip BuildRunItem(string locale, AgentRun run, bool isSelected, Action onSelect)
    {
        var statusText = AgentPageView.LocalizeRunStatus(locale, run.Status);
        var (tone, shape) = run.Status switch
        {
            AgentRunStatus.Running => (StatusDotTone.Info, StatusDotShape.Dot),
            AgentRunStatus.WaitingApproval => (StatusDotTone.Warning, StatusDotShape.Diamond),
            AgentRunStatus.Paused => (StatusDotTone.Neutral, StatusDotShape.Bar),
            AgentRunStatus.Completed => (StatusDotTone.Success, StatusDotShape.Dot),
            AgentRunStatus.Failed => (StatusDotTone.Danger, StatusDotShape.Dot),
            _ => (StatusDotTone.Neutral, StatusDotShape.Ring),
        };

        var children = new List<Node>
        {
            new ArcStatusDot { Tone = tone, Shape = shape, Label = statusText, ShowLabel = false },
            new Text(run.Goal) { Class = "isles-sidebar-task-title" },
        };
        if (IsActive(run.Status))
        {
            children.Add(new Text(statusText)
            {
                Class = run.Status == AgentRunStatus.WaitingApproval ? "isles-run-tag isles-run-tag-approval" : "isles-run-tag",
            });
        }

        var goal = run.Goal.Length > TooltipGoalLength ? run.Goal[..TooltipGoalLength] + "…" : run.Goal;
        return new ArcTooltip
        {
            Content = $"{statusText} · {goal}",
            Class = "isles-tip-wrap",
            Children =
            [
                new ClickArea
                {
                    Class = isSelected ? "isles-click isles-sidebar-task-item isles-sidebar-task-item-active" : "isles-click isles-sidebar-task-item",
                    Attributes = { ["aria-current"] = isSelected ? "true" : "false" },
                    OnClick = _ => onSelect(),
                    Children = [.. children],
                },
            ],
        };
    }

    /// <summary>构建单个一级导航项。</summary>
    /// <param name="label">导航项名称。</param>
    /// <param name="icon">Lucide 图标。</param>
    /// <param name="target">目标分区。</param>
    /// <param name="active">当前激活分区。</param>
    /// <param name="countBadge">可选计数徽标。</param>
    /// <param name="onNavigate">切换回调。</param>
    /// <returns>导航项节点。</returns>
    private static ClickArea BuildNavItem(
        string label,
        SvgDocument icon,
        NavSection target,
        NavSection active,
        string? countBadge,
        Action<NavSection> onNavigate)
    {
        var isActive = target == active;
        var children = new List<Node>
        {
            new Div
            {
                Class = "isles-nav-left",
                Children =
                [
                    new Icon(icon) { Size = "15px" },
                    new Text(label) { Class = isActive ? "isles-nav-label-active" : "isles-nav-label" },
                ],
            },
        };

        if (!string.IsNullOrEmpty(countBadge))
        {
            children.Add(new Text(countBadge) { Class = "isles-nav-count" });
        }

        return new ClickArea
        {
            Class = isActive ? "isles-click isles-nav-item isles-nav-item-active" : "isles-click isles-nav-item",
            Attributes = { ["aria-current"] = isActive ? "page" : "false" },
            OnClick = _ => onNavigate(target),
            Children = [.. children],
        };
    }

    /// <summary>构建「AI 配置」分组下的缩进二级导航项。</summary>
    /// <param name="label">子项名称。</param>
    /// <param name="target">目标分区。</param>
    /// <param name="active">当前激活分区。</param>
    /// <param name="countBadge">可选计数徽标。</param>
    /// <param name="onNavigate">切换回调。</param>
    /// <returns>二级导航项节点。</returns>
    private static ClickArea BuildSubNavItem(
        string label,
        NavSection target,
        NavSection active,
        string? countBadge,
        Action<NavSection> onNavigate)
    {
        var isActive = target == active;
        var children = new List<Node>
        {
            new Text(label) { Class = isActive ? "isles-nav-label-active" : "isles-nav-label" },
        };

        if (!string.IsNullOrEmpty(countBadge))
        {
            children.Add(new Text(countBadge) { Class = "isles-nav-count" });
        }

        return new ClickArea
        {
            Class = isActive ? "isles-click isles-nav-subitem isles-nav-item-active" : "isles-click isles-nav-subitem",
            Attributes = { ["aria-current"] = isActive ? "page" : "false" },
            OnClick = _ => onNavigate(target),
            Children = [.. children],
        };
    }
}
