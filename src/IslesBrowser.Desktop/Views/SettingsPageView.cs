using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Settings;
using IslesBrowser.Desktop.Localization;
using ArcBadge = AwA.Arc.Badge;
using ArcButton = AwA.Arc.Button;
using ArcInput = AwA.Arc.Input;
using ArcSelect = AwA.Arc.Select;
using ArcSelectOption = AwA.Arc.SelectOption;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建“设置”页面（外观与语言、浏览器内核路径与出口查询配置、本地存储与开源合规信息）。
/// </summary>
internal static class SettingsPageView
{
    /// <summary>
    /// 生成设置页面节点树。
    /// </summary>
    /// <param name="locale">
    /// 当前生效的界面语言代码。
    /// </param>
    /// <param name="languagePreference">
    /// 用户保存的语言偏好值（如 <c>auto</c>、<c>zh-CN</c>、<c>en-US</c>）。
    /// </param>
    /// <param name="isDark">
    /// 当前是否为深色主题。
    /// </param>
    /// <param name="minimizeToTrayOnClose">
    /// 点击关闭按钮时是否最小化至系统托盘而非直接退出。
    /// </param>
    /// <param name="kernel">
    /// 当前探测到的内核元数据；未定位到时为 <see langword="null"/>。
    /// </param>
    /// <param name="kernelPathInput">
    /// 内核路径输入框当前文本。
    /// </param>
    /// <param name="ipLookupInput">
    /// 出口 IP 查询接口输入框当前文本。
    /// </param>
    /// <param name="enableRemoteDebugging">
    /// 启动环境时是否默认开启仅绑定 <c>127.0.0.1</c> 的本地 CDP 调试。
    /// </param>
    /// <param name="enableAutomationApi">
    /// 是否开启本地回环认证自动化 HTTP API 服务。
    /// </param>
    /// <param name="automationApiPortInput">
    /// 本地自动化 API 监听端口输入文本（<c>0</c> 表示自动分配）。
    /// </param>
    /// <param name="automationApiBaseUrl">
    /// 当前运行中的本地自动化 API 回环基础地址；未运行时为 <see langword="null"/>。
    /// </param>
    /// <param name="automationDiscoveryPath">
    /// 本机自动化 API 发现文件（<c>automation-api.json</c>）绝对路径。
    /// </param>
    /// <param name="dataDirectory">
    /// 本机数据目录绝对路径。
    /// </param>
    /// <param name="savingKernelSettings">
    /// 是否正在保存内核与出口设置。
    /// </param>
    /// <param name="savingAutomationSettings">
    /// 是否正在保存并应用自动化与本地 CDP 设置。
    /// </param>
    /// <param name="onLanguageChanged">
    /// 语言偏好变更回调。
    /// </param>
    /// <param name="onThemeToggled">
    /// 主题切换回调。
    /// </param>
    /// <param name="onMinimizeToTrayToggled">
    /// 关闭时最小化到托盘偏好切换回调。
    /// </param>
    /// <param name="onKernelPathChanged">
    /// 内核路径输入变更回调。
    /// </param>
    /// <param name="onIpLookupChanged">
    /// 出口查询地址输入变更回调。
    /// </param>
    /// <param name="onSaveSettings">
    /// 保存并检测内核回调。
    /// </param>
    /// <param name="onRemoteDebuggingToggled">
    /// 本地 CDP 开关变更回调。
    /// </param>
    /// <param name="onAutomationApiToggled">
    /// 本地自动化 API 开关变更回调。
    /// </param>
    /// <param name="onAutomationApiPortChanged">
    /// 本地自动化 API 端口输入变更回调。
    /// </param>
    /// <param name="onSaveAutomationSettings">
    /// 保存并应用本地 CDP 与自动化 API 设置回调。
    /// </param>
    /// <returns>
    /// 设置页面容器节点。
    /// </returns>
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
        Action onSaveAutomationSettings)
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

        return new Div
        {
            Class = "isles-page",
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
                new Div
                {
                    Class = "isles-settings-stack",
                    Children =
                    [
                        BuildAppearanceCard(locale, languagePreference, isDark, minimizeToTrayOnClose, languageOptions, onLanguageChanged, onThemeToggled, onMinimizeToTrayToggled),
                        BuildKernelCard(locale, kernel, codecText, kernelPathInput, ipLookupInput, savingKernelSettings, onKernelPathChanged, onIpLookupChanged, onSaveSettings),
                        BuildAutomationCard(
                            locale,
                            enableRemoteDebugging,
                            enableAutomationApi,
                            automationApiPortInput,
                            automationApiBaseUrl,
                            automationDiscoveryPath,
                            savingAutomationSettings,
                            onRemoteDebuggingToggled,
                            onAutomationApiToggled,
                            onAutomationApiPortChanged,
                            onSaveAutomationSettings),
                        BuildComplianceCard(locale, dataDirectory),
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 构建“外观与语言”设置卡片。
    /// </summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="languagePreference">语言偏好。</param>
    /// <param name="isDark">深色标记。</param>
    /// <param name="minimizeToTrayOnClose">关闭时是否最小化至系统托盘。</param>
    /// <param name="languageOptions">可选语言项列表。</param>
    /// <param name="onLanguageChanged">语言切换回调。</param>
    /// <param name="onThemeToggled">主题切换回调。</param>
    /// <param name="onMinimizeToTrayToggled">系统托盘偏好切换回调。</param>
    /// <returns>卡片节点。</returns>
    private static Div BuildAppearanceCard(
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
                                new Text(ShellLocalization.T(locale, "settings.appearance.title")) { Class = "isles-panel-title" },
                                new Text(ShellLocalization.T(locale, "settings.appearance.desc")) { Class = "isles-panel-desc" },
                            ],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-card-body isles-form",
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
                                                        new Div
                                                        {
                                                            Class = !isDark ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                                            OnClick = _ => onThemeToggled(false),
                                                            Children =
                                                            [
                                                                new Icon(ArcIcons.Sun) { Size = "14px" },
                                                                new Text(ShellLocalization.T(locale, "theme.light")),
                                                            ],
                                                        },
                                                        new Div
                                                        {
                                                            Class = isDark ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                                            OnClick = _ => onThemeToggled(true),
                                                            Children =
                                                            [
                                                                new Icon(ArcIcons.Moon) { Size = "14px" },
                                                                new Text(ShellLocalization.T(locale, "theme.dark")),
                                                            ],
                                                        },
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
                                        new Div
                                        {
                                            Class = !minimizeToTrayOnClose ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                            OnClick = _ => onMinimizeToTrayToggled(false),
                                            Children = [new Text(ShellLocalization.T(locale, "settings.appearance.closeExit"))],
                                        },
                                        new Div
                                        {
                                            Class = minimizeToTrayOnClose ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                            OnClick = _ => onMinimizeToTrayToggled(true),
                                            Children = [new Text(ShellLocalization.T(locale, "settings.appearance.closeTray"))],
                                        },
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

    /// <summary>
    /// 构建“浏览器内核”配置卡片。
    /// </summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="kernel">当前内核信息。</param>
    /// <param name="codecText">编解码类型本地化文本。</param>
    /// <param name="kernelPathInput">内核路径输入值。</param>
    /// <param name="ipLookupInput">出口 IP 查询接口输入值。</param>
    /// <param name="saving">是否正在保存内核配置。</param>
    /// <param name="onKernelPathChanged">内核路径变更回调。</param>
    /// <param name="onIpLookupChanged">出口查询地址变更回调。</param>
    /// <param name="onSaveSettings">保存回调。</param>
    /// <returns>卡片节点。</returns>
    private static Div BuildKernelCard(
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
                    Class = "isles-card-body isles-form",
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
                    ],
                },
                new Div
                {
                    Class = "isles-card-foot",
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
        };
    }

    /// <summary>
    /// 构建“自动化与本地 CDP”配置卡片。
    /// </summary>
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
    /// <returns>卡片节点。</returns>
    private static Div BuildAutomationCard(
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
                    Class = "isles-card-body isles-form",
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
                                                        new Div
                                                        {
                                                            Class = !enableRemoteDebugging ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                                            OnClick = _ => onRemoteDebuggingToggled(false),
                                                            Children = [new Text(ShellLocalization.T(locale, "settings.automation.off"))],
                                                        },
                                                        new Div
                                                        {
                                                            Class = enableRemoteDebugging ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                                            OnClick = _ => onRemoteDebuggingToggled(true),
                                                            Children = [new Text(ShellLocalization.T(locale, "settings.automation.onLoopback"))],
                                                        },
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
                                                        new Div
                                                        {
                                                            Class = !enableAutomationApi ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                                            OnClick = _ => onAutomationApiToggled(false),
                                                            Children = [new Text(ShellLocalization.T(locale, "settings.automation.off"))],
                                                        },
                                                        new Div
                                                        {
                                                            Class = enableAutomationApi ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                                            OnClick = _ => onAutomationApiToggled(true),
                                                            Children = [new Text(ShellLocalization.T(locale, "settings.automation.onLoopback"))],
                                                        },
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
                    ],
                },
                new Div
                {
                    Class = "isles-card-foot",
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
        };
    }

    /// <summary>
    /// 构建“本地存储与开源合规”信息卡片。
    /// </summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="dataDirectory">本机数据目录路径。</param>
    /// <returns>卡片节点。</returns>
    private static Div BuildComplianceCard(string locale, string dataDirectory)
    {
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
                                new Text(ShellLocalization.T(locale, "settings.storage.title")) { Class = "isles-panel-title" },
                                new Text(ShellLocalization.T(locale, "settings.storage.desc")) { Class = "isles-panel-desc" },
                            ],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-card-body",
                    Children =
                    [
                        BuildKeyValueRow(ShellLocalization.T(locale, "settings.storage.dataDirKey"), dataDirectory),
                        BuildKeyValueRow(ShellLocalization.T(locale, "settings.storage.desktopLicenseKey"), ShellLocalization.T(locale, "settings.storage.desktopLicenseVal")),
                        BuildKeyValueRow(ShellLocalization.T(locale, "settings.storage.kernelLicenseKey"), ShellLocalization.T(locale, "settings.storage.kernelLicenseVal")),
                        BuildKeyValueRow(ShellLocalization.T(locale, "settings.storage.widevineKey"), ShellLocalization.T(locale, "settings.storage.widevineVal")),
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 构建单行键值展示条目。
    /// </summary>
    /// <param name="keyText">左侧标签。</param>
    /// <param name="valueText">右侧内容。</param>
    /// <returns>键值行节点。</returns>
    private static Div BuildKeyValueRow(string keyText, string valueText) =>
        new()
        {
            Class = "isles-kv-row",
            Children =
            [
                new Text(keyText) { Class = "isles-kv-key" },
                new Text(valueText) { Class = "isles-kv-val" },
            ],
        };
}
