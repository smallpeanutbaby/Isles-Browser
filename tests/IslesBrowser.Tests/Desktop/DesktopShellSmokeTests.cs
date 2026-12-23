using AwA.Arc;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Desktop;
using IslesBrowser.Desktop.Views;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IslesBrowser.Tests.Desktop;

/// <summary>
/// 验证桌面端依赖注入容器、AwA.Arc 注册与主壳子视图初始化的冒烟测试。
/// </summary>
public sealed class DesktopShellSmokeTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-shell-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证 <see cref="ArcControls"/>、<see cref="ArcTheme"/>、<see cref="AppServices"/> 与 <see cref="MainShellView"/> 可无异常初始化。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
    [Fact]
    public async Task AppServicesAndMainShellView_InitializeCleanlyWithAwAUIAndArc()
    {
        ArcControls.Register();
        ArcTheme.Register();

        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<SqliteDatabase>().InitializeAsync(TestContext.Current.CancellationToken);

        using var view = new MainShellView(
            services.GetRequiredService<IProfileRepository>(),
            services.GetRequiredService<IProxyRepository>(),
            services.GetRequiredService<ISettingsStore>(),
            services.GetRequiredService<IKernelLocator>(),
            services.GetRequiredService<IProfileLauncher>(),
            services.GetRequiredService<ICheckupServer>(),
            services.GetRequiredService<IWorkspaceTransferService>(),
            services.GetRequiredService<AppPaths>(),
            initialDarkTheme: false,
            initialLanguage: "en-US");

        Assert.Equal(NavSection.Profiles, view.ActiveSection);
        Assert.Equal("en-US", view.ActiveLocale);
    }

    /// <summary>
    /// 清理测试创建的临时目录。
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
