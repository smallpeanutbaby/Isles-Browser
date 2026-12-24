using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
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
