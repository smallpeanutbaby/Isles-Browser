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
/// 构建「供应商配置」页面：左侧为已配置供应商与可添加的内置供应商，右侧只填名称、接口地址与 API Key。
/// 模型的挑选与管理由 <see cref="AgentModelsPageView"/> 负责。
/// </summary>
internal static class AgentOperatorsPageView
{
    /// <summary>
    /// 生成供应商配置页面节点树。
    /// </summary>
    /// <param name="locale">当前生效界面语言代码。</param>
    /// <param name="operators">已保存的供应商列表。</param>
    /// <param name="providers">已添加的模型列表（用于统计各供应商下的模型数量）。</param>
    /// <param name="editingOperatorId">正在编辑的已保存供应商 ID；为 <see langword="null"/> 时表示新增。</param>
    /// <param name="selectedPresetId">新增时选中的内置供应商预设 ID。</param>
    /// <param name="nameInput">显示名称输入。</param>
    /// <param name="baseUrlInput">OpenAI 兼容接口 Base URL 输入。</param>
    /// <param name="apiKeyInput">API Key 明文输入（密码掩码，保存或离开页面后自动清空）。</param>
    /// <param name="saving">是否正在保存。</param>
    /// <param name="onSelectOperator">选中已保存供应商回调。</param>
    /// <param name="onSelectPreset">选中内置供应商预设回调。</param>
    /// <param name="onNameChanged">显示名称变更回调。</param>
    /// <param name="onBaseUrlChanged">Base URL 变更回调。</param>
    /// <param name="onApiKeyChanged">API Key 输入变更回调。</param>
    /// <param name="onSave">保存供应商回调。</param>
    /// <param name="onDelete">请求删除供应商回调（由调用方弹出确认）。</param>
    /// <param name="onOpenModels">前往「模型配置」并选中该供应商的回调。</param>
    /// <param name="onRefresh">刷新列表回调。</param>
    /// <returns>页面容器节点。</returns>
    public static Div Build(
        string locale,
        IReadOnlyList<AgentOperatorConfig> operators,
        IReadOnlyList<AgentProviderConfig> providers,
        Guid? editingOperatorId,
        string selectedPresetId,
        string nameInput,
        string baseUrlInput,
        string apiKeyInput,
        bool saving,
        Action<AgentOperatorConfig> onSelectOperator,
        Action<AgentProviderPreset> onSelectPreset,
        Action<string> onNameChanged,
        Action<string> onBaseUrlChanged,
        Action<string> onApiKeyChanged,
        Action onSave,
        Action<AgentOperatorConfig> onDelete,
        Action<AgentOperatorConfig> onOpenModels,
        Action onRefresh)
    {
        var editing = operators.FirstOrDefault(o => o.Id == editingOperatorId);
        var activePreset = AgentProviderPreset.FindOrDefault(selectedPresetId);
        var hasSavedKey = !string.IsNullOrEmpty(editing?.SecretRef);

        var railNodes = new List<Node>();
        if (operators.Count > 0)
        {
            railNodes.Add(new Text(ShellLocalization.T(locale, "operators.rail.saved")) { Class = "isles-rail-title isles-rail-group" });
            foreach (var item in operators)
            {
                var captured = item;
                railNodes.Add(BuildRailItem(
                    captured.Name,
                    BuildModelCountText(locale, CountModels(providers, captured.Id)),
                    captured.Id == editing?.Id,
                    () => onSelectOperator(captured)));
            }
        }

        railNodes.Add(new Text(ShellLocalization.T(locale, "operators.rail.available")) { Class = "isles-rail-title isles-rail-group" });
        foreach (var preset in AgentProviderPreset.BuiltIn)
        {
            var captured = preset;
            if (operators.Any(o => AgentProviderPreset.FindByBaseUrl(o.BaseUrl)?.Id == captured.Id))
            {
                continue;
            }

            railNodes.Add(BuildRailItem(
                captured.GetLocalizedName(locale),
                ShellLocalization.T(locale, $"models.cat.{captured.Category}"),
                editing is null && captured.Id == activePreset.Id,
                () => onSelectPreset(captured)));
        }

        var badgeKey = editing is not null
            ? (hasSavedKey ? "operators.form.keySaved" : "settings.agent.noKey")
            : (activePreset.RequiresApiKey ? "operators.form.keyRequired" : "operators.form.localNoKey");
        var namePlaceholder = editing?.Name ?? activePreset.GetLocalizedName(locale);
        var urlPlaceholder = editing?.BaseUrl ?? (string.IsNullOrWhiteSpace(activePreset.BaseUrl) ? "https://api.example.com/v1" : activePreset.BaseUrl);

        var sections = new List<Node>
        {
            new Div
            {
                Class = "isles-flat-section",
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
                                    new Text(ShellLocalization.T(locale, editing is null ? "operators.form.addTitle" : "operators.form.editTitle")) { Class = "isles-panel-title" },
                                    new Text(ShellLocalization.T(locale, "operators.form.desc")) { Class = "isles-panel-desc" },
                                ],
                            },
                            new ArcBadge
                            {
                                Variant = hasSavedKey || (editing is null && !activePreset.RequiresApiKey) ? BadgeVariant.Success : BadgeVariant.Default,
                                Children = [new Text(ShellLocalization.T(locale, badgeKey))],
                            },
                        ],
                    },
                    BuildField(
                        ShellLocalization.T(locale, "settings.agent.nameLabel"),
                        new ArcInput
                        {
                            Size = ControlSize.Medium,
                            Placeholder = namePlaceholder,
                            Value = nameInput,
                            ValueChanged = onNameChanged,
                        }),
                    BuildField(
                        ShellLocalization.T(locale, "settings.agent.baseUrlLabel"),
                        new ArcInput
                        {
                            Size = ControlSize.Medium,
                            Placeholder = urlPlaceholder,
                            Value = baseUrlInput,
                            ValueChanged = onBaseUrlChanged,
                        }),
                    BuildField(
                        ShellLocalization.T(locale, "settings.agent.apiKeyLabel"),
                        new ArcInput
                        {
                            Size = ControlSize.Medium,
                            Class = "isles-operator-key-input",
                            InputType = "password",
                            Placeholder = ShellLocalization.T(locale, hasSavedKey ? "operators.form.keyKeepPlaceholder" : "settings.agent.apiKeyPlaceholder"),
                            Value = apiKeyInput,
                            ValueChanged = onApiKeyChanged,
                        }),
                ],
            },
        };

        var footerActions = new List<Node>();
        if (editing is not null)
        {
            sections.Add(new Div
            {
                Class = "isles-flat-section isles-flat-section-sep",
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
                                    new Text(ShellLocalization.T(locale, "operators.models.title")) { Class = "isles-panel-title" },
                                    new Text(BuildModelCountText(locale, CountModels(providers, editing.Id))) { Class = "isles-panel-desc" },
                                ],
                            },
                            new ArcButton
                            {
                                Variant = ButtonVariant.Secondary,
                                Size = ControlSize.Small,
                                OnClick = _ => onOpenModels(editing),
                                Children = [new Text(ShellLocalization.T(locale, "operators.models.openBtn"))],
                            },
                        ],
                    },
                ],
            });

            footerActions.Add(new ArcButton
            {
                Variant = ButtonVariant.Text,
                Size = ControlSize.Small,
                Disabled = saving,
                OnClick = _ => onDelete(editing),
                Children = [new Text(ShellLocalization.T(locale, "operators.form.deleteBtn"))],
            });
        }

        footerActions.Add(new ArcButton
        {
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Disabled = saving || string.IsNullOrWhiteSpace(nameInput) || string.IsNullOrWhiteSpace(baseUrlInput),
            OnClick = _ => onSave(),
            Children = [new Text(ShellLocalization.T(locale, "operators.form.saveBtn"))],
        });

        return new Div
        {
            Class = "isles-split-page",
            Children =
            [
                BuildHeader(locale, "operators.title", "operators.subtitle", onRefresh),
                new Div
                {
                    Class = "isles-models-layout",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-operators-rail",
                            Children = [new Div { Class = "isles-operators-list", Children = [.. railNodes] }],
                        },
                        new Div
                        {
                            Class = "isles-models-inspector",
                            Children =
                            [
                                new Div { Class = "isles-models-scroll isles-form", Children = [.. sections] },
                                new Div
                                {
                                    Class = "isles-sticky-footer",
                                    Children =
                                    [
                                        new Text(ShellLocalization.T(locale, "settings.agent.apiKeyHint")) { Class = "isles-field-hint" },
                                        new Div { Class = "isles-header-actions", Children = [.. footerActions] },
                                    ],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>构建供应商/模型两页共用的标题栏（标题、说明与刷新按钮）。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="titleKey">标题文案键。</param>
    /// <param name="subtitleKey">说明文案键。</param>
    /// <param name="onRefresh">刷新回调。</param>
    /// <returns>标题栏节点。</returns>
    internal static Div BuildHeader(string locale, string titleKey, string subtitleKey, Action onRefresh) =>
        new()
        {
            Class = "isles-split-header",
            Children =
            [
                new Div
                {
                    Class = "isles-page-title-group",
                    Children =
                    [
                        new Text(ShellLocalization.T(locale, titleKey)) { Class = "isles-page-title" },
                        new Text(ShellLocalization.T(locale, subtitleKey)) { Class = "isles-page-subtitle" },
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
        };

    /// <summary>构建供应商/模型两页共用的左侧列表项。</summary>
    /// <param name="name">供应商名称。</param>
    /// <param name="caption">名称下方的简短说明。</param>
    /// <param name="selected">是否为当前选中项。</param>
    /// <param name="onClick">点击回调。</param>
    /// <returns>列表项节点。</returns>
    internal static ClickArea BuildRailItem(string name, string caption, bool selected, Action onClick) =>
        new()
        {
            Class = selected ? "isles-click isles-operator-item isles-operator-item-active" : "isles-click isles-operator-item",
            OnClick = _ => onClick(),
            Children =
            [
                new Div
                {
                    Class = "isles-operator-main",
                    Children =
                    [
                        new Text(name) { Class = "isles-operator-name" },
                        new Text(caption) { Class = "isles-operator-cat" },
                    ],
                },
            ],
        };

    /// <summary>构建带标签的表单项。</summary>
    /// <param name="label">标签文本。</param>
    /// <param name="input">输入控件。</param>
    /// <returns>表单项节点。</returns>
    internal static Div BuildField(string label, ArcInput input) =>
        new()
        {
            Class = "isles-field",
            Children = [new Text(label) { Class = "isles-field-label" }, input],
        };

    /// <summary>统计指定供应商下已添加的模型数量。</summary>
    /// <param name="providers">全部模型。</param>
    /// <param name="operatorId">供应商 ID。</param>
    /// <returns>模型数量。</returns>
    internal static int CountModels(IReadOnlyList<AgentProviderConfig> providers, Guid operatorId) =>
        providers.Count(p => p.OperatorId == operatorId);

    /// <summary>生成“已添加 N 个模型”文案。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="count">模型数量。</param>
    /// <returns>本地化文案。</returns>
    internal static string BuildModelCountText(string locale, int count) =>
        count == 0
            ? ShellLocalization.T(locale, "operators.models.none")
            : ShellLocalization.Tf(locale, "operators.models.count", count.ToString(CultureInfo.InvariantCulture));
}
