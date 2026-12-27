using System.Globalization;
using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Agent;
using ArcBadge = AwA.Arc.Badge;
using ArcButton = AwA.Arc.Button;
using ArcInput = AwA.Arc.Input;
using ArcTextarea = AwA.Arc.Textarea;
using ClickArea = AwAUI.UI.Button;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建双栏「技能配置」工作台（左侧 356px 无框新建技能编辑器 + 右侧自适应扁平技能库）：
/// 展示默认拒绝的域名白名单，内容被改动过的技能标记为不可用，其余可一键带入「新增任务」执行。
/// </summary>
internal static class AgentSkillsPageView
{
    /// <summary>
    /// 生成双栏技能配置页面节点树。
    /// </summary>
    /// <param name="locale">当前生效界面语言代码。</param>
    /// <param name="skills">已保存技能清单。</param>
    /// <param name="nameInput">新建技能名称输入。</param>
    /// <param name="promptInput">新建技能自然语言指令模板输入。</param>
    /// <param name="domainsInput">新建技能允许访问域名白名单输入（逗号分隔）。</param>
    /// <param name="saving">是否正在保存技能。</param>
    /// <param name="onNameChanged">名称变更回调。</param>
    /// <param name="onPromptChanged">模板变更回调。</param>
    /// <param name="onDomainsChanged">域名白名单变更回调。</param>
    /// <param name="onSave">保存技能回调。</param>
    /// <param name="onReset">清空表单回调。</param>
    /// <param name="onUseSkill">立即使用技能并跳转「新增任务」回调。</param>
    /// <param name="onDeleteSkill">请求删除技能回调（由调用方弹出确认）。</param>
    /// <param name="onRefresh">刷新列表回调。</param>
    /// <returns>页面容器节点。</returns>
    public static Div Build(
        string locale,
        IReadOnlyList<AgentSkill> skills,
        string nameInput,
        string promptInput,
        string domainsInput,
        bool saving,
        Action<string> onNameChanged,
        Action<string> onPromptChanged,
        Action<string> onDomainsChanged,
        Action onSave,
        Action onReset,
        Action<AgentSkill> onUseSkill,
        Action<Guid> onDeleteSkill,
        Action onRefresh)
    {
        var skillRows = new List<Node>();
        if (skills.Count == 0)
        {
            skillRows.Add(new Div
            {
                Class = "isles-empty-box",
                Children =
                [
                    new Div
                    {
                        Class = "isles-empty-icon",
                        Children = [new Icon(ArcIcons.Zap) { Size = "20px" }],
                    },
                    new Text(ShellLocalization.T(locale, "skills.list.title")) { Class = "isles-empty-title" },
                    new Text(ShellLocalization.T(locale, "skills.list.empty")) { Class = "isles-empty-desc" },
                ],
            });
        }
        else
        {
            foreach (var sk in skills)
            {
                var captured = sk;
                var usable = captured.VerifyIntegrity();
                var domainText = captured.AllowedDomains.Count == 0
                    ? ShellLocalization.T(locale, "skills.list.defaultDenyDomains")
                    : string.Join(", ", captured.AllowedDomains);
                var promptPreview = captured.PromptTemplate.Length > 120
                    ? captured.PromptTemplate[..120] + "…"
                    : captured.PromptTemplate;
                var titleNodes = new List<Node>
                {
                    new Text(captured.Name) { Class = "isles-row-title" },
                    new Text($"v{captured.Version}") { Class = "isles-inline-tag" },
                };
                if (!usable)
                {
                    titleNodes.Add(new ArcBadge
                    {
                        Variant = BadgeVariant.Danger,
                        ShowDot = true,
                        Children = [new Text(ShellLocalization.T(locale, "skills.list.unusable"))],
                    });
                }

                skillRows.Add(new Div
                {
                    Class = "isles-list-row",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-auto-meta",
                            Children =
                            [
                                new Div { Class = "isles-row-title-line", Children = [.. titleNodes] },
                                new Text(promptPreview) { Class = "isles-row-sub" },
                                new Text($"{ShellLocalization.T(locale, "agent.domainsCompactLabel")}: {domainText}") { Class = "isles-meta-muted" },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-auto-actions",
                            Children =
                            [
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    Disabled = !usable,
                                    OnClick = _ => onUseSkill(captured),
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-btn-content",
                                            Children =
                                            [
                                                new Icon(ArcIcons.Play) { Size = "12px" },
                                                new Text(ShellLocalization.T(locale, "skills.list.useBtn")),
                                            ],
                                        },
                                    ],
                                },
                                new ClickArea
                                {
                                    Class = "isles-click isles-icon-danger",
                                    AriaLabel = ShellLocalization.T(locale, "common.delete"),
                                    OnClick = _ => onDeleteSkill(captured.Id),
                                    Children = [new Icon(ArcIcons.Trash2) { Size = "14px" }],
                                },
                            ],
                        },
                    ],
                });
            }
        }

        var hasInput = !string.IsNullOrWhiteSpace(nameInput) ||
                       !string.IsNullOrWhiteSpace(promptInput) ||
                       !string.IsNullOrWhiteSpace(domainsInput);

        return new Div
        {
            Class = "isles-split-page",
            Children =
            [
                new Div
                {
                    Class = "isles-split-header",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-page-title-group",
                            Children =
                            [
                                new Text(ShellLocalization.T(locale, "skills.title")) { Class = "isles-page-title" },
                                new Text(ShellLocalization.T(locale, "skills.subtitle")) { Class = "isles-page-subtitle" },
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
                                    OnClick = _ => onRefresh(),
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-btn-content",
                                            Children =
                                            [
                                                new Icon(ArcIcons.RefreshCw) { Size = "13px" },
                                                new Text(ShellLocalization.T(locale, "common.refresh")),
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
                    Class = "isles-skills-layout",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-skills-editor",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-skills-editor-body isles-form",
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-panel-title-wrap",
                                            Children =
                                            [
                                                new Text(ShellLocalization.T(locale, "skills.create.title")) { Class = "isles-panel-title" },
                                                new Text(ShellLocalization.T(locale, "skills.create.desc")) { Class = "isles-panel-desc" },
                                            ],
                                        },
                                        new Div
                                        {
                                            Class = "isles-field",
                                            Children =
                                            [
                                                new Text(ShellLocalization.T(locale, "skills.create.nameLabel")) { Class = "isles-field-label" },
                                                new ArcInput
                                                {
                                                    Size = ControlSize.Medium,
                                                    Placeholder = ShellLocalization.T(locale, "skills.create.namePlaceholder"),
                                                    Value = nameInput,
                                                    ValueChanged = onNameChanged,
                                                },
                                            ],
                                        },
                                        new Div
                                        {
                                            Class = "isles-field",
                                            Children =
                                            [
                                                new Text(ShellLocalization.T(locale, "skills.create.domainsLabel")) { Class = "isles-field-label" },
                                                new ArcInput
                                                {
                                                    Size = ControlSize.Medium,
                                                    Placeholder = ShellLocalization.T(locale, "agent.allowedDomainsPlaceholder"),
                                                    Value = domainsInput,
                                                    ValueChanged = onDomainsChanged,
                                                },
                                            ],
                                        },
                                        new Div
                                        {
                                            Class = "isles-field",
                                            Children =
                                            [
                                                new Text(ShellLocalization.T(locale, "skills.create.promptLabel")) { Class = "isles-field-label" },
                                                new ArcTextarea
                                                {
                                                    Rows = 8,
                                                    Placeholder = ShellLocalization.T(locale, "agent.goalPlaceholder"),
                                                    Value = promptInput,
                                                    ValueChanged = onPromptChanged,
                                                },
                                            ],
                                        },
                                    ],
                                },
                                new Div
                                {
                                    Class = "isles-skills-editor-foot",
                                    Children =
                                    [
                                        new Text(ShellLocalization.T(locale, "skills.create.integrityHint")) { Class = "isles-field-hint" },
                                        new Div
                                        {
                                            Class = "isles-header-actions",
                                            Children =
                                            [
                                                new ArcButton
                                                {
                                                    Variant = ButtonVariant.Text,
                                                    Size = ControlSize.Small,
                                                    Disabled = !hasInput,
                                                    OnClick = _ => onReset(),
                                                    Children = [new Text(ShellLocalization.T(locale, "settings.agent.resetBtn"))],
                                                },
                                                new ArcButton
                                                {
                                                    Variant = ButtonVariant.Primary,
                                                    Size = ControlSize.Small,
                                                    Disabled = saving || string.IsNullOrWhiteSpace(nameInput) || string.IsNullOrWhiteSpace(promptInput),
                                                    OnClick = _ => onSave(),
                                                    Children = [new Text(ShellLocalization.T(locale, "skills.create.saveBtn"))],
                                                },
                                            ],
                                        },
                                    ],
                                },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-skills-library",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-section-head",
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-panel-title-wrap",
                                            Children =
                                            [
                                                new Text(ShellLocalization.T(locale, "skills.list.title")) { Class = "isles-panel-title" },
                                                new Text(ShellLocalization.T(locale, "skills.list.desc")) { Class = "isles-panel-desc" },
                                            ],
                                        },
                                        new ArcBadge
                                        {
                                            Variant = skills.Count > 0 ? BadgeVariant.Success : BadgeVariant.Default,
                                            ShowDot = true,
                                            Children = [new Text(skills.Count.ToString(CultureInfo.InvariantCulture))],
                                        },
                                    ],
                                },
                                new Div
                                {
                                    Class = "isles-table-body",
                                    Children = [.. skillRows],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }
}
