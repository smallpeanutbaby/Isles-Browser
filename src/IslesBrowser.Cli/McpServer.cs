using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace IslesBrowser.Cli;

/// <summary>
/// 原生零外部依赖、NativeAOT 兼容的 Model Context Protocol（MCP）标准输入输出服务器（JSON-RPC 2.0，协议版本 <c>2024-11-05</c>）。
/// 支持优先复用存活的本机自动化 API 守护进程，或在独立无守护模式下自行托管进程内受管会话并在会话结束时全量优雅回收。
/// </summary>
public sealed class McpServer
{
    private const string ProtocolVersion = "2024-11-05";
    private const string ServerName = "isles-browser";

    private readonly IServiceProvider _services;
    private readonly TextReader _input;
    private readonly TextWriter _output;

    /// <summary>
    /// 初始化 MCP 标准输入输出服务器。
    /// </summary>
    /// <param name="services">
    /// 已初始化完成的无头服务容器。
    /// </param>
    /// <param name="input">
    /// JSON-RPC 请求输入流（通常为 <see cref="Console.In"/>）。
    /// </param>
    /// <param name="output">
    /// JSON-RPC 响应输出流（通常为 <see cref="Console.Out"/>）。
    /// </param>
    public McpServer(IServiceProvider services, TextReader input, TextWriter output)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _output = output ?? throw new ArgumentNullException(nameof(output));
    }

    /// <summary>
    /// 持续读取按行分隔的 JSON-RPC 2.0 消息并输出对应 MCP 响应，直至输入流结束或收到取消信号。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 服务器循环结束并完成会话清理后的异步任务。
    /// </returns>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await _input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                await HandleLineAsync(line, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            var launcher = _services.GetRequiredService<IProfileLauncher>();
            using var shutdownCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await launcher.StopAllAsync(shutdownCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    /// <summary>
    /// 解析并分发单条 JSON-RPC 2.0 消息。
    /// </summary>
    /// <param name="line">单行 JSON 文本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>处理完成任务。</returns>
    private async Task HandleLineAsync(string line, CancellationToken cancellationToken)
    {
        var sanitized = line.TrimStart('\uFEFF');
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(sanitized);
        }
        catch (JsonException)
        {
            await WriteErrorResponseAsync(null, -32700, "Parse error: invalid JSON.", cancellationToken).ConfigureAwait(false);
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                await WriteErrorResponseAsync(null, -32600, "Invalid Request.", cancellationToken).ConfigureAwait(false);
                return;
            }

            var hasId = root.TryGetProperty("id", out var idEl) && idEl.ValueKind != JsonValueKind.Undefined;
            var id = hasId ? idEl.Clone() : (JsonElement?)null;

            if (!root.TryGetProperty("method", out var methodEl) || methodEl.ValueKind != JsonValueKind.String)
            {
                if (hasId)
                {
                    await WriteErrorResponseAsync(id, -32600, "Missing method field.", cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            var method = methodEl.GetString()!;
            var hasParams = root.TryGetProperty("params", out var paramsEl) && paramsEl.ValueKind == JsonValueKind.Object;

            // 通知类消息（无 id）直接静默接收。
            if (!hasId)
            {
                return;
            }

            try
            {
                switch (method)
                {
                    case "initialize":
                        await WriteInitializeResultAsync(id!.Value, cancellationToken).ConfigureAwait(false);
                        return;

                    case "ping":
                        await WriteResultAsync(id!.Value, static writer =>
                        {
                            writer.WriteStartObject();
                            writer.WriteEndObject();
                        }, cancellationToken).ConfigureAwait(false);
                        return;

                    case "tools/list":
                        await WriteToolsListResultAsync(id!.Value, cancellationToken).ConfigureAwait(false);
                        return;

                    case "tools/call":
                        if (!hasParams)
                        {
                            await WriteErrorResponseAsync(id, -32602, "Missing params object for tools/call.", cancellationToken)
                                .ConfigureAwait(false);
                            return;
                        }

                        await HandleToolCallAsync(id!.Value, paramsEl, cancellationToken).ConfigureAwait(false);
                        return;

                    default:
                        await WriteErrorResponseAsync(id, -32601, $"Method not found: '{method}'.", cancellationToken)
                            .ConfigureAwait(false);
                        return;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                await WriteErrorResponseAsync(id, -32603, ex.Message, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 执行 <c>tools/call</c> 工具调度并返回标准 MCP 文本结果块。
    /// </summary>
    /// <param name="id">JSON-RPC 请求 ID。</param>
    /// <param name="paramsEl">调用参数对象。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleToolCallAsync(JsonElement id, JsonElement paramsEl, CancellationToken ct)
    {
        if (!paramsEl.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String)
        {
            await WriteErrorResponseAsync(id, -32602, "Missing tool name.", ct).ConfigureAwait(false);
            return;
        }

        var toolName = nameEl.GetString()!;
        var args = paramsEl.TryGetProperty("arguments", out var argsEl) && argsEl.ValueKind == JsonValueKind.Object
            ? argsEl
            : (JsonElement?)null;

        try
        {
            var payload = await ExecuteToolAsync(toolName, args, ct).ConfigureAwait(false);
            await WriteToolResultAsync(id, payload, isError: false, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await WriteToolResultAsync(id, ex.Message, isError: true, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 根据工具名称执行对应的 Isles Browser 控制或 CDP 页面操作。
    /// </summary>
    /// <param name="toolName">MCP 工具名称。</param>
    /// <param name="args">可选工具参数 JSON 对象。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>返回给 MCP 调用方的 JSON 文本内容。</returns>
    private async Task<string> ExecuteToolAsync(string toolName, JsonElement? args, CancellationToken ct)
    {
        var paths = _services.GetRequiredService<AppPaths>();
        var liveDiscovery = AutomationDiscoveryStore.TryReadLive(paths.AutomationDiscoveryPath);
        using var apiClient = liveDiscovery is not null ? new AutomationApiClient(liveDiscovery) : null;

        switch (toolName)
        {
            case "isles_diagnose":
                return await ExecuteDiagnoseToolAsync(paths, liveDiscovery, apiClient, ct).ConfigureAwait(false);

            case "isles_list_profiles":
                if (apiClient is not null)
                {
                    var resp = await apiClient.ListProfilesAsync(ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.ProfilesListResponse);
                }

                var profiles = await _services.GetRequiredService<IProfileRepository>().ListAsync(ct).ConfigureAwait(false);
                var running = _services.GetRequiredService<IProfileLauncher>().GetRunningSessions();
                var listResp = new AutomationApiModels.ProfilesListResponse(
                    profiles.Select(p => new AutomationApiModels.ProfileItemResponse(p, running.TryGetValue(p.Id, out var s), s)).ToList());
                return JsonSerializer.Serialize(listResp, AutomationApiJsonContext.Default.ProfilesListResponse);

            case "isles_create_profile":
                {
                    var name = GetRequiredStringArg(args, "name");
                    var group = GetOptionalStringArg(args, "groupName");
                    var notes = GetOptionalStringArg(args, "notes");
                    var rawProxyId = GetOptionalStringArg(args, "proxyId");
                    Guid? proxyId = null;
                    if (rawProxyId is not null)
                    {
                        if (!Guid.TryParse(rawProxyId, out var pid))
                        {
                            throw new ArgumentException($"Invalid proxyId GUID: '{rawProxyId}'.");
                        }

                        proxyId = pid;
                    }

                    if (apiClient is not null)
                    {
                        var created = await apiClient.CreateProfileAsync(
                            new AutomationApiModels.CreateProfileRequest
                            {
                                Name = name,
                                GroupName = group,
                                ProxyId = proxyId,
                                Notes = notes,
                            },
                            ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(created, AutomationApiJsonContext.Default.BrowserProfile);
                    }

                    var localCreated = await _services.GetRequiredService<IProfileRepository>()
                        .CreateAsync(new ProfileDraft(name, group, proxyId, notes), ct)
                        .ConfigureAwait(false);
                    return JsonSerializer.Serialize(localCreated, AutomationApiJsonContext.Default.BrowserProfile);
                }

            case "isles_update_profile":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    var existing = apiClient is not null
                        ? (await apiClient.ListProfilesAsync(ct).ConfigureAwait(false)).Profiles
                            .Select(p => p.Profile)
                            .FirstOrDefault(p => p.Id == profileId)
                        : await _services.GetRequiredService<IProfileRepository>().GetByIdAsync(profileId, ct).ConfigureAwait(false);
                    if (existing is null)
                    {
                        throw new InvalidOperationException("Profile not found.");
                    }

                    var newName = HasProperty(args, "name") ? GetRequiredStringArg(args, "name") : existing.Name;
                    var newGroup = HasProperty(args, "groupName") ? GetOptionalStringArg(args, "groupName") : existing.GroupName;
                    var newNotes = HasProperty(args, "notes") ? GetOptionalStringArg(args, "notes") : existing.Notes;

                    var newProxyId = existing.ProxyId;
                    if (HasProperty(args, "proxyId"))
                    {
                        var rawProxy = GetOptionalStringArg(args, "proxyId");
                        if (string.IsNullOrWhiteSpace(rawProxy))
                        {
                            newProxyId = null;
                        }
                        else if (Guid.TryParse(rawProxy.Trim(), out var parsedProxy))
                        {
                            newProxyId = parsedProxy;
                        }
                        else
                        {
                            throw new ArgumentException($"Invalid proxyId GUID: '{rawProxy}'.");
                        }
                    }

                    var newOverrides = existing.FingerprintOverrides;
                    if (args.HasValue && args.Value.TryGetProperty("fingerprintOverrides", out var fpEl))
                    {
                        if (fpEl.ValueKind == JsonValueKind.Null)
                        {
                            newOverrides = null;
                        }
                        else if (fpEl.ValueKind == JsonValueKind.String)
                        {
                            var rawFp = fpEl.GetString();
                            newOverrides = string.IsNullOrWhiteSpace(rawFp) ? null : FingerprintOverrides.Deserialize(rawFp);
                        }
                        else if (fpEl.ValueKind == JsonValueKind.Object)
                        {
                            newOverrides = FingerprintOverrides.Deserialize(fpEl.GetRawText());
                        }
                        else
                        {
                            throw new ArgumentException("Argument 'fingerprintOverrides' must be a JSON object, JSON string, or null.");
                        }
                    }

                    var newStartupUrls = existing.StartupUrls;
                    if (args.HasValue && args.Value.TryGetProperty("startupUrls", out var suEl))
                    {
                        if (suEl.ValueKind == JsonValueKind.Null)
                        {
                            newStartupUrls = null;
                        }
                        else if (suEl.ValueKind == JsonValueKind.String)
                        {
                            newStartupUrls = ProfileStartupValidator.ParseStartupUrlsText(suEl.GetString());
                        }
                        else if (suEl.ValueKind == JsonValueKind.Array)
                        {
                            var list = new List<string>();
                            foreach (var item in suEl.EnumerateArray())
                            {
                                if (item.ValueKind != JsonValueKind.String)
                                {
                                    throw new ArgumentException("Each entry in 'startupUrls' must be a string.");
                                }

                                list.Add(item.GetString()!);
                            }

                            newStartupUrls = ProfileStartupValidator.NormalizeStartupUrls(list);
                        }
                        else
                        {
                            throw new ArgumentException("Argument 'startupUrls' must be a string array, newline string, or null.");
                        }
                    }

                    var newExtensionPaths = existing.ExtensionPaths;
                    if (args.HasValue && args.Value.TryGetProperty("extensionPaths", out var extEl))
                    {
                        if (extEl.ValueKind == JsonValueKind.Null)
                        {
                            newExtensionPaths = null;
                        }
                        else if (extEl.ValueKind == JsonValueKind.String)
                        {
                            newExtensionPaths = ProfileExtensionValidator.ParseExtensionPathsText(extEl.GetString());
                        }
                        else if (extEl.ValueKind == JsonValueKind.Array)
                        {
                            var list = new List<string>();
                            foreach (var item in extEl.EnumerateArray())
                            {
                                if (item.ValueKind != JsonValueKind.String)
                                {
                                    throw new ArgumentException("Each entry in 'extensionPaths' must be a string.");
                                }

                                list.Add(item.GetString()!);
                            }

                            newExtensionPaths = ProfileExtensionValidator.NormalizeExtensionPaths(list);
                        }
                        else
                        {
                            throw new ArgumentException("Argument 'extensionPaths' must be a string array, newline string, or null.");
                        }
                    }

                    if (apiClient is not null)
                    {
                        var updated = await apiClient.UpdateProfileAsync(
                            profileId,
                            new AutomationApiModels.CreateProfileRequest
                            {
                                Name = newName,
                                GroupName = newGroup,
                                ProxyId = newProxyId,
                                Notes = newNotes,
                                FingerprintOverrides = newOverrides,
                                StartupUrls = newStartupUrls,
                                Bookmarks = existing.Bookmarks,
                                ExtensionPaths = newExtensionPaths,
                                ExpectedUpdatedAt = existing.UpdatedAt,
                            },
                            ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(updated, AutomationApiJsonContext.Default.BrowserProfile);
                    }

                    using var updateGuard = await _services.GetRequiredService<ProfileOperationGate>()
                        .AcquireAsync(profileId, ct)
                        .ConfigureAwait(false);
                    var localUpdated = await _services.GetRequiredService<IProfileRepository>()
                        .UpdateAsync(
                            profileId,
                            new ProfileDraft(newName, newGroup, newProxyId, newNotes, newOverrides, newStartupUrls, existing.Bookmarks, newExtensionPaths),
                            existing.UpdatedAt,
                            ct)
                        .ConfigureAwait(false);
                    return JsonSerializer.Serialize(localUpdated, AutomationApiJsonContext.Default.BrowserProfile);
                }

            case "isles_delete_profile":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    if (apiClient is not null)
                    {
                        var deleted = await apiClient.DeleteProfileAsync(profileId, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(deleted, AutomationApiJsonContext.Default.DeleteProfileResponse);
                    }

                    using var opGuard = _services.GetRequiredService<ProfileOperationGate>().TryAcquire(profileId)
                        ?? throw new InvalidOperationException("Profile operation is currently in progress. Stop or wait before deleting.");

                    var launcher = _services.GetRequiredService<IProfileLauncher>();
                    if (launcher.IsRunning(profileId) || launcher.IsLaunching(profileId))
                    {
                        throw new InvalidOperationException("Profile is currently running or launching. Stop it before deleting.");
                    }

                    using var lease = _services.GetRequiredService<IProfileLeaseManager>().TryAcquire(profileId)
                        ?? throw new InvalidOperationException("Profile is currently active or locked by another Isles Browser process. Stop it before deleting.");

                    var removed = await _services.GetRequiredService<IProfileRepository>().DeleteAsync(profileId, ct).ConfigureAwait(false);
                    if (!removed)
                    {
                        throw new InvalidOperationException("Profile not found.");
                    }

                    string? diskErr = null;
                    try
                    {
                        _services.GetRequiredService<IProfileDataStore>().DeleteProfileData(profileId);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        diskErr = ex.Message;
                    }

                    return JsonSerializer.Serialize(
                        new AutomationApiModels.DeleteProfileResponse(true, diskErr),
                        AutomationApiJsonContext.Default.DeleteProfileResponse);
                }

            case "isles_launch_profile":
                {
                    var profileArg = GetRequiredStringArg(args, "profile");
                    var initialUrl = GetOptionalStringArg(args, "initialUrl");
                    var headless = GetOptionalBoolArg(args, "headless", defaultValue: false);
                    var cdpPort = GetOptionalIntArg(args, "cdpPort");
                    if (cdpPort is < 0 or > 65535)
                    {
                        throw new ArgumentException($"Argument 'cdpPort' must be between 0 and 65535 (got {cdpPort}).");
                    }

                    var profileId = await ResolveProfileIdAsync(profileArg, apiClient, ct).ConfigureAwait(false);

                    if (apiClient is not null)
                    {
                        var session = await apiClient.LaunchProfileAsync(
                            profileId,
                            new AutomationApiModels.LaunchProfileRequest
                            {
                                InitialUrl = initialUrl,
                                EnableCdp = true,
                                CdpPort = cdpPort,
                                Headless = headless,
                            },
                            ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(session, AutomationApiJsonContext.Default.ProfileSessionInfo);
                    }

                    using var opGuard = await _services.GetRequiredService<ProfileOperationGate>()
                        .AcquireAsync(profileId, ct)
                        .ConfigureAwait(false);
                    var profile = await _services.GetRequiredService<IProfileRepository>().GetByIdAsync(profileId, ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("Profile not found.");
                    var settings = await _services.GetRequiredService<ISettingsStore>().LoadAsync(ct).ConfigureAwait(false);
                    var kernel = _services.GetRequiredService<IKernelLocator>().Locate(settings.KernelPath)
                        ?? throw new InvalidOperationException("No valid Chromium kernel detected.");

                    var result = await _services.GetRequiredService<IProfileLauncher>().LaunchAsync(
                        profile,
                        kernel,
                        settings,
                        new ProfileLaunchOptions(initialUrl, EnableRemoteDebugging: true, RemoteDebuggingPort: cdpPort, Headless: headless),
                        ct).ConfigureAwait(false);
                    if (!result.Succeeded || result.Session is null)
                    {
                        throw new InvalidOperationException(result.ErrorMessage ?? "Failed to launch profile.");
                    }

                    return JsonSerializer.Serialize(result.Session, AutomationApiJsonContext.Default.ProfileSessionInfo);
                }

            case "isles_stop_profile":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    if (apiClient is not null)
                    {
                        var resp = await apiClient.StopProfileAsync(profileId, ct).ConfigureAwait(false);
                        if (string.Equals(resp.Status, "failed", StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException(resp.Error ?? "Failed to terminate running browser profile.");
                        }

                        return JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.StopSessionResponse);
                    }

                    var outcome = await _services.GetRequiredService<IProfileLauncher>().StopWithOutcomeAsync(profileId, cancellationToken: ct).ConfigureAwait(false);
                    if (outcome == ProfileStopOutcome.Failed)
                    {
                        throw new InvalidOperationException("Failed to terminate running browser profile.");
                    }

                    var status = outcome == ProfileStopOutcome.Stopped ? "stopped" : "not_running";
                    return JsonSerializer.Serialize(
                        new AutomationApiModels.StopSessionResponse(outcome == ProfileStopOutcome.Stopped, status),
                        AutomationApiJsonContext.Default.StopSessionResponse);
                }

            case "isles_list_sessions":
                {
                    if (apiClient is not null)
                    {
                        var resp = await apiClient.ListSessionsAsync(ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.SessionsListResponse);
                    }

                    var sessions = _services.GetRequiredService<IProfileLauncher>().GetRunningSessions().Values.ToList();
                    return JsonSerializer.Serialize(
                        new AutomationApiModels.SessionsListResponse(sessions),
                        AutomationApiJsonContext.Default.SessionsListResponse);
                }

            case "isles_list_targets":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    if (apiClient is not null)
                    {
                        var resp = await apiClient.ListTargetsAsync(profileId, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.TargetsListResponse);
                    }

                    var session = RequireLocalCdpSession(profileId);
                    var targets = await CdpClient.ListTargetsAsync(session.CdpPort!.Value, ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(
                        new AutomationApiModels.TargetsListResponse(targets),
                        AutomationApiJsonContext.Default.TargetsListResponse);
                }

            case "isles_navigate":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    var url = GetRequiredStringArg(args, "url");
                    var targetId = GetOptionalStringArg(args, "targetId");

                    if (apiClient is not null)
                    {
                        var resp = await apiClient.NavigateAsync(profileId, url, targetId, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.NavigateResponse);
                    }

                    var session = RequireLocalCdpSession(profileId);
                    var (tid, fid, err) = await CdpClient.NavigateAsync(session.CdpPort!.Value, url, targetId, ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(
                        new AutomationApiModels.NavigateResponse(tid, fid, err),
                        AutomationApiJsonContext.Default.NavigateResponse);
                }

            case "isles_observe":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    var targetId = GetOptionalStringArg(args, "targetId");
                    var includeShot = GetOptionalBoolArg(args, "includeScreenshot", defaultValue: false);

                    if (apiClient is not null)
                    {
                        var obs = await apiClient.ObserveAsync(profileId, targetId, includeShot, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(obs, AutomationApiJsonContext.Default.PageObservation);
                    }

                    var session = RequireLocalCdpSession(profileId);
                    var localObs = await CdpClient.ObservePageAsync(session.CdpPort!.Value, targetId, includeShot, ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(localObs, AutomationApiJsonContext.Default.PageObservation);
                }

            case "isles_evaluate":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    var expr = GetRequiredStringArg(args, "expression");
                    var targetId = GetOptionalStringArg(args, "targetId");
                    var awaitPromise = GetOptionalBoolArg(args, "awaitPromise", defaultValue: true);

                    if (apiClient is not null)
                    {
                        var eval = await apiClient.EvaluateAsync(profileId, expr, targetId, awaitPromise, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(eval, AutomationApiJsonContext.Default.EvalResponse);
                    }

                    var session = RequireLocalCdpSession(profileId);
                    var (tid, val) = await CdpClient.EvaluateAsync(session.CdpPort!.Value, expr, targetId, awaitPromise, ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(
                        new AutomationApiModels.EvalResponse(tid, val),
                        AutomationApiJsonContext.Default.EvalResponse);
                }

            case "isles_screenshot":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    var targetId = GetOptionalStringArg(args, "targetId");
                    var fullPage = GetOptionalBoolArg(args, "fullPage", defaultValue: false);
                    var outputPath = GetOptionalStringArg(args, "outputPath");

                    AutomationApiModels.ScreenshotResponse shot;
                    if (apiClient is not null)
                    {
                        shot = await apiClient.CaptureScreenshotAsync(profileId, targetId, fullPage, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        var session = RequireLocalCdpSession(profileId);
                        var (tid, pngBase64) = await CdpClient.CaptureScreenshotAsync(session.CdpPort!.Value, targetId, fullPage, ct).ConfigureAwait(false);
                        shot = new AutomationApiModels.ScreenshotResponse(tid, "png", pngBase64);
                    }

                    if (!string.IsNullOrWhiteSpace(outputPath))
                    {
                        var fullOut = Path.GetFullPath(outputPath.Trim());
                        var parent = Path.GetDirectoryName(fullOut);
                        if (!string.IsNullOrWhiteSpace(parent))
                        {
                            Directory.CreateDirectory(parent);
                        }

                        var bytes = Convert.FromBase64String(shot.DataBase64);
                        await File.WriteAllBytesAsync(fullOut, bytes, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(
                            new CliOutputModels.ScreenshotFileResult(shot.TargetId, fullOut, bytes.Length),
                            CliJsonContext.Default.ScreenshotFileResult);
                    }

                    return JsonSerializer.Serialize(shot, AutomationApiJsonContext.Default.ScreenshotResponse);
                }

            case "isles_export_cookies":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    CookieExportEnvelope envelope;
                    if (apiClient is not null)
                    {
                        envelope = await apiClient.ExportCookiesAsync(profileId, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        var session = RequireLocalCdpSession(profileId);
                        var cookies = await CdpClient.ExportCookiesAsync(session.CdpWebSocketUrl!, ct).ConfigureAwait(false);
                        envelope = new CookieExportEnvelope
                        {
                            ProfileId = profileId,
                            ExportedAtUtc = DateTimeOffset.UtcNow,
                            Cookies = cookies,
                        };
                    }

                    return BrowserCookieParser.SerializeEnvelope(envelope);
                }

            case "isles_import_cookies":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    var payload = GetRequiredStringArg(args, "cookies");

                    if (apiClient is not null)
                    {
                        var resp = await apiClient.ImportCookiesAsync(profileId, payload, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.CookieImportResponse);
                    }

                    var session = RequireLocalCdpSession(profileId);
                    var parsed = BrowserCookieParser.Parse(payload);
                    if (parsed.Cookies.Count == 0 && parsed.Errors.Count > 0)
                    {
                        throw new ArgumentException(parsed.Errors[0].Message);
                    }

                    var imported = await CdpClient.ImportCookiesAsync(session.CdpWebSocketUrl!, parsed.Cookies, ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(
                        new AutomationApiModels.CookieImportResponse(imported, parsed.Errors.Count, parsed.Errors),
                        AutomationApiJsonContext.Default.CookieImportResponse);
                }

            case "isles_click":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    var selector = GetRequiredStringArg(args, "selector");
                    var targetId = GetOptionalStringArg(args, "targetId");

                    if (apiClient is not null)
                    {
                        var resp = await apiClient.ClickAsync(profileId, selector, targetId, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.ClickResponse);
                    }

                    var session = RequireLocalCdpSession(profileId);
                    var (tid, x, y) = await CdpClient.ClickAsync(session.CdpPort!.Value, selector, targetId, ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(
                        new AutomationApiModels.ClickResponse(tid, x, y),
                        AutomationApiJsonContext.Default.ClickResponse);
                }

            case "isles_type":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    var selector = GetOptionalStringArg(args, "selector");
                    var text = GetRequiredStringArg(args, "text");
                    var clearFirst = GetOptionalBoolArg(args, "clearFirst", defaultValue: false);
                    var pressEnter = GetOptionalBoolArg(args, "pressEnter", defaultValue: false);
                    var targetId = GetOptionalStringArg(args, "targetId");

                    if (apiClient is not null)
                    {
                        var resp = await apiClient.TypeAsync(profileId, selector, text, clearFirst, pressEnter, targetId, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.ActionTargetResponse);
                    }

                    var session = RequireLocalCdpSession(profileId);
                    var tid = await CdpClient.TypeAsync(session.CdpPort!.Value, selector, text, clearFirst, pressEnter, targetId, ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(
                        new AutomationApiModels.ActionTargetResponse(true, tid),
                        AutomationApiJsonContext.Default.ActionTargetResponse);
                }

            case "isles_wait_for":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    var selector = GetRequiredStringArg(args, "selector");
                    var timeoutMs = GetOptionalIntArg(args, "timeoutMs") ?? 10000;
                    var visible = GetOptionalBoolArg(args, "visible", defaultValue: true);
                    var targetId = GetOptionalStringArg(args, "targetId");

                    if (apiClient is not null)
                    {
                        var resp = await apiClient.WaitForSelectorAsync(profileId, selector, timeoutMs, visible, targetId, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.WaitForSelectorResponse);
                    }

                    var session = RequireLocalCdpSession(profileId);
                    var (found, tid, elapsed) = await CdpClient.WaitForSelectorAsync(
                        session.CdpPort!.Value,
                        selector,
                        timeoutMs,
                        visible,
                        targetId,
                        ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(
                        new AutomationApiModels.WaitForSelectorResponse(found, tid, elapsed),
                        AutomationApiJsonContext.Default.WaitForSelectorResponse);
                }

            case "isles_scroll":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    var deltaX = GetOptionalDoubleArg(args, "deltaX") ?? 0;
                    var deltaY = GetOptionalDoubleArg(args, "deltaY") ?? 480;
                    var selector = GetOptionalStringArg(args, "selector");
                    var targetId = GetOptionalStringArg(args, "targetId");

                    if (apiClient is not null)
                    {
                        var resp = await apiClient.ScrollAsync(profileId, deltaX, deltaY, selector, targetId, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.ActionTargetResponse);
                    }

                    var session = RequireLocalCdpSession(profileId);
                    var tid = await CdpClient.ScrollAsync(session.CdpPort!.Value, deltaX, deltaY, selector, targetId, ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(
                        new AutomationApiModels.ActionTargetResponse(true, tid),
                        AutomationApiJsonContext.Default.ActionTargetResponse);
                }

            case "isles_arrange_windows":
                {
                    var modeText = GetOptionalStringArg(args, "mode") ?? "grid";
                    var columns = GetOptionalIntArg(args, "columns");
                    if (apiClient is not null)
                    {
                        var resp = await apiClient.ArrangeWindowsAsync(modeText, columns, null, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.WindowArrangeResult);
                    }

                    if (!Enum.TryParse<WindowLayoutMode>(modeText, ignoreCase: true, out var mode))
                    {
                        throw new ArgumentException($"Unsupported window layout mode '{modeText}'.");
                    }

                    var arrangeResult = _services.GetRequiredService<IWindowLayoutService>().ArrangeRunningWindows(mode, columns);
                    return JsonSerializer.Serialize(arrangeResult, AutomationApiJsonContext.Default.WindowArrangeResult);
                }

            default:
                throw new InvalidOperationException($"Unknown tool: '{toolName}'.");
        }
    }

    /// <summary>
    /// 执行 <c>isles_diagnose</c> 工具并返回当前内核、数据库与守护进程健康状态。
    /// </summary>
    /// <param name="paths">应用存储路径。</param>
    /// <param name="liveDiscovery">可选存活守护进程发现信息。</param>
    /// <param name="apiClient">可选守护进程客户端。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>诊断结果 JSON 文本。</returns>
    private async Task<string> ExecuteDiagnoseToolAsync(
        AppPaths paths,
        AutomationDiscoveryInfo? liveDiscovery,
        AutomationApiClient? apiClient,
        CancellationToken ct)
    {
        var settings = await _services.GetRequiredService<ISettingsStore>().LoadAsync(ct).ConfigureAwait(false);
        var kernel = _services.GetRequiredService<IKernelLocator>().Locate(settings.KernelPath);
        var profiles = await _services.GetRequiredService<IProfileRepository>().ListAsync(ct).ConfigureAwait(false);
        var proxies = await _services.GetRequiredService<IProxyRepository>().ListAsync(ct).ConfigureAwait(false);

        var activeSessions = _services.GetRequiredService<IProfileLauncher>().GetRunningSessions().Count;
        var daemonRunning = false;
        if (apiClient is not null)
        {
            try
            {
                var health = await apiClient.GetHealthAsync(ct).ConfigureAwait(false);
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
            DaemonBaseUrl: daemonRunning ? liveDiscovery?.BaseUrl : null,
            DaemonProcessId: daemonRunning ? liveDiscovery?.ProcessId : null,
            ProfileCount: profiles.Count,
            ProxyCount: proxies.Count,
            ActiveSessions: activeSessions);

        return JsonSerializer.Serialize(result, CliJsonContext.Default.DiagnoseResult);
    }

    /// <summary>
    /// 将用户传入的环境 ID、短前缀或名称解析为唯一环境 <see cref="Guid"/>。
    /// </summary>
    /// <param name="identifier">环境标识或名称。</param>
    /// <param name="apiClient">可选守护进程客户端。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>解析后的唯一环境标识。</returns>
    private async Task<Guid> ResolveProfileIdAsync(string identifier, AutomationApiClient? apiClient, CancellationToken ct)
    {
        if (Guid.TryParse(identifier.Trim(), out var exact))
        {
            return exact;
        }

        IReadOnlyList<BrowserProfile> profiles = apiClient is not null
            ? (await apiClient.ListProfilesAsync(ct).ConfigureAwait(false)).Profiles.Select(p => p.Profile).ToList()
            : await _services.GetRequiredService<IProfileRepository>().ListAsync(ct).ConfigureAwait(false);

        return CliApplication.MatchProfileIdentifier(profiles, identifier).Id;
    }

    /// <summary>
    /// 获取进程内运行中且开启 CDP 的会话快照，不满足时抛出可读异常。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <returns>带有效 CDP 端点的会话信息。</returns>
    private ProfileSessionInfo RequireLocalCdpSession(Guid profileId)
    {
        var running = _services.GetRequiredService<IProfileLauncher>().GetRunningSessions();
        if (!running.TryGetValue(profileId, out var session))
        {
            throw new InvalidOperationException($"Profile '{profileId:D}' is not running.");
        }

        if (!session.CdpPort.HasValue || string.IsNullOrWhiteSpace(session.CdpWebSocketUrl))
        {
            throw new InvalidOperationException($"Profile '{profileId:D}' is running without local CDP enabled.");
        }

        return session;
    }

    /// <summary>
    /// 写出 MCP <c>initialize</c> 握手响应。
    /// </summary>
    /// <param name="id">请求 ID。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private Task WriteInitializeResultAsync(JsonElement id, CancellationToken ct) =>
        WriteResultAsync(id, static writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("protocolVersion", ProtocolVersion);
            writer.WritePropertyName("capabilities");
            writer.WriteStartObject();
            writer.WritePropertyName("tools");
            writer.WriteStartObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WritePropertyName("serverInfo");
            writer.WriteStartObject();
            writer.WriteString("name", ServerName);
            writer.WriteString("version", ProductVersion.Current);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, ct);

    /// <summary>
    /// 写出 MCP <c>tools/list</c> 完整工具清单与 JSON Schema 定义。
    /// </summary>
    /// <param name="id">请求 ID。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private Task WriteToolsListResultAsync(JsonElement id, CancellationToken ct) =>
        WriteResultAsync(id, static writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("tools");
            writer.WriteStartArray();

            WriteToolDef(writer, "isles_diagnose", "Inspect local Isles Browser kernel, SQLite workspace, and automation daemon health.", []);
            WriteToolDef(writer, "isles_list_profiles", "List all isolated browser profiles along with their running session and CDP status.", []);
            WriteToolDef(writer, "isles_create_profile", "Create a new isolated browser profile.", [
                ("name", "string", "Profile display name.", true),
                ("groupName", "string", "Optional group name.", false),
                ("proxyId", "string", "Optional proxy GUID to bind.", false),
                ("notes", "string", "Optional notes.", false),
            ]);
            WriteToolDef(writer, "isles_update_profile", "Update an existing browser profile's metadata, proxy binding, startup URLs, or fine-grained fingerprint overrides (omitted fields remain unchanged).", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                ("name", "string", "Optional new profile name.", false),
                ("groupName", "string|null", "Optional new group name (empty string or null clears group).", false),
                ("proxyId", "string|null", "Optional proxy GUID (empty string or null clears proxy back to direct).", false),
                ("notes", "string|null", "Optional updated notes (empty string or null clears notes).", false),
                ("startupUrls", "string|string[]|null", "Optional startup http(s):// URLs (newline-separated string, string array, or null to clear).", false),
                ("extensionPaths", "string|string[]|null", "Optional unpacked local browser extension directory paths (newline-separated string, string array, or null to clear).", false),
                ("fingerprintOverrides", "object|string|null", "Optional FingerprintOverrides JSON object, JSON string, or null to clear overrides.", false),
            ]);
            WriteToolDef(writer, "isles_delete_profile", "Delete a stopped browser profile and clean up its isolated local user-data directory.", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
            ]);
            WriteToolDef(writer, "isles_launch_profile", "Launch an isolated anti-detect browser profile with loopback CDP enabled.", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                ("initialUrl", "string", "Optional initial HTTP/HTTPS URL.", false),
                ("cdpPort", "integer", "Optional explicit loopback CDP port (0 = auto).", false),
                ("headless", "boolean", "Launch in --headless=new mode.", false),
            ]);
            WriteToolDef(writer, "isles_stop_profile", "Gracefully stop a running browser profile and release its local proxy relay.", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
            ]);
            WriteToolDef(writer, "isles_list_sessions", "List all currently running browser profile sessions and their loopback CDP endpoints.", []);
            WriteToolDef(writer, "isles_list_targets", "List open CDP pages/tabs for a running browser profile.", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
            ]);
            WriteToolDef(writer, "isles_navigate", "Navigate an open tab in a running profile to an HTTP/HTTPS or about:blank URL.", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                ("url", "string", "Target URL (http://, https://, or about:blank).", true),
                ("targetId", "string", "Optional CDP target ID.", false),
            ]);
            WriteToolDef(writer, "isles_observe", "Capture a structured page observation (URL, title, visible interactive DOM elements, and optional screenshot) via CDP.", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                ("targetId", "string", "Optional CDP target ID.", false),
                ("includeScreenshot", "boolean", "Include Base64 PNG screenshot in observation.", false),
            ]);
            WriteToolDef(writer, "isles_evaluate", "Evaluate a JavaScript expression inside a running profile tab via CDP.", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                ("expression", "string", "JavaScript expression to evaluate.", true),
                ("targetId", "string", "Optional CDP target ID.", false),
                ("awaitPromise", "boolean", "Whether to await returned Promise (default true).", false),
            ]);
            WriteToolDef(writer, "isles_screenshot", "Capture a PNG screenshot of a running profile tab (returns Base64 or saves to outputPath).", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                ("targetId", "string", "Optional CDP target ID.", false),
                ("fullPage", "boolean", "Capture beyond the viewport.", false),
                ("outputPath", "string", "Optional file path to save the PNG image.", false),
            ]);
            WriteToolDef(writer, "isles_export_cookies", "Export all cookies from a running CDP-enabled profile as standardized JSON.", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
            ]);
            WriteToolDef(writer, "isles_import_cookies", "Import cookies (JSON array, Playwright storageState JSON, or Netscape cookies.txt) into a running profile via CDP.", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                ("cookies", "string", "Raw JSON array/object or Netscape cookies.txt payload.", true),
            ]);
            WriteToolDef(writer, "isles_click", "Click a visible DOM element matching a CSS selector inside a running profile tab via CDP mouse events.", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                ("selector", "string", "CSS selector of the element to click.", true),
                ("targetId", "string", "Optional CDP target ID.", false),
            ]);
            WriteToolDef(writer, "isles_type", "Focus an optional CSS selector and type text into a running profile tab via CDP Input.insertText.", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                ("text", "string", "Text to type.", true),
                ("selector", "string", "Optional CSS selector to focus before typing.", false),
                ("clearFirst", "boolean", "Clear existing input value before typing (default false).", false),
                ("pressEnter", "boolean", "Press Enter key after typing (default false).", false),
                ("targetId", "string", "Optional CDP target ID.", false),
            ]);
            WriteToolDef(writer, "isles_wait_for", "Poll a running profile tab until a CSS selector matches an element (optionally visible) or times out.", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                ("selector", "string", "CSS selector to wait for.", true),
                ("timeoutMs", "integer", "Timeout in milliseconds (100..60000, default 10000).", false),
                ("visible", "boolean", "Require non-zero bounding box and visibility (default true).", false),
                ("targetId", "string", "Optional CDP target ID.", false),
            ]);
            WriteToolDef(writer, "isles_scroll", "Dispatch a mouse wheel scroll event inside a running profile tab via CDP.", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                ("deltaX", "number", "Horizontal scroll delta in pixels (default 0).", false),
                ("deltaY", "number", "Vertical scroll delta in pixels (default 480).", false),
                ("selector", "string", "Optional CSS selector at which to anchor the scroll event.", false),
                ("targetId", "string", "Optional CDP target ID.", false),
            ]);
            WriteToolDef(writer, "isles_arrange_windows", "Tile or cascade all running managed browser windows across the primary desktop work area.", [
                ("mode", "string", "Layout mode: grid, horizontal, vertical, or cascade (default grid).", false),
                ("columns", "integer", "Optional column count for grid mode (1..8).", false),
            ]);

            writer.WriteEndArray();
            writer.WriteEndObject();
        }, ct);

    /// <summary>
    /// 写入单个 MCP 工具的 JSON Schema 描述块。
    /// </summary>
    /// <param name="writer">JSON 写入器。</param>
    /// <param name="name">工具名。</param>
    /// <param name="description">工具描述。</param>
    /// <param name="properties">参数 schema 元组列表。</param>
    private static void WriteToolDef(
        Utf8JsonWriter writer,
        string name,
        string description,
        (string Name, string Type, string Description, bool Required)[] properties)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("description", description);
        writer.WritePropertyName("inputSchema");
        writer.WriteStartObject();
        writer.WriteString("type", "object");
        writer.WritePropertyName("properties");
        writer.WriteStartObject();
        foreach (var (propName, propType, propDesc, _) in properties)
        {
            writer.WritePropertyName(propName);
            writer.WriteStartObject();
            WritePropertyTypeSchema(writer, propType);
            writer.WriteString("description", propDesc);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();

        var requiredProps = properties.Where(p => p.Required).ToList();
        if (requiredProps.Count > 0)
        {
            writer.WritePropertyName("required");
            writer.WriteStartArray();
            foreach (var req in requiredProps)
            {
                writer.WriteStringValue(req.Name);
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    /// <summary>
    /// 写入参数属性类型约束：单一类型输出标准 <c>type</c>，含 <c>|</c> 的联合类型输出 JSON Schema <c>oneOf</c>（支持 <c>string[]</c>、<c>object</c>、<c>null</c>）。
    /// </summary>
    /// <param name="writer">JSON 写入器。</param>
    /// <param name="propType">类型表达式（如 <c>string</c>、<c>string|string[]|null</c>、<c>object|string|null</c>）。</param>
    private static void WritePropertyTypeSchema(Utf8JsonWriter writer, string propType)
    {
        if (!propType.Contains('|', StringComparison.Ordinal))
        {
            writer.WriteString("type", propType);
            return;
        }

        writer.WritePropertyName("oneOf");
        writer.WriteStartArray();
        foreach (var variant in propType.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            writer.WriteStartObject();
            if (variant.EndsWith("[]", StringComparison.Ordinal))
            {
                writer.WriteString("type", "array");
                writer.WritePropertyName("items");
                writer.WriteStartObject();
                writer.WriteString("type", variant[..^2]);
                writer.WriteEndObject();
            }
            else
            {
                writer.WriteString("type", variant);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    /// <summary>
    /// 写出 <c>tools/call</c> 标准内容块响应。
    /// </summary>
    /// <param name="id">请求 ID。</param>
    /// <param name="text">结果正文。</param>
    /// <param name="isError">是否为错误结果。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private Task WriteToolResultAsync(JsonElement id, string text, bool isError, CancellationToken ct) =>
        WriteResultAsync(id, writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("content");
            writer.WriteStartArray();
            writer.WriteStartObject();
            writer.WriteString("type", "text");
            writer.WriteString("text", text);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteBoolean("isError", isError);
            writer.WriteEndObject();
        }, ct);

    /// <summary>
    /// 写出单行 JSON-RPC 2.0 成功响应帧。
    /// </summary>
    /// <param name="id">请求 ID。</param>
    /// <param name="writeResult">写入 <c>result</c> 字段的回调。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task WriteResultAsync(JsonElement id, Action<Utf8JsonWriter> writeResult, CancellationToken ct)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WritePropertyName("id");
            id.WriteTo(writer);
            writer.WritePropertyName("result");
            writeResult(writer);
            writer.WriteEndObject();
            writer.Flush();
        }

        var line = Encoding.UTF8.GetString(buffer.WrittenSpan);
        await _output.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
        await _output.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 写出单行 JSON-RPC 2.0 错误响应帧。
    /// </summary>
    /// <param name="id">可选请求 ID。</param>
    /// <param name="code">JSON-RPC 错误码。</param>
    /// <param name="message">可读错误消息。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task WriteErrorResponseAsync(JsonElement? id, int code, string message, CancellationToken ct)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WritePropertyName("id");
            if (id.HasValue)
            {
                id.Value.WriteTo(writer);
            }
            else
            {
                writer.WriteNullValue();
            }

            writer.WritePropertyName("error");
            writer.WriteStartObject();
            writer.WriteNumber("code", code);
            writer.WriteString("message", message);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.Flush();
        }

        var line = Encoding.UTF8.GetString(buffer.WrittenSpan);
        await _output.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
        await _output.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 读取必填字符串工具参数。
    /// </summary>
    /// <param name="args">参数 JSON 对象。</param>
    /// <param name="name">参数名。</param>
    /// <returns>非空参数字符串。</returns>
    private static string GetRequiredStringArg(JsonElement? args, string name)
    {
        var value = GetOptionalStringArg(args, name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"Required argument '{name}' is missing or empty.");
        }

        return value;
    }

    /// <summary>
    /// 读取可选字符串工具参数。
    /// </summary>
    /// <param name="args">参数 JSON 对象。</param>
    /// <param name="name">参数名。</param>
    /// <returns>字符串值或 <see langword="null"/>。</returns>
    private static string? GetOptionalStringArg(JsonElement? args, string name)
    {
        if (!args.HasValue || !args.Value.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (el.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException($"Argument '{name}' must be a string.");
        }

        return el.GetString();
    }

    /// <summary>
    /// 读取可选布尔工具参数。
    /// </summary>
    /// <param name="args">参数 JSON 对象。</param>
    /// <param name="name">参数名。</param>
    /// <param name="defaultValue">缺失时的默认值。</param>
    /// <returns>布尔值。</returns>
    private static bool GetOptionalBoolArg(JsonElement? args, string name, bool defaultValue)
    {
        if (!args.HasValue || !args.Value.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return defaultValue;
        }

        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new ArgumentException($"Argument '{name}' must be a boolean."),
        };
    }

    /// <summary>
    /// 读取可选整型工具参数。
    /// </summary>
    /// <param name="args">参数 JSON 对象。</param>
    /// <param name="name">参数名。</param>
    /// <returns>整型值或 <see langword="null"/>。</returns>
    private static int? GetOptionalIntArg(JsonElement? args, string name)
    {
        if (!args.HasValue || !args.Value.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val))
        {
            return val;
        }

        if (el.ValueKind == JsonValueKind.String &&
            int.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        throw new ArgumentException($"Argument '{name}' must be an integer.");
    }

    /// <summary>
    /// 读取可选浮点工具参数。
    /// </summary>
    /// <param name="args">参数 JSON 对象。</param>
    /// <param name="name">参数名。</param>
    /// <returns>浮点值或 <see langword="null"/>。</returns>
    private static double? GetOptionalDoubleArg(JsonElement? args, string name)
    {
        if (!args.HasValue || !args.Value.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var val))
        {
            return val;
        }

        if (el.ValueKind == JsonValueKind.String &&
            double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        throw new ArgumentException($"Argument '{name}' must be a number.");
    }

    /// <summary>
    /// 判断工具参数对象中是否显式包含指定属性。
    /// </summary>
    /// <param name="args">参数 JSON 对象。</param>
    /// <param name="name">属性名。</param>
    /// <returns>包含返回 <see langword="true"/>。</returns>
    private static bool HasProperty(JsonElement? args, string name) =>
        args.HasValue && args.Value.TryGetProperty(name, out _);
}
