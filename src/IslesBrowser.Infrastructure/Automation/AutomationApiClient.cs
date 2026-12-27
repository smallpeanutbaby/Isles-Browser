using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 供 CLI、MCP Server 与集成测试使用的强类型本地回环自动化 API HTTP 客户端（禁用系统代理，自动注入 Bearer 令牌与宿主签发能力票据）。
/// </summary>
public sealed class AutomationApiClient : IDisposable
{
    private static readonly TimeSpan DefaultRequestTimeout = AutomationApiTimeLimits.ServerRequest + AutomationApiTimeLimits.ClientGrace;

    // 任务本身的工作时长之外，留给启动浏览器、建立连接和收尾的时间。
    private static readonly TimeSpan AgentSetupAllowance = TimeSpan.FromMinutes(2);

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _token;
    private readonly string? _adminToken;
    private readonly bool _allowInteractiveAdminCapabilities;
    private readonly string _connectionNonce = Guid.NewGuid().ToString("N");

    /// <summary>
    /// 使用已校验的本机发现信息初始化 API 客户端。
    /// </summary>
    /// <param name="discovery">
    /// 本地回环自动化 API 发现信息。
    /// </param>
    /// <param name="allowInteractiveAdminCapabilities">
    /// 是否允许使用发现文件中的本地管理员凭证申请 Tier 3 能力令牌（默认安全模式 MCP 须传 <see langword="false"/>）。
    /// </param>
    public AutomationApiClient(AutomationDiscoveryInfo discovery, bool allowInteractiveAdminCapabilities = true)
        : this(
            discovery?.BaseUrl ?? throw new ArgumentNullException(nameof(discovery)),
            discovery.Token,
            discovery.AdminToken,
            allowInteractiveAdminCapabilities)
    {
    }

