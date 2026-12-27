using System.Globalization;
using AwA.Arc;
using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.UI;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Environments;
using ArcBadge = AwA.Arc.Badge;
using ArcButton = AwA.Arc.Button;
using ArcInput = AwA.Arc.Input;
using ArcSelect = AwA.Arc.Select;
using ArcSelectOption = AwA.Arc.SelectOption;
using ArcStatusDot = AwA.Arc.StatusDot;
using ArcTextarea = AwA.Arc.Textarea;
using ArcTooltip = AwA.Arc.Tooltip;
using ClickArea = AwAUI.UI.Button;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建桌面端「新增任务 / AI Agent」居中极简主画布：
/// 空闲时呈现悬浮品牌徽章卡片（真实状态圆点）+ 问候语 + 一体化无框圆角指令输入框（可折叠域名白名单、无框 Ghost 工具条与圆形向上发送按钮），
/// 运行或查看历史任务时呈现居中实时思考流与语义操作步骤时间线。
/// </summary>
internal static class AgentPageView
{
    /// <summary>技能下拉框中表示未选中技能的哨兵值。</summary>
    private const string NoSkillSentinel = "__none__";

    /// <summary>
    /// 生成新增任务 / AI Agent 主画布节点树。
    /// </summary>
    /// <param name="locale">当前生效界面语言代码。</param>
    /// <param name="profiles">本地浏览器环境列表。</param>
    /// <param name="providers">已配置的 AI 模型 Provider 列表。</param>
    /// <param name="skills">已保存的 Agent 技能列表。</param>
    /// <param name="runs">近期任务运行记录列表。</param>
    /// <param name="selectedProfileId">当前选中的目标环境 ID 文本。</param>
    /// <param name="selectedProviderId">当前选中的 AI 模型 Provider ID 文本。</param>
    /// <param name="goalInput">自然语言任务目标输入文本。</param>
    /// <param name="allowedDomainsInput">允许域名白名单输入文本（逗号或换行分隔）。</param>
    /// <param name="allowAnyPublicDomains">是否显式放开任意公网域名（仍阻止私网/回环/元数据 SSRF）。</param>
    /// <param name="enableSidePanel">启动 Agent 受控环境时是否挂载零侵入浏览器内置侧边栏（形态 2）。</param>
    /// <param name="activeRunId">当前运行或选中的任务 ID。</param>
    /// <param name="activeRunStatus">当前任务运行状态。</param>
    /// <param name="liveThoughtBuffer">当前正在流式生成的思考/回复片段。</param>
    /// <param name="timelineSteps">当前展示的任务步骤审计明细列表。</param>
    /// <param name="selectedRunSummary">当前任务的最终总结或错误摘要。</param>
    /// <param name="isRunning">是否存在正在执行中的 Agent 任务。</param>
    /// <param name="hasKernel">本机是否已配置可用 Chromium 内核。</param>
    /// <param name="onSelectProfile">切换目标环境回调。</param>
    /// <param name="onSelectProvider">切换 AI 模型 Provider 回调。</param>
    /// <param name="onGoalChanged">自然语言目标变更回调。</param>
    /// <param name="onAllowedDomainsChanged">域名白名单输入变更回调。</param>
    /// <param name="onAllowAnyPublicToggled">放开公网域名开关变更回调。</param>
    /// <param name="onEnableSidePanelToggled">形态 2 浏览器内置侧边栏开关变更回调。</param>
    /// <param name="onStartRun">启动 Agent 任务回调。</param>
    /// <param name="onPauseRun">暂停并人工接管回调。</param>
    /// <param name="onResumeRun">恢复执行回调。</param>
    /// <param name="onCancelRun">取消任务回调。</param>
    /// <param name="onSaveSkill">将当前目标保存为技能回调。</param>
    /// <param name="onApplySkill">应用已有技能填充目标与域名白名单回调。</param>
    /// <param name="onOpenProviderSettings">跳转「模型配置」页面回调。</param>
    /// <param name="isDark">当前是否为深色主题（用于选择对应配色徽标）。</param>
    /// <param name="onNewTask">新建空白任务回调。</param>
    /// <param name="domainsExpanded">是否显式展开底部域名白名单轻量输入行。</param>
    /// <param name="onToggleDomainsExpanded">切换域名白名单行展开/折叠回调。</param>
    /// <param name="onOpenProfiles">尚无任何环境时，点击「暂无环境 · 去创建」跳转「环境管理」页面回调。</param>
    /// <param name="isPausing">是否已请求暂停、正在等当前步骤结束。</param>
    /// <returns>主画布节点。</returns>
    public static Div Build(
        string locale,
        IReadOnlyList<BrowserProfile> profiles,
        IReadOnlyList<AgentProviderConfig> providers,
        IReadOnlyList<AgentSkill> skills,
        IReadOnlyList<AgentRun> runs,
        string selectedProfileId,
        string selectedProviderId,
        string goalInput,
        string allowedDomainsInput,
        bool allowAnyPublicDomains,
        bool enableSidePanel,
        Guid? activeRunId,
        AgentRunStatus? activeRunStatus,
        string liveThoughtBuffer,
        IReadOnlyList<AgentRunStep> timelineSteps,
        string? selectedRunSummary,
        bool isRunning,
        bool hasKernel,
        Action<string> onSelectProfile,
        Action<string> onSelectProvider,
        Action<string> onGoalChanged,
        Action<string> onAllowedDomainsChanged,
        Action<bool> onAllowAnyPublicToggled,
        Action<bool> onEnableSidePanelToggled,
        Action onStartRun,
        Action onPauseRun,
        Action onResumeRun,
        Action onCancelRun,
        Action onSaveSkill,
        Action<AgentSkill> onApplySkill,
        Action onOpenProviderSettings,
        bool isDark = true,
        Action? onNewTask = null,
        bool domainsExpanded = false,
        Action? onToggleDomainsExpanded = null,
        Action? onOpenProfiles = null,
        bool isPausing = false)
    {
        var profileOptions = profiles
            .Select(p => new ArcSelectOption(p.Id.ToString("D"), p.Name, string.IsNullOrWhiteSpace(p.GroupName) ? p.Id.ToString("N")[..8] : p.GroupName, null, true))
            .ToList();

        var providerOptions = providers
            .Select(p => new ArcSelectOption(p.Id.ToString("D"), p.Model, p.Name, null, true))
            .ToList();

        var skillOptions = new List<ArcSelectOption>
        {
            new(NoSkillSentinel, ShellLocalization.T(locale, "agent.skillPickerDefault"), null, null, true),
        };
        foreach (var sk in skills)
        {
            skillOptions.Add(new ArcSelectOption(sk.Id.ToString("D"), sk.Name, sk.PromptTemplate.Length > 32 ? sk.PromptTemplate[..32] + "…" : sk.PromptTemplate, null, true));
        }

        var canStart = !isRunning &&
                       hasKernel &&
                       profiles.Count > 0 &&
                       providers.Count > 0 &&
                       !string.IsNullOrWhiteSpace(selectedProfileId) &&
                       !string.IsNullOrWhiteSpace(selectedProviderId) &&
                       !string.IsNullOrWhiteSpace(goalInput);

        var isPaused = activeRunStatus == AgentRunStatus.Paused;
        var selectedRun = activeRunId.HasValue ? runs.FirstOrDefault(r => r.Id == activeRunId.Value) : null;
        var hasConversation = selectedRun is not null ||
                              isRunning ||
                              timelineSteps.Count > 0 ||
                              !string.IsNullOrWhiteSpace(liveThoughtBuffer) ||
                              !string.IsNullOrWhiteSpace(selectedRunSummary);

        var composerNode = BuildUnifiedComposer(
            locale,
            profileOptions,
            providerOptions,
            skillOptions,
            skills,
            selectedProfileId,
            selectedProviderId,
            goalInput,
            allowedDomainsInput,
            allowAnyPublicDomains,
            enableSidePanel,
            domainsExpanded,
            canStart,
            isRunning,
            isPaused,
            isPausing,
            activeRunId.HasValue,
            onSelectProfile,
            onSelectProvider,
            onGoalChanged,
            onAllowedDomainsChanged,
            onAllowAnyPublicToggled,
            onEnableSidePanelToggled,
            onToggleDomainsExpanded,
            onStartRun,
            onPauseRun,
            onResumeRun,
            onCancelRun,
            onSaveSkill,
            onApplySkill,
            onOpenProviderSettings,
            onOpenProfiles);

        if (!hasConversation)
        {
            var isReady = hasKernel && providers.Count > 0;
            var readyLabel = !hasKernel
                ? ShellLocalization.T(locale, "agent.badge.needKernel")
                : providers.Count == 0
                    ? ShellLocalization.T(locale, "agent.badge.needModel")
                    : ShellLocalization.T(locale, "agent.badge.ready");

            return new Div
            {
                Class = "isles-agent-stage-center",
                Children =
                [
                    new Div
                    {
                        Class = "isles-agent-welcome-wrap",
                        Children =
                        [
                            new Div
                            {
                                Class = "isles-agent-greeting-row",
                                Children =
                                [
                                    new Div
                                    {
                                        Class = "isles-agent-avatar-card",
                                        Children =
                                        [
                                            new Div
                                            {
                                                Class = "isles-agent-avatar-logo",
                                                Children =
                                                [
                                                    new Svg(isDark ? BrandAssets.DarkEmblem : BrandAssets.LightEmblem)
                                                    {
                                                        Width = 34,
                                                        Height = 34,
                                                    },
                                                ],
                                            },
                                            new Text("Isles AI") { Class = "isles-agent-avatar-name" },
                                            new Div
                                            {
                                                Class = "isles-agent-avatar-status",
                                                Children =
                                                [
                                                    new ArcStatusDot
                                                    {
                                                        Tone = isReady ? StatusDotTone.Success : StatusDotTone.Warning,
                                                        Label = readyLabel,
                                                        ShowLabel = true,
                                                    },
                                                ],
                                            },
                                        ],
                                    },
                                    new Div
                                    {
                                        Class = "isles-agent-greeting-text",
                                        Children =
                                        [
                                            new Text(GetTimeGreeting(locale)) { Class = "isles-agent-greeting-title" },
                                            new Text(ShellLocalization.T(locale, "agent.hero.desc")) { Class = "isles-agent-greeting-sub" },
                                        ],
                                    },
                                ],
                            },
                            composerNode,
                        ],
                    },
                ],
            };
        }

        // 运行中或回看历史任务：顶部精简状态条 + 居中可滚动思考/步骤流 + 底部停靠输入框。
        var streamNodes = new List<Node>();
        if (selectedRun is not null)
        {
            streamNodes.Add(new Div
            {
                Class = "isles-agent-goal-bubble",
                Children =
                [
                    new Text(ShellLocalization.T(locale, "agent.goalLabel")) { Class = "isles-field-hint" },
                    new Text(selectedRun.Goal) { Class = "isles-row-title isles-prewrap" },
                ],
            });
        }

        if (!string.IsNullOrWhiteSpace(liveThoughtBuffer))
        {
            streamNodes.Add(new Div
            {
                Class = "isles-proxy-preview",
                Children = [new Text(liveThoughtBuffer) { Class = "isles-field-hint isles-prewrap" }],
            });
        }

        foreach (var step in timelineSteps)
        {
            streamNodes.Add(new Div
            {
                Class = "isles-list-row",
                Children =
                [
                    new Div
                    {
                        Class = "isles-auto-meta",
                        Children =
                        [
                            new Text($"#{step.StepIndex.ToString(CultureInfo.InvariantCulture)} · {step.ToolName} · {step.DurationMs.ToString(CultureInfo.InvariantCulture)} ms") { Class = "isles-agent-item-title" },
                            new Text(string.IsNullOrWhiteSpace(step.ThoughtSummary) ? step.ResultRedactedJson : step.ThoughtSummary) { Class = "isles-field-hint" },
                        ],
                    },
                    new ArcBadge
                    {
                        Variant = step.ApprovalState switch
                        {
                            "rejected" or "denied" => BadgeVariant.Danger,
                            "approved" => BadgeVariant.Success,
                            _ => step.RiskTier == AgentToolTier.Tier2ApprovalRequired ? BadgeVariant.Warning : BadgeVariant.Default,
                        },
                        Children = [new Text(LocalizeApprovalState(locale, step.ApprovalState))],
                    },
                ],
            });
        }

        if (!string.IsNullOrWhiteSpace(selectedRunSummary))
        {
            streamNodes.Add(new Div
            {
                Class = activeRunStatus == AgentRunStatus.Failed ? "isles-dialog-error" : "isles-proxy-preview",
                Children = [new Text(selectedRunSummary) { Class = "isles-prewrap" }],
            });
        }

        var badgeVariant = activeRunStatus switch
        {
            AgentRunStatus.WaitingApproval or AgentRunStatus.Paused => BadgeVariant.Warning,
            AgentRunStatus.Running => BadgeVariant.Secondary,
            AgentRunStatus.Completed => BadgeVariant.Success,
            AgentRunStatus.Failed => BadgeVariant.Danger,
            _ => BadgeVariant.Default,
        };
        var statusText = isPausing && !isPaused
            ? ShellLocalization.T(locale, "agent.status.pausing")
            : activeRunStatus is { } status
                ? LocalizeRunStatus(locale, status)
                : ShellLocalization.T(locale, "agent.status.idle");

        return new Div
        {
            Class = "isles-agent-stage",
            Children =
            [
                new Div
                {
                    Class = "isles-agent-run-topbar",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-agent-run-topbar-inner",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-btn-content",
                                    Children =
                                    [
                                        new ArcBadge
                                        {
                                            Variant = badgeVariant,
                                            ShowDot = true,
                                            Children = [new Text(statusText)],
                                        },
                                        new Text(selectedRun is not null
                                            ? ShellLocalization.Tf(locale, "agent.run.usage", selectedRun.CurrentStep, selectedRun.MaxSteps, selectedRun.InputTokens + selectedRun.OutputTokens)
                                            : ShellLocalization.T(locale, "agent.timeline.title"))
                                        {
                                            Class = "isles-field-hint",
                                        },
                                    ],
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    Disabled = isRunning,
                                    OnClick = _ => onNewTask?.Invoke(),
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-btn-content",
                                            Children =
                                            [
                                                new Icon(ArcIcons.Plus) { Size = "13px" },
                                                new Text(ShellLocalization.T(locale, "nav.newTask")),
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
                    Class = "isles-agent-canvas",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-agent-stream",
                            Children = [.. streamNodes],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-agent-composer-dock",
                    Children = [composerNode],
                },
            ],
        };
    }

    /// <summary>构建一体化无缝圆角指令输入框（外层唯一边界，无框输入区、默认折叠域名白名单、无框 Ghost 工具条与圆形向上发送按钮）。</summary>
    /// <param name="locale">界面语言代码。</param>
    /// <param name="profileOptions">可选环境列表。</param>
    /// <param name="providerOptions">可选已配置模型列表。</param>
    /// <param name="skillOptions">可选技能下拉项。</param>
    /// <param name="skills">技能原始清单。</param>
    /// <param name="selectedProfileId">当前环境 ID。</param>
    /// <param name="selectedProviderId">当前模型 ID。</param>
    /// <param name="goalInput">目标输入文本。</param>
    /// <param name="allowedDomainsInput">允许域名输入文本。</param>
    /// <param name="allowAnyPublicDomains">是否放开任意公网。</param>
    /// <param name="enableSidePanel">是否开启形态 2 内置侧边栏插件。</param>
    /// <param name="domainsExpanded">是否展开域名白名单编辑条。</param>
    /// <param name="canStart">是否允许发送运行。</param>
    /// <param name="isRunning">是否运行中。</param>
    /// <param name="isPaused">是否已暂停。</param>
    /// <param name="isPausing">是否已请求暂停、正在等当前步骤结束。</param>
    /// <param name="canPauseRun">是否已拿到任务 RunId、可以暂停（启动早期只能取消）。</param>
    /// <param name="onSelectProfile">环境选择回调。</param>
    /// <param name="onSelectProvider">模型选择回调。</param>
    /// <param name="onGoalChanged">目标输入回调。</param>
    /// <param name="onAllowedDomainsChanged">白名单输入回调。</param>
    /// <param name="onAllowAnyPublicToggled">出网范围切换回调。</param>
    /// <param name="onEnableSidePanelToggled">侧边栏插件开关回调。</param>
    /// <param name="onToggleDomainsExpanded">展开/折叠域名行回调。</param>
    /// <param name="onStartRun">启动任务回调。</param>
    /// <param name="onPauseRun">暂停回调。</param>
    /// <param name="onResumeRun">恢复回调。</param>
    /// <param name="onCancelRun">取消回调。</param>
    /// <param name="onSaveSkill">保存为技能回调。</param>
    /// <param name="onApplySkill">应用技能回调。</param>
    /// <param name="onOpenProviderSettings">跳转模型配置回调。</param>
    /// <param name="onOpenProfiles">无环境时跳转环境管理回调。</param>
    /// <returns>输入框卡片节点。</returns>
    private static Div BuildUnifiedComposer(
        string locale,
        List<ArcSelectOption> profileOptions,
        List<ArcSelectOption> providerOptions,
        List<ArcSelectOption> skillOptions,
        IReadOnlyList<AgentSkill> skills,
        string selectedProfileId,
        string selectedProviderId,
        string goalInput,
        string allowedDomainsInput,
        bool allowAnyPublicDomains,
        bool enableSidePanel,
        bool domainsExpanded,
        bool canStart,
        bool isRunning,
        bool isPaused,
        bool isPausing,
        bool canPauseRun,
        Action<string> onSelectProfile,
        Action<string> onSelectProvider,
        Action<string> onGoalChanged,
        Action<string> onAllowedDomainsChanged,
        Action<bool> onAllowAnyPublicToggled,
        Action<bool> onEnableSidePanelToggled,
        Action? onToggleDomainsExpanded,
        Action onStartRun,
        Action onPauseRun,
        Action onResumeRun,
        Action onCancelRun,
        Action onSaveSkill,
        Action<AgentSkill> onApplySkill,
        Action onOpenProviderSettings,
        Action? onOpenProfiles)
    {
        var domainCount = allowedDomainsInput
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Length;
        var showDomainsRow = !allowAnyPublicDomains && domainsExpanded;

        // Enter 发送、Shift+Enter 换行；输入法确认候选词的 Enter 和长按重复不算发送。
        Action<KeyEvent> sendOnEnter = e =>
        {
            if (e.PhysicalKey is not (PhysicalKey.Enter or PhysicalKey.NumpadEnter) ||
                e.IsComposing ||
                (e.Modifiers & KeyModifiers.Shift) != 0)
            {
                return;
            }

            e.PreventDefault();
            if (canStart && !e.IsRepeat)
            {
                onStartRun();
            }
        };

        var composerChildren = new List<Node>
        {
            new Div
            {
                Class = "isles-agent-prompt-field",
                Children =
                [
                    new ArcTextarea
                    {
                        Rows = 1,
                        Placeholder = ShellLocalization.T(locale, "agent.goalPlaceholder"),
                        Value = goalInput,
                        ValueChanged = onGoalChanged,
                        Rest = new AttributeDictionary
                        {
                            ["aria-label"] = ShellLocalization.T(locale, "agent.goalLabel"),
                            ["onkeydown"] = sendOnEnter,
                        },
                    },
                ],
            },
        };

        if (showDomainsRow)
        {
            composerChildren.Add(new Div
            {
                Class = "isles-agent-composer-domains",
                Children =
                [
                    new Text(ShellLocalization.T(locale, "agent.domainsCompactLabel")) { Class = "isles-agent-domains-tag" },
                    new Div
                    {
                        Class = "isles-agent-domains-input",
                        Children =
                        [
                            new ArcInput
                            {
                                Size = ControlSize.Small,
                                Placeholder = ShellLocalization.T(locale, "agent.allowedDomainsPlaceholder"),
                                Value = allowedDomainsInput,
                                ValueChanged = onAllowedDomainsChanged,
                            },
                        ],
                    },
                ],
            });
        }

        var leftControls = new List<Node>
        {
            new ClickArea
            {
                Class = allowAnyPublicDomains ? "isles-click isles-agent-mode-pill isles-agent-mode-pill-public" : "isles-click isles-agent-mode-pill isles-agent-mode-pill-safe",
                Attributes = { ["aria-pressed"] = allowAnyPublicDomains ? "true" : "false" },
                OnClick = _ => onAllowAnyPublicToggled(!allowAnyPublicDomains),
                Children =
                [
                    new Icon(allowAnyPublicDomains ? ArcIcons.Globe : ArcIcons.ShieldCheck) { Size = "13px" },
                    new Text(allowAnyPublicDomains ? ShellLocalization.T(locale, "agent.scopeAnyPublic") : ShellLocalization.T(locale, "agent.scopeWhitelist")),
                ],
            },
        };

        if (!allowAnyPublicDomains)
        {
            leftControls.Add(new ClickArea
            {
                Class = showDomainsRow ? "isles-click isles-agent-pill-toggle isles-agent-pill-toggle-active" : "isles-click isles-agent-pill-toggle",
                Attributes = { ["aria-expanded"] = showDomainsRow ? "true" : "false" },
                OnClick = _ => onToggleDomainsExpanded?.Invoke(),
                Children =
                [
                    new Icon(ArcIcons.Link2) { Size = "13px" },
                    new Text(domainCount > 0
                        ? ShellLocalization.Tf(locale, "agent.domainsCount", domainCount)
                        : ShellLocalization.T(locale, "agent.domainsToggle")),
                ],
            });
        }

        if (profileOptions.Count > 0)
        {
            leftControls.Add(new Div
            {
                Class = "isles-agent-inline-select",
                Children =
                [
                    new ArcSelect
                    {
                        Size = ControlSize.Small,
                        Placeholder = ShellLocalization.T(locale, "agent.selectProfileShort"),
                        Options = profileOptions,
                        Value = selectedProfileId,
                        ValueChanged = onSelectProfile,
                    },
                ],
            });
        }
        else
        {
            // ArcSelect 无选项时不渲染空态文案，只会弹出一条空白面板加浮层阴影；改为与「模型配置」一致的引导入口。
            leftControls.Add(new ClickArea
            {
                Class = "isles-click isles-agent-pill-toggle",
                OnClick = _ => onOpenProfiles?.Invoke(),
                Children =
                [
                    new Icon(ArcIcons.Globe) { Size = "13px" },
                    new Text(ShellLocalization.T(locale, "agent.noProfileCreate")),
                ],
            });
        }

        if (skills.Count > 0)
        {
            leftControls.Add(new Div
            {
                Class = "isles-agent-inline-select isles-agent-inline-select-sm",
                Children =
                [
                    new ArcSelect
                    {
                        Size = ControlSize.Small,
                        Placeholder = ShellLocalization.T(locale, "agent.skillPickerDefault"),
                        Options = skillOptions,
                        Value = NoSkillSentinel,
                        ValueChanged = v =>
                        {
                            if (Guid.TryParse(v, out var sid))
                            {
                                var found = skills.FirstOrDefault(x => x.Id == sid);
                                if (found is not null)
                                {
                                    onApplySkill(found);
                                }
                            }
                        },
                    },
                ],
            });
        }

        // 与已有技能内容相同时不再提供保存入口，避免重复保存。
        var goalText = goalInput.Trim();
        if (goalText.Length > 0 && !skills.Any(s => string.Equals(s.PromptTemplate.Trim(), goalText, StringComparison.Ordinal)))
        {
            leftControls.Add(new ClickArea
            {
                Class = "isles-click isles-agent-pill-toggle",
                OnClick = _ => onSaveSkill(),
                Children =
                [
                    new Icon(ArcIcons.Zap) { Size = "13px" },
                    new Text(ShellLocalization.T(locale, "agent.saveSkillBtn")),
                ],
            });
        }

        leftControls.Add(new ClickArea
        {
            Class = enableSidePanel ? "isles-click isles-agent-pill-toggle isles-agent-pill-toggle-active" : "isles-click isles-agent-pill-toggle",
            Attributes = { ["aria-pressed"] = enableSidePanel ? "true" : "false" },
            OnClick = _ => onEnableSidePanelToggled(!enableSidePanel),
            Children =
            [
                new Icon(ArcIcons.PanelRight) { Size = "13px" },
                new Text(ShellLocalization.T(locale, "agent.sidePanelShort")),
            ],
        });

        var rightControls = new List<Node>();
        if (providerOptions.Count > 0)
        {
            rightControls.Add(new Div
            {
                Class = "isles-agent-model-wrap",
                Children =
                [
                    new Icon(ArcIcons.Sparkles) { Size = "13px" },
                    new Div
                    {
                        Class = "isles-agent-inline-select isles-agent-inline-select-model",
                        Children =
                        [
                            new ArcSelect
                            {
                                Size = ControlSize.Small,
                                Placeholder = ShellLocalization.T(locale, "agent.selectModelShort"),
                                Options = providerOptions,
                                Value = selectedProviderId,
                                ValueChanged = onSelectProvider,
                            },
                        ],
                    },
                ],
            });
        }
        else
        {
            rightControls.Add(new ClickArea
            {
                Class = "isles-click isles-agent-pill-toggle",
                OnClick = _ => onOpenProviderSettings(),
                Children =
                [
                    new Icon(ArcIcons.Sparkles) { Size = "13px" },
                    new Text(ShellLocalization.T(locale, "agent.configureProvidersBtn")),
                ],
            });
        }

        if (!isRunning)
        {
            var sendLabel = ShellLocalization.T(locale, "agent.sendBtn");
            rightControls.Add(new ArcTooltip
            {
                Content = ShellLocalization.T(locale, "agent.sendHint"),
                Children =
                [
                    new ArcButton
                    {
                        Variant = ButtonVariant.Primary,
                        Size = ControlSize.Small,
                        Disabled = !canStart,
                        Class = canStart ? "isles-agent-send-circle isles-agent-send-ready" : "isles-agent-send-circle isles-agent-send-idle",
                        Rest = new AttributeDictionary
                        {
                            ["aria-label"] = sendLabel,
                            ["data-testid"] = "agent-send-btn",
                        },
                        OnClick = _ => onStartRun(),
                        Children = [new Icon(ArcIcons.ArrowUp) { Size = "15px" }],
                    },
                ],
            });
        }
        else
        {
            if (!isPaused)
            {
                rightControls.Add(new ArcButton
                {
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    Disabled = !canPauseRun || isPausing,
                    OnClick = _ => onPauseRun(),
                    Children = [new Text(ShellLocalization.T(locale, isPausing ? "agent.pausingBtn" : "agent.pauseBtn"))],
                });
            }
            else
            {
                rightControls.Add(new ArcButton
                {
                    Variant = ButtonVariant.Primary,
                    Size = ControlSize.Small,
                    OnClick = _ => onResumeRun(),
                    Children = [new Text(ShellLocalization.T(locale, "agent.resumeBtn"))],
                });
            }

            rightControls.Add(new ArcButton
            {
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                Class = "isles-agent-send-circle",
                Rest = new AttributeDictionary
                {
                    ["aria-label"] = ShellLocalization.T(locale, "agent.cancelBtn"),
                    ["data-testid"] = "agent-cancel-btn",
                },
                OnClick = _ => onCancelRun(),
                Children = [new Icon(ArcIcons.Square) { Size = "12px" }],
            });
        }

        composerChildren.Add(new Div
        {
            Class = "isles-agent-composer-bar",
            Children =
            [
                new Div
                {
                    Class = "isles-agent-pills-left",
                    Children = [.. leftControls],
                },
                new Div
                {
                    Class = "isles-agent-actions-right",
                    Children = [.. rightControls],
                },
            ],
        });

        return new Div
        {
            Class = "isles-agent-composer",
            Children = [.. composerChildren],
        };
    }

    /// <summary>返回任务状态的界面文案。</summary>
    /// <param name="locale">界面语言代码。</param>
    /// <param name="status">任务状态。</param>
    /// <returns>本地化状态文本。</returns>
    internal static string LocalizeRunStatus(string locale, AgentRunStatus status) => status switch
    {
        AgentRunStatus.Queued => ShellLocalization.T(locale, "agent.status.queued"),
        AgentRunStatus.Running => ShellLocalization.T(locale, "agent.status.running"),
        AgentRunStatus.WaitingApproval => ShellLocalization.T(locale, "agent.status.waitingApproval"),
        AgentRunStatus.Paused => ShellLocalization.T(locale, "agent.status.paused"),
        AgentRunStatus.Completed => ShellLocalization.T(locale, "agent.status.completed"),
        AgentRunStatus.Failed => ShellLocalization.T(locale, "agent.status.failed"),
        AgentRunStatus.Cancelled => ShellLocalization.T(locale, "agent.status.cancelled"),
        _ => status.ToString(),
    };

    /// <summary>返回步骤审批状态的界面文案。</summary>
    /// <param name="locale">界面语言代码。</param>
    /// <param name="approvalState">审计记录中的审批状态值。</param>
    /// <returns>本地化状态文本；未知值原样返回。</returns>
    internal static string LocalizeApprovalState(string locale, string approvalState) => approvalState switch
    {
        "none" => ShellLocalization.T(locale, "agent.approvalState.none"),
        "pending" => ShellLocalization.T(locale, "agent.approvalState.pending"),
        "approved" => ShellLocalization.T(locale, "agent.approvalState.approved"),
        "rejected" => ShellLocalization.T(locale, "agent.approvalState.rejected"),
        "denied" => ShellLocalization.T(locale, "agent.approvalState.denied"),
        _ => approvalState,
    };

    /// <summary>按当前本地时段返回自然友好的问候标题。</summary>
    /// <param name="locale">界面语言代码。</param>
    /// <returns>问候文本。</returns>
    private static string GetTimeGreeting(string locale)
    {
        var hour = DateTime.Now.Hour;
        var key = hour switch
        {
            < 6 => "agent.greeting.night",
            < 12 => "agent.greeting.morning",
            < 18 => "agent.greeting.afternoon",
            _ => "agent.greeting.evening",
        };
        return ShellLocalization.T(locale, key);
    }
}
