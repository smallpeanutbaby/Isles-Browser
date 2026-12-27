using System.Globalization;
using AwA.Arc;
using AwAUI.Svg;
using AwAUI.UI;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Settings;
using IslesBrowser.Desktop.Localization;
using ArcBadge = AwA.Arc.Badge;
using ArcButton = AwA.Arc.Button;
using ArcInput = AwA.Arc.Input;
using ArcSelect = AwA.Arc.Select;
using ArcSelectOption = AwA.Arc.SelectOption;
using ClickArea = AwAUI.UI.Button;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建现代化双栏索引「设置」页面（左侧 196px 设置目录 + 右侧无框发丝线分区表单）：
/// 取消五张纵向堆叠的大卡片与大片留白，按外观、内核、自动化与 CDP、AI 配置及本地合规五个焦点分区清晰组织。
/// </summary>
internal static class SettingsPageView
{
    /// <summary>外观与语言分区键。</summary>
    public const string TabAppearance = "appearance";

    /// <summary>浏览器内核分区键。</summary>
    public const string TabKernel = "kernel";

    /// <summary>自动化与本地 CDP 分区键。</summary>
    public const string TabAutomation = "automation";

    /// <summary>AI 配置快捷入口分区键。</summary>
    public const string TabAi = "ai";

    /// <summary>本地存储与开源合规分区键。</summary>
    public const string TabStorage = "storage";

