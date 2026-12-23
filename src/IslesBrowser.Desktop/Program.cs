using AwA.Arc;
using AwAUI.Desktop;
using IslesBrowser.Core.Settings;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace IslesBrowser.Desktop;

/// <summary>
/// 桌面客户端进程入口点。
/// </summary>
public static class Program
{
    /// <summary>
    /// 初始化本地数据库与用户主题配置后启动 AwAUI + AwA.Arc 主窗口。
    /// </summary>
    /// <param name="args">
    /// 进程启动命令行参数（如 AwAUI 的 <c>--software</c> 软件渲染回退参数）。
    /// </param>
    /// <returns>
    /// 进程退出码（0 表示正常退出）。
    /// </returns>
    public static int Main(string[] args)
    {
        var (dataDirOverride, hostArgs) = ExtractDataDirArg(args);
        using var services = AppServices.Build(dataDirOverride);

        // 启动窗口前先幂等初始化本地 SQLite 表并读取已保存的主题偏好。
        services.GetRequiredService<SqliteDatabase>().InitializeAsync().GetAwaiter().GetResult();
        var initialSettings = services.GetRequiredService<ISettingsStore>().LoadAsync().GetAwaiter().GetResult();

        var app = new App(services, initialSettings.PreferDarkTheme, initialSettings.Language);
        return AwAppBuilder.Create()
            .UseAppId("org.islesbrowser.desktop")
            .UseArcTheme(t => AppTheme.Configure(t, initialSettings.PreferDarkTheme))
            .ConfigureHost((host, _) => ArcTheme.Attach(host.Root))
            .RunApplication(app, hostArgs);
    }

    /// <summary>
    /// 从命令行参数中提取可选的 <c>--data-dir &lt;path&gt;</c> 便携数据目录参数，并返回其余供 AwAUI 宿主使用的参数。
    /// </summary>
    /// <param name="args">
    /// 进程启动参数数组。
    /// </param>
    /// <returns>
    /// 提取到的数据目录路径（未传入时为 <see langword="null"/>）以及过滤后的宿主参数数组。
    /// </returns>
    private static (string? DataDir, string[] HostArgs) ExtractDataDirArg(string[] args)
    {
        string? dataDir = null;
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

            forwarded.Add(args[i]);
        }

        return (dataDir, [.. forwarded]);
    }
}
