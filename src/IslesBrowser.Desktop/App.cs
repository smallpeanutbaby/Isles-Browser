using AwA.Arc;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;
using LocalAppPaths = IslesBrowser.Infrastructure.Storage.AppPaths;

namespace IslesBrowser.Desktop;

/// <summary>
/// AwAUI 桌面应用生命周期类，负责注册 AwA.Arc 组件样式、创建主界面并配置主窗口属性。
/// </summary>
public sealed class App : Application
{
    private readonly IServiceProvider _services;
    private readonly bool _preferDarkTheme;
    private readonly string? _initialLanguage;

    /// <summary>
    /// 初始化桌面应用实例。
    /// </summary>
    /// <param name="services">
    /// 桌面端依赖注入服务容器。
    /// </param>
    /// <param name="preferDarkTheme">
    /// 启动时窗口标题栏的初始浅/深色偏好。
    /// </param>
    /// <param name="initialLanguage">
    /// 启动时初始界面语言偏好（如 <c>auto</c>、<c>zh-CN</c>、<c>en-US</c>）。
    /// </param>
    public App(IServiceProvider services, bool preferDarkTheme = false, string? initialLanguage = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _preferDarkTheme = preferDarkTheme;
        _initialLanguage = initialLanguage;
    }

    /// <summary>
    /// 初始化 AwAUI 框架并注册 AwA.Arc 控件与主题样式表。
    /// </summary>
    public override void Initialize()
    {
        base.Initialize();
        ArcControls.Register();
        ArcTheme.Register();
    }

    /// <summary>
    /// 创建主窗口根视图。
    /// </summary>
    /// <returns>
    /// 装配好服务依赖的 <see cref="MainShellView"/> 节点。
    /// </returns>
    protected override Node CreateMainView()
    {
        return new MainShellView(
            _services.GetRequiredService<IProfileRepository>(),
            _services.GetRequiredService<IProxyRepository>(),
            _services.GetRequiredService<ISettingsStore>(),
            _services.GetRequiredService<IKernelLocator>(),
            _services.GetRequiredService<IProfileLauncher>(),
            _services.GetRequiredService<ICheckupServer>(),
            _services.GetRequiredService<IWorkspaceTransferService>(),
            _services.GetRequiredService<LocalAppPaths>(),
            _preferDarkTheme,
            _initialLanguage);
    }

    /// <summary>
    /// 配置桌面主窗口标题、默认与最小尺寸、原创图标以及匹配主题的标题栏外观。
    /// </summary>
    /// <param name="options">
    /// 窗口配置选项。
    /// </param>
    protected override void ConfigureMainWindow(WindowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Title = "Isles Browser";
        options.Size = new Size(1200, 760);
        options.MinWidth = 960;
        options.MinHeight = 620;
        options.Icon = BrandAssets.CreateWindowIcon();
        options.Theme = _preferDarkTheme ? WindowTheme.Dark : WindowTheme.Light;
        options.Decorations = WindowDecorations.ExtendClientArea;
        options.CornerPreference = WindowCornerPreference.Round;
    }
}