    /// <summary>
    /// 使用本地回环基础地址与 Bearer 令牌初始化 API 客户端。
    /// </summary>
    /// <param name="baseUrl">
    /// 本地回环地址（如 <c>http://127.0.0.1:19422</c>）。
    /// </param>
    /// <param name="token">
    /// Bearer 鉴权令牌。
    /// </param>
    /// <param name="adminToken">
    /// 可选本地管理员票据签发凭证（仅当前用户 ACL 发现文件拥有）。
    /// </param>
    /// <param name="allowInteractiveAdminCapabilities">
    /// 是否允许使用管理员凭证申请 Tier 3 能力令牌。
    /// </param>
    public AutomationApiClient(
        string baseUrl,
        string token,
        string? adminToken = null,
        bool allowInteractiveAdminCapabilities = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        var uri = new Uri(baseUrl.Trim().TrimEnd('/'), UriKind.Absolute);
        if (!AutomationDiscoveryStore.IsValidLoopbackBaseUrl(uri.GetLeftPart(UriPartial.Authority), uri.Port))
        {
            throw new ArgumentException("Automation API base URL must target 127.0.0.1 over HTTP.", nameof(baseUrl));
        }

        _baseUrl = uri.GetLeftPart(UriPartial.Authority);
        _token = token;
        _adminToken = string.IsNullOrWhiteSpace(adminToken) ? null : adminToken.Trim();
        _allowInteractiveAdminCapabilities = allowInteractiveAdminCapabilities && _adminToken is not null;
        _http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(3),
        })
        {
            // 时限按单次请求施加（见 SendAsync），且总比服务端更长，以便收到服务端自己写回的超时答复。
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    /// <summary>获取当前客户端实例绑定的连接防转交随机数。</summary>
    public string ConnectionNonce => _connectionNonce;

    /// <summary>获取普通请求的时限。</summary>
    internal TimeSpan RequestTimeout { get; init; } = DefaultRequestTimeout;

    /// <summary>
    /// 向宿主申请短效进程级 HMAC 能力令牌（Tier 3 或交互式授权自动附加本地管理员凭证并须经宿主严格校验）。
    /// </summary>
    /// <param name="profileId">目标环境标识。</param>
    /// <param name="audience">受众通道（<c>api</c> 或 <c>mcp</c>）。</param>
    /// <param name="maxTier">最高工具安全等级（<c>tier0</c>/<c>tier1</c>/<c>tier2</c>/<c>tier3</c>）。</param>
    /// <param name="interactiveAuthorized">是否请求显式交互式管理员授权。</param>
    /// <param name="ttlSeconds">期望有效期秒数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>宿主签发的能力令牌响应。</returns>
    public Task<AutomationApiModels.IssueCapabilityResponse> IssueCapabilityAsync(
        Guid? profileId,
        string audience = "api",
        string maxTier = "tier1",
        bool interactiveAuthorized = false,
        int ttlSeconds = 60,
        CancellationToken cancellationToken = default)
    {
        var payload = new AutomationApiModels.IssueCapabilityRequest
        {
            ProfileId = profileId,
            Audience = audience,
            MaxTier = maxTier,
            InteractiveAuthorized = interactiveAuthorized,
            TtlSeconds = ttlSeconds,
        };
        var json = JsonSerializer.Serialize(payload, AutomationApiJsonContext.Default.IssueCapabilityRequest);
        var content = new StringContent(json, Encoding.UTF8, "application/json");
        var includeAdmin = interactiveAuthorized || string.Equals(maxTier, "tier3", StringComparison.OrdinalIgnoreCase);
        return SendAsync(
            HttpMethod.Post,
            "/api/v1/capabilities/issue",
            content,
            AutomationApiJsonContext.Default.IssueCapabilityResponse,
            cancellationToken,
            connectionNonce: _connectionNonce,
            includeAdminToken: includeAdmin);
    }

    /// <summary>
    /// 在宿主进程内通过统一 <c>BrowserToolRuntime</c> 与真实 <c>AgentRelayKillSwitch</c> 执行单环境内置 Agent 任务。
    /// </summary>
    /// <param name="request">任务请求体。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务结束时的运行记录。</returns>
    public Task<AgentRun> RunAgentAsync(
        AutomationApiModels.AgentRunApiRequest request,
        CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(request, AutomationApiJsonContext.Default.AgentRunApiRequest);
        return SendAsync(
            HttpMethod.Post,
            "/api/v1/agent/run",
            new StringContent(json, Encoding.UTF8, "application/json"),
            AutomationApiJsonContext.Default.AgentRun,
            cancellationToken,
            includeHostAdminToken: true,
            timeout: AgentRunRequest.DefaultRunTimeout + AgentSetupAllowance);
    }

    /// <summary>
    /// 在宿主进程内通过受限 <c>depth=1</c> Coordinator 与真实 <c>AgentRelayKillSwitch</c> 执行多环境批量 Agent 任务。
    /// </summary>
    /// <param name="request">批量请求体。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>批量汇总报告。</returns>
    public Task<MultiProfileBatchReport> RunAgentBatchAsync(
        AutomationApiModels.AgentBatchApiRequest request,
        CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(request, AutomationApiJsonContext.Default.AgentBatchApiRequest);
        return SendAsync(
            HttpMethod.Post,
            "/api/v1/agent/batch",
            new StringContent(json, Encoding.UTF8, "application/json"),
            AutomationApiJsonContext.Default.MultiProfileBatchReport,
            cancellationToken,
            includeHostAdminToken: true,
            timeout: Math.Max(1, request.ProfileIds.Count) * (AgentRunRequest.DefaultRunTimeout + AgentSetupAllowance));
    }

    /// <summary>
    /// 查询守护服务健康状态与内核概览。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>健康检查响应对象。</returns>
    public Task<AutomationApiModels.HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Get, "/api/v1/health", null, AutomationApiJsonContext.Default.HealthResponse, cancellationToken);

    /// <summary>
    /// 查询全部隔离环境及其实时运行会话状态。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>环境列表响应。</returns>
    public Task<AutomationApiModels.ProfilesListResponse> ListProfilesAsync(CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Get, "/api/v1/profiles", null, AutomationApiJsonContext.Default.ProfilesListResponse, cancellationToken);

    /// <summary>
    /// 创建新的浏览器隔离环境。
    /// </summary>
    /// <param name="request">创建请求参数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>新建环境记录。</returns>
    public Task<BrowserProfile> CreateProfileAsync(
        AutomationApiModels.CreateProfileRequest request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            "/api/v1/profiles",
            request,
            AutomationApiJsonContext.Default.CreateProfileRequest,
            AutomationApiJsonContext.Default.BrowserProfile,
            cancellationToken);

    /// <summary>
    /// 更新指定浏览器隔离环境的基础信息与可选细粒度自定义指纹覆写。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="request">更新请求参数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>更新后的环境记录。</returns>
    public Task<BrowserProfile> UpdateProfileAsync(
        Guid profileId,
        AutomationApiModels.CreateProfileRequest request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync(
            HttpMethod.Put,
            $"/api/v1/profiles/{profileId:D}",
            request,
            AutomationApiJsonContext.Default.CreateProfileRequest,
            AutomationApiJsonContext.Default.BrowserProfile,
            cancellationToken);

    /// <summary>
    /// 批量原子更新多个环境的独立本地扩展目录白名单（传 <see langword="null"/> 或空集合清空）。
    /// </summary>
    /// <param name="profileIds">待更新的环境标识集合。</param>
    /// <param name="extensionPaths">目标未打包扩展目录列表。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>受影响行数响应。</returns>
    public Task<AutomationApiModels.BulkUpdateResponse> BulkAssignExtensionsAsync(
        IReadOnlyList<Guid> profileIds,
        IReadOnlyList<string>? extensionPaths,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            "/api/v1/profiles/bulk-extensions",
            new AutomationApiModels.BulkAssignExtensionsRequest
            {
                ProfileIds = profileIds,
                ExtensionPaths = extensionPaths,
            },
            AutomationApiJsonContext.Default.BulkAssignExtensionsRequest,
            AutomationApiJsonContext.Default.BulkUpdateResponse,
            cancellationToken);

    /// <summary>
    /// 删除已停止的隔离环境。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>删除响应结果。</returns>
    public Task<AutomationApiModels.DeleteProfileResponse> DeleteProfileAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Delete,
            $"/api/v1/profiles/{profileId:D}",
            null,
            AutomationApiJsonContext.Default.DeleteProfileResponse,
            cancellationToken);

    /// <summary>
    /// 查询本地脱敏代理列表。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>代理列表响应。</returns>
    public Task<AutomationApiModels.ProxiesListResponse> ListProxiesAsync(CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Get, "/api/v1/proxies", null, AutomationApiJsonContext.Default.ProxiesListResponse, cancellationToken);

    /// <summary>
    /// 批量导入多行代理文本。
    /// </summary>
    /// <param name="rawLines">多行代理连接串。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>导入统计响应。</returns>
    public Task<AutomationApiModels.BatchImportProxiesResponse> ImportProxiesAsync(
        string rawLines,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            "/api/v1/proxies/import",
            new AutomationApiModels.BatchImportProxiesRequest { Lines = rawLines },
            AutomationApiJsonContext.Default.BatchImportProxiesRequest,
            AutomationApiJsonContext.Default.BatchImportProxiesResponse,
            cancellationToken);

    /// <summary>
    /// 启动指定环境并返回运行会话与本地 CDP 端点信息。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="request">启动参数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>运行会话快照。</returns>
    public Task<ProfileSessionInfo> LaunchProfileAsync(
        Guid profileId,
        AutomationApiModels.LaunchProfileRequest? request = null,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            $"/api/v1/profiles/{profileId:D}/launch",
            request ?? new AutomationApiModels.LaunchProfileRequest(),
            AutomationApiJsonContext.Default.LaunchProfileRequest,
            AutomationApiJsonContext.Default.ProfileSessionInfo,
            cancellationToken);

    /// <summary>
    /// 停止运行中的指定环境。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>停止结果。</returns>
    public Task<AutomationApiModels.StopSessionResponse> StopProfileAsync(
        Guid profileId,
        CancellationToken cancellationToken = default) =>
        StopProfileAsync(profileId, expectedSessionId: null, cancellationToken);

    /// <summary>
    /// 停止运行中的指定环境（按会话实例标识执行条件停止，防止误杀替换后的新会话）。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="expectedSessionId">可选期望匹配的会话实例标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>停止结果。</returns>
    public Task<AutomationApiModels.StopSessionResponse> StopProfileAsync(
        Guid profileId,
        Guid? expectedSessionId,
        CancellationToken cancellationToken = default) =>
        expectedSessionId.HasValue
            ? SendJsonAsync(
                HttpMethod.Post,
                $"/api/v1/profiles/{profileId:D}/stop",
                new AutomationApiModels.StopProfileRequest { ExpectedSessionId = expectedSessionId },
                AutomationApiJsonContext.Default.StopProfileRequest,
                AutomationApiJsonContext.Default.StopSessionResponse,
                cancellationToken)
            : SendAsync(
                HttpMethod.Post,
                $"/api/v1/profiles/{profileId:D}/stop",
                null,
                AutomationApiJsonContext.Default.StopSessionResponse,
                cancellationToken);

    /// <summary>
    /// 停止全部运行中的隔离环境。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>停止结果。</returns>
    public Task<AutomationApiModels.StopSessionResponse> StopAllSessionsAsync(CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Post,
            "/api/v1/sessions/stop-all",
            null,
            AutomationApiJsonContext.Default.StopSessionResponse,
            cancellationToken);

    /// <summary>
    /// 列出全部运行中会话快照。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>会话列表响应。</returns>
    public Task<AutomationApiModels.SessionsListResponse> ListSessionsAsync(CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Get, "/api/v1/sessions", null, AutomationApiJsonContext.Default.SessionsListResponse, cancellationToken);

    /// <summary>
    /// 列出指定运行中会话的 CDP 页面与 Worker 目标。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>目标列表响应。</returns>
    public Task<AutomationApiModels.TargetsListResponse> ListTargetsAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        SendManagedSessionAsync(
            profileId,
            isTier3: false,
            HttpMethod.Get,
            $"/api/v1/sessions/{profileId:D}/targets",
            null,
            AutomationApiJsonContext.Default.TargetsListResponse,
            cancellationToken);

    /// <summary>
    /// 通过 CDP 导出指定运行中环境的全部 Cookie（要求 Tier 3 管理员能力令牌）。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>标准化 Cookie 导出封套。</returns>
    public Task<CookieExportEnvelope> ExportCookiesAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        SendManagedSessionAsync(
            profileId,
            isTier3: true,
            HttpMethod.Get,
            $"/api/v1/sessions/{profileId:D}/cookies",
            null,
            AutomationApiJsonContext.Default.CookieExportEnvelope,
            cancellationToken);

    /// <summary>
    /// 将 JSON 或 Netscape 文本格式的 Cookie 导入指定运行中环境（要求 Tier 3 管理员能力令牌）。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="rawCookiePayload">Cookie 文本或 JSON 载荷。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>脱敏导入统计结果。</returns>
    public Task<AutomationApiModels.CookieImportResponse> ImportCookiesAsync(
        Guid profileId,
        string rawCookiePayload,
        CancellationToken cancellationToken = default) =>
        SendManagedSessionAsync(
            profileId,
            isTier3: true,
            HttpMethod.Post,
            $"/api/v1/sessions/{profileId:D}/cookies",
            new StringContent(rawCookiePayload ?? string.Empty, Encoding.UTF8, "text/plain"),
            AutomationApiJsonContext.Default.CookieImportResponse,
            cancellationToken);

    /// <summary>
    /// 导航运行中环境页面至指定 URL。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="url">目标地址。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>导航结果。</returns>
    public Task<AutomationApiModels.NavigateResponse> NavigateAsync(
        Guid profileId,
        string url,
        string? targetId = null,
        CancellationToken cancellationToken = default) =>
        SendManagedSessionJsonAsync(
            profileId,
            isTier3: false,
            HttpMethod.Post,
            $"/api/v1/sessions/{profileId:D}/navigate",
            new AutomationApiModels.NavigateRequest { Url = url, TargetId = targetId },
            AutomationApiJsonContext.Default.NavigateRequest,
            AutomationApiJsonContext.Default.NavigateResponse,
            cancellationToken);

    /// <summary>
    /// 对运行中环境的活动页面执行结构化观测。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="includeScreenshot">是否附带 PNG 截图。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结构化页面观测对象。</returns>
    public Task<PageObservation> ObserveAsync(
        Guid profileId,
        string? targetId = null,
        bool includeScreenshot = false,
        CancellationToken cancellationToken = default) =>
        SendManagedSessionJsonAsync(
            profileId,
            isTier3: false,
            HttpMethod.Post,
            $"/api/v1/sessions/{profileId:D}/observe",
            new AutomationApiModels.ObserveRequest { TargetId = targetId, IncludeScreenshot = includeScreenshot },
            AutomationApiJsonContext.Default.ObserveRequest,
            AutomationApiJsonContext.Default.PageObservation,
            cancellationToken);

    /// <summary>
    /// 在运行中环境页面执行 JavaScript 表达式（要求 Tier 3 管理员能力令牌）。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="expression">JS 表达式。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="awaitPromise">是否等待 Promise。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>求值结果对象。</returns>
    public Task<AutomationApiModels.EvalResponse> EvaluateAsync(
        Guid profileId,
        string expression,
        string? targetId = null,
        bool awaitPromise = true,
        CancellationToken cancellationToken = default) =>
        SendManagedSessionJsonAsync(
            profileId,
            isTier3: true,
            HttpMethod.Post,
            $"/api/v1/sessions/{profileId:D}/eval",
            new AutomationApiModels.EvalRequest { Expression = expression, TargetId = targetId, AwaitPromise = awaitPromise },
            AutomationApiJsonContext.Default.EvalRequest,
            AutomationApiJsonContext.Default.EvalResponse,
            cancellationToken);

    /// <summary>
    /// 捕获运行中环境页面的 PNG 截图（Base64）。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="fullPage">是否整页截图。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>截图响应对象。</returns>
    public Task<AutomationApiModels.ScreenshotResponse> CaptureScreenshotAsync(
        Guid profileId,
        string? targetId = null,
        bool fullPage = false,
        CancellationToken cancellationToken = default) =>
        SendManagedSessionJsonAsync(
            profileId,
            isTier3: false,
            HttpMethod.Post,
            $"/api/v1/sessions/{profileId:D}/screenshot",
            new AutomationApiModels.ScreenshotRequest { TargetId = targetId, FullPage = fullPage },
            AutomationApiJsonContext.Default.ScreenshotRequest,
            AutomationApiJsonContext.Default.ScreenshotResponse,
            cancellationToken);

    /// <summary>克隆指定隔离环境（自动生成新 ID 与重摇噪声种子）。</summary>
    /// <param name="profileId">源环境标识。</param>
    /// <param name="name">可选新环境名。</param>
    /// <param name="includeProxy">是否沿用源环境代理。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>新建克隆环境记录。</returns>
    public Task<BrowserProfile> CloneProfileAsync(
        Guid profileId,
        string? name = null,
        bool includeProxy = true,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            $"/api/v1/profiles/{profileId:D}/clone",
            new AutomationApiModels.CloneProfileRequest { Name = name, IncludeProxy = includeProxy },
            AutomationApiJsonContext.Default.CloneProfileRequest,
            AutomationApiJsonContext.Default.BrowserProfile,
            cancellationToken);

    /// <summary>检测单条代理连通性与出口延迟。</summary>
    /// <param name="proxyId">代理标识。</param>
    /// <param name="lookupUrl">可选出口探测地址。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>健康检查结果。</returns>
    public Task<ProxyHealthCheckResult> CheckProxyAsync(
        Guid proxyId,
        string? lookupUrl = null,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            $"/api/v1/proxies/{proxyId:D}/check",
            new AutomationApiModels.CheckProxyRequest { LookupUrl = lookupUrl },
            AutomationApiJsonContext.Default.CheckProxyRequest,
            AutomationApiJsonContext.Default.ProxyHealthCheckResult,
            cancellationToken);

    /// <summary>批量检测上游代理连通性与出口延迟。</summary>
    /// <param name="proxyIds">可选限定代理列表（为空时检测全部）。</param>
    /// <param name="lookupUrl">可选出口探测地址。</param>
    /// <param name="maxConcurrency">最大并发数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>批量健康检查响应。</returns>
    public async Task<AutomationApiModels.BatchCheckProxiesResponse> CheckProxiesAsync(
        IReadOnlyList<Guid>? proxyIds = null,
        string? lookupUrl = null,
        int maxConcurrency = 4,
        CancellationToken cancellationToken = default)
    {
        var count = proxyIds is { Count: > 0 }
            ? proxyIds.Count
            : (await ListProxiesAsync(cancellationToken).ConfigureAwait(false)).Proxies.Count;
        return await SendJsonAsync(
            HttpMethod.Post,
            "/api/v1/proxies/check-all",
            new AutomationApiModels.BatchCheckProxiesRequest
            {
                ProxyIds = proxyIds,
                LookupUrl = lookupUrl,
                MaxConcurrency = maxConcurrency,
            },
            AutomationApiJsonContext.Default.BatchCheckProxiesRequest,
            AutomationApiJsonContext.Default.BatchCheckProxiesResponse,
            cancellationToken,
            AutomationApiTimeLimits.ForProxyChecks(DefaultRequestTimeout, count, maxConcurrency)).ConfigureAwait(false);
    }

    /// <summary>一键排布运行中的受管浏览器窗口。</summary>
    /// <param name="mode">排布模式（<c>grid</c>/<c>horizontal</c>/<c>vertical</c>/<c>cascade</c>）。</param>
    /// <param name="columns">可选网格列数。</param>
    /// <param name="profileIds">可选限定环境列表。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>排布执行结果。</returns>
    public Task<WindowArrangeResult> ArrangeWindowsAsync(
        string mode = "grid",
        int? columns = null,
        IReadOnlyList<Guid>? profileIds = null,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            "/api/v1/sessions/arrange",
            new AutomationApiModels.ArrangeWindowsRequest { Mode = mode, Columns = columns, ProfileIds = profileIds },
            AutomationApiJsonContext.Default.ArrangeWindowsRequest,
            AutomationApiJsonContext.Default.WindowArrangeResult,
            cancellationToken);

    /// <summary>点击运行中环境页面匹配 CSS 选择器的元素。</summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="selector">CSS 选择器。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>点击响应对象。</returns>
    public Task<AutomationApiModels.ClickResponse> ClickAsync(
        Guid profileId,
        string selector,
        string? targetId = null,
        CancellationToken cancellationToken = default) =>
        SendManagedSessionJsonAsync(
            profileId,
            isTier3: false,
            HttpMethod.Post,
            $"/api/v1/sessions/{profileId:D}/click",
            new AutomationApiModels.ClickRequest { Selector = selector, TargetId = targetId },
            AutomationApiJsonContext.Default.ClickRequest,
            AutomationApiJsonContext.Default.ClickResponse,
            cancellationToken);

    /// <summary>向运行中环境页面指定元素或当前焦点输入文本。</summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="selector">可选 CSS 选择器。</param>
    /// <param name="text">输入文本。</param>
    /// <param name="clearFirst">是否先清空原值。</param>
    /// <param name="pressEnter">是否按回车键。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>动作响应对象。</returns>
    public Task<AutomationApiModels.ActionTargetResponse> TypeAsync(
        Guid profileId,
        string? selector,
        string text,
        bool clearFirst = false,
        bool pressEnter = false,
        string? targetId = null,
        CancellationToken cancellationToken = default) =>
        SendManagedSessionJsonAsync(
            profileId,
            isTier3: false,
            HttpMethod.Post,
            $"/api/v1/sessions/{profileId:D}/type",
            new AutomationApiModels.TypeTextRequest
            {
                Selector = selector,
                Text = text,
                ClearFirst = clearFirst,
                PressEnter = pressEnter,
                TargetId = targetId,
            },
            AutomationApiJsonContext.Default.TypeTextRequest,
            AutomationApiJsonContext.Default.ActionTargetResponse,
            cancellationToken);

    /// <summary>轮询等待运行中环境页面出现匹配 CSS 选择器的元素。</summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="selector">CSS 选择器。</param>
    /// <param name="timeoutMs">超时毫秒数。</param>
    /// <param name="visible">是否要求可见。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>等待结果响应。</returns>
    public Task<AutomationApiModels.WaitForSelectorResponse> WaitForSelectorAsync(
        Guid profileId,
        string selector,
        int timeoutMs = 10000,
        bool visible = true,
        string? targetId = null,
        CancellationToken cancellationToken = default) =>
        SendManagedSessionJsonAsync(
            profileId,
            isTier3: false,
            HttpMethod.Post,
            $"/api/v1/sessions/{profileId:D}/wait",
            new AutomationApiModels.WaitForSelectorRequest
            {
                Selector = selector,
                TimeoutMs = timeoutMs,
                Visible = visible,
                TargetId = targetId,
            },
            AutomationApiJsonContext.Default.WaitForSelectorRequest,
            AutomationApiJsonContext.Default.WaitForSelectorResponse,
            cancellationToken,
            AutomationApiTimeLimits.ForSelectorWait(DefaultRequestTimeout, timeoutMs));

    /// <summary>在运行中环境页面派发滚轮滚动事件。</summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="deltaX">水平滚动增量。</param>
    /// <param name="deltaY">垂直滚动增量。</param>
    /// <param name="selector">可选目标元素 CSS 选择器。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>动作响应对象。</returns>
    public Task<AutomationApiModels.ActionTargetResponse> ScrollAsync(
        Guid profileId,
        double deltaX,
        double deltaY,
        string? selector = null,
        string? targetId = null,
        CancellationToken cancellationToken = default) =>
        SendManagedSessionJsonAsync(
            profileId,
            isTier3: false,
            HttpMethod.Post,
            $"/api/v1/sessions/{profileId:D}/scroll",
            new AutomationApiModels.ScrollRequest
            {
                DeltaX = deltaX,
                DeltaY = deltaY,
                Selector = selector,
                TargetId = targetId,
            },
            AutomationApiJsonContext.Default.ScrollRequest,
            AutomationApiJsonContext.Default.ActionTargetResponse,
            cancellationToken);

    /// <summary>查询全部环境与指纹预设模板。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>模板列表响应。</returns>
    public Task<AutomationApiModels.TemplatesListResponse> ListTemplatesAsync(CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Get, "/api/v1/templates", null, AutomationApiJsonContext.Default.TemplatesListResponse, cancellationToken);

    /// <summary>创建环境与指纹预设模板。</summary>
    /// <param name="request">创建请求体。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>新建模板记录。</returns>
    public Task<ProfileTemplate> CreateTemplateAsync(
        AutomationApiModels.UpsertTemplateRequest request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            "/api/v1/templates",
            request,
            AutomationApiJsonContext.Default.UpsertTemplateRequest,
            AutomationApiJsonContext.Default.ProfileTemplate,
            cancellationToken);

    /// <summary>删除指定环境与指纹预设模板。</summary>
    /// <param name="templateId">模板标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>删除响应结果。</returns>
    public Task<AutomationApiModels.DeleteTemplateResponse> DeleteTemplateAsync(
        Guid templateId,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Delete,
            $"/api/v1/templates/{templateId:D}",
            null,
            AutomationApiJsonContext.Default.DeleteTemplateResponse,
            cancellationToken);

    /// <summary>查询多窗口受控 CDP 同步器状态。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>同步状态。</returns>
    public Task<WindowSyncStatus> GetWindowSyncStatusAsync(CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Get, "/api/v1/sync", null, AutomationApiJsonContext.Default.WindowSyncStatus, cancellationToken);

    /// <summary>启动多窗口受控 CDP 同步器，自动申领绑定主控环境的能力令牌。</summary>
    /// <param name="masterProfileId">主控环境标识。</param>
    /// <param name="followerProfileIds">从属环境标识列表。</param>
    /// <param name="jitterMinMs">拟人抖动下限毫秒数。</param>
    /// <param name="jitterMaxMs">拟人抖动上限毫秒数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>同步状态。</returns>
    public Task<WindowSyncStatus> StartWindowSyncAsync(
        Guid masterProfileId,
        IReadOnlyList<Guid> followerProfileIds,
        int jitterMinMs = 20,
        int jitterMaxMs = 120,
        CancellationToken cancellationToken = default) =>
        SendManagedSessionJsonAsync(
            masterProfileId,
            isTier3: false,
            HttpMethod.Post,
            "/api/v1/sync/start",
            new AutomationApiModels.StartWindowSyncRequest
            {
                MasterProfileId = masterProfileId,
                FollowerProfileIds = followerProfileIds,
                JitterMinMs = jitterMinMs,
                JitterMaxMs = jitterMaxMs,
            },
            AutomationApiJsonContext.Default.StartWindowSyncRequest,
            AutomationApiJsonContext.Default.WindowSyncStatus,
            cancellationToken);

    /// <summary>停止多窗口受控 CDP 同步器。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>停机后的同步状态。</returns>
    public Task<WindowSyncStatus> StopWindowSyncAsync(CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, "/api/v1/sync/stop", null, AutomationApiJsonContext.Default.WindowSyncStatus, cancellationToken);

    /// <summary>向同步窗口组广播一条显式操作，自动申领绑定主控环境的能力令牌（脚本求值需启用 Tier 3 管理员能力）。</summary>
    /// <param name="action">同步动作。</param>
    /// <param name="includeMaster">是否同时在主控窗口执行。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>广播结果统计。</returns>
    public async Task<WindowSyncBroadcastResult> BroadcastWindowSyncAsync(
        WindowSyncAction action,
        bool includeMaster = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var status = await GetWindowSyncStatusAsync(cancellationToken).ConfigureAwait(false);
        if (status.MasterProfileId is not Guid masterProfileId)
        {
            throw new InvalidOperationException("Window synchronizer is not active. Start a sync group first.");
        }

        return await SendManagedSessionJsonAsync(
            masterProfileId,
            isTier3: action.Kind == WindowSyncActionKind.Evaluate,
            HttpMethod.Post,
            "/api/v1/sync/action",
            new AutomationApiModels.BroadcastWindowSyncRequest { Action = action, IncludeMaster = includeMaster },
            AutomationApiJsonContext.Default.BroadcastWindowSyncRequest,
            AutomationApiJsonContext.Default.WindowSyncBroadcastResult,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 释放底层 HTTP 客户端。
    /// </summary>
    public void Dispose() => _http.Dispose();

    /// <summary>
    /// 先向宿主申领绑定本连接与环境代次的短效能力令牌，再发送受管浏览器会话 JSON 请求。
    /// </summary>
    /// <typeparam name="TReq">请求 DTO 类型。</typeparam>
    /// <typeparam name="TResp">响应 DTO 类型。</typeparam>
    /// <param name="profileId">目标环境标识。</param>
    /// <param name="isTier3">是否属于 Tier 3 管理员原语。</param>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="path">请求路径。</param>
    /// <param name="payload">请求对象。</param>
    /// <param name="reqTypeInfo">请求源生成元数据。</param>
    /// <param name="respTypeInfo">响应源生成元数据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="timeout">可选请求时限（默认 40 秒）。</param>
    /// <returns>响应 DTO 对象。</returns>
    private async Task<TResp> SendManagedSessionJsonAsync<TReq, TResp>(
        Guid profileId,
        bool isTier3,
        HttpMethod method,
        string path,
        TReq payload,
        JsonTypeInfo<TReq> reqTypeInfo,
        JsonTypeInfo<TResp> respTypeInfo,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        var json = JsonSerializer.Serialize(payload, reqTypeInfo);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await SendManagedSessionAsync(profileId, isTier3, method, path, content, respTypeInfo, cancellationToken, timeout)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 先向宿主申领绑定本连接与环境代次的短效能力令牌，再发送受管浏览器会话请求。
    /// </summary>
    /// <typeparam name="TResp">响应 DTO 类型。</typeparam>
    /// <param name="profileId">目标环境标识。</param>
    /// <param name="isTier3">是否属于 Tier 3 管理员原语。</param>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="path">请求路径。</param>
    /// <param name="content">可选请求正文。</param>
    /// <param name="respTypeInfo">响应源生成元数据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="timeout">可选请求时限（默认 40 秒）。</param>
    /// <returns>响应 DTO 对象。</returns>
    private async Task<TResp> SendManagedSessionAsync<TResp>(
        Guid profileId,
        bool isTier3,
        HttpMethod method,
        string path,
        HttpContent? content,
        JsonTypeInfo<TResp> respTypeInfo,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        if (isTier3 && !_allowInteractiveAdminCapabilities)
        {
            throw new UnauthorizedAccessException("Tier 3 admin capability issuance is disabled for this AutomationApiClient.");
        }

        var cap = await IssueCapabilityAsync(
            profileId,
            audience: "api",
            maxTier: isTier3 ? "tier3" : "tier1",
            interactiveAuthorized: isTier3,
            ttlSeconds: 30,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return await SendAsync(
            method,
            path,
            content,
            respTypeInfo,
            cancellationToken,
            capabilityToken: cap.Token,
            connectionNonce: _connectionNonce,
            timeout: timeout).ConfigureAwait(false);
    }

    /// <summary>
    /// 发送 JSON 请求并源生成反序列化强类型响应。
    /// </summary>
    /// <typeparam name="TReq">请求 DTO 类型。</typeparam>
    /// <typeparam name="TResp">响应 DTO 类型。</typeparam>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="path">请求路径。</param>
    /// <param name="payload">请求对象。</param>
    /// <param name="reqTypeInfo">请求源生成类型元数据。</param>
    /// <param name="respTypeInfo">响应源生成类型元数据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="timeout">可选请求时限（默认 40 秒）。</param>
    /// <returns>响应 DTO 对象。</returns>
    private Task<TResp> SendJsonAsync<TReq, TResp>(
        HttpMethod method,
        string path,
        TReq payload,
        JsonTypeInfo<TReq> reqTypeInfo,
        JsonTypeInfo<TResp> respTypeInfo,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        var json = JsonSerializer.Serialize(payload, reqTypeInfo);
        var content = new StringContent(json, Encoding.UTF8, "application/json");
        return SendAsync(method, path, content, respTypeInfo, cancellationToken, timeout: timeout);
    }

    /// <summary>
    /// 执行带 Bearer 鉴权及可选能力令牌头的回环 HTTP 请求并统一解包服务端错误响应。
    /// </summary>
    /// <typeparam name="TResp">响应 DTO 类型。</typeparam>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="path">请求路径。</param>
    /// <param name="content">可选请求内容。</param>
    /// <param name="respTypeInfo">响应源生成类型元数据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="capabilityToken">可选宿主签发能力令牌。</param>
    /// <param name="connectionNonce">可选连接防转交随机数。</param>
    /// <param name="includeAdminToken">是否附加本地管理员票据签发凭证（仅在开启交互管理员能力时附加）。</param>
    /// <param name="includeHostAdminToken">是否附加本地发现文件中的管理员凭证（用于宿主端 Agent 编排调用，独立于 Tier 3 开关）。</param>
    /// <param name="timeout">可选请求时限（默认 40 秒）；Agent 任务按任务本身的时长上限设置。</param>
    /// <returns>响应对象。</returns>
    /// <exception cref="HttpRequestException">无法连接宿主，或宿主在时限内没有答复。</exception>
    private async Task<TResp> SendAsync<TResp>(
        HttpMethod method,
        string path,
        HttpContent? content,
        JsonTypeInfo<TResp> respTypeInfo,
        CancellationToken cancellationToken,
        string? capabilityToken = null,
        string? connectionNonce = null,
        bool includeAdminToken = false,
        bool includeHostAdminToken = false,
        TimeSpan? timeout = null)
    {
        using var req = new HttpRequestMessage(method, $"{_baseUrl}{path}") { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        if (!string.IsNullOrWhiteSpace(capabilityToken))
        {
            req.Headers.TryAddWithoutValidation("X-Isles-Capability", capabilityToken);
        }

        if (!string.IsNullOrWhiteSpace(connectionNonce))
        {
            req.Headers.TryAddWithoutValidation("X-Isles-Connection-Nonce", connectionNonce);
        }

        if (((includeAdminToken && _allowInteractiveAdminCapabilities) || includeHostAdminToken) &&
            !string.IsNullOrWhiteSpace(_adminToken))
        {
            req.Headers.TryAddWithoutValidation("X-Isles-Admin-Token", _adminToken);
        }

        var limit = timeout ?? RequestTimeout;
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestCts.CancelAfter(limit);

        HttpStatusCode statusCode;
        string rawBody;
        try
        {
            using var resp = await _http.SendAsync(req, requestCts.Token).ConfigureAwait(false);
            statusCode = resp.StatusCode;
            rawBody = await resp.Content.ReadAsStringAsync(requestCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // 自己的时限到了，不是调用方取消：两者不能混淆，否则调用方会当成用户中断而丢掉其余结果。
            throw new HttpRequestException($"The Isles Browser host did not answer within {limit.TotalSeconds:0} seconds.", ex);
        }

        if ((int)statusCode is < 200 or > 299)
        {
            string message;
            try
            {
                var err = JsonSerializer.Deserialize(rawBody, AutomationApiJsonContext.Default.ErrorResponse);
                message = !string.IsNullOrWhiteSpace(err?.Error)
                    ? err.Error
                    : $"Automation API returned HTTP {(int)statusCode}.";
            }
            catch (JsonException)
            {
                message = $"Automation API returned HTTP {(int)statusCode}.";
            }

            throw new InvalidOperationException(message);
        }

        var result = JsonSerializer.Deserialize(rawBody, respTypeInfo);
        return result ?? throw new InvalidOperationException("Automation API returned an empty JSON response.");
    }
}
