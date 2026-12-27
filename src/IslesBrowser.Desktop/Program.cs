using System.Globalization;
using AwA.Arc;
using AwAUI.Desktop;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Desktop.Localization;
using IslesBrowser.Desktop.Services;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Interop;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace IslesBrowser.Desktop;

/// <summary>
/// 桌面客户端进程入口点。
/// </summary>
public static class Program
{
    private static readonly TimeSpan AgentRunCancelTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 初始化本地数据库、用户主题与可选本地自动化 API 宿主后启动 AwAUI + AwA.Arc 主窗口，并在退出时优雅关闭全部受管浏览器会话。
    /// </summary>
    /// <param name="args">
    /// 进程启动命令行参数（支持 <c>--data-dir &lt;path&gt;</c>、<c>--software</c>、<c>--enable-api</c> 与 <c>--api-port &lt;port&gt;</c>）。
    /// </param>
    /// <returns>
    /// 进程退出码（0 表示正常退出，1 表示启动失败，2 表示数据目录已被占用）。
    /// </returns>
    public static int Main(string[] args)
    {
        var (dataDirOverride, enableApiOverride, apiPortOverride, hostArgs) = ExtractStartupArgs(args);

        // WinExe 没有控制台：启动或运行中的致命错误都要弹给用户看，否则双击图标后什么都不会出现。
        try
        {
            // P0-5 闭环：无论是否启用 Local Automation API，Desktop 必须在构造 ProfileSessionManager 与进入受管模式前
            // 独占获取并全程持有 workspace-host.lock；存在冲突宿主时拒绝进入无锁受管运行态。
            var startupPaths = new AppPaths(dataDirOverride);
            if (!TryAcquireDesktopHostLock(startupPaths, out var desktopHostLock, out var lockError) || desktopHostLock is null)
            {
                Console.Error.WriteLine($"Error: {lockError}");

                // 查不到存活的持锁进程时，更可能是目录没有写入权限，不能说成“已在运行”。
                var alreadyRunning = WorkspaceHostLockManager.TryReadActiveRecord(startupPaths.LocksDirectory) is not null;
                ShowStartupMessage(alreadyRunning ? "startup.alreadyRunning" : "startup.lockFailed", startupPaths.DataDirectory);
                return 2;
            }

            using (desktopHostLock)
            {
                return RunDesktop(desktopHostLock, dataDirOverride, enableApiOverride, apiPortOverride, hostArgs);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            ShowStartupMessage("startup.fatal", ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// 装配服务、运行主窗口直到退出，并在返回或抛出异常之前停止全部任务与浏览器会话。
    /// </summary>
    /// <param name="desktopHostLock">本进程持有的数据目录宿主锁。</param>
    /// <param name="dataDirOverride">命令行指定的数据目录。</param>
    /// <param name="enableApiOverride">命令行是否要求开启自动化 API。</param>
    /// <param name="apiPortOverride">命令行指定的自动化 API 端口。</param>
    /// <param name="hostArgs">交给 AwAUI 宿主的其余参数。</param>
    /// <returns>主窗口退出码。</returns>
    private static int RunDesktop(
        WorkspaceHostLockHandle desktopHostLock,
        string? dataDirOverride,
        bool enableApiOverride,
        int? apiPortOverride,
        string[] hostArgs)
    {
        var services = AppServices.Build(dataDirOverride, desktopHostLock);
        try
        {
            // 启动窗口前先幂等初始化本地 SQLite 表并读取已保存的主题与语言偏好。
            services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync().GetAwaiter().GetResult();
            var initialSettings = services.GetRequiredService<ISettingsStore>().LoadAsync().GetAwaiter().GetResult();
            var logger = services.GetRequiredService<ILogger<WorkspaceController>>();

            // 必须先于自动化 API 与侧边栏通道：它们一旦开放就可能有新任务开始。
            RunAgentMaintenance(services.GetRequiredService<AgentWorkspaceController>(), logger);

            if (enableApiOverride || initialSettings.EnableAutomationApi)
            {
                TryStartAutomationApiOnStartup(
                    services.GetRequiredService<IAutomationApiHost>(),
                    logger,
                    initialSettings,
                    enableApiOverride,
                    apiPortOverride);
            }

            services.GetRequiredService<Infrastructure.Agent.SidePanelPipeBridge>().Start();

            var app = new App(services, initialSettings.PreferDarkTheme, initialSettings.Language);
            return AwAppBuilder.Create()
                .UseAppId("org.islesbrowser.desktop")
                .UseArcTheme(t => AppTheme.Configure(t, initialSettings.PreferDarkTheme))
                .ConfigureHost((host, _) => ArcTheme.Attach(host.Root))
                .RunApplication(app, hostArgs);
        }
        finally
        {
            // 无论通过自定义关闭按钮、Alt+F4 还是系统任务栏退出，均按同一顺序收尾。
            desktopHostLock.TryBeginDrain();
            ShutDown(services);
        }
    }

    /// <summary>按系统语言弹出一个原生提示框，用于主窗口不可用时告知用户原因。</summary>
    /// <param name="keyPrefix">词条前缀，其下须有 <c>.title</c> 与 <c>.body</c>。</param>
    /// <param name="detail">填入正文的数据目录或错误原因。</param>
    private static void ShowStartupMessage(string keyPrefix, string detail)
    {
        var locale = AppLocalizer.ResolveEffectiveCode(null);
        NativeMessageBox.TryShowWarning(
            AppLocalizer.Get(locale, $"{keyPrefix}.title"),
            AppLocalizer.Format(locale, $"{keyPrefix}.body", detail));
    }

    /// <summary>
    /// 依次停止 Agent 任务、侧边栏通道、受管浏览器会话并释放全部服务；某一步失败只记录日志，不影响后面的步骤。
    /// </summary>
    /// <param name="services">桌面端服务容器。</param>
    private static void ShutDown(ServiceProvider services)
    {
        RunShutdownStep(() => services.GetRequiredService<AgentWorkspaceController>().CancelAllRunsAsync(AgentRunCancelTimeout));
        RunShutdownStep(() => services.GetRequiredService<Infrastructure.Agent.SidePanelPipeBridge>().DisposeAsync().AsTask());
        RunShutdownStep(() => services.GetRequiredService<WorkspaceController>().ShutdownAllSessionsAsync());

        // 容器里有只支持异步释放的服务，同步 Dispose 会抛出异常。
        RunShutdownStep(() => services.DisposeAsync().AsTask());
    }

    /// <summary>执行一个退出步骤，失败时写入标准错误流后继续。</summary>
    /// <param name="step">退出步骤。</param>
    private static void RunShutdownStep(Func<Task> step)
    {
        try
        {
            step().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine(ex);
        }
    }

    /// <summary>整理上次遗留的 Agent 任务记录与过期截图；失败只记录日志，不影响启动。</summary>
    /// <param name="agentController">Agent 工作台控制器。</param>
    /// <param name="logger">诊断日志记录器。</param>
    private static void RunAgentMaintenance(AgentWorkspaceController agentController, ILogger logger)
    {
        try
        {
            agentController.RunStartupMaintenanceAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DesktopLog.AgentMaintenanceFailed(logger, ex);
        }
    }

    /// <summary>
    /// 在 Desktop 进程启动早期、构造 <c>ProfileSessionManager</c> 之前独占获取 <c>workspace-host.lock</c>。
    /// 若同一数据目录已有其他桌面端或 <c>isles serve</c> 宿主持有该锁，则按 Fail-Closed 返回 <see langword="false"/> 阻止双宿主并发。
    /// </summary>
    /// <param name="paths">工作区路径解析器。</param>
    /// <param name="hostLock">成功获取的独占宿主锁句柄。</param>
    /// <param name="error">获取失败时的诊断说明。</param>
    /// <returns>成功独占获取返回 <see langword="true"/>。</returns>
    public static bool TryAcquireDesktopHostLock(
        AppPaths paths,
        out WorkspaceHostLockHandle? hostLock,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(paths);
        hostLock = WorkspaceHostLockManager.TryAcquire(
            paths.LocksDirectory,
            WorkspaceHostMode.Desktop,
            ownerId: $"desktop-{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}",
            publishesDiscovery: false,
            out var fileError);
        if (hostLock is not null)
        {
            error = null;
            return true;
        }

        if (fileError is not null)
        {
            error = $"Cannot use the workspace-host.lock file in '{paths.LocksDirectory}': {fileError.Message}";
            return false;
        }

        var existing = WorkspaceHostLockManager.TryReadActiveRecord(paths.LocksDirectory);
        var detail = existing is not null
            ? $" (owner={existing.OwnerId}, mode={existing.Mode}, PID {existing.ProcessId})"
            : string.Empty;
        error = $"Another Isles Browser host already owns workspace-host.lock for '{paths.DataDirectory}'{detail}. Refusing to start a second unmanaged Desktop host.";
        return false;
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
