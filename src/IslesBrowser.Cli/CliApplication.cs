using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace IslesBrowser.Cli;

/// <summary>
/// Isles Browser 无头命令行主路由器，提供诊断、本地自动化 API 守护服务、MCP Server、环境/代理 CRUD、
/// CDP 启动控制、Cookie 导入导出、页面观测以及 JS 自动化脚本执行（<c>isles run</c>）等全部能力。
/// </summary>
public static class CliApplication
{
    /// <summary>被 Ctrl+C 或终止信号中断时的退出码（POSIX 约定的 128 + SIGINT）。</summary>
    private const int InterruptedExitCode = 130;

    /// <summary>
    /// 执行单次 CLI 命令并返回进程退出码（<c>0</c> 表示成功，非 <c>0</c> 表示参数错误或执行失败）。
    /// </summary>
    /// <param name="args">
    /// 原始命令行参数数组。
    /// </param>
    /// <param name="stdin">
    /// 标准输入流。
    /// </param>
    /// <param name="stdout">
    /// 标准输出流。
    /// </param>
    /// <param name="stderr">
    /// 标准错误流。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌（支持 Ctrl+C 优雅停机）。
    /// </param>
    /// <returns>
    /// 进程退出码。
    /// </returns>
    public static Task<int> RunAsync(
        string[] args,
        TextReader stdin,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken = default) =>
        RunAsync(args, stdin, stdout, stderr, serviceFactory: null, cancellationToken);

    /// <summary>
    /// 使用可选自定义服务工厂执行单次 CLI 命令并返回进程退出码（供集成测试注入替身）。
    /// </summary>
    /// <param name="args">
    /// 原始命令行参数数组。
    /// </param>
    /// <param name="stdin">
    /// 标准输入流。
    /// </param>
    /// <param name="stdout">
    /// 标准输出流。
    /// </param>
    /// <param name="stderr">
    /// 标准错误流。
    /// </param>
    /// <param name="serviceFactory">
    /// 可选自定义服务容器构建委托。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌（支持 Ctrl+C 优雅停机）。
    /// </param>
    /// <returns>
    /// 进程退出码。
    /// </returns>
    public static async Task<int> RunAsync(
        string[] args,
        TextReader stdin,
        TextWriter stdout,
        TextWriter stderr,
        Func<string?, ServiceProvider>? serviceFactory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdin);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        string? dataDir;
        bool jsonOutput;
        List<string> commandArgs;
        try
        {
            (dataDir, jsonOutput, commandArgs) = ExtractGlobalOptions(args);
        }
        catch (ArgumentException ex)
        {
            return await FailAsync(stderr, ex.Message).ConfigureAwait(false);
        }

        if (commandArgs.Count == 0 ||
            IsHelpToken(commandArgs[0]))
        {
            await WriteUsageAsync(stdout).ConfigureAwait(false);
            return 0;
        }

