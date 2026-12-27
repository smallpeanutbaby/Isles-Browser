using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using IslesBrowser.Core;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace IslesBrowser.Cli;

/// <summary>
/// 原生零外部依赖、NativeAOT 兼容的 Model Context Protocol（MCP）标准输入输出服务器（JSON-RPC 2.0，协议版本 <c>2024-11-05</c>）。
/// 支持优先复用存活的本机自动化 API 守护进程，在发现失联或被其他宿主锁定时 fail-closed，
/// 仅在独占抢占 <c>workspace-host.lock</c> 后允许独立托管并在会话结束时全量优雅回收。
/// </summary>
public sealed class McpServer : IDisposable
{
    private const string ProtocolVersion = "2024-11-05";
    private const string ServerName = "isles-browser";

    private static readonly string[] UpdatableProfileFields =
        ["name", "groupName", "proxyId", "notes", "startupUrls", "extensionPaths", "fingerprintOverrides"];

    private readonly IServiceProvider _services;
    private readonly TextReader _input;
    private readonly TextWriter _output;
    private readonly McpServerOptions _options;
    private readonly IAgentAuditSink _auditSink;
    private readonly string _connectionNonce;
    private readonly SemaphoreSlim _outputLock = new(1, 1);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _requestCancellations = new(StringComparer.Ordinal);
    private WorkspaceHostLockHandle? _standaloneHostLock;
    private HmacAgentCapabilityAuthority? _standaloneAuthority;
    private BrowserToolRuntime? _standaloneRuntime;
    private bool _negotiatedAgentSafeMode;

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
    /// <param name="options">
    /// 可选安全模式、单宿主锁策略与能力令牌校验选项。
    /// </param>
    public McpServer(
        IServiceProvider services,
        TextReader input,
        TextWriter output,
        McpServerOptions? options = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _output = output ?? throw new ArgumentNullException(nameof(output));
        _options = options ?? new McpServerOptions();
        _auditSink = _options.AuditSink ?? services.GetService<IAgentAuditSink>() ?? new InMemoryAgentAuditSink();
        _connectionNonce = string.IsNullOrWhiteSpace(_options.ConnectionNonce)
            ? Guid.NewGuid().ToString("N")
            : _options.ConnectionNonce.Trim();
        _negotiatedAgentSafeMode = _options.AgentSafeMode;
    }

