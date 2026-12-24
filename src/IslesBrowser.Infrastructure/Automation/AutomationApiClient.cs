using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 供 CLI、MCP Server 与集成测试使用的强类型本地回环自动化 API HTTP 客户端（禁用系统代理，自动注入 Bearer 令牌）。
/// </summary>
public sealed class AutomationApiClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _token;

    /// <summary>
    /// 使用已校验的本机发现信息初始化 API 客户端。
    /// </summary>
    /// <param name="discovery">
    /// 本地回环自动化 API 发现信息。
    /// </param>
    public AutomationApiClient(AutomationDiscoveryInfo discovery)
        : this(
            discovery?.BaseUrl ?? throw new ArgumentNullException(nameof(discovery)),
            discovery.Token)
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
    public AutomationApiClient(string baseUrl, string token)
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
        _http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(3),
        })
        {
            // 客户端总超时严格长于服务端默认 25s 请求超时与 2s 错误写回窗口，确保优先收到明确 504 JSON 响应。
            Timeout = TimeSpan.FromSeconds(40),
        };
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
        SendAsync(
            HttpMethod.Get,
            $"/api/v1/sessions/{profileId:D}/targets",
            null,
            AutomationApiJsonContext.Default.TargetsListResponse,
            cancellationToken);

    /// <summary>
    /// 通过 CDP 导出指定运行中环境的全部 Cookie。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>标准化 Cookie 导出封套。</returns>
    public Task<CookieExportEnvelope> ExportCookiesAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Get,
            $"/api/v1/sessions/{profileId:D}/cookies",
            null,
            AutomationApiJsonContext.Default.CookieExportEnvelope,
            cancellationToken);

    /// <summary>
    /// 将 JSON 或 Netscape 文本格式的 Cookie 导入指定运行中环境。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="rawCookiePayload">Cookie 文本或 JSON 载荷。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>脱敏导入统计结果。</returns>
    public Task<AutomationApiModels.CookieImportResponse> ImportCookiesAsync(
        Guid profileId,
        string rawCookiePayload,
        CancellationToken cancellationToken = default) =>
        SendAsync(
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
        SendJsonAsync(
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
        SendJsonAsync(
            HttpMethod.Post,
            $"/api/v1/sessions/{profileId:D}/observe",
            new AutomationApiModels.ObserveRequest { TargetId = targetId, IncludeScreenshot = includeScreenshot },
            AutomationApiJsonContext.Default.ObserveRequest,
            AutomationApiJsonContext.Default.PageObservation,
            cancellationToken);

    /// <summary>
    /// 在运行中环境页面执行 JavaScript 表达式。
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
        SendJsonAsync(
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
        SendJsonAsync(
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
    public Task<AutomationApiModels.BatchCheckProxiesResponse> CheckProxiesAsync(
        IReadOnlyList<Guid>? proxyIds = null,
        string? lookupUrl = null,
        int maxConcurrency = 4,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync(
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
            cancellationToken);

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
        SendJsonAsync(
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
        SendJsonAsync(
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
        SendJsonAsync(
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
            cancellationToken);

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
        SendJsonAsync(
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

    /// <summary>启动多窗口受控 CDP 同步器。</summary>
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
        SendJsonAsync(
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

    /// <summary>向同步窗口组广播一条显式操作。</summary>
    /// <param name="action">同步动作。</param>
    /// <param name="includeMaster">是否同时在主控窗口执行。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>广播结果统计。</returns>
    public Task<WindowSyncBroadcastResult> BroadcastWindowSyncAsync(
        WindowSyncAction action,
        bool includeMaster = true,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync(
            HttpMethod.Post,
            "/api/v1/sync/action",
            new AutomationApiModels.BroadcastWindowSyncRequest { Action = action, IncludeMaster = includeMaster },
            AutomationApiJsonContext.Default.BroadcastWindowSyncRequest,
            AutomationApiJsonContext.Default.WindowSyncBroadcastResult,
            cancellationToken);

    /// <summary>
    /// 释放底层 HTTP 客户端。
    /// </summary>
    public void Dispose() => _http.Dispose();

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
    /// <returns>响应 DTO 对象。</returns>
    private Task<TResp> SendJsonAsync<TReq, TResp>(
        HttpMethod method,
        string path,
        TReq payload,
        JsonTypeInfo<TReq> reqTypeInfo,
        JsonTypeInfo<TResp> respTypeInfo,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(payload, reqTypeInfo);
        var content = new StringContent(json, Encoding.UTF8, "application/json");
        return SendAsync(method, path, content, respTypeInfo, cancellationToken);
    }

    /// <summary>
    /// 执行带 Bearer 鉴权的回环 HTTP 请求并统一解包服务端错误响应。
    /// </summary>
    /// <typeparam name="TResp">响应 DTO 类型。</typeparam>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="path">请求路径。</param>
    /// <param name="content">可选请求内容。</param>
    /// <param name="respTypeInfo">响应源生成类型元数据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>响应对象。</returns>
    private async Task<TResp> SendAsync<TResp>(
        HttpMethod method,
        string path,
        HttpContent? content,
        JsonTypeInfo<TResp> respTypeInfo,
        CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(method, $"{_baseUrl}{path}") { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);

        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        var rawBody = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            string message;
            try
            {
                var err = JsonSerializer.Deserialize(rawBody, AutomationApiJsonContext.Default.ErrorResponse);
                message = !string.IsNullOrWhiteSpace(err?.Error)
                    ? err.Error
                    : $"Automation API returned HTTP {(int)resp.StatusCode}.";
            }
            catch (JsonException)
            {
                message = $"Automation API returned HTTP {(int)resp.StatusCode}.";
            }

            throw new InvalidOperationException(message);
        }

        var result = JsonSerializer.Deserialize(rawBody, respTypeInfo);
        return result ?? throw new InvalidOperationException("Automation API returned an empty JSON response.");
    }
}
