using System.Globalization;
using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Desktop.Services;
using ArcButton = AwA.Arc.Button;
using ArcInput = AwA.Arc.Input;
using ArcSelect = AwA.Arc.Select;
using ArcSelectOption = AwA.Arc.SelectOption;
using ArcStatusDot = AwA.Arc.StatusDot;
using ArcTooltip = AwA.Arc.Tooltip;
using ClickArea = AwAUI.UI.Button;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建“环境管理”主工作区视图（搜索筛选、离线自检入口、启动/停止与删除操作）。
/// </summary>
internal static class ProfilesPageView
{
    /// <summary>
    /// 生成环境管理页面节点树。
    /// </summary>
    /// <param name="locale">
    /// 当前生效语言代码。
    /// </param>
    /// <param name="profiles">
    /// 本地全部浏览器环境列表。
    /// </param>
    /// <param name="proxies">
    /// 本地全部代理池列表（用于解析绑定展示）。
    /// </param>
    /// <param name="runningSessions">
    /// 当前运行中会话快照字典。
    /// </param>
    /// <param name="launchingIds">
    /// 当前处于启动中状态的环境标识集合。
    /// </param>
    /// <param name="selectedIds">
    /// 当前多选勾选的环境标识集合。
    /// </param>
    /// <param name="bulkProxySelection">
    /// 批量换绑代理选择值。
    /// </param>
    /// <param name="bulkGroupInput">
    /// 批量设置分组输入文本。
    /// </param>
    /// <param name="bulkBusy">
    /// 是否正在执行批量操作。
    /// </param>
    /// <param name="syncStatus">
    /// 当前多窗口受控 CDP 同步状态。
    /// </param>
    /// <param name="hasKernel">
    /// 当前是否已检测到可用内核。
    /// </param>
    /// <param name="searchQuery">
    /// 当前搜索框文本。
    /// </param>
    /// <param name="selectedGroupKey">
    /// 当前选中的快捷分组筛选键值。
    /// </param>
    /// <param name="searchInputRef">
    /// 可选搜索输入框元素引用（供全局快捷键 <c>Ctrl+K</c> 快速聚焦）。
    /// </param>
    /// <param name="onSearchChanged">
    /// 搜索框文本变更回调。
    /// </param>
    /// <param name="onGroupSelected">
    /// 快捷分组筛选胶囊点击回调。
    /// </param>
    /// <param name="onRefresh">
    /// 刷新按钮回调。
    /// </param>
    /// <param name="onTileWindows">
    /// 一键网格排布运行中窗口回调。
    /// </param>
    /// <param name="onOpenSync">
    /// 打开多窗口受控 CDP 同步器弹窗回调。
    /// </param>
    /// <param name="onOpenBackup">
    /// 打开备份/恢复弹窗回调。
    /// </param>
    /// <param name="onOpenCreate">
    /// 打开创建环境弹窗回调。
    /// </param>
    /// <param name="onToggleSelect">
    /// 切换单行勾选回调。
    /// </param>
    /// <param name="onToggleSelectAll">
    /// 全选/取消全选当前列表回调。
    /// </param>
    /// <param name="onClearSelection">
    /// 清空勾选回调。
    /// </param>
    /// <param name="onBulkProxyChanged">
    /// 批量代理选择变化回调。
    /// </param>
    /// <param name="onBulkGroupChanged">
    /// 批量分组输入变化回调。
    /// </param>
    /// <param name="onBulkLaunch">
    /// 批量错峰启动回调。
    /// </param>
    /// <param name="onBulkStop">
    /// 批量停止回调。
    /// </param>
    /// <param name="onBulkApplyProxy">
    /// 批量换绑代理应用回调。
    /// </param>
    /// <param name="onBulkApplyGroup">
    /// 批量设置分组应用回调。
    /// </param>
    /// <param name="onBulkDelete">
    /// 批量安全删除回调。
    /// </param>
    /// <param name="onLaunch">
    /// 启动环境回调。
    /// </param>
    /// <param name="onLaunchCheckup">
    /// 启动离线指纹自检回调。
    /// </param>
    /// <param name="onClone">
    /// 克隆环境回调。
    /// </param>
    /// <param name="onEditFingerprint">
    /// 打开细粒度自定义指纹微调弹窗回调。
    /// </param>
    /// <param name="onStop">
    /// 停止运行中环境回调。
    /// </param>
    /// <param name="onDelete">
    /// 删除环境回调。
    /// </param>
    /// <returns>
    /// 环境管理页面容器节点。
    /// </returns>
    public static Div Build(
        string locale,
        IReadOnlyList<BrowserProfile> profiles,
        IReadOnlyList<ProxyServer> proxies,
        IReadOnlyDictionary<Guid, ProfileSessionInfo> runningSessions,
        IReadOnlySet<Guid> launchingIds,
        IReadOnlySet<Guid> selectedIds,
        string bulkProxySelection,
        string bulkGroupInput,
        bool bulkBusy,
        WindowSyncStatus syncStatus,
        bool hasKernel,
        string searchQuery,
        string selectedGroupKey,
        Ref<Element>? searchInputRef,
        Action<string> onSearchChanged,
        Action<string> onGroupSelected,
        Action onRefresh,
        Action onTileWindows,
        Action onOpenSync,
        Action onOpenBackup,
        Action onOpenCreate,
        Action<Guid> onToggleSelect,
        Action<IReadOnlyList<Guid>> onToggleSelectAll,
        Action onClearSelection,
        Action<string> onBulkProxyChanged,
        Action<string> onBulkGroupChanged,
        Action onBulkLaunch,
        Action onBulkStop,
        Action onBulkApplyProxy,
        Action onBulkApplyGroup,
        Action onBulkDelete,
        Action<BrowserProfile> onLaunch,
        Action<BrowserProfile> onLaunchCheckup,
        Action<BrowserProfile> onClone,
        Action<BrowserProfile> onEditFingerprint,
        Action<Guid, string> onStop,
        Action<Guid, string> onDelete)
    {
        var proxyLookup = proxies.ToDictionary(p => p.Id);
        var effectiveGroupKey = ProfileGroupFilter.CoerceSelection(selectedGroupKey, profiles);
        var groupChips = ProfileGroupFilter.BuildChips(
            profiles,
            ShellLocalization.T(locale, "profiles.groupFilter.all"),
            ShellLocalization.T(locale, "profiles.groupFilter.ungrouped"));
        var filtered = ProfileGroupFilter.Apply(profiles, proxyLookup, effectiveGroupKey, searchQuery);

        Node contentNode = filtered.Count == 0
            ? BuildEmptyState(locale, profiles.Count == 0, onOpenCreate)
            : BuildTable(
                locale,
                filtered,
                proxyLookup,
                runningSessions,
                launchingIds,
                selectedIds,
                hasKernel,
                onToggleSelect,
                onToggleSelectAll,
                onLaunch,
                onLaunchCheckup,
                onClone,
                onEditFingerprint,
                onStop,
                onDelete);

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
                            new Text(ShellLocalization.T(locale, "profiles.title")) { Class = "isles-page-title" },
                            new Text(ShellLocalization.Tf(locale, "profiles.subtitle", profiles.Count)) { Class = "isles-page-subtitle" },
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
                                Disabled = runningSessions.Count == 0,
                                OnClick = _ => onTileWindows(),
                                Children =
                                [
                                    new Div
                                    {
                                        Class = "isles-btn-content",
                                        Children =
                                        [
                                            new Icon(ArcIcons.Square) { Size = "14px" },
                                            new Text(ShellLocalization.T(locale, "profiles.tileBtn")),
                                        ],
                                    },
                                ],
                            },
                            new ArcButton
                            {
                                Variant = syncStatus.Active ? ButtonVariant.Primary : ButtonVariant.Secondary,
                                Size = ControlSize.Small,
                                OnClick = _ => onOpenSync(),
                                Children =
                                [
                                    new Div
                                    {
                                        Class = "isles-btn-content",
                                        Children =
                                        [
                                            new Icon(ArcIcons.RefreshCw) { Size = "14px" },
                                            new Text(syncStatus.Active
                                                ? ShellLocalization.Tf(locale, "profiles.syncActiveBtn", syncStatus.FollowerProfileIds.Count)
                                                : ShellLocalization.T(locale, "profiles.syncBtn")),
                                        ],
                                    },
                                ],
                            },
                            new ArcButton
                            {
                                Variant = ButtonVariant.Secondary,
                                Size = ControlSize.Small,
                                OnClick = _ => onOpenBackup(),
                                Children =
                                [
                                    new Div
                                    {
                                        Class = "isles-btn-content",
                                        Children =
                                        [
                                            new Icon(ArcIcons.Archive) { Size = "14px" },
                                            new Text(ShellLocalization.T(locale, "profiles.backupBtn")),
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
                                            new Icon(ArcIcons.Plus) { Size = "15px" },
                                            new Text(ShellLocalization.T(locale, "profiles.createBtn")),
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
                                Placeholder = ShellLocalization.T(locale, "profiles.searchPlaceholder"),
                                Value = searchQuery,
                                ValueChanged = onSearchChanged,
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
                                    new Icon(ArcIcons.RefreshCw) { Size = "14px" },
                                    new Text(ShellLocalization.T(locale, "common.refresh")),
                                ],
                            },
                        ],
                    },
                ],
            },
        };

        if (groupChips.Count > 1)
        {
            var chipNodes = new List<Node>(groupChips.Count);
            foreach (var chip in groupChips)
            {
                var chipKey = chip.Key;
                var isActive = string.Equals(effectiveGroupKey, chipKey, StringComparison.OrdinalIgnoreCase);
                chipNodes.Add(new ClickArea
                {
                    Class = isActive ? "isles-click isles-group-chip isles-group-chip-active" : "isles-click isles-group-chip",
                    Attributes = { ["aria-pressed"] = isActive ? "true" : "false" },
                    OnClick = _ => onGroupSelected(chipKey),
                    Children =
                    [
                        new Text(chip.Label),
                        new Text(chip.Count.ToString(CultureInfo.InvariantCulture)) { Class = "isles-group-chip-count" },
                    ],
                });
            }

            pageChildren.Add(new Div
            {
                Class = "isles-group-chips",
                Children = [.. chipNodes],
            });
        }

        if (selectedIds.Count > 0)
        {
            var bulkProxyOptions = new List<ArcSelectOption>
            {
                new(CreateProfileDialogView.DirectProxyOptionValue, ShellLocalization.T(locale, "profiles.proxyDirect"), null, null, true),
            };
            foreach (var px in proxies)
            {
                bulkProxyOptions.Add(new ArcSelectOption(px.Id.ToString("D"), px.Name, px.EndpointDisplay, null, true));
            }

            pageChildren.Add(new Div
            {
                Class = "isles-bulk-bar",
                Children =
                [
                    new Text(ShellLocalization.Tf(locale, "profiles.bulk.selected", selectedIds.Count)) { Class = "isles-bulk-count" },
                    new ArcButton
                    {
                        Variant = ButtonVariant.Primary,
                        Size = ControlSize.Small,
                        Disabled = bulkBusy || !hasKernel,
                        OnClick = _ => onBulkLaunch(),
                        Children = [new Text(ShellLocalization.T(locale, "profiles.bulk.launch"))],
                    },
                    new ArcButton
                    {
                        Variant = ButtonVariant.Secondary,
                        Size = ControlSize.Small,
                        Disabled = bulkBusy,
                        OnClick = _ => onBulkStop(),
                        Children = [new Text(ShellLocalization.T(locale, "profiles.bulk.stop"))],
                    },
                    new Div
                    {
                        Class = "isles-bulk-proxy-select",
                        Children =
                        [
                            new ArcSelect
                            {
                                Size = ControlSize.Small,
                                Options = bulkProxyOptions,
                                Value = bulkProxySelection,
                                ValueChanged = onBulkProxyChanged,
                            },
                        ],
                    },
                    new ArcButton
                    {
                        Variant = ButtonVariant.Secondary,
                        Size = ControlSize.Small,
                        Disabled = bulkBusy,
                        OnClick = _ => onBulkApplyProxy(),
                        Children = [new Text(ShellLocalization.T(locale, "profiles.bulk.applyProxy"))],
                    },
                    new Div
                    {
                        Class = "isles-bulk-group-input",
                        Children =
                        [
                            new ArcInput
                            {
                                Size = ControlSize.Small,
                                Placeholder = ShellLocalization.T(locale, "profiles.bulk.groupPlaceholder"),
                                Value = bulkGroupInput,
                                ValueChanged = onBulkGroupChanged,
                            },
                        ],
                    },
                    new ArcButton
                    {
                        Variant = ButtonVariant.Secondary,
                        Size = ControlSize.Small,
                        Disabled = bulkBusy,
                        OnClick = _ => onBulkApplyGroup(),
                        Children = [new Text(ShellLocalization.T(locale, "profiles.bulk.applyGroup"))],
                    },
                    new ArcButton
                    {
                        Variant = ButtonVariant.Secondary,
                        Size = ControlSize.Small,
                        Disabled = bulkBusy,
                        OnClick = _ => onBulkDelete(),
                        Children = [new Text(ShellLocalization.T(locale, "profiles.bulk.delete"))],
                    },
                    new ArcButton
                    {
                        Variant = ButtonVariant.Text,
                        Size = ControlSize.Small,
                        Disabled = bulkBusy,
                        OnClick = _ => onClearSelection(),
                        Children = [new Text(ShellLocalization.T(locale, "profiles.bulk.clear"))],
                    },
                ],
            });
        }

        pageChildren.Add(contentNode);

        return new Div
        {
            Class = "isles-page",
            Children = [.. pageChildren],
        };
    }

    /// <summary>
    /// 构建空列表或搜索无结果提示区。
    /// </summary>
    /// <param name="locale">
    /// 当前生效语言代码。
    /// </param>
    /// <param name="isWorkspaceEmpty">
    /// 为 <see langword="true"/> 表示尚未创建任何环境，否则为搜索未命中。
    /// </param>
    /// <param name="onOpenCreate">
    /// 打开创建弹窗回调。
    /// </param>
    /// <returns>
    /// 空状态容器节点。
    /// </returns>
    private static Div BuildEmptyState(string locale, bool isWorkspaceEmpty, Action onOpenCreate)
    {
        var emptyChildren = new List<Node>
        {
            new Div
            {
                Class = "isles-empty-icon",
                Children = [new Icon(ArcIcons.Globe) { Size = "20px" }],
            },
            new Text(isWorkspaceEmpty ? ShellLocalization.T(locale, "profiles.empty.title") : ShellLocalization.T(locale, "profiles.emptySearch.title")) { Class = "isles-empty-title" },
            new Text(isWorkspaceEmpty ? ShellLocalization.T(locale, "profiles.empty.desc") : ShellLocalization.T(locale, "profiles.emptySearch.desc")) { Class = "isles-empty-desc" },
        };

        if (isWorkspaceEmpty)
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
                            new Text(ShellLocalization.T(locale, "profiles.createBtn")),
                        ],
                    },
                ],
            });
        }

        return new Div { Class = "isles-empty-box", Children = [.. emptyChildren] };
    }

    /// <summary>
    /// 构建环境列表表头与全部数据行。
    /// </summary>
    /// <param name="locale">
    /// 当前生效语言代码。
    /// </param>
    /// <param name="filtered">
    /// 过滤后的环境列表。
    /// </param>
    /// <param name="proxyLookup">
    /// 按标识索引的代理查找表。
    /// </param>
    /// <param name="runningSessions">
    /// 运行中会话字典。
    /// </param>
    /// <param name="launchingIds">
    /// 正在启动中的环境集合。
    /// </param>
    /// <param name="selectedIds">
    /// 当前多选勾选的环境集合。
    /// </param>
    /// <param name="hasKernel">
    /// 是否存在可用内核。
    /// </param>
    /// <param name="onToggleSelect">
    /// 切换单行勾选回调。
    /// </param>
    /// <param name="onToggleSelectAll">
    /// 全选/取消全选当前列表回调。
    /// </param>
    /// <param name="onLaunch">
    /// 启动回调。
    /// </param>
    /// <param name="onLaunchCheckup">
    /// 离线自检回调。
    /// </param>
    /// <param name="onClone">
    /// 克隆环境回调。
    /// </param>
    /// <param name="onEditFingerprint">
    /// 打开细粒度自定义指纹微调弹窗回调。
    /// </param>
    /// <param name="onStop">
    /// 停止回调。
    /// </param>
    /// <param name="onDelete">
    /// 删除回调。
    /// </param>
    /// <returns>
    /// 表格容器节点。
    /// </returns>
    private static Div BuildTable(
        string locale,
        IReadOnlyList<BrowserProfile> filtered,
        Dictionary<Guid, ProxyServer> proxyLookup,
        IReadOnlyDictionary<Guid, ProfileSessionInfo> runningSessions,
        IReadOnlySet<Guid> launchingIds,
        IReadOnlySet<Guid> selectedIds,
        bool hasKernel,
        Action<Guid> onToggleSelect,
        Action<IReadOnlyList<Guid>> onToggleSelectAll,
        Action<BrowserProfile> onLaunch,
        Action<BrowserProfile> onLaunchCheckup,
        Action<BrowserProfile> onClone,
        Action<BrowserProfile> onEditFingerprint,
        Action<Guid, string> onStop,
        Action<Guid, string> onDelete)
    {
        var filteredIds = filtered.Select(p => p.Id).ToList();
        var allSelected = filteredIds.Count > 0 && filteredIds.All(id => selectedIds.Contains(id));
        var rows = new List<Node>(filtered.Count);
        foreach (var profile in filtered)
        {
            var p = profile;
            var isRunning = runningSessions.TryGetValue(p.Id, out var activeSession);
            var isLaunching = launchingIds.Contains(p.Id);
            var isSelected = selectedIds.Contains(p.Id);

            var titleChildren = new List<Node> { new Text(p.Name) { Class = "isles-row-title" } };
            if (!string.IsNullOrWhiteSpace(p.GroupName))
            {
                titleChildren.Add(new Text(p.GroupName) { Class = "isles-inline-tag" });
            }

            if (p.FingerprintOverrides is { IsEmpty: false })
            {
                titleChildren.Add(new Text(ShellLocalization.T(locale, "profiles.badge.customFp")) { Class = "isles-inline-tag" });
            }

            if (p.StartupUrls is { Count: > 0 })
            {
                titleChildren.Add(new Text(ShellLocalization.Tf(locale, "profiles.startupCount", p.StartupUrls.Count)) { Class = "isles-inline-tag" });
            }

            if (p.ExtensionPaths is { Count: > 0 })
            {
                titleChildren.Add(new Text(ShellLocalization.Tf(locale, "profiles.extensionCount", p.ExtensionPaths.Count)) { Class = "isles-inline-tag" });
            }

            if (isRunning && activeSession is not null)
            {
                titleChildren.Add(new ArcStatusDot
                {
                    Tone = StatusDotTone.Success,
                    Label = ShellLocalization.Tf(locale, "profiles.status.running", activeSession.Timezone),
                    ShowLabel = true,
                });
                if (activeSession.CdpPort is int cdpPort)
                {
                    titleChildren.Add(new Text(ShellLocalization.Tf(locale, "profiles.debugPort", cdpPort.ToString(CultureInfo.InvariantCulture))) { Class = "isles-inline-tag" });
                }
            }

            var proxyNodeChildren = new List<Node>();
            if (p.ProxyId is Guid pid && proxyLookup.TryGetValue(pid, out var boundProxy))
            {
                var endpoint = $"{boundProxy.Protocol.ToString().ToUpperInvariant()} · {boundProxy.Host}:{boundProxy.Port}";
                proxyNodeChildren.Add(new ArcTooltip
                {
                    Content = endpoint,
                    Class = "isles-tip-wrap",
                    Children = [new Text(endpoint) { Class = "isles-proxy-endpoint" }],
                });
                proxyNodeChildren.Add(new Text(boundProxy.Name) { Class = "isles-inline-tag" });
                if (boundProxy.LastHealth is { } pxHealth)
                {
                    if (pxHealth.Ok && pxHealth.LatencyMs.HasValue)
                    {
                        proxyNodeChildren.Add(new Text($"{pxHealth.LatencyMs.Value.ToString(CultureInfo.InvariantCulture)} ms") { Class = "isles-health-ok" });
                    }
                    else if (!pxHealth.Ok)
                    {
                        proxyNodeChildren.Add(new ArcTooltip
                        {
                            Content = string.IsNullOrWhiteSpace(pxHealth.ErrorMessage)
                                ? ShellLocalization.T(locale, "proxies.health.failed")
                                : pxHealth.ErrorMessage,
                            Class = "isles-tip-wrap",
                            Children = [new Text(ShellLocalization.T(locale, "profiles.proxyOffline")) { Class = "isles-health-fail" }],
                        });
                    }
                }
            }
            else
            {
                proxyNodeChildren.Add(new Text(ShellLocalization.T(locale, "profiles.proxyDirect")) { Class = "isles-row-sub" });
            }

            var subInfo = string.IsNullOrWhiteSpace(p.Notes)
                ? $"ID: {p.Id.ToString("N")[..8]}"
                : $"ID: {p.Id.ToString("N")[..8]} · {p.Notes}";
            var createdDisplay = p.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

            rows.Add(new Div
            {
                Class = "isles-table-row",
                Children =
                [
                    new Div
                    {
                        Class = "isles-col-check",
                        Children =
                        [
                            new ClickArea
                            {
                                Class = isSelected ? "isles-click isles-checkbox isles-checkbox-checked" : "isles-click isles-checkbox",
                                Role = Role.CheckBox,
                                AriaLabel = ShellLocalization.Tf(locale, "profiles.selectRow", p.Name),
                                Attributes = { ["aria-checked"] = isSelected ? "true" : "false" },
                                OnClick = _ => onToggleSelect(p.Id),
                                Children = isSelected ? [new Text("✓") { Class = "isles-checkbox-mark" }] : [],
                            },
                        ],
                    },
                    new Div
                    {
                        Class = "isles-col-name",
                        Children =
                        [
                            new Div { Class = "isles-row-title-line", Children = [.. titleChildren] },
                            new Text(subInfo) { Class = "isles-row-sub" },
                        ],
                    },
                    new Div
                    {
                        Class = "isles-col-proxy",
                        Children = [.. proxyNodeChildren],
                    },
                    new Text(createdDisplay) { Class = "isles-col-time" },
                    new Div
                    {
                        Class = "isles-col-actions",
                        Children =
                        [
                            new ArcTooltip
                            {
                                Content = ShellLocalization.T(locale, "profiles.action.clone"),
                                Children =
                                [
                                    new ClickArea
                                    {
                                        Class = "isles-click isles-icon-btn",
                                        AriaLabel = ShellLocalization.T(locale, "profiles.action.clone"),
                                        OnClick = _ => onClone(p),
                                        Children = [new Icon(ArcIcons.Copy) { Size = "15px" }],
                                    },
                                ],
                            },
                            new ArcTooltip
                            {
                                Content = ShellLocalization.T(locale, "profiles.action.editFp"),
                                Children =
                                [
                                    new ClickArea
                                    {
                                        Class = "isles-click isles-icon-btn",
                                        AriaLabel = ShellLocalization.T(locale, "profiles.action.editFp"),
                                        OnClick = _ => onEditFingerprint(p),
                                        Children = [new Icon(ArcIcons.Settings) { Size = "15px" }],
                                    },
                                ],
                            },
                            new ArcTooltip
                            {
                                Content = ShellLocalization.T(locale, "profiles.action.checkup"),
                                Children =
                                [
                                    new ClickArea
                                    {
                                        Class = "isles-click isles-icon-btn",
                                        AriaLabel = ShellLocalization.T(locale, "profiles.action.checkup"),
                                        OnClick = _ => onLaunchCheckup(p),
                                        Children = [new Icon(ArcIcons.ShieldCheck) { Size = "15px" }],
                                    },
                                ],
                            },
                            isRunning
                                ? new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    OnClick = _ => onStop(p.Id, p.Name),
                                    Children = [new Text(ShellLocalization.T(locale, "common.stop"))],
                                }
                                : new ArcButton
                                {
                                    Variant = hasKernel ? ButtonVariant.Primary : ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    Disabled = isLaunching,
                                    OnClick = _ => onLaunch(p),
                                    Children = [new Text(isLaunching ? ShellLocalization.T(locale, "common.launching") : ShellLocalization.T(locale, "common.open"))],
                                },
                            new ArcTooltip
                            {
                                Content = ShellLocalization.T(locale, "profiles.action.delete"),
                                Children =
                                [
                                    new ClickArea
                                    {
                                        Class = "isles-click isles-icon-danger",
                                        AriaLabel = ShellLocalization.T(locale, "profiles.action.delete"),
                                        OnClick = _ => onDelete(p.Id, p.Name),
                                        Children = [new Icon(ArcIcons.Trash2) { Size = "15px" }],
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
                        new Div
                        {
                            Class = "isles-col-check",
                            Children =
                            [
                                new ClickArea
                                {
                                    Class = allSelected ? "isles-click isles-checkbox isles-checkbox-checked" : "isles-click isles-checkbox",
                                    Role = Role.CheckBox,
                                    AriaLabel = ShellLocalization.T(locale, "profiles.selectAll"),
                                    Attributes = { ["aria-checked"] = allSelected ? "true" : "false" },
                                    OnClick = _ => onToggleSelectAll(filteredIds),
                                    Children = allSelected ? [new Text("✓") { Class = "isles-checkbox-mark" }] : [],
                                },
                            ],
                        },
                        new Text(ShellLocalization.T(locale, "profiles.col.name")) { Class = "isles-col-name" },
                        new Text(ShellLocalization.T(locale, "profiles.col.proxy")) { Class = "isles-col-proxy" },
                        new Text(ShellLocalization.T(locale, "common.createdAt")) { Class = "isles-col-time" },
                        new Div { Class = "isles-col-actions-header", Children = [new Text(ShellLocalization.T(locale, "common.actions"))] },
                    ],
                },
                .. rows,
            ],
        };
    }
}
