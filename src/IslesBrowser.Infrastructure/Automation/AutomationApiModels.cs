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
    public sealed record HealthResponse(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("version")] string Version,
        [property: JsonPropertyName("processId")] int ProcessId,
        [property: JsonPropertyName("mode")] string Mode,
        [property: JsonPropertyName("dataDirectory")] string DataDirectory,
        [property: JsonPropertyName("kernelReady")] bool KernelReady,
        [property: JsonPropertyName("kernelVersion")] string? KernelVersion,
        [property: JsonPropertyName("kernelPath")] string? KernelPath,
        [property: JsonPropertyName("activeSessions")] int ActiveSessions);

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

        /// <summary>可选乐观并发版本令牌（仅 <c>PUT /api/v1/profiles/{id}</c> 生效，不匹配时返回 <c>409 Conflict</c>）。</summary>
        [JsonPropertyName("expectedUpdatedAt")]
        public DateTimeOffset? ExpectedUpdatedAt { get; init; }
    }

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
}
