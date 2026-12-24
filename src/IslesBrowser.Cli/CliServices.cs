using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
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

namespace IslesBrowser.Cli;

/// <summary>
/// 无头 CLI、守护 API 与 MCP 服务的依赖注入组合根（严格仅写滚动文件日志，绝不向标准输出打印日志以保护 JSON / MCP 帧）。
/// </summary>
public static class CliServices
{
    /// <summary>
    /// 构建无 UI 依赖的 CLI 服务容器。
    /// </summary>
    /// <param name="dataDirectoryOverride">
    /// 可选便携数据目录覆盖路径。
    /// </param>
    /// <returns>
    /// 已完成注册的 <see cref="ServiceProvider"/> 实例。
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
        services.AddSingleton<IWorkspaceTransferService, WorkspaceTransferService>();
        services.AddSingleton<LocalAutomationApiServer>();
        services.AddSingleton<IAutomationApiHost>(sp => sp.GetRequiredService<LocalAutomationApiServer>());
        return services.BuildServiceProvider();
    }
}