    /// <summary>
    /// 生成双栏设置页面节点树。
    /// </summary>
    /// <param name="locale">当前生效的界面语言代码。</param>
    /// <param name="languagePreference">用户保存的语言偏好值（如 <c>auto</c>、<c>zh-CN</c>、<c>en-US</c>）。</param>
    /// <param name="isDark">当前是否为深色主题。</param>
    /// <param name="minimizeToTrayOnClose">点击关闭按钮时是否最小化至系统托盘而非直接退出。</param>
    /// <param name="kernel">当前探测到的内核元数据；未定位到时为 <see langword="null"/>。</param>
    /// <param name="kernelPathInput">内核路径输入框当前文本。</param>
    /// <param name="ipLookupInput">出口 IP 查询接口输入框当前文本。</param>
    /// <param name="enableRemoteDebugging">启动环境时是否默认开启仅绑定 <c>127.0.0.1</c> 的本地 CDP 调试。</param>
    /// <param name="enableAutomationApi">是否开启本地回环认证自动化 HTTP API 服务。</param>
    /// <param name="automationApiPortInput">本地自动化 API 监听端口输入文本（<c>0</c> 表示自动分配）。</param>
    /// <param name="automationApiBaseUrl">当前运行中的本地自动化 API 回环基础地址；未运行时为 <see langword="null"/>。</param>
    /// <param name="automationDiscoveryPath">本机自动化 API 发现文件（<c>automation-api.json</c>）绝对路径。</param>
    /// <param name="dataDirectory">本机数据目录绝对路径。</param>
    /// <param name="savingKernelSettings">是否正在保存内核与出口设置。</param>
    /// <param name="savingAutomationSettings">是否正在保存并应用自动化与本地 CDP 设置。</param>
    /// <param name="onLanguageChanged">语言偏好变更回调。</param>
    /// <param name="onThemeToggled">主题切换回调。</param>
    /// <param name="onMinimizeToTrayToggled">关闭时最小化到托盘偏好切换回调。</param>
    /// <param name="onKernelPathChanged">内核路径输入变更回调。</param>
    /// <param name="onIpLookupChanged">出口查询地址输入变更回调。</param>
    /// <param name="onSaveSettings">保存并检测内核回调。</param>
    /// <param name="onRemoteDebuggingToggled">本地 CDP 开关变更回调。</param>
    /// <param name="onAutomationApiToggled">本地自动化 API 开关变更回调。</param>
    /// <param name="onAutomationApiPortChanged">本地自动化 API 端口输入变更回调。</param>
    /// <param name="onSaveAutomationSettings">保存并应用本地 CDP 与自动化 API 设置回调。</param>
    /// <param name="agentProviders">可选已配置 AI 模型 Provider 列表。</param>
    /// <param name="onNavigateAiSection">跳转至独立 AI 配置页（模型/技能/插件）回调。</param>
    /// <param name="activeSettingsTab">当前激活的左侧设置索引分区键。</param>
    /// <param name="onSelectSettingsTab">切换左侧设置索引分区回调。</param>
    /// <returns>设置页面容器节点。</returns>
    public static Div Build(
        string locale,
        string languagePreference,
        bool isDark,
        bool minimizeToTrayOnClose,
        KernelInfo? kernel,
        string kernelPathInput,
        string ipLookupInput,
        bool enableRemoteDebugging,
        bool enableAutomationApi,
        string automationApiPortInput,
        string? automationApiBaseUrl,
        string automationDiscoveryPath,
        string dataDirectory,
        bool savingKernelSettings,
        bool savingAutomationSettings,
        Action<string> onLanguageChanged,
        Action<bool> onThemeToggled,
        Action<bool> onMinimizeToTrayToggled,
        Action<string> onKernelPathChanged,
        Action<string> onIpLookupChanged,
        Action onSaveSettings,
        Action<bool> onRemoteDebuggingToggled,
        Action<bool> onAutomationApiToggled,
        Action<string> onAutomationApiPortChanged,
        Action onSaveAutomationSettings,
        IReadOnlyList<AgentProviderConfig>? agentProviders = null,
        Action<NavSection>? onNavigateAiSection = null,
        string activeSettingsTab = TabAppearance,
        Action<string>? onSelectSettingsTab = null)
    {
        var systemResolved = AppLocalizer.GetDescriptor(AppLocalizer.ResolveEffectiveCode(AppSettings.DefaultLanguage));
        var languageOptions = new List<ArcSelectOption>
        {
            new(
                AppSettings.DefaultLanguage,
                ShellLocalization.Tf(locale, "settings.appearance.languageAuto", systemResolved.NativeName),
                ShellLocalization.T(locale, "settings.appearance.languageAutoDesc"),
                null,
                true),
        };
        foreach (var item in AppLocalizer.SupportedLocales)
        {
            languageOptions.Add(new ArcSelectOption(item.Code, item.NativeName, item.Code, null, true));
        }

        var codecText = kernel?.CodecProfile switch
        {
            KernelCodecProfile.Oss => ShellLocalization.T(locale, "settings.kernel.codecOss"),
            KernelCodecProfile.Full => ShellLocalization.T(locale, "settings.kernel.codecFull"),
            _ => ShellLocalization.T(locale, "settings.kernel.codecUnknown"),
        };

        var currentTab = string.IsNullOrWhiteSpace(activeSettingsTab) ? TabAppearance : activeSettingsTab;
        var activePane = currentTab switch
        {
            TabKernel => BuildKernelPane(locale, kernel, codecText, kernelPathInput, ipLookupInput, savingKernelSettings, onKernelPathChanged, onIpLookupChanged, onSaveSettings),
            TabAutomation => BuildAutomationPane(locale, enableRemoteDebugging, enableAutomationApi, automationApiPortInput, automationApiBaseUrl, automationDiscoveryPath, savingAutomationSettings, onRemoteDebuggingToggled, onAutomationApiToggled, onAutomationApiPortChanged, onSaveAutomationSettings),
            TabAi => BuildAiShortcutPane(locale, agentProviders?.Count ?? 0, onNavigateAiSection),
            TabStorage => BuildCompliancePane(locale, dataDirectory),
            _ => BuildAppearancePane(locale, languagePreference, isDark, minimizeToTrayOnClose, languageOptions, onLanguageChanged, onThemeToggled, onMinimizeToTrayToggled),
        };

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
                                new Text(ShellLocalization.T(locale, "settings.title")) { Class = "isles-page-title" },
                                new Text(ShellLocalization.T(locale, "settings.subtitle")) { Class = "isles-page-subtitle" },
                            ],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-settings-layout",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-settings-nav",
                            Children =
                            [
                                BuildSettingsNavItem(ShellLocalization.T(locale, "settings.nav.appearance"), ArcIcons.SunMoon, TabAppearance, currentTab, onSelectSettingsTab),
                                BuildSettingsNavItem(ShellLocalization.T(locale, "settings.nav.kernel"), ArcIcons.Cpu, TabKernel, currentTab, onSelectSettingsTab),
                                BuildSettingsNavItem(ShellLocalization.T(locale, "settings.nav.automation"), ArcIcons.Terminal, TabAutomation, currentTab, onSelectSettingsTab),
                                BuildSettingsNavItem(ShellLocalization.T(locale, "settings.nav.ai"), ArcIcons.Sparkles, TabAi, currentTab, onSelectSettingsTab),
                                BuildSettingsNavItem(ShellLocalization.T(locale, "settings.nav.storage"), ArcIcons.ShieldCheck, TabStorage, currentTab, onSelectSettingsTab),
                            ],
                        },
                        new Div
                        {
                            Class = "isles-settings-content",
                            Children = [activePane],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>构建左侧设置索引条目。</summary>
    /// <param name="label">分组标题。</param>
    /// <param name="icon">Lucide 图标。</param>
    /// <param name="tabKey">分区键。</param>
    /// <param name="activeKey">当前激活分区键。</param>
    /// <param name="onSelect">点击切换回调。</param>
    /// <returns>索引条目节点。</returns>
    private static ClickArea BuildSettingsNavItem(
        string label,
        SvgDocument icon,
        string tabKey,
        string activeKey,
        Action<string>? onSelect)
    {
        var active = string.Equals(tabKey, activeKey, StringComparison.Ordinal);
        return new ClickArea
        {
            Class = active ? "isles-click isles-settings-nav-item isles-settings-nav-item-active" : "isles-click isles-settings-nav-item",
            Attributes = { ["aria-current"] = active ? "true" : "false" },
            OnClick = _ => onSelect?.Invoke(tabKey),
            Children =
            [
                new Icon(icon) { Size = "15px" },
                new Text(label),
            ],
        };
    }

    /// <summary>构建分段切换器中的单个选项。</summary>
    /// <param name="label">选项文本。</param>
    /// <param name="active">是否为当前选中项。</param>
    /// <param name="onSelect">选中回调。</param>
    /// <param name="icon">可选前置图标。</param>
    /// <returns>选项按钮节点。</returns>
    private static ClickArea BuildSegment(string label, bool active, Action onSelect, SvgDocument? icon = null) =>
        new()
        {
            Class = active ? "isles-click isles-seg-item isles-seg-item-active" : "isles-click isles-seg-item",
            Attributes = { ["aria-pressed"] = active ? "true" : "false" },
            OnClick = _ => onSelect(),
            Children = icon is null
                ? [new Text(label)]
                : [new Icon(icon) { Size = "13px" }, new Text(label)],
        };

    /// <summary>构建「外观与语言」无框设置分区。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="languagePreference">语言偏好。</param>
    /// <param name="isDark">深色标记。</param>
    /// <param name="minimizeToTrayOnClose">关闭时是否最小化至系统托盘。</param>
    /// <param name="languageOptions">可选语言项列表。</param>
    /// <param name="onLanguageChanged">语言切换回调。</param>
    /// <param name="onThemeToggled">主题切换回调。</param>
    /// <param name="onMinimizeToTrayToggled">系统托盘偏好切换回调。</param>
    /// <returns>分区节点。</returns>
    private static Div BuildAppearancePane(
        string locale,
        string languagePreference,
        bool isDark,
        bool minimizeToTrayOnClose,
        List<ArcSelectOption> languageOptions,
        Action<string> onLanguageChanged,
        Action<bool> onThemeToggled,
        Action<bool> onMinimizeToTrayToggled)
    {
        return new Div
        {
            Class = "isles-settings-pane isles-form",
            Children =
            [
                new Div
                {
                    Class = "isles-panel-title-wrap",
                    Children =
                    [
                        new Text(ShellLocalization.T(locale, "settings.appearance.title")) { Class = "isles-panel-title" },
                        new Text(ShellLocalization.T(locale, "settings.appearance.desc")) { Class = "isles-panel-desc" },
                    ],
                },
                new Div
                {
                    Class = "isles-flat-section isles-flat-section-sep",
                    Children =
                    [
                        new Div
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
                                                new Text(ShellLocalization.T(locale, "settings.appearance.languageLabel")) { Class = "isles-field-label" },
                                                new ArcSelect
                                                {
                                                    Size = ControlSize.Medium,
                                                    Options = languageOptions,
                                                    Value = languagePreference,
                                                    ValueChanged = onLanguageChanged,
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
                                                new Text(ShellLocalization.T(locale, "settings.appearance.themeLabel")) { Class = "isles-field-label" },
                                                new Div
                                                {
                                                    Class = "isles-segmented",
                                                    Children =
                                                    [
                                                        BuildSegment(ShellLocalization.T(locale, "theme.light"), !isDark, () => onThemeToggled(false), ArcIcons.Sun),
                                                        BuildSegment(ShellLocalization.T(locale, "theme.dark"), isDark, () => onThemeToggled(true), ArcIcons.Moon),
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
                            Class = "isles-field",
                            Children =
                            [
                                new Text(ShellLocalization.T(locale, "settings.appearance.closeBehaviorLabel")) { Class = "isles-field-label" },
                                new Div
                                {
                                    Class = "isles-segmented",
                                    Children =
                                    [
                                        BuildSegment(ShellLocalization.T(locale, "settings.appearance.closeExit"), !minimizeToTrayOnClose, () => onMinimizeToTrayToggled(false)),
                                        BuildSegment(ShellLocalization.T(locale, "settings.appearance.closeTray"), minimizeToTrayOnClose, () => onMinimizeToTrayToggled(true)),
                                    ],
                                },
                                new Text(ShellLocalization.T(locale, "settings.appearance.closeBehaviorHint")) { Class = "isles-field-hint" },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>构建「浏览器内核」无框设置分区。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="kernel">当前内核信息。</param>
    /// <param name="codecText">编解码类型本地化文本。</param>
    /// <param name="kernelPathInput">内核路径输入值。</param>
    /// <param name="ipLookupInput">出口 IP 查询接口输入值。</param>
    /// <param name="saving">是否正在保存内核配置。</param>
    /// <param name="onKernelPathChanged">内核路径变更回调。</param>
    /// <param name="onIpLookupChanged">出口查询地址变更回调。</param>
    /// <param name="onSaveSettings">保存回调。</param>
    /// <returns>分区节点。</returns>
    private static Div BuildKernelPane(
        string locale,
        KernelInfo? kernel,
        string codecText,
        string kernelPathInput,
        string ipLookupInput,
        bool saving,
        Action<string> onKernelPathChanged,
        Action<string> onIpLookupChanged,
        Action onSaveSettings)
    {
        return new Div
        {
            Class = "isles-settings-pane isles-form",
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
                                new Text(ShellLocalization.T(locale, "settings.kernel.title")) { Class = "isles-panel-title" },
                                new Text(ShellLocalization.T(locale, "settings.kernel.desc")) { Class = "isles-panel-desc" },
                            ],
                        },
                        new ArcBadge
                        {
                            Variant = kernel is not null ? BadgeVariant.Success : BadgeVariant.Warning,
                            ShowDot = true,
                            Children = [new Text(kernel is not null ? ShellLocalization.Tf(locale, "settings.kernel.badgeReady", kernel.Version) : ShellLocalization.T(locale, "settings.kernel.badgeMissing"))],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-flat-section isles-flat-section-sep",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-field",
                            Children =
                            [
                                new Text(ShellLocalization.T(locale, "settings.kernel.pathLabel")) { Class = "isles-field-label" },
                                new ArcInput
                                {
                                    Size = ControlSize.Medium,
                                    Placeholder = ShellLocalization.T(locale, "settings.kernel.pathPlaceholder"),
                                    Value = kernelPathInput,
                                    ValueChanged = onKernelPathChanged,
                                },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-field",
                            Children =
                            [
                                new Text(ShellLocalization.T(locale, "settings.kernel.ipLookupLabel")) { Class = "isles-field-label" },
                                new ArcInput
                                {
                                    Size = ControlSize.Medium,
                                    Placeholder = AppSettings.DefaultIpLookupUrl,
                                    Value = ipLookupInput,
                                    ValueChanged = onIpLookupChanged,
                                },
                                new Text(ShellLocalization.T(locale, "settings.kernel.ipLookupHint")) { Class = "isles-field-hint" },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-section-action-bar isles-flat-section-sep",
                            Children =
                            [
                                new Text(kernel is not null
                                    ? $"{codecText} · {ShellLocalization.LocalizeKernelSource(locale, kernel.Source)} · {kernel.ExecutablePath}"
                                    : ShellLocalization.T(locale, "settings.kernel.hintMissing"))
                                {
                                    Class = "isles-field-hint",
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    Disabled = saving,
                                    OnClick = _ => onSaveSettings(),
                                    Children = [new Text(ShellLocalization.T(locale, "settings.kernel.saveBtn"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>构建「自动化与本地 CDP」无框设置分区。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="enableRemoteDebugging">是否默认开启本地 CDP。</param>
    /// <param name="enableAutomationApi">是否开启本地回环自动化 HTTP API。</param>
    /// <param name="automationApiPortInput">API 端口输入值。</param>
    /// <param name="automationApiBaseUrl">运行中 API 地址。</param>
    /// <param name="automationDiscoveryPath">本机发现文件路径。</param>
    /// <param name="saving">是否正在保存并应用自动化设置。</param>
    /// <param name="onRemoteDebuggingToggled">CDP 开关回调。</param>
    /// <param name="onAutomationApiToggled">API 开关回调。</param>
    /// <param name="onAutomationApiPortChanged">端口输入回调。</param>
    /// <param name="onSaveAutomationSettings">保存并应用回调。</param>
    /// <returns>分区节点。</returns>
    private static Div BuildAutomationPane(
        string locale,
        bool enableRemoteDebugging,
        bool enableAutomationApi,
        string automationApiPortInput,
        string? automationApiBaseUrl,
        string automationDiscoveryPath,
        bool saving,
        Action<bool> onRemoteDebuggingToggled,
        Action<bool> onAutomationApiToggled,
        Action<string> onAutomationApiPortChanged,
        Action onSaveAutomationSettings)
    {
        var apiRunning = !string.IsNullOrWhiteSpace(automationApiBaseUrl);
        return new Div
        {
            Class = "isles-settings-pane isles-form",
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
                                new Text(ShellLocalization.T(locale, "settings.automation.title")) { Class = "isles-panel-title" },
                                new Text(ShellLocalization.T(locale, "settings.automation.desc")) { Class = "isles-panel-desc" },
                            ],
                        },
                        new ArcBadge
                        {
                            Variant = apiRunning ? BadgeVariant.Success : BadgeVariant.Default,
                            ShowDot = true,
                            Children = [new Text(apiRunning
                                ? ShellLocalization.Tf(locale, "settings.automation.apiRunningBadge", automationApiBaseUrl!)
                                : ShellLocalization.T(locale, "settings.automation.apiStoppedBadge"))],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-flat-section isles-flat-section-sep",
                    Children =
                    [
                        new Div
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
                                                new Text(ShellLocalization.T(locale, "settings.automation.cdpLabel")) { Class = "isles-field-label" },
                                                new Div
                                                {
                                                    Class = "isles-segmented",
                                                    Children =
                                                    [
                                                        BuildSegment(ShellLocalization.T(locale, "settings.automation.off"), !enableRemoteDebugging, () => onRemoteDebuggingToggled(false)),
                                                        BuildSegment(ShellLocalization.T(locale, "settings.automation.onLoopback"), enableRemoteDebugging, () => onRemoteDebuggingToggled(true)),
                                                    ],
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
                                                new Text(ShellLocalization.T(locale, "settings.automation.apiLabel")) { Class = "isles-field-label" },
                                                new Div
                                                {
                                                    Class = "isles-segmented",
                                                    Children =
                                                    [
                                                        BuildSegment(ShellLocalization.T(locale, "settings.automation.off"), !enableAutomationApi, () => onAutomationApiToggled(false)),
                                                        BuildSegment(ShellLocalization.T(locale, "settings.automation.onLoopback"), enableAutomationApi, () => onAutomationApiToggled(true)),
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
                            Class = "isles-field",
                            Children =
                            [
                                new Text(ShellLocalization.T(locale, "settings.automation.portLabel")) { Class = "isles-field-label" },
                                new ArcInput
                                {
                                    Size = ControlSize.Medium,
                                    Placeholder = "0",
                                    Value = automationApiPortInput,
                                    ValueChanged = onAutomationApiPortChanged,
                                },
                                new Text(ShellLocalization.Tf(locale, "settings.automation.discoveryHint", automationDiscoveryPath)) { Class = "isles-field-hint" },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-section-action-bar isles-flat-section-sep",
                            Children =
                            [
                                new Text(ShellLocalization.T(locale, "settings.automation.securityNote")) { Class = "isles-field-hint" },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    Disabled = saving,
                                    OnClick = _ => onSaveAutomationSettings(),
                                    Children = [new Text(ShellLocalization.T(locale, "settings.automation.saveBtn"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>构建「AI 配置」直达导航分区。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="providerCount">已配置模型数量。</param>
    /// <param name="onNavigateAiSection">跳转对应 AI 配置分区回调。</param>
    /// <returns>分区节点。</returns>
    private static Div BuildAiShortcutPane(
        string locale,
        int providerCount,
        Action<NavSection>? onNavigateAiSection) =>
        new()
        {
            Class = "isles-settings-pane",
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
                                new Text(ShellLocalization.T(locale, "settings.agent.title")) { Class = "isles-panel-title" },
                                new Text(ShellLocalization.T(locale, "settings.agent.movedDesc")) { Class = "isles-panel-desc" },
                            ],
                        },
                        new ArcBadge
                        {
                            Variant = providerCount > 0 ? BadgeVariant.Success : BadgeVariant.Default,
                            ShowDot = true,
                            Children = [new Text(providerCount.ToString(CultureInfo.InvariantCulture))],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-integration-list",
                    Children =
                    [
                        BuildAiLinkRow(locale, ShellLocalization.T(locale, "nav.agentOperators"), ShellLocalization.T(locale, "operators.subtitle"), NavSection.AgentOperators, onNavigateAiSection),
                        BuildAiLinkRow(locale, ShellLocalization.T(locale, "nav.agentModels"), ShellLocalization.T(locale, "models.subtitle"), NavSection.AgentModels, onNavigateAiSection),
                        BuildAiLinkRow(locale, ShellLocalization.T(locale, "nav.agentSkills"), ShellLocalization.T(locale, "skills.subtitle"), NavSection.AgentSkills, onNavigateAiSection),
                        BuildAiLinkRow(locale, ShellLocalization.T(locale, "nav.agentPlugins"), ShellLocalization.T(locale, "plugins.subtitle"), NavSection.AgentPlugins, onNavigateAiSection),
                    ],
                },
                new Text(ShellLocalization.T(locale, "settings.agent.apiKeyHint")) { Class = "isles-field-hint" },
            ],
        };

    /// <summary>构建单条 AI 子页面快捷跳转行。</summary>
    /// <param name="locale">语言代码。</param>
    /// <param name="title">页面标题。</param>
    /// <param name="desc">页面简介。</param>
    /// <param name="target">目标导航分区。</param>
    /// <param name="onNavigate">跳转回调。</param>
    /// <returns>跳转行节点。</returns>
    private static ClickArea BuildAiLinkRow(
        string locale,
        string title,
        string desc,
        NavSection target,
        Action<NavSection>? onNavigate) =>
        new()
        {
            Class = "isles-click isles-ai-link-row",
            OnClick = _ => onNavigate?.Invoke(target),
            Children =
            [
                new Div
                {
                    Class = "isles-panel-title-wrap",
                    Children =
                    [
                        new Text(title) { Class = "isles-row-title" },
                        new Text(desc) { Class = "isles-row-sub" },
                    ],
                },
                new Div
                {
                    Class = "isles-btn-content",
                    Children =
                    [
                        new Text(ShellLocalization.T(locale, "settings.ai.openPage")) { Class = "isles-meta-muted" },
                        new Icon(ArcIcons.ChevronRight) { Size = "14px" },
                    ],
                },
            ],
        };

    /// <summary>构建「本地存储与开源合规」低噪说明分区。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="dataDirectory">本机数据目录路径。</param>
    /// <returns>分区节点。</returns>
    private static Div BuildCompliancePane(string locale, string dataDirectory) =>
        new()
        {
            Class = "isles-settings-pane",
            Children =
            [
                new Div
                {
                    Class = "isles-panel-title-wrap",
                    Children =
                    [
                        new Text(ShellLocalization.T(locale, "settings.storage.title")) { Class = "isles-panel-title" },
                        new Text(ShellLocalization.T(locale, "settings.storage.desc")) { Class = "isles-panel-desc" },
                    ],
                },
                new Div
                {
                    Class = "isles-flat-section isles-flat-section-sep",
                    Children =
                    [
                        BuildKeyValueRow(ShellLocalization.T(locale, "settings.storage.dataDirKey"), dataDirectory, isPath: true),
                        BuildKeyValueRow(ShellLocalization.T(locale, "settings.storage.desktopLicenseKey"), ShellLocalization.T(locale, "settings.storage.desktopLicenseVal")),
                        BuildKeyValueRow(ShellLocalization.T(locale, "settings.storage.kernelLicenseKey"), ShellLocalization.T(locale, "settings.storage.kernelLicenseVal")),
                        BuildKeyValueRow(ShellLocalization.T(locale, "settings.storage.widevineKey"), ShellLocalization.T(locale, "settings.storage.widevineVal")),
                    ],
                },
            ],
        };

    /// <summary>构建单行键值说明。</summary>
    /// <param name="key">键名。</param>
    /// <param name="val">值文本。</param>
    /// <param name="isPath">值是否为路径（用等宽字体显示）。</param>
    /// <returns>键值行节点。</returns>
    private static Div BuildKeyValueRow(string key, string val, bool isPath = false) =>
        new()
        {
            Class = "isles-kv-row",
            Children =
            [
                new Text(key) { Class = "isles-kv-key" },
                new Text(val) { Class = isPath ? "isles-kv-val isles-mono" : "isles-kv-val" },
            ],
        };
}
