using System.Globalization;
using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Proxies;
using ArcButton = AwA.Arc.Button;
using ArcInput = AwA.Arc.Input;
using ArcStatusDot = AwA.Arc.StatusDot;
using ArcTooltip = AwA.Arc.Tooltip;
using ClickArea = AwAUI.UI.Button;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建「代理池」管理工作区视图：
/// 紧凑 40px 工具条、收缩至 136px 的精炼操作列、状态圆点健康指示、低对比度绑定计数与无框空状态。
/// </summary>
internal static class ProxiesPageView
{
    /// <summary>
    /// 生成代理池页面节点树。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="proxies">本地全部代理记录列表。</param>
    /// <param name="boundProfileCounts">按代理标识索引的已绑定浏览器环境数量字典。</param>
    /// <param name="checkingIds">当前正在执行测速的代理标识集合。</param>
    /// <param name="checkingAll">是否正在执行全量批量测速。</param>
    /// <param name="searchQuery">当前搜索关键字。</param>
    /// <param name="searchInputRef">可选搜索输入框元素引用（供全局快捷键 <c>Ctrl+K</c> 聚焦）。</param>
    /// <param name="onSearchChanged">搜索框变更回调。</param>
    /// <param name="onRefresh">刷新回调。</param>
    /// <param name="onCheckAll">一键批量检测全部代理回调。</param>
    /// <param name="onCheckSingle">单条代理测速回调。</param>
    /// <param name="onOpenBatchImport">打开批量导入代理弹窗回调。</param>
    /// <param name="onOpenCreate">打开新增单条代理弹窗回调。</param>
    /// <param name="onDelete">删除代理回调（传入代理标识、名称与已绑定环境数）。</param>
    /// <returns>代理池页面容器节点。</returns>
    public static Div Build(
        string locale,
        IReadOnlyList<ProxyServer> proxies,
        IReadOnlyDictionary<Guid, int> boundProfileCounts,
        IReadOnlySet<Guid> checkingIds,
        bool checkingAll,
        string searchQuery,
        Ref<Element>? searchInputRef,
        Action<string> onSearchChanged,
        Action onRefresh,
        Action onCheckAll,
        Action<Guid, string> onCheckSingle,
        Action onOpenBatchImport,
        Action onOpenCreate,
        Action<Guid, string, int> onDelete)
    {
        var query = searchQuery.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? proxies
            : proxies.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Host.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.EndpointDisplay.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (p.Username?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                p.Protocol.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        Node contentNode = filtered.Count == 0
            ? BuildEmptyState(locale, proxies.Count == 0, onOpenCreate)
            : BuildTable(locale, filtered, boundProfileCounts, checkingIds, onCheckSingle, onDelete);

        return new Div
        {
            Class = "isles-page",
            Children =
            [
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
                                new Text(ShellLocalization.T(locale, "proxies.title")) { Class = "isles-page-title" },
                                new Text(ShellLocalization.Tf(locale, "proxies.subtitle", proxies.Count)) { Class = "isles-page-subtitle" },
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
                                    OnClick = _ => onOpenBatchImport(),
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-btn-content",
                                            Children =
                                            [
                                                new Icon(ArcIcons.Upload) { Size = "13px" },
                                                new Text(ShellLocalization.T(locale, "proxies.batchImportBtn")),
                                            ],
                                        },
                                    ],
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    OnClick = _ => onOpenCreate(),
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-btn-content",
                                            Children =
                                            [
                                                new Icon(ArcIcons.Plus) { Size = "14px" },
                                                new Text(ShellLocalization.T(locale, "proxies.addBtn")),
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
                    Class = "isles-toolbar",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-search-wrap",
                            Children =
                            [
                                new ArcInput
                                {
                                    Ref = searchInputRef,
                                    Size = ControlSize.Small,
                                    Leading = new Icon(ArcIcons.Search) { Size = "14px" },
                                    Placeholder = ShellLocalization.T(locale, "proxies.searchPlaceholder"),
                                    Value = searchQuery,
                                    ValueChanged = onSearchChanged,
                                },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-toolbar-right",
                            Children =
                            [
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    Disabled = checkingAll || proxies.Count == 0,
                                    OnClick = _ => onCheckAll(),
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-btn-content",
                                            Children =
                                            [
                                                new Icon(ArcIcons.ShieldCheck) { Size = "13px" },
                                                new Text(checkingAll
                                                    ? ShellLocalization.T(locale, "proxies.checking")
                                                    : ShellLocalization.T(locale, "proxies.checkAllBtn")),
                                            ],
                                        },
                                    ],
                                },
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
                contentNode,
            ],
        };
    }

    /// <summary>构建代理池空状态提示区。</summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="isPoolEmpty">是否尚未保存任何代理。</param>
    /// <param name="onOpenCreate">打开添加代理弹窗回调。</param>
    /// <returns>空状态容器节点。</returns>
    private static Div BuildEmptyState(string locale, bool isPoolEmpty, Action onOpenCreate)
    {
        var emptyChildren = new List<Node>
        {
            new Div
            {
                Class = "isles-empty-icon",
                Children = [new Icon(ArcIcons.Server) { Size = "20px" }],
            },
            new Text(isPoolEmpty ? ShellLocalization.T(locale, "proxies.empty.title") : ShellLocalization.T(locale, "proxies.emptySearch.title")) { Class = "isles-empty-title" },
            new Text(isPoolEmpty ? ShellLocalization.T(locale, "proxies.empty.desc") : ShellLocalization.T(locale, "proxies.emptySearch.desc")) { Class = "isles-empty-desc" },
        };

        if (isPoolEmpty)
        {
            emptyChildren.Add(new ArcButton
            {
                Variant = ButtonVariant.Primary,
                Size = ControlSize.Small,
                OnClick = _ => onOpenCreate(),
                Children =
                [
                    new Div
                    {
                        Class = "isles-btn-content",
                        Children =
                        [
                            new Icon(ArcIcons.Plus) { Size = "14px" },
                            new Text(ShellLocalization.T(locale, "proxies.addBtn")),
                        ],
                    },
                ],
            });
        }

        return new Div { Class = "isles-empty-box", Children = [.. emptyChildren] };
    }

    /// <summary>构建代理池数据表格（紧凑 136px 操作列与低噪健康状态）。</summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="filtered">过滤后的代理列表。</param>
    /// <param name="boundProfileCounts">按代理标识索引的已绑定浏览器环境数量字典。</param>
    /// <param name="checkingIds">当前正在测速的代理标识集合。</param>
    /// <param name="onCheckSingle">单条代理测速回调。</param>
    /// <param name="onDelete">删除代理回调。</param>
    /// <returns>表格容器节点。</returns>
    private static Div BuildTable(
        string locale,
        IReadOnlyList<ProxyServer> filtered,
        IReadOnlyDictionary<Guid, int> boundProfileCounts,
        IReadOnlySet<Guid> checkingIds,
        Action<Guid, string> onCheckSingle,
        Action<Guid, string, int> onDelete)
    {
        var rows = new List<Node>(filtered.Count);
        foreach (var proxy in filtered)
        {
            var item = proxy;
            var boundCount = boundProfileCounts.GetValueOrDefault(item.Id);
            var isChecking = checkingIds.Contains(item.Id);
            var createdDisplay = item.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

            var titleLineChildren = new List<Node>
            {
                new Text(item.Name) { Class = "isles-row-title" },
                new Text(item.Protocol.ToString().ToUpperInvariant()) { Class = "isles-inline-tag" },
            };

            if (item.LastHealth is { } health)
            {
                if (health.Ok)
                {
                    var ms = health.LatencyMs.HasValue
                        ? $"{health.LatencyMs.Value.ToString(CultureInfo.InvariantCulture)} ms"
                        : "OK";
                    var geo = string.Join(
                        " · ",
                        new[] { ms, health.CountryCode, health.EgressIp }.Where(s => !string.IsNullOrWhiteSpace(s)));
                    titleLineChildren.Add(new ArcStatusDot
                    {
                        Tone = StatusDotTone.Success,
                        Label = geo,
                        ShowLabel = true,
                    });
                }
                else
                {
                    var errText = string.IsNullOrWhiteSpace(health.ErrorMessage)
                        ? ShellLocalization.T(locale, "proxies.health.failed")
                        : health.ErrorMessage;
                    titleLineChildren.Add(new ArcTooltip
                    {
                        Content = errText,
                        Class = "isles-tip-wrap",
                        Children =
                        [
                            new ArcStatusDot
                            {
                                Tone = StatusDotTone.Danger,
                                Label = errText.Length > 30 ? errText[..30] + "…" : errText,
                                ShowLabel = true,
                            },
                        ],
                    });
                }
            }

            var subMetaParts = new List<string>
            {
                item.Username is null ? ShellLocalization.T(locale, "proxies.noAuth") : ShellLocalization.Tf(locale, "proxies.username", item.Username),
            };
            if (boundCount > 0)
            {
                subMetaParts.Add(ShellLocalization.Tf(locale, "proxies.boundProfiles", boundCount));
            }

            rows.Add(new Div
            {
                Class = "isles-table-row",
                Children =
                [
                    new Div
                    {
                        Class = "isles-col-name",
                        Children =
                        [
                            new Div
                            {
                                Class = "isles-row-title-line",
                                Children = [.. titleLineChildren],
                            },
                            new Text(string.Join(" · ", subMetaParts)) { Class = "isles-row-sub" },
                        ],
                    },
                    new Div
                    {
                        Class = "isles-col-proxy",
                        Children =
                        [
                            new ArcTooltip
                            {
                                Content = item.EndpointDisplay,
                                Class = "isles-tip-wrap",
                                Children = [new Text(item.EndpointDisplay) { Class = "isles-proxy-endpoint" }],
                            },
                            new Text(item.HasPassword ? ShellLocalization.T(locale, "proxies.passwordEncrypted") : ShellLocalization.T(locale, "proxies.noPassword")) { Class = "isles-meta-muted" },
                        ],
                    },
                    new Text(createdDisplay) { Class = "isles-col-time" },
                    new Div
                    {
                        Class = "isles-col-actions-compact",
                        Children =
                        [
                            new ArcButton
                            {
                                Variant = ButtonVariant.Secondary,
                                Size = ControlSize.Small,
                                Disabled = isChecking,
                                OnClick = _ => onCheckSingle(item.Id, item.Name),
                                Children = [new Text(isChecking ? ShellLocalization.T(locale, "proxies.checking") : ShellLocalization.T(locale, "proxies.action.check"))],
                            },
                            new ArcTooltip
                            {
                                Content = ShellLocalization.T(locale, "proxies.action.delete"),
                                Children =
                                [
                                    new ClickArea
                                    {
                                        Class = "isles-click isles-icon-danger",
                                        AriaLabel = ShellLocalization.T(locale, "proxies.action.delete"),
                                        OnClick = _ => onDelete(item.Id, item.Name, boundCount),
                                        Children = [new Icon(ArcIcons.Trash2) { Size = "14px" }],
                                    },
                                ],
                            },
                        ],
                    },
                ],
            });
        }

        return new Div
        {
            Class = "isles-table-body",
            Children =
            [
                new Div
                {
                    Class = "isles-table-header",
                    Children =
                    [
                        new Text(ShellLocalization.T(locale, "proxies.col.name")) { Class = "isles-col-name" },
                        new Text(ShellLocalization.T(locale, "proxies.col.endpoint")) { Class = "isles-col-proxy" },
                        new Text(ShellLocalization.T(locale, "common.createdAt")) { Class = "isles-col-time" },
                        new Div { Class = "isles-col-actions-compact-header", Children = [new Text(ShellLocalization.T(locale, "common.actions"))] },
                    ],
                },
                .. rows,
            ],
        };
    }
}
