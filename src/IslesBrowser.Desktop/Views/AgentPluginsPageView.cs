using AwA.Arc;
using AwAUI.Svg;
using AwAUI.UI;
using ArcButton = AwA.Arc.Button;
using ArcStatusDot = AwA.Arc.StatusDot;
using ClickArea = AwAUI.UI.Button;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建现代化「插件配置」集成列表页：
/// 顶部呈现常驻低噪安全护栏条（<c>AgentSafeMode</c> / <c>workspace-host.lock</c> / <c>Fail-Closed</c>），
/// 下方以扁平发丝线集成行统一管理浏览器内置侧边栏插件（形态 2）、MCP Server 外部智能体连接器与本地自动化 API/CDP 接口。
/// </summary>
internal static class AgentPluginsPageView
{
    /// <summary>
    /// 生成插件配置页面节点树。
    /// </summary>
    /// <param name="locale">当前生效界面语言代码。</param>
    /// <param name="sidePanelEnabled">形态 2 浏览器内置侧边栏插件当前是否已开启 Opt-In。</param>
    /// <param name="automationApiBaseUrl">当前运行中的本地回环自动化 API 地址（未启动时为 <see langword="null"/>）。</param>
    /// <param name="enableRemoteDebugging">启动环境时是否默认开启本地 CDP。</param>
    /// <param name="automationDiscoveryPath">发现文件绝对路径。</param>
    /// <param name="onToggleSidePanel">切换形态 2 浏览器内置侧边栏插件 Opt-In 回调。</param>
    /// <param name="onOpenAutomationSettings">跳转系统设置页配置本地 CDP / API 回调。</param>
    /// <param name="expandedPluginKey">当前展开技术详情的插件键名（可为空）。</param>
    /// <param name="onTogglePluginDetails">展开或收起指定插件详情回调。</param>
    /// <returns>页面容器节点。</returns>
    public static Div Build(
        string locale,
        bool sidePanelEnabled,
        string? automationApiBaseUrl,
        bool enableRemoteDebugging,
        string automationDiscoveryPath,
        Action<bool> onToggleSidePanel,
        Action onOpenAutomationSettings,
        string? expandedPluginKey = "mcp",
        Action<string>? onTogglePluginDetails = null)
    {
        var apiRunning = !string.IsNullOrWhiteSpace(automationApiBaseUrl);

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
                                new Text(ShellLocalization.T(locale, "plugins.title")) { Class = "isles-page-title" },
                                new Text(ShellLocalization.T(locale, "plugins.subtitle")) { Class = "isles-page-subtitle" },
                            ],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-security-strip",
                    Children =
                    [
                        new Icon(ArcIcons.ShieldCheck) { Size = "15px" },
                        new Text(ShellLocalization.T(locale, "plugins.securityGuardBanner")),
                    ],
                },
                new Div
                {
                    Class = "isles-integration-list",
                    Children =
                    [
                        BuildIntegrationItem(
                            locale,
                            key: "sidepanel",
                            icon: ArcIcons.PanelRight,
                            title: ShellLocalization.T(locale, "plugins.sidepanel.title"),
                            desc: ShellLocalization.T(locale, "plugins.sidepanel.desc"),
                            statusTone: sidePanelEnabled ? StatusDotTone.Success : StatusDotTone.Neutral,
                            statusText: ShellLocalization.T(locale, sidePanelEnabled ? "plugins.status.enabled" : "plugins.status.disabled"),
                            primaryControl: new ClickArea
                            {
                                Class = sidePanelEnabled ? "isles-click isles-switch-pill isles-switch-pill-on" : "isles-click isles-switch-pill",
                                OnClick = _ => onToggleSidePanel(!sidePanelEnabled),
                                Children =
                                [
                                    new Text(ShellLocalization.T(locale, sidePanelEnabled ? "plugins.status.enabled" : "agent.sidePanelOn")),
                                ],
                            },
                            expanded: string.Equals(expandedPluginKey, "sidepanel", StringComparison.Ordinal),
                            onToggleDetails: onTogglePluginDetails,
                            detailsNodes:
                            [
                                BuildKvRow(ShellLocalization.T(locale, "plugins.sidepanel.manifestKey"), "extensions/isles-agent-sidepanel (MV3)"),
                                BuildKvRow(ShellLocalization.T(locale, "plugins.sidepanel.footprintKey"), ShellLocalization.T(locale, "plugins.sidepanel.footprintVal")),
                                BuildKvRow(ShellLocalization.T(locale, "plugins.sidepanel.transportKey"), ShellLocalization.T(locale, "plugins.sidepanel.transportVal")),
                            ]),
                        BuildIntegrationItem(
                            locale,
                            key: "mcp",
                            icon: ArcIcons.Cpu,
                            title: ShellLocalization.T(locale, "plugins.mcp.title"),
                            desc: ShellLocalization.T(locale, "plugins.mcp.desc"),
                            statusTone: StatusDotTone.Success,
                            statusText: ShellLocalization.T(locale, "plugins.mcp.badge"),
                            primaryControl: null,
                            expanded: string.Equals(expandedPluginKey, "mcp", StringComparison.Ordinal),
                            onToggleDetails: onTogglePluginDetails,
                            detailsNodes:
                            [
                                BuildKvRow(ShellLocalization.T(locale, "plugins.mcp.policyKey"), ShellLocalization.T(locale, "plugins.mcp.policyVal")),
                                BuildKvRow(ShellLocalization.T(locale, "plugins.mcp.hostLockKey"), ShellLocalization.T(locale, "plugins.mcp.hostLockVal")),
                                new Div
                                {
                                    Class = "isles-code-box",
                                    Children =
                                    [
                                        new Text("{ \"mcpServers\": { \"isles-browser\": { \"command\": \"isles\", \"args\": [\"mcp\"] } } }") { Class = "isles-code-text" },
                                    ],
                                },
                            ]),
                        BuildIntegrationItem(
                            locale,
                            key: "api",
                            icon: ArcIcons.Terminal,
                            title: ShellLocalization.T(locale, "plugins.api.title"),
                            desc: ShellLocalization.T(locale, "plugins.api.desc"),
                            statusTone: apiRunning ? StatusDotTone.Success : StatusDotTone.Neutral,
                            statusText: apiRunning
                                ? ShellLocalization.Tf(locale, "settings.automation.apiRunningBadge", automationApiBaseUrl!)
                                : ShellLocalization.T(locale, "settings.automation.apiStoppedBadge"),
                            primaryControl: new ArcButton
                            {
                                Variant = ButtonVariant.Secondary,
                                Size = ControlSize.Small,
                                OnClick = _ => onOpenAutomationSettings(),
                                Children = [new Text(ShellLocalization.T(locale, "plugins.api.openSettingsBtn"))],
                            },
                            expanded: string.Equals(expandedPluginKey, "api", StringComparison.Ordinal),
                            onToggleDetails: onTogglePluginDetails,
                            detailsNodes:
                            [
                                BuildKvRow(ShellLocalization.T(locale, "plugins.api.cdpKey"), ShellLocalization.T(locale, enableRemoteDebugging ? "settings.automation.onLoopback" : "settings.automation.off")),
                                BuildKvRow(ShellLocalization.T(locale, "plugins.api.discoveryKey"), automationDiscoveryPath),
                                new Text(ShellLocalization.T(locale, "settings.automation.securityNote")) { Class = "isles-field-hint" },
                            ]),
                    ],
                },
            ],
        };
    }

    /// <summary>构建单条集成行（图标、标题与描述、状态圆点、主操作及可展开详情抽屉）。</summary>
    /// <param name="locale">界面语言代码。</param>
    /// <param name="key">集成唯一键。</param>
    /// <param name="icon">Lucide 图标。</param>
    /// <param name="title">集成名称。</param>
    /// <param name="desc">一句简介。</param>
    /// <param name="statusTone">状态圆点色调。</param>
    /// <param name="statusText">状态文案。</param>
    /// <param name="primaryControl">可选主操作控件。</param>
    /// <param name="expanded">是否展开技术详情。</param>
    /// <param name="onToggleDetails">切换详情回调。</param>
    /// <param name="detailsNodes">详情子节点列表。</param>
    /// <returns>集成项节点。</returns>
    private static Div BuildIntegrationItem(
        string locale,
        string key,
        SvgDocument icon,
        string title,
        string desc,
        StatusDotTone statusTone,
        string statusText,
        Node? primaryControl,
        bool expanded,
        Action<string>? onToggleDetails,
        IReadOnlyList<Node> detailsNodes)
    {
        var actionNodes = new List<Node>
        {
            new ArcStatusDot
            {
                Tone = statusTone,
                Label = statusText,
                ShowLabel = true,
            },
        };

        if (primaryControl is not null)
        {
            actionNodes.Add(primaryControl);
        }

        actionNodes.Add(new ClickArea
        {
            Class = "isles-click isles-agent-pill-toggle",
            OnClick = _ => onToggleDetails?.Invoke(key),
            Children =
            [
                new Text(ShellLocalization.T(locale, expanded ? "plugins.detailsHide" : "plugins.detailsShow")),
                new Icon(expanded ? ArcIcons.ChevronDown : ArcIcons.ChevronRight) { Size = "13px" },
            ],
        });

        var itemChildren = new List<Node>
        {
            new Div
            {
                Class = "isles-integration-row",
                Children =
                [
                    new Div
                    {
                        Class = "isles-integration-left",
                        Children =
                        [
                            new Div
                            {
                                Class = "isles-integration-icon",
                                Children = [new Icon(icon) { Size = "18px" }],
                            },
                            new Div
                            {
                                Class = "isles-panel-title-wrap",
                                Children =
                                [
                                    new Text(title) { Class = "isles-panel-title" },
                                    new Text(desc) { Class = "isles-panel-desc" },
                                ],
                            },
                        ],
                    },
                    new Div
                    {
                        Class = "isles-integration-actions",
                        Children = [.. actionNodes],
                    },
                ],
            },
        };

        if (expanded)
        {
            itemChildren.Add(new Div
            {
                Class = "isles-integration-details",
                Children = [.. detailsNodes],
            });
        }

        return new Div
        {
            Class = "isles-integration-item",
            Children = [.. itemChildren],
        };
    }

    /// <summary>构建单行键值说明。</summary>
    /// <param name="key">键名。</param>
    /// <param name="val">值文本。</param>
    /// <returns>行容器节点。</returns>
    private static Div BuildKvRow(string key, string val) =>
        new()
        {
            Class = "isles-kv-row",
            Children =
            [
                new Text(key) { Class = "isles-kv-key" },
                new Text(val) { Class = "isles-kv-val" },
            ],
        };
}
