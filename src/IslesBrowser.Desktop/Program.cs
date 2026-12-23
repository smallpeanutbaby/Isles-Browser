using System.Globalization;
using AwA.Arc;
using AwAUI.Desktop;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Desktop.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace IslesBrowser.Desktop;

/// <summary>
/// 桌面客户端进程入口点。
/// </summary>
public static class Program
{
    /// <summary>
    /// 初始化本地数据库、用户主题与可选本地自动化 API 宿主后启动 AwAUI + AwA.Arc 主窗口，并在退出时优雅关闭全部受管浏览器会话。
    /// </summary>
    /// <param name="args">
    /// 进程启动命令行参数（支持 <c>--data-dir &lt;path&gt;</c>、<c>--software</c>、<c>--enable-api</c> 与 <c>--api-port &lt;port&gt;</c>）。
    /// </param>
    /// <returns>
    /// 进程退出码（0 表示正常退出）。
    /// </returns>
    public static int Main(string[] args)
    {
        var (dataDirOverride, enableApiOverride, apiPortOverride, hostArgs) = ExtractStartupArgs(args);
        using var services = AppServices.Build(dataDirOverride);

        // 启动窗口前先幂等初始化本地 SQLite 表并读取已保存的主题与语言偏好。
        services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync().GetAwaiter().GetResult();
        var initialSettings = services.GetRequiredService<ISettingsStore>().LoadAsync().GetAwaiter().GetResult();

        if (enableApiOverride || initialSettings.EnableAutomationApi)
        {
            TryStartAutomationApiOnStartup(
                services.GetRequiredService<IAutomationApiHost>(),
                services.GetRequiredService<ILogger<WorkspaceController>>(),
                initialSettings,
                enableApiOverride,
                apiPortOverride);
        }

        var app = new App(services, initialSettings.PreferDarkTheme, initialSettings.Language);
        try
        {
            return AwAppBuilder.Create()
                .UseAppId("org.islesbrowser.desktop")
                .UseArcTheme(t => AppTheme.Configure(t, initialSettings.PreferDarkTheme))
                .ConfigureHost((host, _) => ArcTheme.Attach(host.Root))
                .RunApplication(app, hostArgs);
        }
        finally
        {
            // 无论通过自定义关闭按钮、Alt+F4 还是系统任务栏退出，均优雅停止本地自动化 API 与全部受管浏览器会话。
            services.GetRequiredService<WorkspaceController>().ShutdownAllSessionsAsync().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// 在桌面客户端启动阶段尽力拉起本地回环自动化 API 宿主；若端口被占用或同一数据目录已有其他发布者（如 <c>isles serve</c>），
    /// 则记录日志并优雅降级继续打开主窗口，绝不崩溃或破坏既有发布者的发现文件。
    /// </summary>
    /// <param name="apiHost">桌面端本地自动化 API 宿主实例。</param>
    /// <param name="logger">诊断日志记录器。</param>
    /// <param name="initialSettings">启动时加载的客户端设置快照。</param>
    /// <param name="enableApiOverride">命令行是否显式传入 <c>--enable-api</c>。</param>
    /// <param name="apiPortOverride">命令行可选覆盖的 API 监听端口。</param>
    /// <returns>成功启动返回 <see langword="true"/>；未启用或遇到端口/发布者冲突降级返回 <see langword="false"/>。</returns>
    public static bool TryStartAutomationApiOnStartup(
        IAutomationApiHost apiHost,
        ILogger logger,
        AppSettings initialSettings,
        bool enableApiOverride,
        int? apiPortOverride)
    {
        ArgumentNullException.ThrowIfNull(apiHost);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(initialSettings);

        if (!enableApiOverride && !initialSettings.EnableAutomationApi)
        {
            return false;
        }

        var requestedPort = apiPortOverride ?? initialSettings.AutomationApiPort;
        try
        {
            apiHost.StartAsync(requestedPort, mode: "desktop", writeDiscoveryFile: true)
                .GetAwaiter()
                .GetResult();
            return true;
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ArgumentOutOfRangeException or InvalidOperationException)
        {
            DesktopLog.AutomationApiFailed(logger, ex);
            return false;
        }
    }

    /// <summary>
    /// 从命令行参数中提取便携数据目录与可选本地自动化 API 参数，并返回其余供 AwAUI 宿主使用的参数。
    /// </summary>
    /// <param name="args">
    /// 进程启动参数数组。
    /// </param>
    /// <returns>
    /// 解析后的数据目录、API 开关、API 端口与过滤后的宿主参数数组。
    /// </returns>
    private static (string? DataDir, bool EnableApi, int? ApiPort, string[] HostArgs) ExtractStartupArgs(string[] args)
    {
        string? dataDir = null;
        var enableApi = false;
        int? apiPort = null;
        var forwarded = new List<string>(args.Length);

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    dataDir = args[++i];
                }

                continue;
            }

            if (args[i].Equals("--enable-api", StringComparison.OrdinalIgnoreCase))
            {
                enableApi = true;
                continue;
            }

            if (args[i].Equals("--api-port", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length &&
                    int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                    parsed is >= 0 and <= 65535)
                {
                    apiPort = parsed;
                    enableApi = true;
                    i++;
                }

                continue;
            }

            forwarded.Add(args[i]);
        }

        return (dataDir, enableApi, apiPort, [.. forwarded]);
    }
}