    /// <summary>
    /// 持续读取按行分隔的 JSON-RPC 2.0 消息并输出对应 MCP 响应，直至输入流结束或收到取消信号。
    /// 请求按到达顺序逐个执行；读取独立进行，长调用期间仍会立即应答 <c>ping</c> 并处理 <c>notifications/cancelled</c>。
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
            await ServeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _standaloneHostLock?.TryBeginDrain();
            var launcher = _services.GetRequiredService<IProfileLauncher>();
            using var shutdownCts = new CancellationTokenSource(CliServices.BrowserStopTimeout);
            try
            {
                await launcher.StopAllAsync(shutdownCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                Dispose();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _standaloneRuntime = null;
        _standaloneAuthority?.Dispose();
        _standaloneAuthority = null;
        _standaloneHostLock?.Dispose();
        _standaloneHostLock = null;
        _outputLock.Dispose();
    }

    /// <summary>
    /// 并行运行读取循环与请求执行循环；输入结束后等待已收到的请求全部执行完。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>输入结束且全部请求执行完成的任务。</returns>
    private async Task ServeAsync(CancellationToken cancellationToken)
    {
        var queue = Channel.CreateUnbounded<PendingRequest>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var worker = ProcessRequestsAsync(queue.Reader, cancellationToken);
        try
        {
            while (true)
            {
                // 控制台输入的“异步”读取会一直占住线程，放到线程池等待，停止信号才能立即结束会话。
                var read = Task.Run(async () => await _input.ReadLineAsync(cancellationToken).ConfigureAwait(false), cancellationToken)
                    .WaitAsync(cancellationToken);
                if (await Task.WhenAny(read, worker).ConfigureAwait(false) != read)
                {
                    // 输出已断开，执行循环提前结束：不再接收无人处理的请求。
                    break;
                }

                var line = await read.ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                await AcceptLineAsync(line, queue.Writer, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            queue.Writer.Complete();
            await worker.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 按到达顺序逐个执行队列中的请求。
    /// </summary>
    /// <param name="queue">待执行请求队列。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>队列关闭且全部请求执行完成的任务。</returns>
    private async Task ProcessRequestsAsync(ChannelReader<PendingRequest> queue, CancellationToken cancellationToken)
    {
        await foreach (var request in queue.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await HandleRequestAsync(request, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (_requestCancellations.TryRemove(request.Id.GetRawText(), out var cancellation))
                {
                    cancellation.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// 解析单条 JSON-RPC 2.0 消息：立即处理 <c>ping</c>、取消通知与格式错误，其余请求排队执行。
    /// </summary>
    /// <param name="line">单行 JSON 文本。</param>
    /// <param name="queue">待执行请求队列。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>处理完成任务。</returns>
    private async Task AcceptLineAsync(string line, ChannelWriter<PendingRequest> queue, CancellationToken cancellationToken)
    {
        var sanitized = line.TrimStart('\uFEFF');
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return;
        }

        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(sanitized);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            await WriteErrorResponseAsync(null, -32700, "Parse error: invalid JSON.", cancellationToken).ConfigureAwait(false);
            return;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            await WriteErrorResponseAsync(null, -32600, "Invalid Request.", cancellationToken).ConfigureAwait(false);
            return;
        }

        var hasId = root.TryGetProperty("id", out var id);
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

        // 通知类消息（无 id）不需要响应，其中只有取消通知会产生作用。
        if (!hasId)
        {
            if (method == "notifications/cancelled" && hasParams && paramsEl.TryGetProperty("requestId", out var requestId))
            {
                await CancelRequestAsync(requestId.GetRawText()).ConfigureAwait(false);
            }

            return;
        }

        if (method == "ping")
        {
            await WriteResultAsync(id, static writer =>
            {
                writer.WriteStartObject();
                writer.WriteEndObject();
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        // 取消来源在读取时登记，排队中尚未执行的请求也能被取消。
        var requestToken = cancellationToken;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_requestCancellations.TryAdd(id.GetRawText(), cancellation))
        {
            requestToken = cancellation.Token;
        }
        else
        {
            cancellation.Dispose();
        }

        await queue.WriteAsync(new PendingRequest(id, method, hasParams ? paramsEl : null, requestToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 取消仍在排队或执行中的请求；已完成或未知的请求直接忽略。
    /// </summary>
    /// <param name="requestKey">请求 ID 的原始 JSON 文本。</param>
    /// <returns>取消回调执行完成的任务。</returns>
    private async Task CancelRequestAsync(string requestKey)
    {
        // 谁从字典中取走取消来源，谁负责释放，避免与执行循环重复释放。
        if (_requestCancellations.TryRemove(requestKey, out var cancellation))
        {
            await cancellation.CancelAsync().ConfigureAwait(false);
            cancellation.Dispose();
        }
    }

    /// <summary>
    /// 执行单个排队请求并写出响应。
    /// </summary>
    /// <param name="request">待执行请求。</param>
    /// <param name="cancellationToken">服务器级取消令牌。</param>
    /// <returns>处理完成任务。</returns>
    private async Task HandleRequestAsync(PendingRequest request, CancellationToken cancellationToken)
    {
        try
        {
            switch (request.Method)
            {
                case "initialize":
                    NegotiateInitializeCapabilities(request.Params);
                    await WriteInitializeResultAsync(request.Id, cancellationToken).ConfigureAwait(false);
                    return;

                case "tools/list":
                    await WriteToolsListResultAsync(request.Id, cancellationToken).ConfigureAwait(false);
                    return;

                case "tools/call":
                    if (request.Params is not { } toolParams)
                    {
                        await WriteErrorResponseAsync(request.Id, -32602, "Missing params object for tools/call.", cancellationToken)
                            .ConfigureAwait(false);
                        return;
                    }

                    await HandleToolCallAsync(request.Id, toolParams, request.Token, cancellationToken).ConfigureAwait(false);
                    return;

                default:
                    await WriteErrorResponseAsync(request.Id, -32601, $"Method not found: '{request.Method}'.", cancellationToken)
                        .ConfigureAwait(false);
                    return;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await WriteErrorResponseAsync(request.Id, -32603, ex.Message, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 执行 <c>tools/call</c> 工具调度并返回标准 MCP 文本结果块。
    /// </summary>
    /// <param name="id">JSON-RPC 请求 ID。</param>
    /// <param name="paramsEl">调用参数对象。</param>
    /// <param name="requestToken">客户端取消该请求时触发的取消令牌。</param>
    /// <param name="ct">服务器级取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task HandleToolCallAsync(JsonElement id, JsonElement paramsEl, CancellationToken requestToken, CancellationToken ct)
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

        if (requestToken.IsCancellationRequested)
        {
            return;
        }

        string payload;
        var isError = false;
        try
        {
            payload = await ExecuteToolAsync(toolName, args, requestToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 权限拒绝在各自入口已单独记录，这里只补记执行失败。
            if (IsProfileChange(toolName) && ex is not UnauthorizedAccessException)
            {
                RecordProfileChange(
                    toolName,
                    TryGetProfileGuidArg(args),
                    AgentToolTier.Tier1Interaction,
                    "error",
                    ex is OperationCanceledException ? "cancelled" : "tool_execution_failed",
                    AgentObservationSanitizer.RedactSecrets(ex.Message));
            }

            payload = ex.Message;
            isError = true;
        }

        // 协议约定已取消的请求不再回写响应。
        if (!requestToken.IsCancellationRequested)
        {
            await WriteToolResultAsync(id, payload, isError, ct).ConfigureAwait(false);
        }
    }

    /// <summary>判断工具是否会改变环境数据或启停环境（这类调用全部记入审计）。</summary>
    /// <param name="toolName">MCP 工具名称。</param>
    /// <returns>属于环境变更返回 <see langword="true"/>。</returns>
    private static bool IsProfileChange(string toolName) =>
        toolName is
            "isles_create_profile" or
            "isles_update_profile" or
            "isles_delete_profile" or
            "isles_launch_profile" or
            "isles_stop_profile";

    /// <summary>读取以 GUID 形式传入的环境参数，供失败审计使用。</summary>
    /// <param name="args">参数 JSON 对象。</param>
    /// <returns>环境标识；缺失或不是 GUID 时返回 <see langword="null"/>。</returns>
    private static Guid? TryGetProfileGuidArg(JsonElement? args) =>
        args.HasValue &&
        args.Value.TryGetProperty("profile", out var el) &&
        el.ValueKind == JsonValueKind.String &&
        Guid.TryParse(el.GetString(), out var id)
            ? id
            : null;

    /// <summary>为一次环境变更写入审计记录。</summary>
    /// <param name="toolName">MCP 工具名称。</param>
    /// <param name="profileId">目标环境标识；尚未解析时为 <see langword="null"/>。</param>
    /// <param name="tier">动作安全级别。</param>
    /// <param name="outcome">结果（<c>allowed</c>、<c>denied</c> 或 <c>error</c>）。</param>
    /// <param name="errorCode">可选错误码。</param>
    /// <param name="detail">不含敏感值的说明。</param>
    private void RecordProfileChange(string toolName, Guid? profileId, AgentToolTier tier, string outcome, string? errorCode, string detail) =>
        _auditSink.Record(new AgentAuditRecord(
            DateTimeOffset.UtcNow,
            Guid.Empty,
            0,
            profileId,
            AgentCapabilityAudience.Mcp,
            "mcp",
            toolName,
            tier,
            outcome,
            errorCode,
            ["mcp.profile_change"],
            detail));

    /// <summary>
    /// 校验当前会话是否允许删除环境、改动本地扩展路径或代理绑定；安全模式下记录拒绝并抛出异常。
    /// </summary>
    /// <param name="toolName">MCP 工具名称。</param>
    /// <param name="profileId">目标环境标识；尚未解析时为 <see langword="null"/>。</param>
    /// <param name="operation">面向调用方的操作说明（英文）。</param>
    private void RequireAdminMode(string toolName, Guid? profileId, string operation)
    {
        if (!_negotiatedAgentSafeMode)
        {
            return;
        }

        var message = $"{operation} is not allowed in agent-safe MCP mode. The operator must start the server with 'isles mcp --allow-admin-tools'.";
        RecordProfileChange(toolName, profileId, AgentToolTier.Tier3AdminOnly, "denied", "admin_mode_required", message);
        throw new UnauthorizedAccessException(message);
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
        var allowAdminApi = !_negotiatedAgentSafeMode && _options.AllowExplicitAdminCapabilityMint;
        using var apiClient = liveDiscovery is not null ? new AutomationApiClient(liveDiscovery, allowInteractiveAdminCapabilities: allowAdminApi) : null;

        // 单宿主防双开护栏：无可用发现文件时，若其他宿主正持有 workspace-host.lock（含 writeDiscovery=false 或发现损坏场景），
        // 或配置了严格单宿主策略且未显式允许 standalone，一律 fail-closed，绝不静默新建本地 ProfileSessionManager。
        if (apiClient is null && RequiresLocalHostOwnership(toolName))
        {
            EnsureLocalStandaloneHostOwnership(paths);
        }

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
                        RecordProfileChange(toolName, created.Id, AgentToolTier.Tier1Interaction, "allowed", null, "Created a browser profile.");
                        return JsonSerializer.Serialize(created, AutomationApiJsonContext.Default.BrowserProfile);
                    }

                    var localCreated = await _services.GetRequiredService<IProfileRepository>()
                        .CreateAsync(new ProfileDraft(name, group, proxyId, notes), ct)
                        .ConfigureAwait(false);
                    RecordProfileChange(toolName, localCreated.Id, AgentToolTier.Tier1Interaction, "allowed", null, "Created a browser profile.");
                    return JsonSerializer.Serialize(localCreated, AutomationApiJsonContext.Default.BrowserProfile);
                }

            case "isles_update_profile":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    var changesProxy = HasProperty(args, "proxyId");
                    var changesExtensions = HasProperty(args, "extensionPaths");
                    if (changesProxy)
                    {
                        RequireAdminMode(toolName, profileId, "Changing 'proxyId'");
                    }

                    if (changesExtensions)
                    {
                        RequireAdminMode(toolName, profileId, "Changing 'extensionPaths'");
                    }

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
                    if (changesProxy)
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

                    RecordProfileChange(
                        toolName,
                        profileId,
                        changesProxy || changesExtensions ? AgentToolTier.Tier3AdminOnly : AgentToolTier.Tier1Interaction,
                        "allowed",
                        null,
                        $"Changing fields: {string.Join(", ", UpdatableProfileFields.Where(field => HasProperty(args, field)))}.");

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
                    RequireAdminMode(toolName, TryGetProfileGuidArg(args), "Deleting a profile");
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    RecordProfileChange(toolName, profileId, AgentToolTier.Tier3AdminOnly, "allowed", null, "Deleting a browser profile and its local data.");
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
                    RecordProfileChange(toolName, profileId, AgentToolTier.Tier1Interaction, "allowed", null, "Launching a browser profile.");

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
                    RecordProfileChange(toolName, profileId, AgentToolTier.Tier1Interaction, "allowed", null, "Stopping a browser profile.");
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
                    var targets = await ExecuteStandaloneManagedToolAsync(
                        session,
                        "list_tabs",
                        "{}",
                        targetId: null,
                        navigationUrl: null,
                        isTier3: false,
                        async innerCt =>
                        {
                            var list = await CdpClient.ListTargetsAsync(session.CdpPort!.Value, innerCt).ConfigureAwait(false);
                            return (list, $"listed {list.Count} targets");
                        },
                        ct).ConfigureAwait(false);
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
                    var navResp = await ExecuteStandaloneManagedToolAsync(
                        session,
                        "navigate",
                        $"{{\"url\":\"{JsonEncodedText.Encode(url)}\"}}",
                        targetId: targetId,
                        navigationUrl: url,
                        isTier3: false,
                        async innerCt =>
                        {
                            var (tid, fid, err) = await CdpClient.NavigateAsync(session.CdpPort!.Value, url, targetId, innerCt).ConfigureAwait(false);
                            return (new AutomationApiModels.NavigateResponse(tid, fid, err), $"navigated target={tid}");
                        },
                        ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(navResp, AutomationApiJsonContext.Default.NavigateResponse);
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
                    var localObs = await ExecuteStandaloneManagedToolAsync(
                        session,
                        "observe_page",
                        "{}",
                        targetId: targetId,
                        navigationUrl: null,
                        isTier3: false,
                        async innerCt =>
                        {
                            var obs = await CdpClient.ObservePageAsync(session.CdpPort!.Value, targetId, includeShot, innerCt).ConfigureAwait(false);
                            return (obs, $"observed target={obs.TargetId}");
                        },
                        ct).ConfigureAwait(false);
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
                        await AuthorizeMcpTier3EntryAsync("eval_js", profileId, session: null, apiClient, ct).ConfigureAwait(false);
                        var eval = await apiClient.EvaluateAsync(profileId, expr, targetId, awaitPromise, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(eval, AutomationApiJsonContext.Default.EvalResponse);
                    }

                    var session = RequireLocalCdpSession(profileId);
                    await AuthorizeMcpTier3EntryAsync("eval_js", profileId, session, apiClient: null, ct).ConfigureAwait(false);
                    var evalResp = await ExecuteStandaloneManagedToolAsync(
                        session,
                        "eval_js",
                        "{}",
                        targetId: targetId,
                        navigationUrl: null,
                        isTier3: true,
                        async innerCt =>
                        {
                            var (tid, val) = await CdpClient.EvaluateAsync(session.CdpPort!.Value, expr, targetId, awaitPromise, innerCt).ConfigureAwait(false);
                            return (new AutomationApiModels.EvalResponse(tid, val), $"evaluated target={tid}");
                        },
                        ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(evalResp, AutomationApiJsonContext.Default.EvalResponse);
                }

            case "isles_screenshot":
                {
                    var profileId = await ResolveProfileIdAsync(GetRequiredStringArg(args, "profile"), apiClient, ct).ConfigureAwait(false);
                    var targetId = GetOptionalStringArg(args, "targetId");
                    var fullPage = GetOptionalBoolArg(args, "fullPage", defaultValue: false);
                    var outputPath = GetOptionalStringArg(args, "outputPath");

                    if (!string.IsNullOrWhiteSpace(outputPath))
                    {
                        var localSess = apiClient is null ? RequireLocalCdpSession(profileId) : null;
                        await AuthorizeMcpTier3EntryAsync("custom_path_export", profileId, localSess, apiClient, ct).ConfigureAwait(false);
                    }

                    AutomationApiModels.ScreenshotResponse shot;
                    if (apiClient is not null)
                    {
                        shot = await apiClient.CaptureScreenshotAsync(profileId, targetId, fullPage, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        var session = RequireLocalCdpSession(profileId);
                        shot = await ExecuteStandaloneManagedToolAsync(
                            session,
                            "capture_screenshot",
                            "{}",
                            targetId: targetId,
                            navigationUrl: null,
                            isTier3: false,
                            async innerCt =>
                            {
                                var (tid, pngBase64) = await CdpClient.CaptureScreenshotAsync(session.CdpPort!.Value, targetId, fullPage, innerCt).ConfigureAwait(false);
                                return (new AutomationApiModels.ScreenshotResponse(tid, "png", pngBase64), $"screenshot target={tid}");
                            },
                            ct).ConfigureAwait(false);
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
                        await AuthorizeMcpTier3EntryAsync("cookies_export", profileId, session: null, apiClient, ct).ConfigureAwait(false);
                        envelope = await apiClient.ExportCookiesAsync(profileId, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        var session = RequireLocalCdpSession(profileId);
                        await AuthorizeMcpTier3EntryAsync("cookies_export", profileId, session, apiClient: null, ct).ConfigureAwait(false);
                        var cookies = await ExecuteStandaloneManagedToolAsync(
                            session,
                            "cookies_export",
                            "{}",
                            targetId: null,
                            navigationUrl: null,
                            isTier3: true,
                            async innerCt =>
                            {
                                var list = await CdpClient.ExportCookiesAsync(session.CdpWebSocketUrl!, innerCt).ConfigureAwait(false);
                                return (list, $"exported {list.Count} cookies");
                            },
                            ct).ConfigureAwait(false);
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
                        await AuthorizeMcpTier3EntryAsync("cookies_import", profileId, session: null, apiClient, ct).ConfigureAwait(false);
                        var resp = await apiClient.ImportCookiesAsync(profileId, payload, ct).ConfigureAwait(false);
                        return JsonSerializer.Serialize(resp, AutomationApiJsonContext.Default.CookieImportResponse);
                    }

                    var session = RequireLocalCdpSession(profileId);
                    await AuthorizeMcpTier3EntryAsync("cookies_import", profileId, session, apiClient: null, ct).ConfigureAwait(false);
                    var parsed = BrowserCookieParser.Parse(payload);
                    if (parsed.Cookies.Count == 0 && parsed.Errors.Count > 0)
                    {
                        throw new ArgumentException(parsed.Errors[0].Message);
                    }

                    var imported = await ExecuteStandaloneManagedToolAsync(
                        session,
                        "cookies_import",
                        $"{{\"count\":{parsed.Cookies.Count.ToString(CultureInfo.InvariantCulture)}}}",
                        targetId: null,
                        navigationUrl: null,
                        isTier3: true,
                        async innerCt =>
                        {
                            var count = await CdpClient.ImportCookiesAsync(session.CdpWebSocketUrl!, parsed.Cookies, innerCt).ConfigureAwait(false);
                            return (count, $"imported {count} cookies");
                        },
                        ct).ConfigureAwait(false);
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
                    var clickResp = await ExecuteStandaloneManagedToolAsync(
                        session,
                        "click",
                        $"{{\"selector\":\"{JsonEncodedText.Encode(selector)}\"}}",
                        targetId: targetId,
                        navigationUrl: null,
                        isTier3: false,
                        async innerCt =>
                        {
                            var (tid, x, y) = await CdpClient.ClickAsync(session.CdpPort!.Value, selector, targetId, innerCt).ConfigureAwait(false);
                            return (new AutomationApiModels.ClickResponse(tid, x, y), $"clicked target={tid}");
                        },
                        ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(clickResp, AutomationApiJsonContext.Default.ClickResponse);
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
                    var tid = await ExecuteStandaloneManagedToolAsync(
                        session,
                        "type",
                        "{}",
                        targetId: targetId,
                        navigationUrl: null,
                        isTier3: false,
                        async innerCt =>
                        {
                            var typedTid = await CdpClient.TypeAsync(session.CdpPort!.Value, selector, text, clearFirst, pressEnter, targetId, innerCt).ConfigureAwait(false);
                            return (typedTid, $"typed target={typedTid}");
                        },
                        ct).ConfigureAwait(false);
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
                    var waitResp = await ExecuteStandaloneManagedToolAsync(
                        session,
                        "wait_for",
                        $"{{\"selector\":\"{JsonEncodedText.Encode(selector)}\"}}",
                        targetId: targetId,
                        navigationUrl: null,
                        isTier3: false,
                        async innerCt =>
                        {
                            var (found, tid, elapsed) = await CdpClient.WaitForSelectorAsync(
                                session.CdpPort!.Value,
                                selector,
                                timeoutMs,
                                visible,
                                targetId,
                                innerCt).ConfigureAwait(false);
                            return (new AutomationApiModels.WaitForSelectorResponse(found, tid, elapsed), $"wait_for found={found}");
                        },
                        ct).ConfigureAwait(false);
                    return JsonSerializer.Serialize(waitResp, AutomationApiJsonContext.Default.WaitForSelectorResponse);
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
                    var tid = await ExecuteStandaloneManagedToolAsync(
                        session,
                        "scroll",
                        "{}",
                        targetId: targetId,
                        navigationUrl: null,
                        isTier3: false,
                        async innerCt =>
                        {
                            var scrollTid = await CdpClient.ScrollAsync(session.CdpPort!.Value, deltaX, deltaY, selector, targetId, innerCt).ConfigureAwait(false);
                            return (scrollTid, $"scrolled target={scrollTid}");
                        },
                        ct).ConfigureAwait(false);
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
    /// 在 MCP <c>initialize</c> 阶段完成能力协商（支持客户端显式声明安全 Agent 模式）。
    /// </summary>
    /// <param name="paramsEl">可选初始化参数 JSON 对象。</param>
    private void NegotiateInitializeCapabilities(JsonElement? paramsEl)
    {
        if (paramsEl is null ||
            !paramsEl.Value.TryGetProperty("capabilities", out var caps) ||
            caps.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (caps.TryGetProperty("experimental", out var exp) &&
            exp.ValueKind == JsonValueKind.Object &&
            exp.TryGetProperty("islesAgent", out var agentCaps) &&
            agentCaps.ValueKind == JsonValueKind.Object &&
            agentCaps.TryGetProperty("agentSafeMode", out var safeEl) &&
            safeEl.ValueKind is JsonValueKind.True or JsonValueKind.False &&
            safeEl.GetBoolean())
        {
            // 仅允许向更严格的安全模式收紧，绝不允许客户端通过握手把服务端配置的 AgentSafeMode 降级。
            _negotiatedAgentSafeMode = true;
        }
    }

    /// <summary>
    /// 判断指定工具在无存活守护进程时是否涉及本地浏览器宿主所有权（启动/操控会话）。
    /// </summary>
    /// <param name="toolName">MCP 工具名。</param>
    /// <returns>需要独占宿主所有权返回 <see langword="true"/>。</returns>
    private static bool RequiresLocalHostOwnership(string toolName) =>
        toolName is
            "isles_launch_profile" or
            "isles_stop_profile" or
            "isles_list_targets" or
            "isles_navigate" or
            "isles_observe" or
            "isles_evaluate" or
            "isles_screenshot" or
            "isles_export_cookies" or
            "isles_import_cookies" or
            "isles_click" or
            "isles_type" or
            "isles_wait_for" or
            "isles_scroll" or
            "isles_arrange_windows";

    /// <summary>
    /// 在无存活发现宿主时强制校验并独占获取 <c>workspace-host.lock</c>；若另一宿主正持锁或未显式允许 standalone 一律 fail-closed。
    /// </summary>
    /// <param name="paths">应用存储路径解析器。</param>
    private void EnsureLocalStandaloneHostOwnership(AppPaths paths)
    {
        if (_standaloneHostLock is not null && _standaloneHostLock.State == WorkspaceHostOwnershipState.ActiveHost)
        {
            return;
        }

        var existingLock = WorkspaceHostLockManager.TryReadActiveRecord(paths.LocksDirectory);
        if (existingLock is not null)
        {
            throw new InvalidOperationException(
                $"Fail-closed: another Isles Browser host (owner={existingLock.OwnerId}, mode={existingLock.Mode}, PID {existingLock.ProcessId}) already owns workspace-host.lock; refusing to create a duplicate local ProfileSessionManager.");
        }

        if (_options.RequireExplicitStandalone && !_options.AllowStandalone)
        {
            throw new InvalidOperationException(
                "Fail-closed: no running Isles Browser host was found, and this MCP server was started with --require-host. Start Isles Browser Desktop or 'isles serve' first.");
        }

        _standaloneHostLock = WorkspaceHostLockManager.TryAcquire(
            paths.LocksDirectory,
            WorkspaceHostMode.ExplicitStandalone,
            ownerId: "mcp-standalone",
            publishesDiscovery: false,
            out var lockFileError);
        if (_standaloneHostLock is null)
        {
            throw new InvalidOperationException(
                lockFileError is null
                    ? "Fail-closed: unable to acquire workspace-host.lock; another host is starting or active for this data directory."
                    : $"Cannot use the workspace-host.lock file: {lockFileError.Message}",
                lockFileError);
        }
    }

    /// <summary>
    /// 在独立托管 MCP 模式下，通过唯一总闸 <see cref="BrowserToolRuntime"/> 统一派发全部浏览器动作
    /// （强制绑定宿主锁身份的能力令牌、改动类动作的单环境 <see cref="ProfileActionLease"/>、Relay Kill Switch 与不可绕过审计）。
    /// </summary>
    /// <typeparam name="T">动作结果类型。</typeparam>
    /// <param name="session">本地运行中会话。</param>
    /// <param name="manifestToolName">规范工具名。</param>
    /// <param name="canonicalArgsJson">规范化参数 JSON。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="navigationUrl">可选导航 URL。</param>
    /// <param name="isTier3">是否属于 Tier 3 管理员动作。</param>
    /// <param name="action">底层执行委托。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>动作返回值。</returns>
    private async Task<T> ExecuteStandaloneManagedToolAsync<T>(
        ProfileSessionInfo session,
        string manifestToolName,
        string canonicalArgsJson,
        string? targetId,
        string? navigationUrl,
        bool isTier3,
        Func<CancellationToken, Task<(T Value, string AuditSummary)>> action,
        CancellationToken ct)
    {
        var (authority, runtime, leases) = EnsureStandaloneRuntime();
        var sessionIdStr = session.SessionId == Guid.Empty ? session.ProfileId.ToString("D") : session.SessionId.ToString("D");

        string? capabilityToken;
        if (isTier3)
        {
            if (_options.CapabilityAuthority is not null)
            {
                capabilityToken = _options.CapabilityToken;
            }
            else if (!_negotiatedAgentSafeMode && _options.AllowExplicitAdminCapabilityMint)
            {
                capabilityToken = authority.Issue(new AgentCapabilityClaims(
                    $"mcp_admin_{Guid.NewGuid():N}",
                    AgentToolManifest.CurrentVersion,
                    AgentToolTier.Tier3AdminOnly,
                    session.ProfileId,
                    session.SessionGeneration,
                    session.RelayIdentity,
                    authority.HostInstanceNonce,
                    authority.OwnerId,
                    AgentCapabilityAudience.Mcp,
                    _connectionNonce,
                    InteractiveAuthorized: true,
                    DateTimeOffset.UtcNow.AddSeconds(-2),
                    DateTimeOffset.UtcNow.AddSeconds(30)));
            }
            else
            {
                throw new UnauthorizedAccessException($"Tier 3 admin tool '{manifestToolName}' requires a verified capability token.");
            }
        }
        else
        {
            capabilityToken = authority.Issue(new AgentCapabilityClaims(
                $"mcp_std_{Guid.NewGuid():N}",
                AgentToolManifest.CurrentVersion,
                AgentToolTier.Tier1Interaction,
                session.ProfileId,
                session.SessionGeneration,
                session.RelayIdentity,
                authority.HostInstanceNonce,
                authority.OwnerId,
                AgentCapabilityAudience.Mcp,
                _connectionNonce,
                InteractiveAuthorized: false,
                DateTimeOffset.UtcNow.AddSeconds(-2),
                DateTimeOffset.UtcNow.AddSeconds(30)));
        }

        // 只读动作与等待不需要动作租约，长时间等待才不会挡住同一环境的其他操作。
        ProfileActionLease? lease = null;
        _ = AgentToolManifest.TryGet(manifestToolName, out var tool);
        if (tool is not { RequiresActionLease: false })
        {
            var leaseResult = await leases.TryAcquireAsync(
                session.ProfileId,
                sessionIdStr,
                $"mcp:{_connectionNonce}",
                TimeSpan.FromMilliseconds(250),
                ct).ConfigureAwait(false);
            if (!leaseResult.Succeeded || leaseResult.Lease is null)
            {
                throw new InvalidOperationException(leaseResult.ErrorMessage ?? "Profile action lease is currently held by another active operation.");
            }

            lease = leaseResult.Lease;
        }

        try
        {
            T? capturedValue = default;
            Exception? capturedException = null;
            var execReq = new AgentToolExecutionRequest(
                RunId: Guid.Empty,
                StepIndex: 0,
                ToolName: manifestToolName,
                CanonicalArgsJson: canonicalArgsJson,
                CapabilityToken: capabilityToken,
                Audience: AgentCapabilityAudience.Mcp,
                ConnectionNonce: _connectionNonce,
                AgentMode: false,
                ProfileId: session.ProfileId,
                SessionId: sessionIdStr,
                IsAgentControlledSession: session.IsAgentControlled,
                SessionGeneration: session.SessionGeneration,
                RelayIdentity: session.RelayIdentity,
                TargetId: targetId ?? string.Empty,
                InitialUrl: string.Empty,
                RefId: null,
                DocumentEpoch: lease?.DocumentEpoch ?? 0,
                TargetAccessibleName: null,
                TargetRole: null,
                FormActionUrl: null,
                NavigationUrl: navigationUrl,
                AllowedDomains: AllowedDomainSet.AllowAnyPublicDomain,
                ActionLease: lease,
                RequireEntryPointAdminCheck: isTier3);

            var execRes = await runtime.ExecuteAsync(
                execReq,
                async innerCt =>
                {
                    try
                    {
                        var (value, summary) = await action(innerCt).ConfigureAwait(false);
                        capturedValue = value;
                        return summary;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        capturedException = ex;
                        throw;
                    }
                },
                ct).ConfigureAwait(false);

            if (capturedException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(capturedException).Throw();
            }

            if (!execRes.Succeeded)
            {
                throw new UnauthorizedAccessException(execRes.ErrorMessage ?? $"BrowserToolRuntime denied MCP tool '{manifestToolName}' ({execRes.ErrorCode}).");
            }

            return capturedValue!;
        }
        finally
        {
            if (lease is not null)
            {
                leases.Release(lease);
            }
        }
    }

    /// <summary>获取或按宿主锁身份初始化独立托管 MCP 模式下的唯一 <see cref="BrowserToolRuntime"/>。</summary>
    /// <returns>能力机构、总闸与动作租约协调器。</returns>
    private (IAgentCapabilityAuthority Authority, BrowserToolRuntime Runtime, IProfileActionLeaseCoordinator Leases) EnsureStandaloneRuntime()
    {
        var leases = _services.GetService<IProfileActionLeaseCoordinator>() ?? new InMemoryProfileActionLeaseCoordinator();
        if (_standaloneRuntime is not null)
        {
            var existingAuth = _options.CapabilityAuthority ?? _standaloneAuthority!;
            return (existingAuth, _standaloneRuntime, leases);
        }

        IAgentCapabilityAuthority authority;
        if (_options.CapabilityAuthority is not null)
        {
            authority = _options.CapabilityAuthority;
        }
        else
        {
            var nonce = _standaloneHostLock?.Record.InstanceNonce ?? Guid.NewGuid().ToString("N");
            var owner = _standaloneHostLock?.Record.OwnerId ?? "mcp-standalone";
            _standaloneAuthority = new HmacAgentCapabilityAuthority(nonce, owner);
            authority = _standaloneAuthority;
        }

        var approvals = _services.GetService<IApprovalGrantStore>() ?? new InMemoryApprovalGrantStore();
        var riskPolicy = _services.GetService<RiskPolicyTable>() ?? RiskPolicyTable.CreateDefault();
        var killSwitches = _services.GetService<AgentRelayKillSwitchRegistry>();
        _standaloneRuntime = new BrowserToolRuntime(authority, leases, approvals, riskPolicy, _auditSink, killSwitchRegistry: killSwitches);
        return (authority, _standaloneRuntime, leases);
    }

    /// <summary>
    /// 在 MCP 入口层对 Tier 3 管理员工具（<c>eval_js</c>、<c>cookies_export</c>、<c>cookies_import</c>、<c>custom_path_export</c>）
    /// 强制执行能力令牌核验与不可绕过脱敏审计（彻底移除 <c>mcp.legacy_channel</c> 放行旁路）。
    /// </summary>
    /// <param name="manifestToolName">对应 <see cref="AgentToolManifest"/> 中的规范工具名。</param>
    /// <param name="profileId">目标环境标识。</param>
    /// <param name="session">可选本地运行会话（独立模式传入）。</param>
    /// <param name="apiClient">可选远端宿主 API 客户端。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>核验完成任务。</returns>
    private async Task AuthorizeMcpTier3EntryAsync(
        string manifestToolName,
        Guid profileId,
        ProfileSessionInfo? session,
        AutomationApiClient? apiClient,
        CancellationToken ct)
    {
        if (_negotiatedAgentSafeMode)
        {
            _auditSink.Record(new AgentAuditRecord(
                DateTimeOffset.UtcNow,
                Guid.Empty,
                0,
                profileId,
                AgentCapabilityAudience.Mcp,
                "mcp-agent-safe",
                manifestToolName,
                AgentToolTier.Tier3AdminOnly,
                "denied",
                "tier3_forbidden_in_agent_mode",
                ["mcp.tier3.entry_denied"],
                $"Tier 3 tool '{manifestToolName}' is disabled in default agent-safe MCP mode."));
            throw new UnauthorizedAccessException(
                $"Tier 3 admin tool '{manifestToolName}' is forbidden in agent-safe MCP mode without explicit admin authorization and a verified capability token.");
        }

        // 1. 显式注入进程能力权威与令牌时，严格按受众/宿主/归属/连接防转交/环境/代次/交互授权完整验签。
        if (_options.CapabilityAuthority is not null)
        {
            var verification = _options.CapabilityAuthority.Verify(
                _options.CapabilityToken,
                new AgentCapabilityVerificationRequest(
                    ExpectedAudience: AgentCapabilityAudience.Mcp,
                    ExpectedHostInstanceNonce: _options.CapabilityAuthority.HostInstanceNonce,
                    ExpectedOwnerId: _options.CapabilityAuthority.OwnerId,
                    ExpectedConnectionNonce: _connectionNonce,
                    RequiredTier: AgentToolTier.Tier3AdminOnly,
                    ExpectedManifestVersion: AgentToolManifest.CurrentVersion,
                    ExpectedProfileId: profileId,
                    ExpectedSessionGeneration: session?.SessionGeneration,
                    ExpectedRelayIdentity: session?.RelayIdentity,
                    RequireInteractiveAuthorization: true));

            if (!verification.IsValid)
            {
                _auditSink.Record(new AgentAuditRecord(
                    DateTimeOffset.UtcNow,
                    Guid.Empty,
                    0,
                    profileId,
                    AgentCapabilityAudience.Mcp,
                    _options.CapabilityAuthority.OwnerId,
                    manifestToolName,
                    AgentToolTier.Tier3AdminOnly,
                    "denied",
                    verification.ErrorCode,
                    ["mcp.tier3.capability_denied"],
                    verification.ErrorMessage));
                throw new UnauthorizedAccessException(
                    verification.ErrorMessage ?? $"Tier 3 admin tool '{manifestToolName}' capability check failed.");
            }

            _auditSink.Record(new AgentAuditRecord(
                DateTimeOffset.UtcNow,
                Guid.Empty,
                0,
                profileId,
                AgentCapabilityAudience.Mcp,
                _options.CapabilityAuthority.OwnerId,
                manifestToolName,
                AgentToolTier.Tier3AdminOnly,
                "allowed",
                null,
                ["mcp.tier3.capability_verified"],
                $"MCP Tier 3 tool '{manifestToolName}' authorized via verified capability token."));
            return;
        }

        // 2. 操作者显式启用 --allow-admin-tools：连入活跃宿主时，求值与 Cookie 调用由宿主对该次调用自带的 Tier 3 能力验签；
        //    写入自定义路径只发生在本进程，必须先请宿主凭本地管理员凭证签发票据确认。
        //    独立托管模式时由本地宿主锁绑定的唯一权威签发并立即验签（绝不走 legacy 放行）。
        if (_options.AllowExplicitAdminCapabilityMint)
        {
            if (apiClient is not null && manifestToolName != "custom_path_export")
            {
                _auditSink.Record(new AgentAuditRecord(
                    DateTimeOffset.UtcNow,
                    Guid.Empty,
                    0,
                    profileId,
                    AgentCapabilityAudience.Mcp,
                    "mcp",
                    manifestToolName,
                    AgentToolTier.Tier3AdminOnly,
                    "allowed",
                    null,
                    ["mcp.tier3.operator_granted"],
                    $"MCP Tier 3 tool '{manifestToolName}' enabled by the operator; the host verifies the capability of the call itself."));
                return;
            }

            if (apiClient is not null)
            {
                var issued = await apiClient.IssueCapabilityAsync(
                    profileId,
                    audience: "mcp",
                    maxTier: "tier3",
                    interactiveAuthorized: true,
                    ttlSeconds: 30,
                    cancellationToken: ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(issued.Token))
                {
                    throw new UnauthorizedAccessException($"Host refused to issue Tier 3 MCP capability for '{manifestToolName}'.");
                }

                _auditSink.Record(new AgentAuditRecord(
                    DateTimeOffset.UtcNow,
                    Guid.Empty,
                    0,
                    profileId,
                    AgentCapabilityAudience.Mcp,
                    issued.OwnerId,
                    manifestToolName,
                    AgentToolTier.Tier3AdminOnly,
                    "allowed",
                    null,
                    ["mcp.tier3.host_ticket_verified"],
                    $"MCP Tier 3 tool '{manifestToolName}' authorized via host-issued admin capability ticket (sessionGen={issued.SessionGeneration.ToString(CultureInfo.InvariantCulture)})."));
                return;
            }

            var (authority, _, _) = EnsureStandaloneRuntime();
            var token = authority.Issue(new AgentCapabilityClaims(
                $"mcp_tier3_{Guid.NewGuid():N}",
                AgentToolManifest.CurrentVersion,
                AgentToolTier.Tier3AdminOnly,
                profileId,
                session?.SessionGeneration ?? 1,
                session?.RelayIdentity,
                authority.HostInstanceNonce,
                authority.OwnerId,
                AgentCapabilityAudience.Mcp,
                _connectionNonce,
                InteractiveAuthorized: true,
                DateTimeOffset.UtcNow.AddSeconds(-2),
                DateTimeOffset.UtcNow.AddSeconds(30)));
            var check = authority.Verify(
                token,
                new AgentCapabilityVerificationRequest(
                    ExpectedAudience: AgentCapabilityAudience.Mcp,
                    ExpectedHostInstanceNonce: authority.HostInstanceNonce,
                    ExpectedOwnerId: authority.OwnerId,
                    ExpectedConnectionNonce: _connectionNonce,
                    RequiredTier: AgentToolTier.Tier3AdminOnly,
                    ExpectedManifestVersion: AgentToolManifest.CurrentVersion,
                    ExpectedProfileId: profileId,
                    ExpectedSessionGeneration: session?.SessionGeneration ?? 1,
                    ExpectedRelayIdentity: session?.RelayIdentity,
                    RequireInteractiveAuthorization: true));
            if (!check.IsValid)
            {
                throw new UnauthorizedAccessException(check.ErrorMessage ?? $"Standalone MCP Tier 3 verification failed for '{manifestToolName}'.");
            }

            _auditSink.Record(new AgentAuditRecord(
                DateTimeOffset.UtcNow,
                Guid.Empty,
                0,
                profileId,
                AgentCapabilityAudience.Mcp,
                authority.OwnerId,
                manifestToolName,
                AgentToolTier.Tier3AdminOnly,
                "allowed",
                null,
                ["mcp.tier3.standalone_capability_verified"],
                $"MCP Tier 3 tool '{manifestToolName}' authorized via standalone host-bound capability token."));
            return;
        }

        _auditSink.Record(new AgentAuditRecord(
            DateTimeOffset.UtcNow,
            Guid.Empty,
            0,
            profileId,
            AgentCapabilityAudience.Mcp,
            "mcp-unverified",
            manifestToolName,
            AgentToolTier.Tier3AdminOnly,
            "denied",
            "capability_authority_missing",
            ["mcp.tier3.entry_denied"],
            $"Tier 3 tool '{manifestToolName}' denied: no verified capability authority or explicit admin grant."));
        throw new UnauthorizedAccessException(
            $"Tier 3 admin tool '{manifestToolName}' requires a verified capability token (legacy bypass removed).");
    }

    /// <summary>
    /// 写出 MCP <c>initialize</c> 握手响应（含版本化工具清单与安全模式能力协商声明）。
    /// </summary>
    /// <param name="id">请求 ID。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private Task WriteInitializeResultAsync(JsonElement id, CancellationToken ct) =>
        WriteResultAsync(id, writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("protocolVersion", ProtocolVersion);
            writer.WritePropertyName("capabilities");
            writer.WriteStartObject();
            writer.WritePropertyName("tools");
            writer.WriteStartObject();
            writer.WriteEndObject();
            writer.WritePropertyName("experimental");
            writer.WriteStartObject();
            writer.WritePropertyName("islesAgent");
            writer.WriteStartObject();
            writer.WriteString("manifestVersion", AgentToolManifest.CurrentVersion);
            writer.WriteBoolean("agentSafeMode", _negotiatedAgentSafeMode);
            writer.WriteBoolean("singleHostLockRequired", true);
            writer.WriteEndObject();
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
    /// 写出 MCP <c>tools/list</c> 完整工具清单与 JSON Schema 定义（安全 Agent 模式下隐藏 Tier 3 管理员工具、删除环境以及扩展与代理改动字段）。
    /// </summary>
    /// <param name="id">请求 ID。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private Task WriteToolsListResultAsync(JsonElement id, CancellationToken ct) =>
        WriteResultAsync(id, writer =>
        {
            var hideAdminTools = _negotiatedAgentSafeMode;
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
            (string Name, string Type, string Description, bool Required)[] adminUpdateFields = hideAdminTools
                ? []
                :
                [
                    ("proxyId", "string|null", "Optional proxy GUID (empty string or null clears proxy back to direct).", false),
                    ("extensionPaths", "string|string[]|null", "Optional unpacked local browser extension directory paths (newline-separated string, string array, or null to clear).", false),
                ];
            WriteToolDef(writer, "isles_update_profile", hideAdminTools
                ? "Update an existing browser profile's metadata, startup URLs, or fine-grained fingerprint overrides (omitted fields remain unchanged; proxy and extension changes are disabled in agent-safe mode)."
                : "Update an existing browser profile's metadata, proxy binding, extensions, startup URLs, or fine-grained fingerprint overrides (omitted fields remain unchanged).", [
                ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                ("name", "string", "Optional new profile name.", false),
                ("groupName", "string|null", "Optional new group name (empty string or null clears group).", false),
                ("notes", "string|null", "Optional updated notes (empty string or null clears notes).", false),
                ("startupUrls", "string|string[]|null", "Optional startup http(s):// URLs (newline-separated string, string array, or null to clear).", false),
                ("fingerprintOverrides", "object|string|null", "Optional FingerprintOverrides JSON object, JSON string, or null to clear overrides.", false),
                .. adminUpdateFields,
            ]);
            if (!hideAdminTools)
            {
                WriteToolDef(writer, "isles_delete_profile", "Delete a stopped browser profile and clean up its isolated local user-data directory.", [
                    ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                ]);
            }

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
            if (!hideAdminTools)
            {
                WriteToolDef(writer, "isles_evaluate", "Evaluate a JavaScript expression inside a running profile tab via CDP.", [
                    ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                    ("expression", "string", "JavaScript expression to evaluate.", true),
                    ("targetId", "string", "Optional CDP target ID.", false),
                    ("awaitPromise", "boolean", "Whether to await returned Promise (default true).", false),
                ]);
            }

            if (hideAdminTools)
            {
                WriteToolDef(writer, "isles_screenshot", "Capture a PNG screenshot of a running profile tab (returns Base64; custom host paths disabled in agent-safe mode).", [
                    ("profile", "string", "Profile GUID, unique short prefix, or name.", true),
                    ("targetId", "string", "Optional CDP target ID.", false),
                    ("fullPage", "boolean", "Capture beyond the viewport.", false),
                ]);
            }
            else
            {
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
            }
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

        await WriteFrameAsync(buffer, ct).ConfigureAwait(false);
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

        await WriteFrameAsync(buffer, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 写出一整行响应；读取循环与执行循环会同时写出，必须互斥才不会交错。
    /// </summary>
    /// <param name="buffer">已序列化的单帧 JSON。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task WriteFrameAsync(ArrayBufferWriter<byte> buffer, CancellationToken ct)
    {
        var line = Encoding.UTF8.GetString(buffer.WrittenSpan);
        await _outputLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _output.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await _output.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _outputLock.Release();
        }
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

    /// <summary>已读取、等待按到达顺序执行的 JSON-RPC 请求。</summary>
    /// <param name="Id">请求 ID。</param>
    /// <param name="Method">方法名。</param>
    /// <param name="Params">可选参数对象。</param>
    /// <param name="Token">客户端取消该请求或服务器停止时触发的取消令牌。</param>
    private sealed record PendingRequest(JsonElement Id, string Method, JsonElement? Params, CancellationToken Token);
}