        // 形态 2 浏览器内置 Side Panel Native Messaging 宿主模式：
        // 支持显式 --sidepanel-native-host 或 Chromium 直启真实 isles.exe 时传入的固定扩展来源参数（零 .cmd 包装脚本），
        // 严格 Fail-Closed 仅转发至活动宿主命名管道，绝不实例化本地 ProfileSessionManager。
        if (string.Equals(commandArgs[0], "--sidepanel-native-host", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(commandArgs[0], $"chrome-extension://{SidePanelExtensionConstants.FixedExtensionId}/", StringComparison.OrdinalIgnoreCase))
        {
            return await CliSidePanelNativeHost.RunAsync(
                new AppPaths(dataDir),
                Console.OpenStandardInput(),
                Console.OpenStandardOutput(),
                cancellationToken).ConfigureAwait(false);
        }

        // 帮助与选项校验都在打开工作区之前完成，写错的命令不会产生任何作用。
        if (commandArgs.Skip(1).Any(static token => token is "--help" or "-h"))
        {
            await WriteUsageAsync(stdout).ConfigureAwait(false);
            return 0;
        }

        if (CliCommandOptions.Validate(commandArgs) is { } optionError)
        {
            return await FailAsync(stderr, optionError).ConfigureAwait(false);
        }

        var command = commandArgs[0].ToLowerInvariant();
        var rest = commandArgs.Skip(1).ToList();

        // 常驻服务以中断作为正常停止方式，其余命令被中断说明工作没有做完。
        var isService = command is "serve" or "mcp";

        try
        {
            using var services = (serviceFactory ?? CliServices.Build)(dataDir);
            await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(cancellationToken).ConfigureAwait(false);

            var exitCode = command switch
            {
                "diagnose" => await HandleDiagnoseAsync(services, jsonOutput, stdout, cancellationToken).ConfigureAwait(false),
                "serve" => await HandleServeAsync(services, rest, jsonOutput, stdout, cancellationToken).ConfigureAwait(false),
                "mcp" => await HandleMcpAsync(services, rest, stdin, stdout, cancellationToken).ConfigureAwait(false),
                "profiles" => await HandleProfilesAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "proxies" => await HandleProxiesAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "templates" => await HandleTemplatesAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "launch" => await HandleLaunchAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "stop" => await HandleStopAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "sessions" => await HandleSessionsAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "sync" => await HandleSyncAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "targets" => await HandleTargetsAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "navigate" => await HandleNavigateAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "observe" => await HandleObserveAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "eval" => await HandleEvalAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "screenshot" => await HandleScreenshotAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "cookies" => await HandleCookiesAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "run" => await HandleRunScriptAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "batch" => await HandleBatchAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "agent" => await CliAgentCommands.HandleAsync(services, rest, jsonOutput, stdin, stdout, stderr, cancellationToken).ConfigureAwait(false),
                _ => await FailAsync(stderr, $"Unknown command '{command}'. Run 'isles --help' for usage.").ConfigureAwait(false),
            };
            return exitCode != 0 && !isService && cancellationToken.IsCancellationRequested ? InterruptedExitCode : exitCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return isService ? 0 : InterruptedExitCode;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await stderr.WriteLineAsync($"Error: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
    }

    /// <summary>
    /// 按精确 GUID、唯一短 ID 前缀或唯一名称（忽略大小写）匹配浏览器环境。
    /// </summary>
    /// <param name="profiles">
    /// 候选环境列表。
    /// </param>
    /// <param name="identifier">
    /// 用户输入的环境标识、前缀或名称。
    /// </param>
    /// <returns>
    /// 唯一命中的环境记录。
    /// </returns>
    public static BrowserProfile MatchProfileIdentifier(IReadOnlyList<BrowserProfile> profiles, string identifier)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);

        var needle = identifier.Trim();
        if (Guid.TryParse(needle, out var exactId))
        {
            var exact = profiles.FirstOrDefault(p => p.Id == exactId);
            if (exact is not null)
            {
                return exact;
            }
        }

        var exactNameMatches = profiles
            .Where(p => string.Equals(p.Name, needle, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (exactNameMatches.Count == 1)
        {
            return exactNameMatches[0];
        }

        if (exactNameMatches.Count > 1)
        {
            throw new InvalidOperationException($"Multiple profiles share the name '{needle}'. Specify the profile GUID instead.");
        }

        var prefixMatches = profiles
            .Where(p => p.Id.ToString("N").StartsWith(needle, StringComparison.OrdinalIgnoreCase) ||
                        p.Id.ToString("D").StartsWith(needle, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (prefixMatches.Count == 1)
        {
            return prefixMatches[0];
        }

        if (prefixMatches.Count > 1)
        {
            throw new InvalidOperationException($"Ambiguous profile prefix '{needle}'. Provide more characters or the full GUID.");
        }

        throw new InvalidOperationException($"Profile '{needle}' was not found.");
    }

    /// <summary>
    /// 执行 <c>isles diagnose</c> 命令，检查内核、数据库、环境与守护服务状态。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="jsonOutput">是否 JSON 格式输出。</param>
    /// <param name="stdout">标准输出流。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleDiagnoseAsync(
        IServiceProvider services,
        bool jsonOutput,
        TextWriter stdout,
        CancellationToken ct)
    {
        var paths = services.GetRequiredService<AppPaths>();
        var settings = await services.GetRequiredService<ISettingsStore>().LoadAsync(ct).ConfigureAwait(false);
        var kernel = services.GetRequiredService<IKernelLocator>().Locate(settings.KernelPath);
        var profiles = await services.GetRequiredService<IProfileRepository>().ListAsync(ct).ConfigureAwait(false);
        var proxies = await services.GetRequiredService<IProxyRepository>().ListAsync(ct).ConfigureAwait(false);

        var live = AutomationDiscoveryStore.TryReadLive(paths.AutomationDiscoveryPath);
        var daemonRunning = false;
        var activeSessions = 0;

        if (live is not null)
        {
            using var client = new AutomationApiClient(live);
            try
            {
                var health = await client.GetHealthAsync(ct).ConfigureAwait(false);
                daemonRunning = health.Ok;
                activeSessions = health.ActiveSessions;
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
            {
                daemonRunning = false;
            }
        }

        var result = new CliOutputModels.DiagnoseResult(
            Ok: kernel is not null,
            DataDirectory: paths.DataDirectory,
            DatabasePath: paths.DatabasePath,
            KernelReady: kernel is not null,
            KernelVersion: kernel?.Version,
            KernelCodec: kernel?.CodecProfile.ToString(),
            KernelPath: kernel?.ExecutablePath,
            DaemonRunning: daemonRunning,
            DaemonBaseUrl: daemonRunning ? live?.BaseUrl : null,
            DaemonProcessId: daemonRunning ? live?.ProcessId : null,
            ProfileCount: profiles.Count,
            ProxyCount: proxies.Count,
            ActiveSessions: activeSessions);

        if (jsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(result, CliJsonContext.Default.DiagnoseResult)).ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync($"Data Dir : {result.DataDirectory}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"Kernel   : {(result.KernelReady ? $"Ready ({result.KernelVersion}, {result.KernelCodec}) -> {result.KernelPath}" : "Not Found")}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"Daemon   : {(result.DaemonRunning ? $"Running ({result.DaemonBaseUrl}, PID {result.DaemonProcessId})" : "Not Running")}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"Profiles : {result.ProfileCount}  |  Proxies: {result.ProxyCount}  |  Active Sessions: {result.ActiveSessions}").ConfigureAwait(false);
        }

        return result.KernelReady ? 0 : 1;
    }

    /// <summary>
    /// 执行 <c>isles serve</c> 启动无头本地回环自动化控制 API 守护服务并在取消时优雅停机。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">子命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 格式输出。</param>
    /// <param name="stdout">标准输出流。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleServeAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        CancellationToken ct)
    {
        var port = ParseOptionalIntFlag(args, "--port") ?? 0;
        var apiHost = services.GetRequiredService<IAutomationApiHost>();
        var launcher = services.GetRequiredService<IProfileLauncher>();

        var discovery = await apiHost.StartAsync(port, mode: "daemon", writeDiscoveryFile: true, ct).ConfigureAwait(false);
        var ready = new CliOutputModels.ServeReadyResult(
            Ready: true,
            BaseUrl: discovery.BaseUrl,
            Port: discovery.Port,
            ProcessId: discovery.ProcessId,
            DiscoveryFile: apiHost.DiscoveryFilePath);

        if (jsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(ready, CliJsonContext.Default.ServeReadyResult)).ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync($"Isles Automation API listening on {ready.BaseUrl} (PID {ready.ProcessId})").ConfigureAwait(false);
            await stdout.WriteLineAsync($"Discovery file: {ready.DiscoveryFile}").ConfigureAwait(false);
            await stdout.WriteLineAsync("Press Ctrl+C to stop daemon and gracefully close all managed browser profiles.").ConfigureAwait(false);
        }

        await stdout.FlushAsync(ct).ConfigureAwait(false);

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            await apiHost.StopAsync(CancellationToken.None).ConfigureAwait(false);
            using var stopCts = new CancellationTokenSource(CliServices.BrowserStopTimeout);
            try
            {
                await launcher.StopAllAsync(stopCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        return 0;
    }

    /// <summary>
    /// 执行 <c>isles mcp [--allow-admin-tools] [--require-host]</c> 启动标准输入输出 MCP 服务器
    /// （默认以安全 Agent Allowlist 模式启动，隐藏并拦截 Tier 3 管理员工具；仅在显式指定 <c>--allow-admin-tools</c> 时允许签发受验能力令牌）。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">子命令参数。</param>
    /// <param name="stdin">输入流。</param>
    /// <param name="stdout">输出流。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleMcpAsync(
        IServiceProvider services,
        List<string> args,
        TextReader stdin,
        TextWriter stdout,
        CancellationToken ct)
    {
        var allowAdminTools = HasFlag(args, "--allow-admin-tools");
        var requireHost = HasFlag(args, "--require-host");
        var options = new McpServerOptions(
            AgentSafeMode: !allowAdminTools,
            RequireExplicitStandalone: requireHost,
            AllowStandalone: !requireHost,
            AllowExplicitAdminCapabilityMint: allowAdminTools);
        using var server = new McpServer(services, stdin, stdout, options);
        await server.RunAsync(ct).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// 处理 <c>isles profiles list | create | delete</c> 命令。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">子命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleProfilesAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        if (args.Count == 0)
        {
            return await FailAsync(stderr, "Usage: isles profiles <list|create|clone|delete>").ConfigureAwait(false);
        }

        var sub = args[0].ToLowerInvariant();
        var subArgs = args.Skip(1).ToList();
        using var api = TryCreateDaemonClient(services);

        if (sub == "list")
        {
            AutomationApiModels.ProfilesListResponse list;
            if (api is not null)
            {
                list = await api.ListProfilesAsync(ct).ConfigureAwait(false);
            }
            else
            {
                var profiles = await services.GetRequiredService<IProfileRepository>().ListAsync(ct).ConfigureAwait(false);
                list = new AutomationApiModels.ProfilesListResponse(
                    profiles.Select(p => new AutomationApiModels.ProfileItemResponse(p, false, null)).ToList());
            }

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(list, AutomationApiJsonContext.Default.ProfilesListResponse))
                    .ConfigureAwait(false);
            }
            else
            {
                foreach (var item in list.Profiles)
                {
                    var status = item.Running && item.Session is not null
                        ? item.Session.CdpPort.HasValue
                            ? $"RUNNING (PID {item.Session.ProcessId}, CDP :{item.Session.CdpPort.Value})"
                            : $"RUNNING (PID {item.Session.ProcessId})"
                        : "STOPPED";
                    await stdout.WriteLineAsync($"{item.Profile.Id:D}  {item.Profile.Name}  [{status}]").ConfigureAwait(false);
                }
            }

            return 0;
        }

        if (sub == "create")
        {
            var name = GetFirstPositional(subArgs);
            if (string.IsNullOrWhiteSpace(name))
            {
                return await FailAsync(stderr, "Usage: isles profiles create <name> [--group <g>] [--proxy <guid>] [--notes <n>]")
                    .ConfigureAwait(false);
            }

            var group = ParseOptionalStringFlag(subArgs, "--group");
            var notes = ParseOptionalStringFlag(subArgs, "--notes");
            var proxyText = ParseOptionalStringFlag(subArgs, "--proxy");
            var extensions = ParseMultiStringFlag(subArgs, "--extension");
            Guid? proxyId = null;
            if (proxyText is not null)
            {
                if (!Guid.TryParse(proxyText, out var parsedProxy))
                {
                    return await FailAsync(stderr, $"Invalid proxy GUID: '{proxyText}'.").ConfigureAwait(false);
                }

                proxyId = parsedProxy;
            }

            BrowserProfile created;
            if (api is not null)
            {
                created = await api.CreateProfileAsync(
                    new AutomationApiModels.CreateProfileRequest
                    {
                        Name = name,
                        GroupName = group,
                        ProxyId = proxyId,
                        Notes = notes,
                        ExtensionPaths = extensions,
                    },
                    ct).ConfigureAwait(false);
            }
            else
            {
                created = await services.GetRequiredService<IProfileRepository>()
                    .CreateAsync(new ProfileDraft(name, group, proxyId, notes, ExtensionPaths: extensions), ct)
                    .ConfigureAwait(false);
            }

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(created, AutomationApiJsonContext.Default.BrowserProfile))
                    .ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync($"Created profile '{created.Name}' ({created.Id:D})").ConfigureAwait(false);
            }

            return 0;
        }

        if (sub == "delete")
        {
            var target = GetFirstPositional(subArgs);
            if (string.IsNullOrWhiteSpace(target))
            {
                return await FailAsync(stderr, "Usage: isles profiles delete <id-or-name>").ConfigureAwait(false);
            }

            var profile = await ResolveProfileAsync(services, api, target, ct).ConfigureAwait(false);
            AutomationApiModels.DeleteProfileResponse deleted;
            if (api is not null)
            {
                deleted = await api.DeleteProfileAsync(profile.Id, ct).ConfigureAwait(false);
            }
            else
            {
                var leaseManager = services.GetRequiredService<IProfileLeaseManager>();
                using var lease = leaseManager.TryAcquire(profile.Id);
                if (lease is null)
                {
                    return await FailAsync(
                        stderr,
                        $"Profile '{profile.Name}' ({profile.Id:D}) is currently active or locked by another Isles Browser process.").ConfigureAwait(false);
                }

                var removed = await services.GetRequiredService<IProfileRepository>().DeleteAsync(profile.Id, ct).ConfigureAwait(false);
                string? diskError = null;
                if (removed)
                {
                    try
                    {
                        services.GetRequiredService<IProfileDataStore>().DeleteProfileData(profile.Id);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        diskError = ex.Message;
                    }
                }

                deleted = new AutomationApiModels.DeleteProfileResponse(removed, diskError);
            }

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(deleted, AutomationApiJsonContext.Default.DeleteProfileResponse))
                    .ConfigureAwait(false);
            }
            else if (!deleted.Deleted)
            {
                return await FailAsync(stderr, $"Profile '{profile.Name}' ({profile.Id:D}) no longer exists.").ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync($"Deleted profile '{profile.Name}' ({profile.Id:D})").ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(deleted.DiskCleanupError))
                {
                    await stderr.WriteLineAsync($"Warning: some local data of this profile could not be removed: {deleted.DiskCleanupError}").ConfigureAwait(false);
                }
            }

            return deleted.Deleted ? 0 : 1;
        }

        if (sub == "clone")
        {
            var target = GetFirstPositional(subArgs);
            if (string.IsNullOrWhiteSpace(target))
            {
                return await FailAsync(stderr, "Usage: isles profiles clone <id-or-name> [--name <newName>] [--no-proxy]")
                    .ConfigureAwait(false);
            }

            var source = await ResolveProfileAsync(services, api, target, ct).ConfigureAwait(false);
            var newName = ParseOptionalStringFlag(subArgs, "--name");
            var includeProxy = !HasFlag(subArgs, "--no-proxy");

            BrowserProfile cloned;
            if (api is not null)
            {
                cloned = await api.CloneProfileAsync(source.Id, newName, includeProxy, ct).ConfigureAwait(false);
            }
            else
            {
                var draft = BuildCloneDraft(source, newName, includeProxy);
                cloned = await services.GetRequiredService<IProfileRepository>().CreateAsync(draft, ct).ConfigureAwait(false);
            }

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(cloned, AutomationApiJsonContext.Default.BrowserProfile))
                    .ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync($"Cloned profile '{source.Name}' -> '{cloned.Name}' ({cloned.Id:D})").ConfigureAwait(false);
            }

            return 0;
        }

        return await FailAsync(stderr, $"Unknown profiles subcommand '{sub}'.").ConfigureAwait(false);
    }

    /// <summary>
    /// 处理 <c>isles proxies list | import</c> 命令。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">子命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleProxiesAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        if (args.Count == 0)
        {
            return await FailAsync(stderr, "Usage: isles proxies <list|import|check>").ConfigureAwait(false);
        }

        var sub = args[0].ToLowerInvariant();
        var subArgs = args.Skip(1).ToList();
        using var api = TryCreateDaemonClient(services);

        if (sub == "list")
        {
            var resp = api is not null
                ? await api.ListProxiesAsync(ct).ConfigureAwait(false)
                : new AutomationApiModels.ProxiesListResponse(
                    await services.GetRequiredService<IProxyRepository>().ListAsync(ct).ConfigureAwait(false));

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.ProxiesListResponse))
                    .ConfigureAwait(false);
            }
            else
            {
                foreach (var p in resp.Proxies)
                {
                    await stdout.WriteLineAsync($"{p.Id:D}  {p.Protocol}://{p.Host}:{p.Port}  ({p.Name})").ConfigureAwait(false);
                }
            }

            return 0;
        }

        if (sub == "import")
        {
            var filePath = ParseOptionalStringFlag(subArgs, "--in");
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return await FailAsync(stderr, "Usage: isles proxies import --in <proxies.txt>").ConfigureAwait(false);
            }

            var raw = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
            AutomationApiModels.BatchImportProxiesResponse result;
            if (api is not null)
            {
                result = await api.ImportProxiesAsync(raw, ct).ConfigureAwait(false);
            }
            else
            {
                var outcome = await services.GetRequiredService<IWorkspaceTransferService>()
                    .ImportProxiesFromTextAsync(raw, ct)
                    .ConfigureAwait(false);
                result = new AutomationApiModels.BatchImportProxiesResponse(outcome.ImportedCount, outcome.Errors.Count);
            }

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(result, AutomationApiJsonContext.Default.BatchImportProxiesResponse))
                    .ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync($"Imported {result.ImportedCount} proxy(ies), skipped {result.SkippedCount}.").ConfigureAwait(false);
            }

            return 0;
        }

        if (sub == "check")
        {
            var target = GetFirstPositional(subArgs);
            var lookupUrl = ParseOptionalStringFlag(subArgs, "--lookup-url");
            var concurrency = ParseOptionalIntFlag(subArgs, "--concurrency") ?? 4;

            if (string.IsNullOrWhiteSpace(target) || target.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                IReadOnlyList<ProxyHealthCheckResult> results;
                if (api is not null)
                {
                    var resp = await api.CheckProxiesAsync(null, lookupUrl, concurrency, ct).ConfigureAwait(false);
                    results = resp.Results;
                }
                else
                {
                    var settings = await services.GetRequiredService<ISettingsStore>().LoadAsync(ct).ConfigureAwait(false);
                    var effectiveLookup = lookupUrl ?? settings.IpLookupUrl;
                    var allProxies = await services.GetRequiredService<IProxyRepository>().ListAsync(ct).ConfigureAwait(false);
                    results = await services.GetRequiredService<IProxyHealthChecker>()
                        .CheckManyAsync(allProxies.Select(p => p.Id).ToList(), effectiveLookup, concurrency, ct)
                        .ConfigureAwait(false);
                }

                if (jsonOutput)
                {
                    await stdout.WriteLineAsync(
                        JsonSerializer.Serialize(
                            new AutomationApiModels.BatchCheckProxiesResponse(results),
                            AutomationApiJsonContext.Default.BatchCheckProxiesResponse)).ConfigureAwait(false);
                }
                else
                {
                    foreach (var r in results)
                    {
                        var detail = r.Ok
                            ? $"OK {r.LatencyMs}ms {r.EgressIp ?? "tcp"} {r.CountryCode ?? string.Empty} {r.Timezone ?? string.Empty}".Trim()
                            : $"FAIL {r.LatencyMs}ms ({r.ErrorMessage})";
                        await stdout.WriteLineAsync($"{r.ProxyId:D}  {detail}").ConfigureAwait(false);
                    }
                }

                return results.All(r => r.Ok) ? 0 : 1;
            }

            if (!Guid.TryParse(target.Trim(), out var proxyId))
            {
                return await FailAsync(stderr, $"Invalid proxy GUID: '{target}'. Use a proxy GUID or 'all'.").ConfigureAwait(false);
            }

            ProxyHealthCheckResult single;
            if (api is not null)
            {
                single = await api.CheckProxyAsync(proxyId, lookupUrl, ct).ConfigureAwait(false);
            }
            else
            {
                var settings = await services.GetRequiredService<ISettingsStore>().LoadAsync(ct).ConfigureAwait(false);
                var effectiveLookup = lookupUrl ?? settings.IpLookupUrl;
                single = await services.GetRequiredService<IProxyHealthChecker>()
                    .CheckAsync(proxyId, effectiveLookup, ct)
                    .ConfigureAwait(false);
            }

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(single, AutomationApiJsonContext.Default.ProxyHealthCheckResult))
                    .ConfigureAwait(false);
            }
            else
            {
                var status = single.Ok
                    ? $"OK {single.LatencyMs}ms {single.EgressIp ?? "tcp"} {single.CountryCode ?? string.Empty} {single.Timezone ?? string.Empty}".Trim()
                    : $"FAIL {single.LatencyMs}ms ({single.ErrorMessage})";
                await stdout.WriteLineAsync($"{single.ProxyId:D}  {status}").ConfigureAwait(false);
            }

            return single.Ok ? 0 : 1;
        }

        return await FailAsync(stderr, $"Unknown proxies subcommand '{sub}'.").ConfigureAwait(false);
    }

    /// <summary>
    /// 处理 <c>isles templates list | create | delete</c> 环境与指纹预设模板命令。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">子命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleTemplatesAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        if (args.Count == 0)
        {
            return await FailAsync(stderr, "Usage: isles templates <list|create|delete>").ConfigureAwait(false);
        }

        var sub = args[0].ToLowerInvariant();
        var subArgs = args.Skip(1).ToList();
        using var api = TryCreateDaemonClient(services);

        if (sub == "list")
        {
            var resp = api is not null
                ? await api.ListTemplatesAsync(ct).ConfigureAwait(false)
                : new AutomationApiModels.TemplatesListResponse(
                    await services.GetRequiredService<IProfileTemplateRepository>().ListAsync(ct).ConfigureAwait(false));

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.TemplatesListResponse))
                    .ConfigureAwait(false);
            }
            else if (resp.Templates.Count == 0)
            {
                await stdout.WriteLineAsync("No templates found.").ConfigureAwait(false);
            }
            else
            {
                foreach (var t in resp.Templates)
                {
                    await stdout.WriteLineAsync($"{t.Id:D}  {t.Name}  {(string.IsNullOrWhiteSpace(t.DefaultGroupName) ? string.Empty : $"[{t.DefaultGroupName}]")}".TrimEnd())
                        .ConfigureAwait(false);
                }
            }

            return 0;
        }

        if (sub == "create")
        {
            var name = GetFirstPositional(subArgs);
            if (string.IsNullOrWhiteSpace(name))
            {
                return await FailAsync(stderr, "Usage: isles templates create <name> [--desc <d>] [--group <g>] [--from-profile <id|name>]")
                    .ConfigureAwait(false);
            }

            var desc = ParseOptionalStringFlag(subArgs, "--desc");
            var group = ParseOptionalStringFlag(subArgs, "--group");
            var fromProfileArg = ParseOptionalStringFlag(subArgs, "--from-profile");
            Core.Fingerprints.FingerprintOverrides? fp = null;
            IReadOnlyList<string>? startupUrls = null;
            IReadOnlyList<ProfileBookmark>? bookmarks = null;
            IReadOnlyList<string>? extensionPaths = ParseMultiStringFlag(subArgs, "--extension");

            if (!string.IsNullOrWhiteSpace(fromProfileArg))
            {
                var source = await ResolveProfileAsync(services, api, fromProfileArg, ct).ConfigureAwait(false);
                group ??= source.GroupName;
                fp = source.FingerprintOverrides;
                startupUrls = source.StartupUrls;
                bookmarks = source.Bookmarks;
                extensionPaths ??= source.ExtensionPaths;
            }

            ProfileTemplate created;
            if (api is not null)
            {
                created = await api.CreateTemplateAsync(
                    new AutomationApiModels.UpsertTemplateRequest
                    {
                        Name = name,
                        Description = desc,
                        DefaultGroupName = group,
                        FingerprintOverrides = fp,
                        StartupUrls = startupUrls,
                        Bookmarks = bookmarks,
                        ExtensionPaths = extensionPaths,
                    },
                    ct).ConfigureAwait(false);
            }
            else
            {
                created = await services.GetRequiredService<IProfileTemplateRepository>()
                    .CreateAsync(new ProfileTemplateDraft(name, desc, group, fp, startupUrls, bookmarks, extensionPaths), ct)
                    .ConfigureAwait(false);
            }

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(created, AutomationApiJsonContext.Default.ProfileTemplate))
                    .ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync($"Created template '{created.Name}' ({created.Id:D})").ConfigureAwait(false);
            }

            return 0;
        }

        if (sub == "delete")
        {
            var target = GetFirstPositional(subArgs);
            if (string.IsNullOrWhiteSpace(target))
            {
                return await FailAsync(stderr, "Usage: isles templates delete <id-or-name>").ConfigureAwait(false);
            }

            var templates = api is not null
                ? (await api.ListTemplatesAsync(ct).ConfigureAwait(false)).Templates
                : await services.GetRequiredService<IProfileTemplateRepository>().ListAsync(ct).ConfigureAwait(false);

            ProfileTemplate? matched = null;
            if (Guid.TryParse(target.Trim(), out var exactId))
            {
                matched = templates.FirstOrDefault(t => t.Id == exactId);
            }

            matched ??= templates.FirstOrDefault(t => string.Equals(t.Name, target.Trim(), StringComparison.OrdinalIgnoreCase));
            if (matched is null)
            {
                return await FailAsync(stderr, $"Template '{target}' was not found.").ConfigureAwait(false);
            }

            AutomationApiModels.DeleteTemplateResponse deleted;
            if (api is not null)
            {
                deleted = await api.DeleteTemplateAsync(matched.Id, ct).ConfigureAwait(false);
            }
            else
            {
                var ok = await services.GetRequiredService<IProfileTemplateRepository>().DeleteAsync(matched.Id, ct).ConfigureAwait(false);
                deleted = new AutomationApiModels.DeleteTemplateResponse(ok);
            }

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(deleted, AutomationApiJsonContext.Default.DeleteTemplateResponse))
                    .ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync($"Deleted template '{matched.Name}' ({matched.Id:D})").ConfigureAwait(false);
            }

            return deleted.Deleted ? 0 : 1;
        }

        return await FailAsync(stderr, $"Unknown templates subcommand '{sub}'.").ConfigureAwait(false);
    }

    /// <summary>
    /// 处理 <c>isles launch &lt;id-or-name&gt;</c> 命令（优先通过存活守护进程拉起；无守护进程时支持 <c>--wait</c> 前台托管）。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleLaunchAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var target = GetFirstPositional(args);
        if (string.IsNullOrWhiteSpace(target))
        {
            return await FailAsync(stderr, "Usage: isles launch <id-or-name> [--url <http(s)://...>] [--cdp|--no-cdp] [--cdp-port <port>] [--headless] [--wait]")
                .ConfigureAwait(false);
        }

        var url = ParseOptionalStringFlag(args, "--url");
        var cdpPort = ParseOptionalIntFlag(args, "--cdp-port");
        var hasCdp = HasFlag(args, "--cdp");
        var noCdp = HasFlag(args, "--no-cdp");
        if (noCdp && (hasCdp || cdpPort.HasValue))
        {
            return await FailAsync(stderr, "Cannot combine '--no-cdp' with '--cdp' or '--cdp-port'.").ConfigureAwait(false);
        }

        var enableCdp = !noCdp;
        var headless = HasFlag(args, "--headless");
        var wait = HasFlag(args, "--wait");
        var launchExtensions = ParseMultiStringFlag(args, "--extension");

        using var api = TryCreateDaemonClient(services);
        var profile = await ResolveProfileAsync(services, api, target, ct).ConfigureAwait(false);

        if (api is not null)
        {
            var session = await api.LaunchProfileAsync(
                profile.Id,
                new AutomationApiModels.LaunchProfileRequest
                {
                    InitialUrl = url,
                    EnableCdp = enableCdp,
                    CdpPort = cdpPort,
                    Headless = headless,
                    ExtensionPaths = launchExtensions,
                },
                ct).ConfigureAwait(false);

            await WriteSessionInfoAsync(stdout, session, jsonOutput).ConfigureAwait(false);
            return 0;
        }

        if (!wait)
        {
            return await FailAsync(
                stderr,
                "No running Isles automation daemon found. Start one with 'isles serve' (or enable Local Automation API in Desktop Settings), or pass '--wait' to host this session in the foreground.").ConfigureAwait(false);
        }

        // 前台托管同样会启动浏览器，必须先成为本工作区唯一宿主，不能与桌面端或其他宿主并行管理同一批环境。
        var locksDirectory = services.GetRequiredService<AppPaths>().LocksDirectory;
        using var hostLock = WorkspaceHostLockManager.TryAcquire(
            locksDirectory,
            WorkspaceHostMode.ExplicitStandalone,
            ownerId: "cli-launch-wait",
            publishesDiscovery: false,
            out var lockFileError);
        if (lockFileError is not null)
        {
            return await FailAsync(stderr, $"Cannot use the workspace-host.lock file: {lockFileError.Message}").ConfigureAwait(false);
        }

        if (hostLock is null)
        {
            var owner = WorkspaceHostLockManager.TryReadActiveRecord(locksDirectory);
            var ownerText = owner is null ? string.Empty : $" (PID {owner.ProcessId})";
            return await FailAsync(
                stderr,
                $"Another Isles Browser host{ownerText} already manages this workspace (workspace-host.lock). Enable Local Automation API in Desktop Settings so this command can use it, or close that host first.").ConfigureAwait(false);
        }

        var settings = await services.GetRequiredService<ISettingsStore>().LoadAsync(ct).ConfigureAwait(false);
        var kernel = services.GetRequiredService<IKernelLocator>().Locate(settings.KernelPath);
        if (kernel is null)
        {
            return await FailAsync(stderr, "No valid Chromium kernel detected.").ConfigureAwait(false);
        }

        var launcher = services.GetRequiredService<IProfileLauncher>();
        var launchRes = await launcher.LaunchAsync(
            profile,
            kernel,
            settings,
            new ProfileLaunchOptions(url, enableCdp, cdpPort, headless, AdditionalExtensionPaths: launchExtensions),
            ct).ConfigureAwait(false);

        if (!launchRes.Succeeded || launchRes.Session is null)
        {
            return await FailAsync(stderr, launchRes.ErrorMessage ?? "Failed to launch profile.").ConfigureAwait(false);
        }

        var launchedSessionId = launchRes.Session.SessionId;
        var exitTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSessionsChanged(object? sender, EventArgs e)
        {
            if (!launcher.IsRunning(profile.Id) ||
                (launchedSessionId != Guid.Empty &&
                 launcher.GetRunningSessions().TryGetValue(profile.Id, out var current) &&
                 current.SessionId != launchedSessionId))
            {
                exitTcs.TrySetResult();
            }
        }

        // 先订阅会话退出事件再写 stdout/Flush，并在订阅后立即复核当前存活态，杜绝输出刷新期间进程已退出导致永久挂起。
        launcher.SessionsChanged += OnSessionsChanged;
        try
        {
            if (!launcher.IsRunning(profile.Id))
            {
                exitTcs.TrySetResult();
            }

            await WriteSessionInfoAsync(stdout, launchRes.Session, jsonOutput).ConfigureAwait(false);
            await stdout.FlushAsync(ct).ConfigureAwait(false);

            if (!launcher.IsRunning(profile.Id))
            {
                exitTcs.TrySetResult();
            }

            try
            {
                await exitTcs.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        finally
        {
            launcher.SessionsChanged -= OnSessionsChanged;
            hostLock.TryBeginDrain();
            using var stopCts = new CancellationTokenSource(CliServices.BrowserStopTimeout);
            try
            {
                await launcher.StopAllAsync(stopCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        return 0;
    }

    /// <summary>
    /// 处理 <c>isles stop &lt;id-or-name&gt; | --all</c> 命令。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleStopAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        using var api = RequireDaemonClient(services);
        if (HasFlag(args, "--all"))
        {
            var allResp = await api.StopAllSessionsAsync(ct).ConfigureAwait(false);
            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(allResp, AutomationApiJsonContext.Default.StopSessionResponse))
                    .ConfigureAwait(false);
            }
            else if (allResp.Stopped)
            {
                await stdout.WriteLineAsync("Stopped all running browser profiles.").ConfigureAwait(false);
            }
            else
            {
                await stderr.WriteLineAsync("Failed to stop one or more running browser profiles.").ConfigureAwait(false);
            }

            return allResp.Stopped ? 0 : 1;
        }

        var target = GetFirstPositional(args);
        if (string.IsNullOrWhiteSpace(target))
        {
            return await FailAsync(stderr, "Usage: isles stop <id-or-name> | --all").ConfigureAwait(false);
        }

        var profile = await ResolveProfileAsync(services, api, target, ct).ConfigureAwait(false);
        var resp = await api.StopProfileAsync(profile.Id, ct).ConfigureAwait(false);
        var isFailure = string.Equals(resp.Status, "failed", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(resp.Status, "session_mismatch", StringComparison.OrdinalIgnoreCase);

        if (jsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.StopSessionResponse))
                .ConfigureAwait(false);
        }
        else if (resp.Stopped)
        {
            await stdout.WriteLineAsync($"Stopped profile '{profile.Name}'.").ConfigureAwait(false);
        }
        else if (isFailure)
        {
            await stderr.WriteLineAsync(resp.Error ?? $"Failed to stop running profile '{profile.Name}'.").ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync($"Profile '{profile.Name}' was not running.").ConfigureAwait(false);
        }

        return isFailure ? 1 : 0;
    }

    /// <summary>
    /// 处理 <c>isles sessions [arrange]</c> 查询或排布运行中会话窗口。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">可选子命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleSessionsAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        if (args.Count > 0 && args[0].Equals("arrange", StringComparison.OrdinalIgnoreCase))
        {
            var subArgs = args.Skip(1).ToList();
            var modeText = ParseOptionalStringFlag(subArgs, "--mode") ?? "grid";
            var cols = ParseOptionalIntFlag(subArgs, "--cols");

            using var daemon = RequireDaemonClient(services);
            var arranged = await daemon.ArrangeWindowsAsync(modeText, cols, null, ct).ConfigureAwait(false);

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(arranged, AutomationApiJsonContext.Default.WindowArrangeResult))
                    .ConfigureAwait(false);
            }
            else
            {
                var total = arranged.ArrangedCount + arranged.SkippedCount;
                await stdout.WriteLineAsync($"Arranged {arranged.ArrangedCount}/{total} window(s) using '{arranged.Mode}' mode.")
                    .ConfigureAwait(false);
            }

            return 0;
        }

        if (args.Count > 0)
        {
            return await FailAsync(stderr, $"Unknown sessions subcommand '{args[0]}'. Usage: isles sessions [arrange --mode grid|horizontal|vertical|cascade --cols N]")
                .ConfigureAwait(false);
        }

        using var api = TryCreateDaemonClient(services);
        var resp = api is not null
            ? await api.ListSessionsAsync(ct).ConfigureAwait(false)
            : new AutomationApiModels.SessionsListResponse([]);

        if (jsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.SessionsListResponse))
                .ConfigureAwait(false);
        }
        else if (resp.Sessions.Count == 0)
        {
            await stdout.WriteLineAsync("No active sessions.").ConfigureAwait(false);
        }
        else
        {
            foreach (var s in resp.Sessions)
            {
                await WriteSessionInfoAsync(stdout, s, jsonOutput: false).ConfigureAwait(false);
            }
        }

        return 0;
    }

    /// <summary>
    /// 处理 <c>isles sync status | start | stop</c> 受控 CDP 多窗口同步命令。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">子命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleSyncAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        if (args.Count == 0)
        {
            return await FailAsync(stderr, "Usage: isles sync <status|start <master> <follower1> [...] [--jitter-min N] [--jitter-max N]|stop>")
                .ConfigureAwait(false);
        }

        var sub = args[0].ToLowerInvariant();
        var subArgs = args.Skip(1).ToList();
        using var api = RequireDaemonClient(services);

        if (sub == "status")
        {
            var status = await api.GetWindowSyncStatusAsync(ct).ConfigureAwait(false);
            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(status, AutomationApiJsonContext.Default.WindowSyncStatus))
                    .ConfigureAwait(false);
            }
            else if (!status.Active)
            {
                await stdout.WriteLineAsync("Window sync is idle.").ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync($"Sync ACTIVE  Master={status.MasterProfileId:D}  Followers={status.FollowerProfileIds.Count}  Jitter={status.JitterMinMs}-{status.JitterMaxMs}ms  Synced={status.SyncedActionsCount}")
                    .ConfigureAwait(false);
                if (status.UnresponsiveProfileIds is { Count: > 0 } unresponsiveIds)
                {
                    await stdout.WriteLineAsync($"Not responding: {string.Join(", ", unresponsiveIds.Select(id => id.ToString("D")))} (syncing resumes automatically once the window responds)")
                        .ConfigureAwait(false);
                }
            }

            return 0;
        }

        if (sub == "start")
        {
            var positionals = GetPositionals(subArgs);
            if (positionals.Count < 2)
            {
                return await FailAsync(stderr, "Usage: isles sync start <master> <follower1> [<follower2>...] [--jitter-min <ms>] [--jitter-max <ms>]")
                    .ConfigureAwait(false);
            }

            var master = await ResolveProfileAsync(services, api, positionals[0], ct).ConfigureAwait(false);
            var followers = new List<Guid>(positionals.Count - 1);
            foreach (var f in positionals.Skip(1))
            {
                var fp = await ResolveProfileAsync(services, api, f, ct).ConfigureAwait(false);
                followers.Add(fp.Id);
            }

            var jitterMin = ParseOptionalIntFlag(subArgs, "--jitter-min") ?? 20;
            var jitterMax = ParseOptionalIntFlag(subArgs, "--jitter-max") ?? 120;
            var status = await api.StartWindowSyncAsync(master.Id, followers, jitterMin, jitterMax, ct).ConfigureAwait(false);

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(status, AutomationApiJsonContext.Default.WindowSyncStatus))
                    .ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync($"Started CDP sync: master={master.Name} ({master.Id:D}), followers={status.FollowerProfileIds.Count}, jitter={status.JitterMinMs}-{status.JitterMaxMs}ms")
                    .ConfigureAwait(false);
            }

            return 0;
        }

        if (sub == "stop")
        {
            var status = await api.StopWindowSyncAsync(ct).ConfigureAwait(false);
            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(status, AutomationApiJsonContext.Default.WindowSyncStatus))
                    .ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync("Stopped CDP window sync.").ConfigureAwait(false);
            }

            return 0;
        }

        return await FailAsync(stderr, $"Unknown sync subcommand '{sub}'.").ConfigureAwait(false);
    }

    /// <summary>
    /// 处理 <c>isles targets &lt;id-or-name&gt;</c> 列出运行中环境的页面目标。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleTargetsAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var target = GetFirstPositional(args);
        if (string.IsNullOrWhiteSpace(target))
        {
            return await FailAsync(stderr, "Usage: isles targets <id-or-name>").ConfigureAwait(false);
        }

        using var api = RequireDaemonClient(services);
        var profile = await ResolveProfileAsync(services, api, target, ct).ConfigureAwait(false);
        var resp = await api.ListTargetsAsync(profile.Id, ct).ConfigureAwait(false);

        if (jsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.TargetsListResponse))
                .ConfigureAwait(false);
        }
        else
        {
            foreach (var t in resp.Targets)
            {
                await stdout.WriteLineAsync($"{t.Id}  [{t.Type}]  {t.Title}  {t.Url}").ConfigureAwait(false);
            }
        }

        return 0;
    }

    /// <summary>
    /// 处理 <c>isles navigate &lt;id-or-name&gt; &lt;url&gt;</c> 命令。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleNavigateAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var positionals = GetPositionals(args);
        if (positionals.Count < 2)
        {
            return await FailAsync(stderr, "Usage: isles navigate <id-or-name> <url> [--target <id>]").ConfigureAwait(false);
        }

        var targetId = ParseOptionalStringFlag(args, "--target");
        using var api = RequireDaemonClient(services);
        var profile = await ResolveProfileAsync(services, api, positionals[0], ct).ConfigureAwait(false);
        var resp = await api.NavigateAsync(profile.Id, positionals[1], targetId, ct).ConfigureAwait(false);

        if (jsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.NavigateResponse))
                .ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync($"Navigated target {resp.TargetId} (frame {resp.FrameId})").ConfigureAwait(false);
        }

        return string.IsNullOrWhiteSpace(resp.ErrorText) ? 0 : 1;
    }

    /// <summary>
    /// 处理 <c>isles observe &lt;id-or-name&gt;</c> 结构化观测命令。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleObserveAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var target = GetFirstPositional(args);
        if (string.IsNullOrWhiteSpace(target))
        {
            return await FailAsync(stderr, "Usage: isles observe <id-or-name> [--target <id>] [--screenshot <pngPath>]")
                .ConfigureAwait(false);
        }

        var targetId = ParseOptionalStringFlag(args, "--target");
        var screenshotPath = ParseOptionalStringFlag(args, "--screenshot");
        using var api = RequireDaemonClient(services);
        var profile = await ResolveProfileAsync(services, api, target, ct).ConfigureAwait(false);
        var obs = await api.ObserveAsync(profile.Id, targetId, includeScreenshot: !string.IsNullOrWhiteSpace(screenshotPath), ct)
            .ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(screenshotPath) && !string.IsNullOrWhiteSpace(obs.ScreenshotBase64))
        {
            var fullOut = Path.GetFullPath(screenshotPath);
            var parent = Path.GetDirectoryName(fullOut);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }

            await File.WriteAllBytesAsync(fullOut, Convert.FromBase64String(obs.ScreenshotBase64), ct).ConfigureAwait(false);
            obs = obs with { ScreenshotBase64 = null };
        }

        if (jsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(obs, AutomationApiJsonContext.Default.PageObservation))
                .ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync($"Target  : {obs.TargetId}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"URL     : {obs.Url}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"Title   : {obs.Title} ({obs.ReadyState}, {obs.ViewportWidth}x{obs.ViewportHeight})").ConfigureAwait(false);
            await stdout.WriteLineAsync($"Elements: {obs.Elements.Count}").ConfigureAwait(false);
            foreach (var el in obs.Elements.Take(20))
            {
                await stdout.WriteLineAsync($"  [{el.Index}] <{el.Tag}> {(el.Visible ? "visible" : "hidden")} \"{el.Text}\"").ConfigureAwait(false);
            }
        }

        return 0;
    }

    /// <summary>
    /// 处理 <c>isles eval &lt;id-or-name&gt; &lt;expression&gt;</c> JS 求值命令。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleEvalAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var positionals = GetPositionals(args);
        if (positionals.Count < 2)
        {
            return await FailAsync(stderr, "Usage: isles eval <id-or-name> <js-expression> [--target <id>]").ConfigureAwait(false);
        }

        var targetId = ParseOptionalStringFlag(args, "--target");
        using var api = RequireDaemonClient(services);
        var profile = await ResolveProfileAsync(services, api, positionals[0], ct).ConfigureAwait(false);
        var resp = await api.EvaluateAsync(profile.Id, positionals[1], targetId, awaitPromise: true, ct).ConfigureAwait(false);

        if (jsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.EvalResponse))
                .ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync(resp.Value.GetRawText()).ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>
    /// 处理 <c>isles screenshot &lt;id-or-name&gt; --out &lt;file.png&gt;</c> 截图命令。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleScreenshotAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var target = GetFirstPositional(args);
        var outPath = ParseOptionalStringFlag(args, "--out");
        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(outPath))
        {
            return await FailAsync(stderr, "Usage: isles screenshot <id-or-name> --out <file.png> [--target <id>] [--full-page]")
                .ConfigureAwait(false);
        }

        var targetId = ParseOptionalStringFlag(args, "--target");
        var fullPage = HasFlag(args, "--full-page");
        using var api = RequireDaemonClient(services);
        var profile = await ResolveProfileAsync(services, api, target, ct).ConfigureAwait(false);
        var shot = await api.CaptureScreenshotAsync(profile.Id, targetId, fullPage, ct).ConfigureAwait(false);

        var fullOut = Path.GetFullPath(outPath);
        var parent = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var bytes = Convert.FromBase64String(shot.DataBase64);
        await File.WriteAllBytesAsync(fullOut, bytes, ct).ConfigureAwait(false);

        var saved = new CliOutputModels.ScreenshotFileResult(shot.TargetId, fullOut, bytes.Length);
        if (jsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(saved, CliJsonContext.Default.ScreenshotFileResult))
                .ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync($"Saved PNG screenshot ({saved.Bytes} bytes) to {saved.OutputPath}").ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>
    /// 处理 <c>isles cookies export | import</c> 命令。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleCookiesAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        if (args.Count < 2)
        {
            return await FailAsync(stderr, "Usage: isles cookies <export|import> <id-or-name> [--out <file>|--in <file>]")
                .ConfigureAwait(false);
        }

        var sub = args[0].ToLowerInvariant();
        var subArgs = args.Skip(1).ToList();
        var target = GetFirstPositional(subArgs);
        if (string.IsNullOrWhiteSpace(target))
        {
            return await FailAsync(stderr, "Usage: isles cookies <export|import> <id-or-name> [--out <file>|--in <file>]")
                .ConfigureAwait(false);
        }

        using var api = RequireDaemonClient(services);
        var profile = await ResolveProfileAsync(services, api, target, ct).ConfigureAwait(false);

        if (sub == "export")
        {
            var envelope = await api.ExportCookiesAsync(profile.Id, ct).ConfigureAwait(false);
            var outPath = ParseOptionalStringFlag(subArgs, "--out");
            var serialized = BrowserCookieParser.SerializeEnvelope(envelope);

            if (!string.IsNullOrWhiteSpace(outPath))
            {
                var fullOut = Path.GetFullPath(outPath);
                var parent = Path.GetDirectoryName(fullOut);
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                await WriteOwnerOnlyTextAsync(fullOut, serialized, ct).ConfigureAwait(false);
                var fileResult = new CliOutputModels.CookieExportFileResult(profile.Id, envelope.Cookies.Count, fullOut);
                if (jsonOutput)
                {
                    await stdout.WriteLineAsync(JsonSerializer.Serialize(fileResult, CliJsonContext.Default.CookieExportFileResult))
                        .ConfigureAwait(false);
                }
                else
                {
                    await stdout.WriteLineAsync($"Exported {fileResult.CookieCount} cookie(s) to {fileResult.OutputPath}")
                        .ConfigureAwait(false);
                }
            }
            else
            {
                await stdout.WriteLineAsync(serialized).ConfigureAwait(false);
            }

            return 0;
        }

        if (sub == "import")
        {
            var inPath = ParseOptionalStringFlag(subArgs, "--in");
            if (string.IsNullOrWhiteSpace(inPath) || !File.Exists(inPath))
            {
                return await FailAsync(stderr, "Usage: isles cookies import <id-or-name> --in <cookies.json|cookies.txt>")
                    .ConfigureAwait(false);
            }

            var raw = await File.ReadAllTextAsync(inPath, ct).ConfigureAwait(false);
            var resp = await api.ImportCookiesAsync(profile.Id, raw, ct).ConfigureAwait(false);

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.CookieImportResponse))
                    .ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync($"Imported {resp.ImportedCount} cookie(s) into '{profile.Name}' (skipped {resp.SkippedCount}).")
                    .ConfigureAwait(false);
            }

            return 0;
        }

        return await FailAsync(stderr, $"Unknown cookies subcommand '{sub}'.").ConfigureAwait(false);
    }

    /// <summary>
    /// 执行 <c>isles run &lt;script.mjs&gt; --profile &lt;id-or-name&gt;</c>：拉起（或复用）开启 CDP 的隔离环境并调用 Node.js 自动化运行器生成 <c>receipt.json</c>。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleRunScriptAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var scriptArg = GetFirstPositional(args);
        var profileArg = ParseOptionalStringFlag(args, "--profile");
        if (string.IsNullOrWhiteSpace(scriptArg) || string.IsNullOrWhiteSpace(profileArg))
        {
            return await FailAsync(stderr, "Usage: isles run <script.mjs> --profile <id-or-name> [--artifacts <dir>] [--url <url>] [--headless] [--keep-open] [--node <path>]")
                .ConfigureAwait(false);
        }

        var scriptPath = Path.GetFullPath(scriptArg);
        if (!File.Exists(scriptPath))
        {
            return await FailAsync(stderr, $"Automation script not found: '{scriptPath}'.").ConfigureAwait(false);
        }

        var runnerPath = LocateJsRunnerPath();
        if (runnerPath is null)
        {
            return await FailAsync(stderr, "Unable to locate 'automation/runner.mjs' next to the CLI binary or repository root.")
                .ConfigureAwait(false);
        }

        var paths = services.GetRequiredService<AppPaths>();
        var artifactsArg = ParseOptionalStringFlag(args, "--artifacts");
        var artifactsDir = !string.IsNullOrWhiteSpace(artifactsArg)
            ? Path.GetFullPath(artifactsArg)
            : Path.Combine(paths.DataDirectory, "artifacts", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24]);
        Directory.CreateDirectory(artifactsDir);

        var initialUrl = ParseOptionalStringFlag(args, "--url");
        var headless = HasFlag(args, "--headless");
        var keepOpen = HasFlag(args, "--keep-open");
        var nodeExecutable = ParseOptionalStringFlag(args, "--node") ?? "node";

        var liveDiscovery = AutomationTaskHostHandoff.TryConsume() ?? AutomationDiscoveryStore.TryReadLive(paths.AutomationDiscoveryPath);
        using var externalApi = liveDiscovery is not null ? new AutomationApiClient(liveDiscovery) : null;
        if (keepOpen && externalApi is null)
        {
            return await FailAsync(
                stderr,
                "Option '--keep-open' requires a running Isles automation daemon ('isles serve' or Desktop Local Automation API) so the browser session and local proxy relay can remain alive after the script exits.").ConfigureAwait(false);
        }

        var profile = await ResolveProfileAsync(services, externalApi, profileArg, ct).ConfigureAwait(false);

        ProfileSessionInfo session;
        string apiUrl;
        string apiToken;
        var launchedByThisRun = false;
        Guid? ownedSessionId = null;
        IAutomationApiHost? ephemeralHost = null;
        Process? runnerProc = null;
        Task<string>? runnerStdOutTask = null;
        Task<string>? runnerStdErrTask = null;
        var localLauncher = services.GetRequiredService<IProfileLauncher>();

        try
        {
            if (externalApi is not null && liveDiscovery is not null)
            {
                // 原子请求启动或复用，由服务端在环境锁内返回 ReusedExisting 与 SessionId，避免预检竞态与误杀替换会话。
                session = await externalApi.LaunchProfileAsync(
                    profile.Id,
                    new AutomationApiModels.LaunchProfileRequest
                    {
                        InitialUrl = initialUrl,
                        EnableCdp = true,
                        Headless = headless,
                    },
                    ct).ConfigureAwait(false);

                launchedByThisRun = !session.ReusedExisting;
                ownedSessionId = launchedByThisRun && session.SessionId != Guid.Empty
                    ? session.SessionId
                    : null;
                apiUrl = liveDiscovery.BaseUrl;
                apiToken = liveDiscovery.Token;
            }
            else
            {
                var settings = await services.GetRequiredService<ISettingsStore>().LoadAsync(ct).ConfigureAwait(false);
                var kernel = services.GetRequiredService<IKernelLocator>().Locate(settings.KernelPath);
                if (kernel is null)
                {
                    return await FailAsync(stderr, "No valid Chromium kernel detected.").ConfigureAwait(false);
                }

                ephemeralHost = services.GetRequiredService<IAutomationApiHost>();
                var ephemeralDiscovery = await ephemeralHost.StartAsync(0, mode: "run", writeDiscoveryFile: false, ct).ConfigureAwait(false);
                apiUrl = ephemeralDiscovery.BaseUrl;
                apiToken = ephemeralDiscovery.Token;

                var launchRes = await localLauncher.LaunchAsync(
                    profile,
                    kernel,
                    settings,
                    new ProfileLaunchOptions(initialUrl, EnableRemoteDebugging: true, Headless: headless),
                    ct).ConfigureAwait(false);
                if (!launchRes.Succeeded || launchRes.Session is null)
                {
                    return await FailAsync(stderr, launchRes.ErrorMessage ?? "Failed to launch profile.").ConfigureAwait(false);
                }

                session = launchRes.Session;
                launchedByThisRun = !session.ReusedExisting;
                ownedSessionId = session.SessionId != Guid.Empty ? session.SessionId : null;
            }

            if (string.IsNullOrWhiteSpace(session.CdpHttpUrl) || string.IsNullOrWhiteSpace(session.CdpWebSocketUrl))
            {
                return await FailAsync(stderr, "Launched profile did not report a valid local CDP endpoint.").ConfigureAwait(false);
            }

            var psi = new ProcessStartInfo
            {
                FileName = nodeExecutable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(runnerPath);
            psi.ArgumentList.Add(scriptPath);
            psi.Environment["ISLES_CDP_URL"] = session.CdpHttpUrl;
            psi.Environment["ISLES_CDP_WS"] = session.CdpWebSocketUrl;
            psi.Environment["ISLES_API_URL"] = apiUrl;
            psi.Environment["ISLES_API_TOKEN"] = apiToken;
            psi.Environment["ISLES_PROFILE_ID"] = profile.Id.ToString("D");
            psi.Environment["ISLES_PROFILE_NAME"] = profile.Name;
            psi.Environment["ISLES_ARTIFACTS_DIR"] = artifactsDir;

            ct.ThrowIfCancellationRequested();
            runnerProc = Process.Start(psi);
            if (runnerProc is null)
            {
                return await FailAsync(stderr, $"Failed to start Node.js runner '{nodeExecutable}'.").ConfigureAwait(false);
            }

            runnerStdOutTask = runnerProc.StandardOutput.ReadToEndAsync(ct);
            runnerStdErrTask = runnerProc.StandardError.ReadToEndAsync(ct);
            await runnerProc.WaitForExitAsync(ct).ConfigureAwait(false);

            var runnerOut = await runnerStdOutTask.ConfigureAwait(false);
            var runnerErr = await runnerStdErrTask.ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(runnerErr))
            {
                await stderr.WriteLineAsync(runnerErr.TrimEnd()).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(runnerOut))
            {
                await stdout.WriteLineAsync(runnerOut.TrimEnd()).ConfigureAwait(false);
            }
            else if (!jsonOutput)
            {
                await stdout.WriteLineAsync($"Artifacts directory: {artifactsDir}").ConfigureAwait(false);
            }

            return runnerProc.ExitCode;
        }
        finally
        {
            await TerminateRunnerProcessAsync(runnerProc, runnerStdOutTask, runnerStdErrTask).ConfigureAwait(false);

            if (ephemeralHost is not null)
            {
                await ephemeralHost.StopAsync(CancellationToken.None).ConfigureAwait(false);
                using var stopCts = new CancellationTokenSource(CliServices.BrowserStopTimeout);
                try
                {
                    await localLauncher.StopAllAsync(stopCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
            else if (launchedByThisRun && !keepOpen && externalApi is not null)
            {
                try
                {
                    await externalApi.StopProfileAsync(profile.Id, expectedSessionId: ownedSessionId, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
                {
                }
            }
        }
    }

    /// <summary>
    /// 处理 <c>isles batch run &lt;script.mjs&gt;</c> 并发批量执行同一自动化脚本并输出结构化 JSON / Markdown 汇总报告。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">子命令参数。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>全部成功返回 0，任一失败返回 1。</returns>
    private static async Task<int> HandleBatchAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        if (args.Count == 0 || !args[0].Equals("run", StringComparison.OrdinalIgnoreCase))
        {
            return await FailAsync(
                stderr,
                "Usage: isles batch run <script.mjs> (--profiles <a,b> | --group <g> | --all) [--concurrency 3] [--url <url>] [--headless] [--artifacts <dir>] [--report-out <json>] [--markdown-out <md>] [--node <path>]")
                .ConfigureAwait(false);
        }

        var subArgs = args.Skip(1).ToList();
        var scriptArg = GetFirstPositional(subArgs);
        if (string.IsNullOrWhiteSpace(scriptArg))
        {
            return await FailAsync(stderr, "Missing script path for 'isles batch run'.").ConfigureAwait(false);
        }

        var scriptPath = Path.GetFullPath(scriptArg);
        if (!File.Exists(scriptPath))
        {
            return await FailAsync(stderr, $"Automation script not found: '{scriptPath}'.").ConfigureAwait(false);
        }

        var runnerPath = LocateJsRunnerPath();
        if (runnerPath is null)
        {
            return await FailAsync(stderr, "Unable to locate 'automation/runner.mjs' next to the CLI binary or repository root.")
                .ConfigureAwait(false);
        }

        var profilesArg = ParseOptionalStringFlag(subArgs, "--profiles");
        var groupArg = ParseOptionalStringFlag(subArgs, "--group");
        var allFlag = HasFlag(subArgs, "--all");
        if (string.IsNullOrWhiteSpace(profilesArg) && string.IsNullOrWhiteSpace(groupArg) && !allFlag)
        {
            return await FailAsync(stderr, "Specify at least one target selector: --profiles <id1,id2>, --group <name>, or --all.")
                .ConfigureAwait(false);
        }

        var concurrency = Math.Clamp(ParseOptionalIntFlag(subArgs, "--concurrency") ?? 3, 1, 16);
        var initialUrl = ParseOptionalStringFlag(subArgs, "--url");
        var headless = HasFlag(subArgs, "--headless");
        var nodeExecutable = ParseOptionalStringFlag(subArgs, "--node") ?? "node";
        var reportOut = ParseOptionalStringFlag(subArgs, "--report-out");
        var markdownOut = ParseOptionalStringFlag(subArgs, "--markdown-out");

        var paths = services.GetRequiredService<AppPaths>();
        var artifactsArg = ParseOptionalStringFlag(subArgs, "--artifacts");
        var artifactsRoot = !string.IsNullOrWhiteSpace(artifactsArg)
            ? Path.GetFullPath(artifactsArg)
            : Path.Combine(paths.DataDirectory, "artifacts", $"batch-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..28]);
        Directory.CreateDirectory(artifactsRoot);

        var liveDiscovery = AutomationTaskHostHandoff.TryConsume() ?? AutomationDiscoveryStore.TryReadLive(paths.AutomationDiscoveryPath);
        using var externalApi = liveDiscovery is not null ? new AutomationApiClient(liveDiscovery) : null;

        IReadOnlyList<BrowserProfile> allProfiles = externalApi is not null
            ? (await externalApi.ListProfilesAsync(ct).ConfigureAwait(false)).Profiles.Select(p => p.Profile).ToList()
            : await services.GetRequiredService<IProfileRepository>().ListAsync(ct).ConfigureAwait(false);

        var selected = new List<BrowserProfile>();
        var seen = new HashSet<Guid>();
        if (allFlag)
        {
            foreach (var p in allProfiles)
            {
                if (seen.Add(p.Id))
                {
                    selected.Add(p);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(groupArg))
        {
            var groupTarget = groupArg.Trim();
            foreach (var p in allProfiles)
            {
                if (string.Equals(p.GroupName, groupTarget, StringComparison.OrdinalIgnoreCase) && seen.Add(p.Id))
                {
                    selected.Add(p);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(profilesArg))
        {
            foreach (var token in profilesArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var matched = MatchProfileIdentifier(allProfiles, token);
                if (seen.Add(matched.Id))
                {
                    selected.Add(matched);
                }
            }
        }

        if (selected.Count == 0)
        {
            return await FailAsync(stderr, "No profiles matched the batch selector.").ConfigureAwait(false);
        }

        string apiUrl;
        string apiToken;
        IAutomationApiHost? ephemeralHost = null;
        var localLauncher = services.GetRequiredService<IProfileLauncher>();
        AppSettings? localSettings = null;
        KernelInfo? localKernel = null;

        var totalSw = Stopwatch.StartNew();
        try
        {
            if (externalApi is not null && liveDiscovery is not null)
            {
                apiUrl = liveDiscovery.BaseUrl;
                apiToken = liveDiscovery.Token;
            }
            else
            {
                localSettings = await services.GetRequiredService<ISettingsStore>().LoadAsync(ct).ConfigureAwait(false);
                localKernel = services.GetRequiredService<IKernelLocator>().Locate(localSettings.KernelPath);
                if (localKernel is null)
                {
                    return await FailAsync(stderr, "No valid Chromium kernel detected.").ConfigureAwait(false);
                }

                ephemeralHost = services.GetRequiredService<IAutomationApiHost>();
                var ephemeralDiscovery = await ephemeralHost.StartAsync(0, mode: "batch", writeDiscoveryFile: false, ct).ConfigureAwait(false);
                apiUrl = ephemeralDiscovery.BaseUrl;
                apiToken = ephemeralDiscovery.Token;
            }

            using var gate = new SemaphoreSlim(concurrency, concurrency);
            var orderedResults = new CliOutputModels.BatchRunProfileResult[selected.Count];

            var tasks = selected.Select(async (profile, index) =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                var itemSw = Stopwatch.StartNew();
                var itemArtifacts = Path.Combine(artifactsRoot, profile.Id.ToString("D"));
                Directory.CreateDirectory(itemArtifacts);

                var launchedByThisItem = false;
                Guid? ownedSessionId = null;
                Process? runnerProc = null;
                Task<string>? outTask = null;
                Task<string>? errTask = null;

                try
                {
                    ProfileSessionInfo session;
                    if (externalApi is not null)
                    {
                        session = await externalApi.LaunchProfileAsync(
                            profile.Id,
                            new AutomationApiModels.LaunchProfileRequest
                            {
                                InitialUrl = initialUrl,
                                EnableCdp = true,
                                Headless = headless,
                            },
                            ct).ConfigureAwait(false);
                        launchedByThisItem = !session.ReusedExisting;
                        ownedSessionId = launchedByThisItem && session.SessionId != Guid.Empty ? session.SessionId : null;
                    }
                    else
                    {
                        var launchRes = await localLauncher.LaunchAsync(
                            profile,
                            localKernel!,
                            localSettings!,
                            new ProfileLaunchOptions(initialUrl, EnableRemoteDebugging: true, Headless: headless),
                            ct).ConfigureAwait(false);
                        if (!launchRes.Succeeded || launchRes.Session is null)
                        {
                            orderedResults[index] = new CliOutputModels.BatchRunProfileResult(
                                profile.Id,
                                profile.Name,
                                ExitCode: 1,
                                Succeeded: false,
                                DurationMs: itemSw.ElapsedMilliseconds,
                                ArtifactsDirectory: itemArtifacts,
                                Error: launchRes.ErrorMessage ?? "Failed to launch profile.");
                            return;
                        }

                        session = launchRes.Session;
                        launchedByThisItem = !session.ReusedExisting;
                        ownedSessionId = launchedByThisItem && session.SessionId != Guid.Empty ? session.SessionId : null;
                    }

                    if (string.IsNullOrWhiteSpace(session.CdpHttpUrl) || string.IsNullOrWhiteSpace(session.CdpWebSocketUrl))
                    {
                        orderedResults[index] = new CliOutputModels.BatchRunProfileResult(
                            profile.Id,
                            profile.Name,
                            ExitCode: 1,
                            Succeeded: false,
                            DurationMs: itemSw.ElapsedMilliseconds,
                            ArtifactsDirectory: itemArtifacts,
                            Error: "Launched profile did not report a valid local CDP endpoint.");
                        return;
                    }

                    var psi = new ProcessStartInfo
                    {
                        FileName = nodeExecutable,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                    };
                    psi.ArgumentList.Add(runnerPath);
                    psi.ArgumentList.Add(scriptPath);
                    psi.Environment["ISLES_CDP_URL"] = session.CdpHttpUrl;
                    psi.Environment["ISLES_CDP_WS"] = session.CdpWebSocketUrl;
                    psi.Environment["ISLES_API_URL"] = apiUrl;
                    psi.Environment["ISLES_API_TOKEN"] = apiToken;
                    psi.Environment["ISLES_PROFILE_ID"] = profile.Id.ToString("D");
                    psi.Environment["ISLES_PROFILE_NAME"] = profile.Name;
                    psi.Environment["ISLES_ARTIFACTS_DIR"] = itemArtifacts;

                    ct.ThrowIfCancellationRequested();
                    runnerProc = Process.Start(psi);
                    if (runnerProc is null)
                    {
                        orderedResults[index] = new CliOutputModels.BatchRunProfileResult(
                            profile.Id,
                            profile.Name,
                            ExitCode: 1,
                            Succeeded: false,
                            DurationMs: itemSw.ElapsedMilliseconds,
                            ArtifactsDirectory: itemArtifacts,
                            Error: $"Failed to start Node.js runner '{nodeExecutable}'.");
                        return;
                    }

                    outTask = runnerProc.StandardOutput.ReadToEndAsync(ct);
                    errTask = runnerProc.StandardError.ReadToEndAsync(ct);
                    await runnerProc.WaitForExitAsync(ct).ConfigureAwait(false);
                    var runnerOut = await outTask.ConfigureAwait(false);
                    var runnerErr = await errTask.ConfigureAwait(false);

                    if (!string.IsNullOrWhiteSpace(runnerOut))
                    {
                        await File.WriteAllTextAsync(Path.Combine(itemArtifacts, "stdout.log"), runnerOut, ct).ConfigureAwait(false);
                    }

                    if (!string.IsNullOrWhiteSpace(runnerErr))
                    {
                        await File.WriteAllTextAsync(Path.Combine(itemArtifacts, "stderr.log"), runnerErr, ct).ConfigureAwait(false);
                    }

                    orderedResults[index] = new CliOutputModels.BatchRunProfileResult(
                        profile.Id,
                        profile.Name,
                        ExitCode: runnerProc.ExitCode,
                        Succeeded: runnerProc.ExitCode == 0,
                        DurationMs: itemSw.ElapsedMilliseconds,
                        ArtifactsDirectory: itemArtifacts,
                        Error: runnerProc.ExitCode == 0
                            ? null
                            : ReadReceiptError(runnerOut) ?? FirstNonEmptyLine(runnerErr) ?? $"Script exited with code {runnerProc.ExitCode}.");
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                {
                    orderedResults[index] = new CliOutputModels.BatchRunProfileResult(
                        profile.Id,
                        profile.Name,
                        ExitCode: 1,
                        Succeeded: false,
                        DurationMs: itemSw.ElapsedMilliseconds,
                        ArtifactsDirectory: itemArtifacts,
                        Error: ex.Message);
                }
                finally
                {
                    try
                    {
                        await TerminateRunnerProcessAsync(runnerProc, outTask, errTask).ConfigureAwait(false);

                        if (launchedByThisItem && externalApi is not null)
                        {
                            await externalApi.StopProfileAsync(profile.Id, ownedSessionId, CancellationToken.None).ConfigureAwait(false);
                        }
                        else if (launchedByThisItem)
                        {
                            await localLauncher.StopWithOutcomeAsync(profile.Id, ownedSessionId, CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
                    {
                    }
                    finally
                    {
                        // 清理出任何问题都要让出名额，否则排队的环境会一直等下去。
                        gate.Release();
                    }
                }
            }).ToArray();

            await Task.WhenAll(tasks).ConfigureAwait(false);
            totalSw.Stop();

            string? fullReportPath = null;
            string? fullMarkdownPath = null;
            var succeededCount = orderedResults.Count(r => r.Succeeded);
            var failedCount = orderedResults.Length - succeededCount;

            if (!string.IsNullOrWhiteSpace(reportOut))
            {
                fullReportPath = Path.GetFullPath(reportOut);
            }

            if (!string.IsNullOrWhiteSpace(markdownOut))
            {
                fullMarkdownPath = Path.GetFullPath(markdownOut);
            }

            var summary = new CliOutputModels.BatchRunSummary(
                ScriptPath: scriptPath,
                TotalProfiles: orderedResults.Length,
                SucceededCount: succeededCount,
                FailedCount: failedCount,
                Concurrency: concurrency,
                DurationMs: totalSw.ElapsedMilliseconds,
                ReportPath: fullReportPath,
                MarkdownPath: fullMarkdownPath,
                Results: orderedResults);

            if (fullReportPath is not null)
            {
                var parent = Path.GetDirectoryName(fullReportPath);
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                var reportJson = JsonSerializer.Serialize(summary, CliJsonContext.Default.BatchRunSummary);
                await File.WriteAllTextAsync(fullReportPath, reportJson, ct).ConfigureAwait(false);
            }

            if (fullMarkdownPath is not null)
            {
                var parent = Path.GetDirectoryName(fullMarkdownPath);
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                await File.WriteAllTextAsync(fullMarkdownPath, BuildBatchMarkdownReport(summary), ct).ConfigureAwait(false);
            }

            if (jsonOutput)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(summary, CliJsonContext.Default.BatchRunSummary)).ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync($"Batch complete: {summary.SucceededCount}/{summary.TotalProfiles} succeeded in {summary.DurationMs}ms (concurrency={summary.Concurrency})")
                    .ConfigureAwait(false);
                foreach (var r in summary.Results)
                {
                    var state = r.Succeeded ? "OK" : $"FAIL({r.ExitCode})";
                    await stdout.WriteLineAsync($"  [{state}] {r.ProfileName} ({r.ProfileId:D}) {r.DurationMs}ms {(r.Error ?? string.Empty)}".TrimEnd())
                        .ConfigureAwait(false);
                }
            }

            return failedCount == 0 ? 0 : 1;
        }
        finally
        {
            if (ephemeralHost is not null)
            {
                await ephemeralHost.StopAsync(CancellationToken.None).ConfigureAwait(false);
                using var stopCts = new CancellationTokenSource(CliServices.BrowserStopTimeout);
                try
                {
                    await localLauncher.StopAllAsync(stopCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
    }

    /// <summary>
    /// 按服务端克隆接口的同一规则生成克隆草稿：噪声种子全部重摇，默认名称不超过长度上限。
    /// </summary>
    /// <param name="source">源环境。</param>
    /// <param name="newName">可选新名称。</param>
    /// <param name="includeProxy">是否保留代理绑定。</param>
    /// <returns>已校验的环境草稿。</returns>
    private static ProfileDraft BuildCloneDraft(BrowserProfile source, string? newName, bool includeProxy)
    {
        FingerprintOverrides? overrides = null;
        if (source.FingerprintOverrides is { IsEmpty: false } original)
        {
            Span<byte> bytes = stackalloc byte[12];
            RandomNumberGenerator.Fill(bytes);
            overrides = original with
            {
                CanvasSeed = BitConverter.ToInt32(bytes[..4]),
                ClientRectsSeed = BitConverter.ToInt32(bytes[4..8]),
                AudioSeed = BitConverter.ToInt32(bytes[8..12]),
            };
        }

        const string suffix = " (Copy)";
        var baseName = source.Name.Trim();
        var maxBaseLength = ProfileDraft.MaxNameLength - suffix.Length;
        var name = !string.IsNullOrWhiteSpace(newName)
            ? newName.Trim()
            : (baseName.Length > maxBaseLength ? baseName[..maxBaseLength] : baseName) + suffix;

        return new ProfileDraft(
            name,
            source.GroupName,
            includeProxy ? source.ProxyId : null,
            source.Notes,
            overrides,
            source.StartupUrls,
            source.Bookmarks,
            source.ExtensionPaths).NormalizeAndValidate();
    }

    /// <summary>
    /// 写入仅当前用户可读写的文本文件（Cookie 等同于登录凭据；Windows 由用户目录的访问控制保护）。
    /// </summary>
    /// <param name="path">目标路径。</param>
    /// <param name="content">文件内容。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>写入完成任务。</returns>
    private static async Task WriteOwnerOnlyTextAsync(string path, string content, CancellationToken ct)
    {
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = ownerOnly;
        }

        await using var stream = new FileStream(path, options);
        if (!OperatingSystem.IsWindows())
        {
            // 创建权限只对新文件生效，覆盖旧文件时要在写入内容前收紧。
            File.SetUnixFileMode(stream.SafeFileHandle, ownerOnly);
        }

        await stream.WriteAsync(Encoding.UTF8.GetBytes(content), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 从运行器最后一行输出的执行回执中读取脚本错误。
    /// </summary>
    /// <param name="runnerOut">运行器标准输出（脚本自己的输出在前，回执在最后一行）。</param>
    /// <returns>脚本错误；没有回执或回执未记录错误时返回 <see langword="null"/>。</returns>
    private static string? ReadReceiptError(string runnerOut)
    {
        var lastLine = runnerOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        if (lastLine is null || !lastLine.StartsWith('{'))
        {
            return null;
        }

        try
        {
            using var receipt = JsonDocument.Parse(lastLine);
            return receipt.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(error.GetString())
                    ? error.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 提取文本中首行非空错误摘要。
    /// </summary>
    /// <param name="text">原始文本。</param>
    /// <returns>首行非空内容或 <see langword="null"/>。</returns>
    private static string? FirstNonEmptyLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed;
            }
        }

        return null;
    }

    /// <summary>
    /// 生成批量自动化执行的 Markdown 表格汇总报告。
    /// </summary>
    /// <param name="summary">汇总数据。</param>
    /// <returns>Markdown 文本。</returns>
    private static string BuildBatchMarkdownReport(CliOutputModels.BatchRunSummary summary)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Isles Browser Batch Run Report");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Script**: `{summary.ScriptPath}`");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Result**: {summary.SucceededCount} / {summary.TotalProfiles} succeeded ({summary.FailedCount} failed)");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Concurrency**: {summary.Concurrency}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Duration**: {summary.DurationMs} ms");
        sb.AppendLine();
        sb.AppendLine("| Profile | Status | Exit Code | Duration (ms) | Error |");
        sb.AppendLine("| --- | --- | ---: | ---: | --- |");
        foreach (var r in summary.Results)
        {
            var name = r.ProfileName.Replace("|", "\\|", StringComparison.Ordinal);
            var err = (r.Error ?? string.Empty)
                .Replace("|", "\\|", StringComparison.Ordinal)
                .ReplaceLineEndings(" ");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| {name} (`{r.ProfileId:D}`) | {(r.Succeeded ? "OK" : "FAIL")} | {r.ExitCode} | {r.DurationMs} | {err} |");
        }

        return sb.ToString();
    }

    /// <summary>
    /// 定位 <c>automation/runner.mjs</c> 文件路径（优先程序目录，回退向上扫描仓库根目录）。
    /// </summary>
    /// <returns>绝对路径或 <see langword="null"/>。</returns>
    private static string? LocateJsRunnerPath()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "automation", "runner.mjs"),
            Path.Combine(Environment.CurrentDirectory, "automation", "runner.mjs"),
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 6 && dir is not null; depth++, dir = dir.Parent)
        {
            var probe = Path.Combine(dir.FullName, "automation", "runner.mjs");
            if (File.Exists(probe))
            {
                return probe;
            }
        }

        return null;
    }

    /// <summary>
    /// 尝试按本机发现文件创建指向运行中自动化守护进程的 API 客户端。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <returns>存活客户端或 <see langword="null"/>。</returns>
    private static AutomationApiClient? TryCreateDaemonClient(IServiceProvider services)
    {
        var paths = services.GetRequiredService<AppPaths>();
        var live = AutomationDiscoveryStore.TryReadLive(paths.AutomationDiscoveryPath);
        return live is not null ? new AutomationApiClient(live) : null;
    }

    /// <summary>
    /// 要求存在存活的本地自动化守护进程并返回客户端，否则抛出明确提示。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <returns>存活客户端。</returns>
    private static AutomationApiClient RequireDaemonClient(IServiceProvider services) =>
        TryCreateDaemonClient(services)
        ?? throw new InvalidOperationException("No running Isles automation daemon found. Start one with 'isles serve' or enable Local Automation API in Desktop Settings.");

    /// <summary>
    /// 解析环境标识或名称为对应的 <see cref="BrowserProfile"/> 对象。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="api">可选守护进程客户端。</param>
    /// <param name="identifier">环境标识、前缀或名称。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>命中的环境记录。</returns>
    private static async Task<BrowserProfile> ResolveProfileAsync(
        IServiceProvider services,
        AutomationApiClient? api,
        string identifier,
        CancellationToken ct)
    {
        IReadOnlyList<BrowserProfile> profiles = api is not null
            ? (await api.ListProfilesAsync(ct).ConfigureAwait(false)).Profiles.Select(p => p.Profile).ToList()
            : await services.GetRequiredService<IProfileRepository>().ListAsync(ct).ConfigureAwait(false);

        return MatchProfileIdentifier(profiles, identifier);
    }

    /// <summary>
    /// 以 JSON 或可读表格格式输出单条运行会话信息。
    /// </summary>
    /// <param name="stdout">输出流。</param>
    /// <param name="session">运行会话快照。</param>
    /// <param name="jsonOutput">是否输出 JSON。</param>
    /// <returns>写入完成任务。</returns>
    private static async Task WriteSessionInfoAsync(TextWriter stdout, ProfileSessionInfo session, bool jsonOutput)
    {
        if (jsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(session, AutomationApiJsonContext.Default.ProfileSessionInfo))
                .ConfigureAwait(false);
            return;
        }

        await stdout.WriteLineAsync($"Profile : {session.ProfileId:D} (PID {session.ProcessId}, {session.Timezone})").ConfigureAwait(false);
        if (session.CdpPort.HasValue)
        {
            await stdout.WriteLineAsync($"CDP HTTP: {session.CdpHttpUrl}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"CDP WS  : {session.CdpWebSocketUrl}").ConfigureAwait(false);
        }

        if (session.LocalRelayPort.HasValue)
        {
            await stdout.WriteLineAsync($"Relay   : socks5://127.0.0.1:{session.LocalRelayPort.Value}").ConfigureAwait(false);
        }

        if (session.StartupWarning is not null)
        {
            await stdout.WriteLineAsync($"Warning : {session.StartupWarning}").ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 从全局命令行参数中提取 <c>--data-dir</c> 与 <c>--json</c> 选项，返回剩余子命令参数。
    /// </summary>
    /// <param name="args">原始参数数组。</param>
    /// <returns>数据目录、JSON 开关与剩余参数列表。</returns>
    private static (string? DataDir, bool JsonOutput, List<string> Remaining) ExtractGlobalOptions(string[] args)
    {
        string? dataDir = null;
        var json = false;
        var remaining = new List<string>(args.Length);

        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (token.Equals("--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                // 漏写路径时若继续执行，会悄悄操作默认工作区。
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new ArgumentException("Option '--data-dir' requires a value.");
                }

                dataDir = args[++i];
                continue;
            }

            if (token.Equals("--json", StringComparison.OrdinalIgnoreCase))
            {
                json = true;
                continue;
            }

            remaining.Add(token);
        }

        return (dataDir, json, remaining);
    }

    /// <summary>
    /// 提取子命令参数中的所有非选项位置参数（跳过带值开关及其参数）。
    /// </summary>
    /// <param name="args">子命令参数列表。</param>
    /// <returns>位置参数列表。</returns>
    private static List<string> GetPositionals(List<string> args)
    {
        var result = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var token = args[i];
            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                if (CliCommandOptions.IsValueFlag(token) && i + 1 < args.Count)
                {
                    i++;
                }

                continue;
            }

            result.Add(token);
        }

        return result;
    }

    /// <summary>
    /// 提取首个非选项位置参数。
    /// </summary>
    /// <param name="args">子命令参数列表。</param>
    /// <returns>首个位置参数或 <see langword="null"/>。</returns>
    private static string? GetFirstPositional(List<string> args)
    {
        var positionals = GetPositionals(args);
        return positionals.Count > 0 ? positionals[0] : null;
    }

    /// <summary>
    /// 读取可重复出现的字符串选项值列表（如多次 <c>--extension &lt;dir&gt;</c>）。
    /// </summary>
    /// <param name="args">参数列表。</param>
    /// <param name="flagName">选项名。</param>
    /// <returns>非空值列表；未提供时返回 <see langword="null"/>。</returns>
    private static List<string>? ParseMultiStringFlag(List<string> args, string flagName)
    {
        List<string>? values = null;
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (args[i].Equals(flagName, StringComparison.OrdinalIgnoreCase))
            {
                values ??= [];
                values.Add(args[i + 1]);
                i++;
            }
        }

        return values;
    }

    /// <summary>
    /// 读取可选字符串选项值。
    /// </summary>
    /// <param name="args">参数列表。</param>
    /// <param name="flagName">选项名。</param>
    /// <returns>选项值或 <see langword="null"/>。</returns>
    private static string? ParseOptionalStringFlag(List<string> args, string flagName)
    {
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (args[i].Equals(flagName, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    /// <summary>
    /// 读取可选整型选项值。
    /// </summary>
    /// <param name="args">参数列表。</param>
    /// <param name="flagName">选项名。</param>
    /// <returns>整型值或 <see langword="null"/>。</returns>
    internal static int? ParseOptionalIntFlag(List<string> args, string flagName)
    {
        var raw = ParseOptionalStringFlag(args, flagName);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new ArgumentException($"Option '{flagName}' expects an integer value, got '{raw}'.");
        }

        return parsed;
    }

    /// <summary>
    /// 判断布尔标志是否存在。
    /// </summary>
    /// <param name="args">参数列表。</param>
    /// <param name="flagName">标志名。</param>
    /// <returns>存在返回 <see langword="true"/>。</returns>
    private static bool HasFlag(List<string> args, string flagName) =>
        args.Any(a => a.Equals(flagName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 判断参数是否为帮助请求标记。
    /// </summary>
    /// <param name="token">命令片段。</param>
    /// <returns>是帮助标记返回 <see langword="true"/>。</returns>
    private static bool IsHelpToken(string token) =>
        token.Equals("help", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("-h", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 在取消或异常退出路径中终止残留的 Node.js 自动化子进程树、限时等待退出并观察挂起的标准流读取任务，
    /// 避免携带 <c>ISLES_API_TOKEN</c> 与本地 CDP 端点环境变量的孤儿运行器继续存活。
    /// </summary>
    /// <param name="proc">已启动的 Node.js 运行器进程对象（可为空）。</param>
    /// <param name="outTask">标准输出异步读取任务（可为空）。</param>
    /// <param name="errTask">标准错误异步读取任务（可为空）。</param>
    /// <returns>清理完成任务。</returns>
    private static async Task TerminateRunnerProcessAsync(
        Process? proc,
        Task<string>? outTask,
        Task<string>? errTask)
    {
        if (proc is null)
        {
            return;
        }

        try
        {
            var hasExited = false;
            try
            {
                hasExited = proc.HasExited;
            }
            catch (InvalidOperationException)
            {
                hasExited = true;
            }

            if (!hasExited)
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                }

                try
                {
                    using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await proc.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
                {
                }
            }
        }
        finally
        {
            proc.Dispose();
        }

        foreach (var streamTask in new[] { outTask, errTask })
        {
            if (streamTask is null)
            {
                continue;
            }

            try
            {
                await streamTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>
    /// 向标准错误写出错误提示并返回非零退出码。
    /// </summary>
    /// <param name="stderr">标准错误流。</param>
    /// <param name="message">错误信息。</param>
    /// <returns>退出码 1。</returns>
    private static async Task<int> FailAsync(TextWriter stderr, string message)
    {
        await stderr.WriteLineAsync(message).ConfigureAwait(false);
        return 1;
    }

    /// <summary>
    /// 输出完整的 CLI 命令行帮助手册。
    /// </summary>
    /// <param name="stdout">标准输出流。</param>
    /// <returns>写入完成任务。</returns>
    private static Task WriteUsageAsync(TextWriter stdout) =>
        stdout.WriteLineAsync(
            """
            Isles Browser CLI (isles) — Local anti-detect browser automation, CDP, Cookie transfer & MCP server

            Global options:
              --data-dir <path>      Override local data directory (default %LOCALAPPDATA%\IslesBrowser)
              --json                 Emit machine-readable JSON output

            Commands:
              diagnose               Inspect kernel, SQLite workspace, and automation API daemon health
              serve [--port <p>]     Run headless local loopback Automation HTTP API daemon (127.0.0.1 + Bearer)
              mcp [--require-host] [--allow-admin-tools]
                                     Run native MCP Server over stdio (admin tools: evaluate, cookies, delete, extension/proxy changes)

              profiles list          List browser profiles and running CDP endpoints
              profiles create <name> [--group <g>] [--proxy <guid>] [--notes <n>] [--extension <dir>]...
              profiles clone <id|name> [--name <newName>] [--no-proxy]
              profiles delete <id|name>

              proxies list           List configured upstream proxies (redacted)
              proxies import --in <file>
              proxies check [<id|all>] [--lookup-url <url>] [--concurrency <n>]

              templates list         List reusable profile & fingerprint templates
              templates create <name> [--desc <d>] [--group <g>] [--from-profile <id|name>] [--extension <dir>]...
              templates delete <id|name>

              launch <id|name> [--url <http(s)://...>] [--cdp|--no-cdp] [--cdp-port <p>] [--headless] [--extension <dir>]... [--wait]
              stop <id|name> | --all
              sessions [arrange [--mode grid|horizontal|vertical|cascade] [--cols <n>]]
              sync status | start <master> <follower1> [...] [--jitter-min <ms>] [--jitter-max <ms>] | stop

              targets <id|name>
              navigate <id|name> <url> [--target <id>]
              observe <id|name> [--target <id>] [--screenshot <png>]
              eval <id|name> <js> [--target <id>]
              screenshot <id|name> --out <png> [--target <id>] [--full-page]

              cookies export <id|name> [--out <cookies.json>]
              cookies import <id|name> --in <cookies.json|cookies.txt>

              run <script.mjs> --profile <id|name> [--artifacts <dir>] [--url <url>] [--headless] [--keep-open]
              batch run <script.mjs> (--profiles <a,b> | --group <g> | --all) [--concurrency 3] [--headless] [--report-out <json>] [--markdown-out <md>]

              agent providers list|delete <id>|test <id>
              agent providers add --name <n> --base-url <url> --model <m> [--api-key-stdin | --api-key-env <VAR>] [--llm-proxy <url>] [--max-steps <n>]
              agent skills list|add|delete
              agent runs
              agent audit [--limit <n>]
              agent run --profile <id|name> --provider <id|name> [--model <m>] --goal <text> [--allow-domain <d>... | --allow-any-public]
                        [--max-steps <n>] [--auto-launch] [--headless] [--sidepanel] [--standalone]
              agent batch --profiles <a,b> --provider <id|name> [--model <m>] --goal <text> [--allow-domain <d>... | --allow-any-public]
                        [--concurrency 2] [--max-steps <n>] [--auto-launch] [--headless] [--export-format json|csv|md]
            """);
}
