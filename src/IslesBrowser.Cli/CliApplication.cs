using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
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

        var (dataDir, jsonOutput, commandArgs) = ExtractGlobalOptions(args);
        if (commandArgs.Count == 0 ||
            IsHelpToken(commandArgs[0]))
        {
            await WriteUsageAsync(stdout).ConfigureAwait(false);
            return 0;
        }

        using var services = (serviceFactory ?? CliServices.Build)(dataDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(cancellationToken).ConfigureAwait(false);

        var command = commandArgs[0].ToLowerInvariant();
        var rest = commandArgs.Skip(1).ToList();

        try
        {
            return command switch
            {
                "diagnose" => await HandleDiagnoseAsync(services, jsonOutput, stdout, cancellationToken).ConfigureAwait(false),
                "serve" => await HandleServeAsync(services, rest, jsonOutput, stdout, cancellationToken).ConfigureAwait(false),
                "mcp" => await HandleMcpAsync(services, stdin, stdout, cancellationToken).ConfigureAwait(false),
                "profiles" => await HandleProfilesAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "proxies" => await HandleProxiesAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "launch" => await HandleLaunchAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "stop" => await HandleStopAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "sessions" => await HandleSessionsAsync(services, jsonOutput, stdout, cancellationToken).ConfigureAwait(false),
                "targets" => await HandleTargetsAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "navigate" => await HandleNavigateAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "observe" => await HandleObserveAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "eval" => await HandleEvalAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "screenshot" => await HandleScreenshotAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "cookies" => await HandleCookiesAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                "run" => await HandleRunScriptAsync(services, rest, jsonOutput, stdout, stderr, cancellationToken).ConfigureAwait(false),
                _ => await FailAsync(stderr, $"Unknown command '{command}'. Run 'isles --help' for usage.").ConfigureAwait(false),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 0;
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
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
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
            using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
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
    /// 执行 <c>isles mcp</c> 启动标准输入输出 MCP 服务器。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="stdin">输入流。</param>
    /// <param name="stdout">输出流。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleMcpAsync(
        IServiceProvider services,
        TextReader stdin,
        TextWriter stdout,
        CancellationToken ct)
    {
        var server = new McpServer(services, stdin, stdout);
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
            return await FailAsync(stderr, "Usage: isles profiles <list|create|delete>").ConfigureAwait(false);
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
                    },
                    ct).ConfigureAwait(false);
            }
            else
            {
                created = await services.GetRequiredService<IProfileRepository>()
                    .CreateAsync(new ProfileDraft(name, group, proxyId, notes), ct)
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
            else
            {
                await stdout.WriteLineAsync($"Deleted profile '{profile.Name}' ({profile.Id:D})").ConfigureAwait(false);
            }

            return deleted.Deleted ? 0 : 1;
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
            return await FailAsync(stderr, "Usage: isles proxies <list|import>").ConfigureAwait(false);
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

        return await FailAsync(stderr, $"Unknown proxies subcommand '{sub}'.").ConfigureAwait(false);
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
            new ProfileLaunchOptions(url, enableCdp, cdpPort, headless),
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
            using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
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
    /// 处理 <c>isles sessions</c> 查询所有运行中会话。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleSessionsAsync(
        IServiceProvider services,
        bool jsonOutput,
        TextWriter stdout,
        CancellationToken ct)
    {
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

                await File.WriteAllTextAsync(fullOut, serialized, ct).ConfigureAwait(false);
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

        var liveDiscovery = AutomationDiscoveryStore.TryReadLive(paths.AutomationDiscoveryPath);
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

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return await FailAsync(stderr, $"Failed to start Node.js runner '{nodeExecutable}'.").ConfigureAwait(false);
            }

            var stdOutTask = proc.StandardOutput.ReadToEndAsync(ct);
            var stdErrTask = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);

            var runnerOut = await stdOutTask.ConfigureAwait(false);
            var runnerErr = await stdErrTask.ConfigureAwait(false);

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

            return proc.ExitCode;
        }
        finally
        {
            if (ephemeralHost is not null)
            {
                await ephemeralHost.StopAsync(CancellationToken.None).ConfigureAwait(false);
                using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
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
                if (i + 1 < args.Length)
                {
                    dataDir = args[++i];
                }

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
                if (IsValueFlag(token) && i + 1 < args.Count)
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
    /// 判断指定开关名是否属于带后续值的 CLI 选项。
    /// </summary>
    /// <param name="flag">开关名称。</param>
    /// <returns>带值开关返回 <see langword="true"/>。</returns>
    private static bool IsValueFlag(string flag) =>
        flag.Equals("--port", StringComparison.OrdinalIgnoreCase) ||
        flag.Equals("--group", StringComparison.OrdinalIgnoreCase) ||
        flag.Equals("--proxy", StringComparison.OrdinalIgnoreCase) ||
        flag.Equals("--notes", StringComparison.OrdinalIgnoreCase) ||
        flag.Equals("--in", StringComparison.OrdinalIgnoreCase) ||
        flag.Equals("--out", StringComparison.OrdinalIgnoreCase) ||
        flag.Equals("--url", StringComparison.OrdinalIgnoreCase) ||
        flag.Equals("--cdp-port", StringComparison.OrdinalIgnoreCase) ||
        flag.Equals("--target", StringComparison.OrdinalIgnoreCase) ||
        flag.Equals("--screenshot", StringComparison.OrdinalIgnoreCase) ||
        flag.Equals("--profile", StringComparison.OrdinalIgnoreCase) ||
        flag.Equals("--artifacts", StringComparison.OrdinalIgnoreCase) ||
        flag.Equals("--node", StringComparison.OrdinalIgnoreCase);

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
    private static int? ParseOptionalIntFlag(List<string> args, string flagName)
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
              mcp                    Run native MCP Server over stdio (JSON-RPC 2.0)

              profiles list          List browser profiles and running CDP endpoints
              profiles create <name> [--group <g>] [--proxy <guid>] [--notes <n>]
              profiles delete <id|name>

              proxies list           List configured upstream proxies (redacted)
              proxies import --in <file>

              launch <id|name> [--url <http(s)://...>] [--cdp|--no-cdp] [--cdp-port <p>] [--headless] [--wait]
              stop <id|name> | --all
              sessions               List running sessions and CDP endpoints

              targets <id|name>
              navigate <id|name> <url> [--target <id>]
              observe <id|name> [--target <id>] [--screenshot <png>]
              eval <id|name> <js> [--target <id>]
              screenshot <id|name> --out <png> [--target <id>] [--full-page]

              cookies export <id|name> [--out <cookies.json>]
              cookies import <id|name> --in <cookies.json|cookies.txt>

              run <script.mjs> --profile <id|name> [--artifacts <dir>] [--url <url>] [--headless] [--keep-open]
            """);
}
