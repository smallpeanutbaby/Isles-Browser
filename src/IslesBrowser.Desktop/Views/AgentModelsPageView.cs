using System.Globalization;
using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Agent;
using IslesBrowser.Desktop.Services;
using ArcBadge = AwA.Arc.Badge;
using ArcButton = AwA.Arc.Button;
using ArcInput = AwA.Arc.Input;
using ClickArea = AwAUI.UI.Button;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建「模型配置」页面：左侧选择已配置的供应商，右侧挑选或输入模型 ID 添加，并管理全部已启用模型。
/// 接口地址与 API Key 由 <see cref="AgentOperatorsPageView"/> 负责，本页不出现任何凭据输入。
/// </summary>
internal static class AgentModelsPageView
{
    /// <summary>
    /// 生成模型配置页面节点树。
    /// </summary>
    /// <param name="locale">当前生效界面语言代码。</param>
    /// <param name="operators">已保存的供应商列表。</param>
    /// <param name="providers">已添加的模型列表。</param>
    /// <param name="activeOperator">当前选中的供应商；尚无供应商时为 <see langword="null"/>。</param>
    /// <param name="defaultProviderId">当前生效的默认模型 ID 文本。</param>
    /// <param name="modelInput">模型 ID 输入。</param>
    /// <param name="saving">是否正在添加模型。</param>
    /// <param name="testingProviderId">正在执行连通性测试的模型 Provider ID。</param>
    /// <param name="onSelectOperator">切换左侧供应商回调。</param>
    /// <param name="onSelectCatalogModel">点击推荐模型卡片填入模型 ID 回调。</param>
    /// <param name="onModelChanged">模型 ID 变更回调。</param>
    /// <param name="onSave">添加模型回调。</param>
    /// <param name="onSetDefault">设为默认模型回调。</param>
    /// <param name="onTest">测试连通性回调。</param>
    /// <param name="onDelete">请求删除模型回调（由调用方弹出确认）。</param>
    /// <param name="onOpenOperators">前往「供应商配置」回调。</param>
    /// <param name="onRefresh">刷新列表回调。</param>
    /// <returns>页面容器节点。</returns>
    public static Div Build(
        string locale,
        IReadOnlyList<AgentOperatorConfig> operators,
        IReadOnlyList<AgentProviderConfig> providers,
        AgentOperatorConfig? activeOperator,
        string defaultProviderId,
        string modelInput,
        bool saving,
        Guid? testingProviderId,
        Action<AgentOperatorConfig> onSelectOperator,
        Action<AgentModelCatalogItem> onSelectCatalogModel,
        Action<string> onModelChanged,
        Action onSave,
        Action<Guid> onSetDefault,
        Action<Guid> onTest,
        Action<Guid> onDelete,
        Action onOpenOperators,
        Action onRefresh)
    {
        var railNodes = new List<Node>();
        foreach (var item in operators)
        {
            var captured = item;
            railNodes.Add(AgentOperatorsPageView.BuildRailItem(
                captured.Name,
                AgentOperatorsPageView.BuildModelCountText(locale, AgentOperatorsPageView.CountModels(providers, captured.Id)),
                captured.Id == activeOperator?.Id,
                () => onSelectOperator(captured)));
        }

        if (operators.Count == 0)
        {
            railNodes.Add(new Text(ShellLocalization.T(locale, "models.rail.empty")) { Class = "isles-list-empty" });
        }

        var sections = new List<Node>
        {
            activeOperator is null
                ? BuildNoOperatorSection(locale, onOpenOperators)
                : BuildAddModelSection(locale, activeOperator, providers, modelInput, onSelectCatalogModel, onModelChanged),
        };
        if (activeOperator is not null || providers.Count > 0)
        {
            sections.Add(BuildSavedModelsSection(locale, providers, defaultProviderId, testingProviderId, onSetDefault, onTest, onDelete));
        }

        var inspectorChildren = new List<Node>
        {
            new Div { Class = "isles-models-scroll isles-form", Children = [.. sections] },
        };
        if (activeOperator is not null)
        {
            inspectorChildren.Add(new Div
            {
                Class = "isles-sticky-footer",
                Children =
                [
                    new Text(ShellLocalization.T(locale, "models.saved.desc")) { Class = "isles-field-hint" },
                    new Div
                    {
                        Class = "isles-header-actions",
                        Children =
                        [
                            new ArcButton
                            {
                                Variant = ButtonVariant.Primary,
                                Size = ControlSize.Small,
                                Disabled = saving || string.IsNullOrWhiteSpace(modelInput),
                                OnClick = _ => onSave(),
                                Children = [new Text(ShellLocalization.T(locale, "models.add.saveBtn"))],
                            },
                        ],
                    },
                ],
            });
        }

        return new Div
        {
            Class = "isles-split-page",
            Children =
            [
                AgentOperatorsPageView.BuildHeader(locale, "models.title", "models.subtitle", onRefresh),
                new Div
                {
                    Class = "isles-models-layout",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-operators-rail",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-rail-head",
                                    Children =
                                    [
                                        new Text(ShellLocalization.T(locale, "models.rail.title")) { Class = "isles-rail-title" },
                                        new Text(operators.Count.ToString(CultureInfo.InvariantCulture)) { Class = "isles-meta-muted" },
                                    ],
                                },
                                new Div { Class = "isles-operators-list", Children = [.. railNodes] },
                            ],
                        },
                        new Div { Class = "isles-models-inspector", Children = [.. inspectorChildren] },
                    ],
                },
            ],
        };
    }

    /// <summary>构建尚无供应商时的引导分区。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="onOpenOperators">前往「供应商配置」回调。</param>
    /// <returns>引导节点。</returns>
    private static Div BuildNoOperatorSection(string locale, Action onOpenOperators) =>
        new()
        {
            Class = "isles-empty-box",
            Children =
            [
                new Div
                {
                    Class = "isles-empty-icon",
                    Children = [new Icon(ArcIcons.Layers) { Size = "20px" }],
                },
                new Text(ShellLocalization.T(locale, "models.noOperator.title")) { Class = "isles-empty-title" },
                new Text(ShellLocalization.T(locale, "models.noOperator.desc")) { Class = "isles-empty-desc" },
                new ArcButton
                {
                    Variant = ButtonVariant.Primary,
                    Size = ControlSize.Small,
                    OnClick = _ => onOpenOperators(),
                    Children = [new Text(ShellLocalization.T(locale, "models.noOperator.btn"))],
                },
            ],
        };

    /// <summary>构建「添加模型」分区（推荐模型卡片 + 自定义模型 ID）。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="activeOperator">当前选中的供应商。</param>
    /// <param name="providers">已添加的模型列表。</param>
    /// <param name="modelInput">模型 ID 输入。</param>
    /// <param name="onSelectCatalogModel">点击推荐模型卡片回调。</param>
    /// <param name="onModelChanged">模型 ID 变更回调。</param>
    /// <returns>分区节点。</returns>
    private static Div BuildAddModelSection(
        string locale,
        AgentOperatorConfig activeOperator,
        IReadOnlyList<AgentProviderConfig> providers,
        string modelInput,
        Action<AgentModelCatalogItem> onSelectCatalogModel,
        Action<string> onModelChanged)
    {
        var isZh = locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        var preset = AgentProviderPreset.FindByBaseUrl(activeOperator.BaseUrl);

        var chips = new List<Node>();
        foreach (var item in preset?.Models ?? [])
        {
            var captured = item;
            var selected = string.Equals(modelInput.Trim(), captured.ModelId, StringComparison.OrdinalIgnoreCase);
            var added = providers.Any(p => p.OperatorId == activeOperator.Id && string.Equals(p.Model, captured.ModelId, StringComparison.Ordinal));
            var headChildren = new List<Node>
            {
                new Text(captured.DisplayName) { Class = "isles-model-chip-name" },
            };
            if (added)
            {
                headChildren.Add(new Text(ShellLocalization.T(locale, "models.add.addedTag")) { Class = "isles-meta-muted" });
            }
            else if (selected)
            {
                headChildren.Add(new Icon(ArcIcons.Check) { Size = "13px" });
            }

            chips.Add(new ClickArea
            {
                Class = selected ? "isles-click isles-model-chip isles-model-chip-active" : "isles-click isles-model-chip",
                OnClick = _ => onSelectCatalogModel(captured),
                Children =
                [
                    new Div { Class = "isles-model-chip-head", Children = [.. headChildren] },
                    new Text($"{captured.ModelId} · {(isZh ? captured.Tag : captured.TagEn)}") { Class = "isles-model-chip-meta" },
                ],
            });
        }

        var children = new List<Node>
        {
            new Div
            {
                Class = "isles-panel-title-wrap",
                Children =
                [
                    new Text(ShellLocalization.T(locale, "models.add.title")) { Class = "isles-panel-title" },
                    new Text(ShellLocalization.Tf(locale, "models.add.desc", activeOperator.Name)) { Class = "isles-panel-desc" },
                ],
            },
        };
        if (chips.Count > 0)
        {
            children.Add(new Div { Class = "isles-model-grid", Children = [.. chips] });
        }

        children.Add(AgentOperatorsPageView.BuildField(
            ShellLocalization.T(locale, "models.add.modelIdLabel"),
            new ArcInput
            {
                Size = ControlSize.Medium,
                Class = "isles-model-id-input",
                Placeholder = string.IsNullOrWhiteSpace(preset?.DefaultModel) ? "model-id" : preset.DefaultModel,
                Value = modelInput,
                ValueChanged = onModelChanged,
            }));

        return new Div { Class = "isles-flat-section", Children = [.. children] };
    }

    /// <summary>构建「已启用模型」列表分区。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="providers">已添加的模型列表。</param>
    /// <param name="defaultProviderId">当前默认模型 Provider ID 文本。</param>
    /// <param name="testingProviderId">正在测试连通性的模型 Provider ID。</param>
    /// <param name="onSetDefault">设为默认模型回调。</param>
    /// <param name="onTest">测试连通性回调。</param>
    /// <param name="onDelete">删除模型回调。</param>
    /// <returns>分区节点。</returns>
    private static Div BuildSavedModelsSection(
        string locale,
        IReadOnlyList<AgentProviderConfig> providers,
        string defaultProviderId,
        Guid? testingProviderId,
        Action<Guid> onSetDefault,
        Action<Guid> onTest,
        Action<Guid> onDelete)
    {
        var rows = new List<Node>();
        if (providers.Count == 0)
        {
            rows.Add(new Text(ShellLocalization.T(locale, "models.saved.empty")) { Class = "isles-list-empty" });
        }

        foreach (var p in providers)
        {
            var pid = p.Id;
            var testing = testingProviderId == pid;
            var isDefault = string.Equals(defaultProviderId, pid.ToString("D"), StringComparison.OrdinalIgnoreCase);

            var titleBadges = new List<Node>
            {
                new Text(p.Model) { Class = "isles-row-title" },
                new Text(p.Name) { Class = "isles-inline-tag" },
            };
            var actionBtns = new List<Node>();
            if (isDefault)
            {
                titleBadges.Add(new ArcBadge
                {
                    Variant = BadgeVariant.Success,
                    ShowDot = true,
                    Children = [new Text(ShellLocalization.T(locale, "models.saved.defaultBadge"))],
                });
            }
            else
            {
                actionBtns.Add(new ArcButton
                {
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    OnClick = _ => onSetDefault(pid),
                    Children = [new Text(ShellLocalization.T(locale, "models.saved.setDefaultBtn"))],
                });
            }

            actionBtns.Add(new ArcButton
            {
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                Disabled = testing,
                OnClick = _ => onTest(pid),
                Children = [new Text(ShellLocalization.T(locale, testing ? "settings.agent.testingBtn" : "settings.agent.testBtn"))],
            });
            actionBtns.Add(new ClickArea
            {
                Class = "isles-click isles-icon-danger",
                AriaLabel = ShellLocalization.T(locale, "common.delete"),
                OnClick = _ => onDelete(pid),
                Children = [new Icon(ArcIcons.Trash2) { Size = "14px" }],
            });

            rows.Add(new Div
            {
                Class = "isles-list-row",
                Children =
                [
                    new Div
                    {
                        Class = "isles-auto-meta",
                        Children =
                        [
                            new Div { Class = "isles-row-title-line", Children = [.. titleBadges] },
                            new Text(p.BaseUrl) { Class = "isles-row-sub" },
                        ],
                    },
                    new Div { Class = "isles-auto-actions", Children = [.. actionBtns] },
                ],
            });
        }

        return new Div
        {
            Class = "isles-flat-section isles-flat-section-sep",
            Children =
            [
                new Div
                {
                    Class = "isles-section-head",
                    Children =
                    [
                        new Text(ShellLocalization.T(locale, "models.saved.title")) { Class = "isles-panel-title" },
                        new ArcBadge
                        {
                            Variant = providers.Count > 0 ? BadgeVariant.Success : BadgeVariant.Default,
                            ShowDot = true,
                            Children = [new Text(providers.Count.ToString(CultureInfo.InvariantCulture))],
                        },
                    ],
                },
                new Div { Class = "isles-table-body", Children = [.. rows] },
            ],
        };
    }
}
