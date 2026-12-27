using System.Text.Json;
using System.Text.Json.Serialization;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 集中定义本地回环自动化控制 HTTP API 的强类型请求与响应数据传输模型（全部通过源生成 JSON 上下文零反射序列化）。
/// </summary>
public static class AutomationApiModels
{
    /// <summary>
    /// 表示统一错误响应体。
    /// </summary>
    /// <param name="Error">可读错误摘要。</param>
    /// <param name="ExitCode">可选进程退出码（如内核拒绝配置返回 78）。</param>
    public sealed record ErrorResponse(
        [property: JsonPropertyName("error")] string Error,
        [property: JsonPropertyName("exitCode")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExitCode = null);

    /// <summary>
    /// 表示健康检查与服务运行概览响应。
    /// </summary>
    /// <param name="Ok">服务是否健康。</param>
    /// <param name="Version">客户端版本号。</param>
    /// <param name="ProcessId">宿主进程 PID。</param>
    /// <param name="Mode">运行模式（<c>desktop</c> 或 <c>daemon</c>）。</param>
    /// <param name="DataDirectory">当前数据目录。</param>
    /// <param name="KernelReady">是否检测到有效内核。</param>
    /// <param name="KernelVersion">内核版本（若就绪）。</param>
    /// <param name="KernelPath">内核可执行文件路径（若就绪）。</param>
    /// <param name="ActiveSessions">当前活动会话数量。</param>
    /// <param name="HostInstanceNonce">当前活跃宿主实例随机标识（供客户端握手核对）。</param>
    /// <param name="OwnerId">当前活跃宿主归属标识。</param>
    public sealed record HealthResponse(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("version")] string Version,
        [property: JsonPropertyName("processId")] int ProcessId,
        [property: JsonPropertyName("mode")] string Mode,
        [property: JsonPropertyName("dataDirectory")] string DataDirectory,
        [property: JsonPropertyName("kernelReady")] bool KernelReady,
        [property: JsonPropertyName("kernelVersion")] string? KernelVersion,
        [property: JsonPropertyName("kernelPath")] string? KernelPath,
        [property: JsonPropertyName("activeSessions")] int ActiveSessions,
        [property: JsonPropertyName("hostInstanceNonce")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HostInstanceNonce = null,
        [property: JsonPropertyName("ownerId")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OwnerId = null);

    /// <summary>
    /// 表示带实时运行会话信息的环境列表条目。
    /// </summary>
    /// <param name="Profile">环境元数据。</param>
    /// <param name="Running">是否正在运行。</param>
    /// <param name="Session">运行中会话详情（含 CDP 端口与 WebSocket 地址）。</param>
    public sealed record ProfileItemResponse(
        [property: JsonPropertyName("profile")] BrowserProfile Profile,
        [property: JsonPropertyName("running")] bool Running,
        [property: JsonPropertyName("session")] ProfileSessionInfo? Session);

    /// <summary>
    /// 表示环境列表响应。
    /// </summary>
    /// <param name="Profiles">全部环境条目集合。</param>
    public sealed record ProfilesListResponse(
        [property: JsonPropertyName("profiles")] IReadOnlyList<ProfileItemResponse> Profiles);

    /// <summary>
    /// 表示创建环境请求体。
    /// </summary>
    public sealed record CreateProfileRequest
    {
        /// <summary>环境显示名称（必填）。</summary>
        [JsonPropertyName("name")]
        public string Name { get; init; } = string.Empty;

        /// <summary>可选分组名。</summary>
        [JsonPropertyName("groupName")]
        public string? GroupName { get; init; }

        /// <summary>可选关联代理标识。</summary>
        [JsonPropertyName("proxyId")]
        public Guid? ProxyId { get; init; }

        /// <summary>可选备注说明。</summary>
        [JsonPropertyName("notes")]
        public string? Notes { get; init; }

        /// <summary>可选细粒度指纹覆写配置。</summary>
        [JsonPropertyName("fingerprintOverrides")]
        public FingerprintOverrides? FingerprintOverrides { get; init; }

        /// <summary>可选每次启动自动打开的绝对 <c>http(s)://</c> URL 列表。</summary>
        [JsonPropertyName("startupUrls")]
        public IReadOnlyList<string>? StartupUrls { get; init; }

        /// <summary>可选预置书签列表。</summary>
        [JsonPropertyName("bookmarks")]
        public IReadOnlyList<ProfileBookmark>? Bookmarks { get; init; }

        /// <summary>可选该环境隔离挂载的本地已解压扩展目录绝对路径列表。</summary>
        [JsonPropertyName("extensionPaths")]
        public IReadOnlyList<string>? ExtensionPaths { get; init; }

        /// <summary>可选乐观并发版本令牌（仅 <c>PUT /api/v1/profiles/{id}</c> 生效，不匹配时返回 <c>409 Conflict</c>）。</summary>
        [JsonPropertyName("expectedUpdatedAt")]
        public DateTimeOffset? ExpectedUpdatedAt { get; init; }
    }

    /// <summary>表示克隆环境请求体。</summary>
    public sealed record CloneProfileRequest
    {
        /// <summary>可选新环境显示名称（留空时自动追加 <c>(Copy)</c> 后缀）。</summary>
        [JsonPropertyName("name")]
        public string? Name { get; init; }

        /// <summary>是否沿用源环境绑定的上游代理（默认 <see langword="true"/>）。</summary>
        [JsonPropertyName("includeProxy")]
        public bool IncludeProxy { get; init; } = true;
    }

    /// <summary>表示批量换绑上游代理请求体。</summary>
    public sealed record BulkAssignProxyRequest
    {
        /// <summary>待更新的环境标识集合。</summary>
        [JsonPropertyName("profileIds")]
        public IReadOnlyList<Guid> ProfileIds { get; init; } = [];

        /// <summary>目标上游代理标识（<see langword="null"/> 表示批量切回直连）。</summary>
        [JsonPropertyName("proxyId")]
        public Guid? ProxyId { get; init; }
    }

    /// <summary>表示批量修改环境分组请求体。</summary>
    public sealed record BulkAssignGroupRequest
    {
        /// <summary>待更新的环境标识集合。</summary>
        [JsonPropertyName("profileIds")]
        public IReadOnlyList<Guid> ProfileIds { get; init; } = [];

        /// <summary>目标分组名（<see langword="null"/> 或空白表示清除分组）。</summary>
        [JsonPropertyName("groupName")]
        public string? GroupName { get; init; }
    }

    /// <summary>表示批量绑定或清空环境隔离扩展目录请求体。</summary>
    public sealed record BulkAssignExtensionsRequest
    {
        /// <summary>待更新的环境标识集合。</summary>
        [JsonPropertyName("profileIds")]
        public IReadOnlyList<Guid> ProfileIds { get; init; } = [];

        /// <summary>目标本地已解压扩展目录列表（<see langword="null"/> 或空表示清除）。</summary>
        [JsonPropertyName("extensionPaths")]
        public IReadOnlyList<string>? ExtensionPaths { get; init; }
    }

    /// <summary>表示批量更新操作影响行数响应体。</summary>
    /// <param name="UpdatedCount">实际更新的环境行数。</param>
    public sealed record BulkUpdateResponse(
        [property: JsonPropertyName("updatedCount")] int UpdatedCount);

    /// <summary>表示环境与指纹预设模板创建/更新请求体。</summary>
    public sealed record UpsertTemplateRequest
    {
        /// <summary>模板名称（必填）。</summary>
        [JsonPropertyName("name")]
        public string Name { get; init; } = string.Empty;

        /// <summary>可选模板说明。</summary>
        [JsonPropertyName("description")]
        public string? Description { get; init; }

        /// <summary>可选默认分组名。</summary>
        [JsonPropertyName("defaultGroupName")]
        public string? DefaultGroupName { get; init; }

        /// <summary>可选细粒度指纹覆写配置。</summary>
        [JsonPropertyName("fingerprintOverrides")]
        public FingerprintOverrides? FingerprintOverrides { get; init; }

        /// <summary>可选默认启动页 URL 列表。</summary>
        [JsonPropertyName("startupUrls")]
        public IReadOnlyList<string>? StartupUrls { get; init; }

        /// <summary>可选预置书签列表。</summary>
        [JsonPropertyName("bookmarks")]
        public IReadOnlyList<ProfileBookmark>? Bookmarks { get; init; }

        /// <summary>可选模板预置的本地已解压扩展目录绝对路径列表。</summary>
        [JsonPropertyName("extensionPaths")]
        public IReadOnlyList<string>? ExtensionPaths { get; init; }
    }

    /// <summary>表示环境模板列表响应体。</summary>
    /// <param name="Templates">全部模板只读列表。</param>
    public sealed record TemplatesListResponse(
        [property: JsonPropertyName("templates")] IReadOnlyList<ProfileTemplate> Templates);

    /// <summary>表示删除模板响应体。</summary>
    /// <param name="Deleted">是否成功删除。</param>
    public sealed record DeleteTemplateResponse(
        [property: JsonPropertyName("deleted")] bool Deleted);

    /// <summary>表示真实硬件指纹语料库查询响应体。</summary>
    /// <param name="GpuPresets">全部 18 款桌面 GPU 预设。</param>
    /// <param name="Archetypes">全部 14 套市场加权真实硬件档案。</param>
    public sealed record HardwareCorpusResponse(
        [property: JsonPropertyName("gpuPresets")] IReadOnlyList<GpuPreset> GpuPresets,
        [property: JsonPropertyName("archetypes")] IReadOnlyList<HardwareDeviceArchetype> Archetypes);

    /// <summary>表示单条代理健康检测请求体。</summary>
    public sealed record CheckProxyRequest
    {
        /// <summary>可选出口探测地址（未传时遵循当前应用设置）。</summary>
        [JsonPropertyName("lookupUrl")]
        public string? LookupUrl { get; init; }
    }

    /// <summary>表示批量代理健康检测请求体。</summary>
    public sealed record BatchCheckProxiesRequest
    {
        /// <summary>可选限定检测的代理 ID 列表（留空则检测全部代理）。</summary>
        [JsonPropertyName("proxyIds")]
        public IReadOnlyList<Guid>? ProxyIds { get; init; }

        /// <summary>可选出口探测地址。</summary>
        [JsonPropertyName("lookupUrl")]
        public string? LookupUrl { get; init; }

        /// <summary>最大并发度（1..16，默认 4）。</summary>
        [JsonPropertyName("maxConcurrency")]
        public int MaxConcurrency { get; init; } = 4;
    }

    /// <summary>表示批量代理健康检测响应体。</summary>
    /// <param name="Results">各代理健康检测结果列表。</param>
    public sealed record BatchCheckProxiesResponse(
        [property: JsonPropertyName("results")] IReadOnlyList<ProxyHealthCheckResult> Results);

    /// <summary>
    /// 表示删除环境响应体。
    /// </summary>
    /// <param name="Deleted">是否成功删除数据库记录。</param>
    /// <param name="DiskCleanupError">可选磁盘目录清理告警。</param>
    public sealed record DeleteProfileResponse(
        [property: JsonPropertyName("deleted")] bool Deleted,
        [property: JsonPropertyName("diskCleanupError")] string? DiskCleanupError = null);

    /// <summary>
    /// 表示代理列表响应体（脱敏，绝不含代理密码）。
    /// </summary>
    /// <param name="Proxies">代理服务器只读列表。</param>
    public sealed record ProxiesListResponse(
        [property: JsonPropertyName("proxies")] IReadOnlyList<ProxyServer> Proxies);

    /// <summary>
    /// 表示批量导入代理请求体。
    /// </summary>
    public sealed record BatchImportProxiesRequest
    {
        /// <summary>多行代理原始文本。</summary>
        [JsonPropertyName("lines")]
        public string Lines { get; init; } = string.Empty;
    }

    /// <summary>
    /// 表示批量导入代理响应体。
    /// </summary>
    /// <param name="ImportedCount">成功入库数量。</param>
    /// <param name="SkippedCount">因格式错误跳过数量。</param>
    public sealed record BatchImportProxiesResponse(
        [property: JsonPropertyName("importedCount")] int ImportedCount,
        [property: JsonPropertyName("skippedCount")] int SkippedCount);

    /// <summary>
    /// 表示启动隔离环境请求体。
    /// </summary>
    public sealed record LaunchProfileRequest
    {
        /// <summary>可选初始打开的 HTTP/HTTPS 页面地址。</summary>
        [JsonPropertyName("initialUrl")]
        public string? InitialUrl { get; init; }

        /// <summary>是否启用本地回环 CDP（自动化 API 默认为 <see langword="true"/>）。</summary>
        [JsonPropertyName("enableCdp")]
        public bool? EnableCdp { get; init; }

        /// <summary>可选显式本地回环 CDP 端口（<c>0</c> 表示自动分配）。</summary>
        [JsonPropertyName("cdpPort")]
        public int? CdpPort { get; init; }

        /// <summary>是否以无头模式启动。</summary>
        [JsonPropertyName("headless")]
        public bool Headless { get; init; }

        /// <summary>可选本次启动额外打开的绝对 <c>http(s)://</c> 启动页列表。</summary>
        [JsonPropertyName("startupUrls")]
        public IReadOnlyList<string>? StartupUrls { get; init; }

        /// <summary>可选本次启动额外隔离挂载的本地已解压扩展目录绝对路径列表。</summary>
        [JsonPropertyName("extensionPaths")]
        public IReadOnlyList<string>? ExtensionPaths { get; init; }

        /// <summary>是否以 Agent 专属受控模式启动（独立 <c>AgentEgressRelay</c> Kill Switch 与禁 QUIC/PAC）。</summary>
        [JsonPropertyName("agentControlled")]
        public bool AgentControlled { get; init; }

        /// <summary>当 <see cref="AgentControlled"/> 为 <see langword="true"/> 时的可选允许公网域名规则列表。</summary>
        [JsonPropertyName("agentAllowedDomains")]
        public IReadOnlyList<string>? AgentAllowedDomains { get; init; }

        /// <summary>当 <see cref="AgentControlled"/> 为 <see langword="true"/> 时是否显式允许任意公网域名。</summary>
        [JsonPropertyName("allowAnyPublic")]
        public bool AllowAnyPublic { get; init; }

        /// <summary>是否同时挂载零侵入浏览器内置 Agent 侧边栏（形态 2）。</summary>
        [JsonPropertyName("enableAgentSidePanel")]
        public bool EnableAgentSidePanel { get; init; }
    }

    /// <summary>表示一键窗口排布请求体。</summary>
    public sealed record ArrangeWindowsRequest
    {
        /// <summary>排布模式（<c>grid</c>、<c>horizontal</c>、<c>vertical</c> 或 <c>cascade</c>）。</summary>
        [JsonPropertyName("mode")]
        public string? Mode { get; init; }

        /// <summary>可选指定网格列数（1..8）。</summary>
        [JsonPropertyName("columns")]
        public int? Columns { get; init; }

        /// <summary>可选限定参与排布的环境 ID 列表。</summary>
        [JsonPropertyName("profileIds")]
        public IReadOnlyList<Guid>? ProfileIds { get; init; }
    }

    /// <summary>表示按选择器点击元素请求体。</summary>
    public sealed record ClickRequest
    {
        /// <summary>目标元素 CSS 选择器。</summary>
        [JsonPropertyName("selector")]
        public string Selector { get; init; } = string.Empty;

        /// <summary>可选 CDP 目标 ID。</summary>
        [JsonPropertyName("targetId")]
        public string? TargetId { get; init; }
    }

    /// <summary>表示点击元素响应体。</summary>
    /// <param name="TargetId">目标标识。</param>
    /// <param name="X">点击视口 X 坐标。</param>
    /// <param name="Y">点击视口 Y 坐标。</param>
    public sealed record ClickResponse(
        [property: JsonPropertyName("targetId")] string TargetId,
        [property: JsonPropertyName("x")] double X,
        [property: JsonPropertyName("y")] double Y);

    /// <summary>表示向页面输入框键入文本请求体。</summary>
    public sealed record TypeTextRequest
    {
        /// <summary>可选目标输入框 CSS 选择器（为空时输入当前焦点）。</summary>
        [JsonPropertyName("selector")]
        public string? Selector { get; init; }

        /// <summary>待输入的文本。</summary>
        [JsonPropertyName("text")]
        public string Text { get; init; } = string.Empty;

        /// <summary>是否先清空原值。</summary>
        [JsonPropertyName("clearFirst")]
        public bool ClearFirst { get; init; }

        /// <summary>输入结束后是否按回车键。</summary>
        [JsonPropertyName("pressEnter")]
        public bool PressEnter { get; init; }

        /// <summary>可选 CDP 目标 ID。</summary>
        [JsonPropertyName("targetId")]
        public string? TargetId { get; init; }
    }

    /// <summary>表示等待元素选择器请求体。</summary>
    public sealed record WaitForSelectorRequest
    {
        /// <summary>CSS 选择器。</summary>
        [JsonPropertyName("selector")]
        public string Selector { get; init; } = string.Empty;

        /// <summary>超时毫秒数（100..60000，默认 10000）。</summary>
        [JsonPropertyName("timeoutMs")]
        public int TimeoutMs { get; init; } = 10000;

        /// <summary>是否要求元素可见（默认 <see langword="true"/>）。</summary>
        [JsonPropertyName("visible")]
        public bool Visible { get; init; } = true;

        /// <summary>可选 CDP 目标 ID。</summary>
        [JsonPropertyName("targetId")]
        public string? TargetId { get; init; }
    }

    /// <summary>表示等待元素选择器响应体。</summary>
    /// <param name="Found">是否命中目标元素。</param>
    /// <param name="TargetId">目标标识。</param>
    /// <param name="ElapsedMs">耗时毫秒数。</param>
    public sealed record WaitForSelectorResponse(
        [property: JsonPropertyName("found")] bool Found,
        [property: JsonPropertyName("targetId")] string TargetId,
        [property: JsonPropertyName("elapsedMs")] int ElapsedMs);

    /// <summary>表示滚轮滚动页面请求体。</summary>
    public sealed record ScrollRequest
    {
        /// <summary>水平滚动像素增量。</summary>
        [JsonPropertyName("deltaX")]
        public double DeltaX { get; init; }

        /// <summary>垂直滚动像素增量。</summary>
        [JsonPropertyName("deltaY")]
        public double DeltaY { get; init; }

        /// <summary>可选目标元素 CSS 选择器。</summary>
        [JsonPropertyName("selector")]
        public string? Selector { get; init; }

        /// <summary>可选 CDP 目标 ID。</summary>
        [JsonPropertyName("targetId")]
        public string? TargetId { get; init; }
    }

    /// <summary>表示单目标页面动作完成响应体。</summary>
    /// <param name="Ok">动作是否完成。</param>
    /// <param name="TargetId">目标标识。</param>
    public sealed record ActionTargetResponse(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("targetId")] string TargetId);

    /// <summary>表示启动多窗口受控 CDP 同步器请求体。</summary>
    public sealed record StartWindowSyncRequest
    {
        /// <summary>主控运行中环境标识。</summary>
        [JsonPropertyName("masterProfileId")]
        public Guid MasterProfileId { get; init; }

        /// <summary>从属环境标识列表。</summary>
        [JsonPropertyName("followerProfileIds")]
        public IReadOnlyList<Guid> FollowerProfileIds { get; init; } = [];

        /// <summary>拟人随机延迟下限（毫秒，默认 20）。</summary>
        [JsonPropertyName("jitterMinMs")]
        public int JitterMinMs { get; init; } = 20;

        /// <summary>拟人随机延迟上限（毫秒，默认 120）。</summary>
        [JsonPropertyName("jitterMaxMs")]
        public int JitterMaxMs { get; init; } = 120;
    }

    /// <summary>表示显式广播多窗口同步动作请求体。</summary>
    public sealed record BroadcastWindowSyncRequest
    {
        /// <summary>同步动作对象。</summary>
        [JsonPropertyName("action")]
        public WindowSyncAction? Action { get; init; }

        /// <summary>是否同时在主控窗口执行（默认 <see langword="true"/>）。</summary>
        [JsonPropertyName("includeMaster")]
        public bool IncludeMaster { get; init; } = true;
    }

    /// <summary>
    /// 表示活动会话列表响应体。
    /// </summary>
    /// <param name="Sessions">活动会话快照列表。</param>
    public sealed record SessionsListResponse(
        [property: JsonPropertyName("sessions")] IReadOnlyList<ProfileSessionInfo> Sessions);

    /// <summary>
    /// 表示按会话实例条件停止环境的请求体。
    /// </summary>
    public sealed record StopProfileRequest
    {
        /// <summary>可选期望匹配的会话实例标识（设置时仅在该会话实例仍为当前活动会话时才停机）。</summary>
        [JsonPropertyName("expectedSessionId")]
        public Guid? ExpectedSessionId { get; init; }
    }

    /// <summary>
    /// 表示停止会话响应体。
    /// </summary>
    /// <param name="Stopped">是否已确认停止。</param>
    /// <param name="Status">可选细粒度停机状态（<c>stopped</c>、<c>not_running</c>、<c>session_mismatch</c>、<c>failed</c>）。</param>
    /// <param name="Error">停机失败或会话不匹配时的可读错误说明。</param>
    public sealed record StopSessionResponse(
        [property: JsonPropertyName("stopped")] bool Stopped,
        [property: JsonPropertyName("status")] string? Status = null,
        [property: JsonPropertyName("error")] string? Error = null);

    /// <summary>
    /// 表示目标列表响应体。
    /// </summary>
    /// <param name="Targets">当前页面/Worker 目标列表。</param>
    public sealed record TargetsListResponse(
        [property: JsonPropertyName("targets")] IReadOnlyList<CdpTargetInfo> Targets);

    /// <summary>
    /// 表示 Cookie 导入结果响应体（脱敏，不回显任何 Cookie 值）。
    /// </summary>
    /// <param name="ImportedCount">成功提交导入数量。</param>
    /// <param name="SkippedCount">因格式无效被跳过数量。</param>
    /// <param name="Errors">脱敏错误列表。</param>
    public sealed record CookieImportResponse(
        [property: JsonPropertyName("importedCount")] int ImportedCount,
        [property: JsonPropertyName("skippedCount")] int SkippedCount,
        [property: JsonPropertyName("errors")] IReadOnlyList<CookieImportError> Errors);

    /// <summary>
    /// 表示页面导航请求体。
    /// </summary>
    public sealed record NavigateRequest
    {
        /// <summary>目标页面地址。</summary>
        [JsonPropertyName("url")]
        public string Url { get; init; } = string.Empty;

        /// <summary>可选指定 CDP 目标 ID。</summary>
        [JsonPropertyName("targetId")]
        public string? TargetId { get; init; }
    }

    /// <summary>
    /// 表示页面导航响应体。
    /// </summary>
    /// <param name="TargetId">实际导航的目标标识。</param>
    /// <param name="FrameId">主帧标识。</param>
    /// <param name="ErrorText">可选导航错误文本。</param>
    public sealed record NavigateResponse(
        [property: JsonPropertyName("targetId")] string TargetId,
        [property: JsonPropertyName("frameId")] string FrameId,
        [property: JsonPropertyName("errorText")] string? ErrorText);

    /// <summary>
    /// 表示页面结构化观测请求体。
    /// </summary>
    public sealed record ObserveRequest
    {
        /// <summary>可选指定 CDP 目标 ID。</summary>
        [JsonPropertyName("targetId")]
        public string? TargetId { get; init; }

        /// <summary>是否同时捕获 PNG 截图（Base64）。</summary>
        [JsonPropertyName("includeScreenshot")]
        public bool IncludeScreenshot { get; init; }
    }

    /// <summary>
    /// 表示 JS 表达式求值请求体。
    /// </summary>
    public sealed record EvalRequest
    {
        /// <summary>待执行的 JavaScript 表达式。</summary>
        [JsonPropertyName("expression")]
        public string Expression { get; init; } = string.Empty;

        /// <summary>可选目标 ID。</summary>
        [JsonPropertyName("targetId")]
        public string? TargetId { get; init; }

        /// <summary>是否等待 Promise 解析完成（默认 <see langword="true"/>）。</summary>
        [JsonPropertyName("awaitPromise")]
        public bool AwaitPromise { get; init; } = true;
    }

    /// <summary>
    /// 表示 JS 表达式求值响应体。
    /// </summary>
    /// <param name="TargetId">执行目标标识。</param>
    /// <param name="Value">按值返回的 JSON 结果。</param>
    public sealed record EvalResponse(
        [property: JsonPropertyName("targetId")] string TargetId,
        [property: JsonPropertyName("value")] JsonElement Value);

    /// <summary>
    /// 表示页面截图请求体。
    /// </summary>
    public sealed record ScreenshotRequest
    {
        /// <summary>可选目标 ID。</summary>
        [JsonPropertyName("targetId")]
        public string? TargetId { get; init; }

        /// <summary>是否整页截图。</summary>
        [JsonPropertyName("fullPage")]
        public bool FullPage { get; init; }
    }

    /// <summary>
    /// 表示页面截图响应体。
    /// </summary>
    /// <param name="TargetId">目标标识。</param>
    /// <param name="Format">图片格式（固定 <c>png</c>）。</param>
    /// <param name="DataBase64">Base64 编码的 PNG 数据。</param>
    public sealed record ScreenshotResponse(
        [property: JsonPropertyName("targetId")] string TargetId,
        [property: JsonPropertyName("format")] string Format,
        [property: JsonPropertyName("dataBase64")] string DataBase64);

    /// <summary>
    /// 表示原始 CDP 命令透传请求体。
    /// </summary>
    public sealed record CdpCommandRequest
    {
        /// <summary>CDP 方法名（如 <c>Browser.getVersion</c> 或 <c>Page.reload</c>）。</summary>
        [JsonPropertyName("method")]
        public string Method { get; init; } = string.Empty;

        /// <summary>可选参数对象。</summary>
        [JsonPropertyName("params")]
        public JsonElement? Params { get; init; }

        /// <summary>可选目标 ID（设置时路由到该目标的页面 WebSocket，否则发送到浏览器级 WebSocket）。</summary>
        [JsonPropertyName("targetId")]
        public string? TargetId { get; init; }

        /// <summary>目标作用域（<c>browser</c> 或 <c>page</c>；当 <see cref="TargetId"/> 为空且设为 <c>page</c> 时自动选取首个页面）。</summary>
        [JsonPropertyName("scope")]
        public string? Scope { get; init; }
    }

    /// <summary>
    /// 表示原始 CDP 命令透传响应体。
    /// </summary>
    /// <param name="Method">已执行的方法名。</param>
    /// <param name="Result">CDP 返回结果对象。</param>
    public sealed record CdpCommandResponse(
        [property: JsonPropertyName("method")] string Method,
        [property: JsonPropertyName("result")] JsonElement Result);

    /// <summary>
    /// 表示向宿主申请短效进程级 HMAC 能力令牌的请求体（签发 Tier 3 必须同时通过独立本地管理员凭证校验）。
    /// </summary>
    public sealed record IssueCapabilityRequest
    {
        /// <summary>目标浏览器环境标识。</summary>
        [JsonPropertyName("profileId")]
        public Guid? ProfileId { get; init; }

        /// <summary>目标受众通道（仅允许 <c>api</c> 或 <c>mcp</c>）。</summary>
        [JsonPropertyName("audience")]
        public string Audience { get; init; } = "api";

        /// <summary>请求的最高工具安全等级（<c>tier0</c>/<c>tier1</c>/<c>tier2</c>/<c>tier3</c>）。</summary>
        [JsonPropertyName("maxTier")]
        public string MaxTier { get; init; } = "tier1";

        /// <summary>是否请求交互式管理员授权（仅 Tier 3 且携带有效管理员凭证时允许）。</summary>
        [JsonPropertyName("interactiveAuthorized")]
        public bool InteractiveAuthorized { get; init; }

        /// <summary>期望有效期秒数（5..300，默认 60）。</summary>
        [JsonPropertyName("ttlSeconds")]
        public int TtlSeconds { get; init; } = 60;
    }

    /// <summary>
    /// 表示宿主签发的短效进程级 HMAC 能力令牌响应体。
    /// </summary>
    /// <param name="Token">已签名的 HMAC 能力令牌。</param>
    /// <param name="ExpiresAtUtc">过期 UTC 时间。</param>
    /// <param name="HostInstanceNonce">签发宿主实例 Nonce。</param>
    /// <param name="OwnerId">签发宿主归属标识。</param>
    /// <param name="SessionGeneration">绑定的会话代次。</param>
    /// <param name="RelayIdentity">绑定的中继身份标识（若目标为 Agent 受控会话）。</param>
    public sealed record IssueCapabilityResponse(
        [property: JsonPropertyName("token")] string Token,
        [property: JsonPropertyName("expiresAtUtc")] DateTimeOffset ExpiresAtUtc,
        [property: JsonPropertyName("hostInstanceNonce")] string HostInstanceNonce,
        [property: JsonPropertyName("ownerId")] string OwnerId,
        [property: JsonPropertyName("sessionGeneration")] long SessionGeneration,
        [property: JsonPropertyName("relayIdentity")] string? RelayIdentity = null);

    /// <summary>
    /// 表示通过宿主统一 <c>BrowserToolRuntime</c> 与真实 <c>AgentRelayKillSwitch</c> 执行单环境 Agent 任务的 API 请求体。
    /// </summary>
    public sealed record AgentRunApiRequest
    {
        /// <summary>目标环境标识。</summary>
        [JsonPropertyName("profileId")]
        public Guid ProfileId { get; init; }

        /// <summary>目标 AI 模型 Provider 标识。</summary>
        [JsonPropertyName("providerId")]
        public Guid ProviderId { get; init; }

        /// <summary>自然语言目标描述。</summary>
        [JsonPropertyName("goal")]
        public string Goal { get; init; } = string.Empty;

        /// <summary>显式允许访问的域名规则列表。</summary>
        [JsonPropertyName("allowedDomains")]
        public IReadOnlyList<string>? AllowedDomains { get; init; }

        /// <summary>是否显式允许访问任意公网域名。</summary>
        [JsonPropertyName("allowAnyPublic")]
        public bool AllowAnyPublic { get; init; }

        /// <summary>可选最大步骤预算覆盖。</summary>
        [JsonPropertyName("maxSteps")]
        public int? MaxSteps { get; init; }

        /// <summary>环境未运行时是否自动以 Agent 受控模式启动。</summary>
        [JsonPropertyName("autoLaunchIfStopped")]
        public bool AutoLaunchIfStopped { get; init; }

        /// <summary>自动启动时是否使用无头模式。</summary>
        [JsonPropertyName("headless")]
        public bool Headless { get; init; }

        /// <summary>自动启动时是否挂载零侵入 Side Panel（形态 2）。</summary>
        [JsonPropertyName("enableSidePanel")]
        public bool EnableSidePanel { get; init; }
    }

    /// <summary>
    /// 表示通过宿主统一 Coordinator（<c>depth=1</c>）与真实 <c>AgentRelayKillSwitch</c> 执行多环境批量 Agent 任务的 API 请求体。
    /// </summary>
    public sealed record AgentBatchApiRequest
    {
        /// <summary>参与批量执行的隔离环境标识列表。</summary>
        [JsonPropertyName("profileIds")]
        public IReadOnlyList<Guid> ProfileIds { get; init; } = [];

        /// <summary>目标 AI 模型 Provider 标识。</summary>
        [JsonPropertyName("providerId")]
        public Guid ProviderId { get; init; }

        /// <summary>自然语言目标描述。</summary>
        [JsonPropertyName("goal")]
        public string Goal { get; init; } = string.Empty;

        /// <summary>显式允许访问的域名规则列表。</summary>
        [JsonPropertyName("allowedDomains")]
        public IReadOnlyList<string>? AllowedDomains { get; init; }

        /// <summary>是否显式允许访问任意公网域名。</summary>
        [JsonPropertyName("allowAnyPublic")]
        public bool AllowAnyPublic { get; init; }

        /// <summary>最大并发环境数（1..4，默认 2）。</summary>
        [JsonPropertyName("maxConcurrency")]
        public int MaxConcurrency { get; init; } = 2;

        /// <summary>可选单环境最大步骤预算覆盖。</summary>
        [JsonPropertyName("maxSteps")]
        public int? MaxSteps { get; init; }

        /// <summary>环境未运行时是否自动以 Agent 受控模式启动。</summary>
        [JsonPropertyName("autoLaunchIfStopped")]
        public bool AutoLaunchIfStopped { get; init; }

        /// <summary>自动启动时是否使用无头模式。</summary>
        [JsonPropertyName("headless")]
        public bool Headless { get; init; }
    }
}
