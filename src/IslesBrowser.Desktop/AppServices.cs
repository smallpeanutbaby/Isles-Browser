using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Infrastructure.Kernel;
using IslesBrowser.Infrastructure.Networking;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Settings;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Infrastructure.Transfer;
using Microsoft.Extensions.DependencyInjection;

namespace IslesBrowser.Desktop;

/// <summary>
/// 桌面端依赖注入组合根，集中装配 Core 接口与 Infrastructure 本地实现。
/// </summary>
public static class AppServices
{
    /// <summary>
    /// 构建包含存储、加密、配置、内核定位、离线自检、批量迁移与运行时启动器服务的 <see cref="ServiceProvider"/>。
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
        services.AddSingleton(new AppPaths(dataDirectoryOverride));
        services.AddSingleton<ISecretProtector, DpapiSecretProtector>();
        services.AddSingleton<ProfileKeyStore>();
        services.AddSingleton<ISettingsStore, JsonSettingsStore>();
        services.AddSingleton<SqliteDatabase>();
        services.AddSingleton<IProfileRepository, SqliteProfileRepository>();
        services.AddSingleton<IProxyRepository, SqliteProxyRepository>();
        services.AddSingleton<IKernelLocator>(_ => new LocalKernelLocator());
        services.AddSingleton<IProfileLauncher, ProfileSessionManager>();
        services.AddSingleton<ICheckupServer, LocalCheckupServer>();
        services.AddSingleton<IWorkspaceTransferService, WorkspaceTransferService>();
        return services.BuildServiceProvider();
    }
}
