using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Desktop.Services;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Kernel;
using IslesBrowser.Infrastructure.Logging;
using IslesBrowser.Infrastructure.Networking;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Settings;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Infrastructure.Transfer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace IslesBrowser.Desktop;

/// <summary>
/// 桌面端依赖注入组合根（唯一引用 Infrastructure 具体实现的类型），集中装配 Core 接口、脱敏日志、工作区控制器与本地基础设施。
/// </summary>
public static class AppServices
{
    /// <summary>
    /// 构建包含存储、日志、加密、配置、内核定位、离线自检、批量迁移、工作区控制器与运行时启动器服务的 <see cref="ServiceProvider"/>。
    /// </summary>
    /// <param name="dataDirectoryOverride">
    /// 可选数据根目录覆盖路径（供自动化测试或便携运行使用）。
    /// </param>
    /// <returns>
    /// 已配置完成的服务提供者（由调用方负责释放）。
    /// </returns>
    public static ServiceProvider Build(string? dataDirectoryOverride = null)
    {
        var services = new ServiceCollection();
        var paths = new AppPaths(dataDirectoryOverride);

        services.AddSingleton(paths);
        services.AddSingleton<IAppStoragePaths>(paths);
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddProvider(new LocalFileLoggerProvider(paths));
        });

        services.AddSingleton(_ => PlatformSecretProtectorFactory.Create(paths));
        services.AddSingleton<IProfileLeaseManager, FileProfileLeaseManager>();
        services.AddSingleton<ProfileKeyStore>();
        services.AddSingleton<IProfileDataStore>(sp => sp.GetRequiredService<ProfileKeyStore>());
        services.AddSingleton<ISettingsStore, JsonSettingsStore>();
        services.AddSingleton<SqliteDatabase>();
        services.AddSingleton<IWorkspaceInitializer>(sp => sp.GetRequiredService<SqliteDatabase>());
        services.AddSingleton<IProfileRepository, SqliteProfileRepository>();
        services.AddSingleton<IProfileTemplateRepository, SqliteProfileTemplateRepository>();
        services.AddSingleton<IProxyRepository, SqliteProxyRepository>();
        services.AddSingleton<IAutomationScheduleRepository, SqliteAutomationScheduleRepository>();
        services.AddSingleton<IAutomationReceiptStore, FileAutomationReceiptStore>();
        services.AddSingleton<IAutomationTaskRunner, LocalAutomationTaskRunner>();
        services.AddSingleton<IAutomationScheduleBackgroundRunner, AutomationScheduleBackgroundRunner>();
        services.AddSingleton<IKernelLocator>(_ => new LocalKernelLocator());
        services.AddSingleton<ICdpEndpointResolver>(_ => new CdpEndpointResolver());
        services.AddSingleton<IKernelProcessLauncher, PlatformKernelProcessLauncher>();
        services.AddSingleton<IProxyRelayFactory, LocalSocks5RelayFactory>();
        services.AddSingleton<IEgressIpLookupClient, HttpEgressIpLookupClient>();
        services.AddSingleton<IProxyHealthChecker, ProxyHealthCheckService>();
        services.AddSingleton<ProfileOperationGate>();
        services.AddSingleton<IProfileLauncher, ProfileSessionManager>();
        services.AddSingleton<IWindowLayoutService, Win32WindowLayoutService>();
        services.AddSingleton<IWindowSynchronizer, CdpWindowSynchronizer>();
        services.AddSingleton<ICheckupServer, LocalCheckupServer>();
        services.AddSingleton<IWorkspaceTransferService, WorkspaceTransferService>();
        services.AddSingleton<LocalAutomationApiServer>();
        services.AddSingleton<IAutomationApiHost>(sp => sp.GetRequiredService<LocalAutomationApiServer>());
        services.AddSingleton<WorkspaceController>();
        return services.BuildServiceProvider();
    }
}
