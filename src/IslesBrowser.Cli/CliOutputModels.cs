using System.Text.Json.Serialization;

namespace IslesBrowser.Cli;

/// <summary>
/// 集中定义 CLI 命令结构化 JSON 输出与 MCP JSON-RPC 辅助模型（全部经源生成上下文序列化）。
/// </summary>
public static class CliOutputModels
{
    /// <summary>
    /// 表示 <c>isles diagnose</c> 诊断报告输出。
    /// </summary>
    /// <param name="Ok">核心运行环境与内核是否就绪。</param>
    /// <param name="DataDirectory">当前生效数据根目录。</param>
    /// <param name="DatabasePath">本地 SQLite 数据库路径。</param>
    /// <param name="KernelReady">是否定位到有效 Chromium 内核。</param>
    /// <param name="KernelVersion">内核版本。</param>
    /// <param name="KernelCodec">内核编解码配置。</param>
    /// <param name="KernelPath">内核可执行文件路径。</param>
    /// <param name="DaemonRunning">本机自动化 API 守护进程是否存活。</param>
    /// <param name="DaemonBaseUrl">存活守护进程回环基础地址。</param>
    /// <param name="DaemonProcessId">存活守护进程 PID。</param>
    /// <param name="ProfileCount">本机隔离环境总数。</param>
    /// <param name="ProxyCount">本机代理池总数。</param>
    /// <param name="ActiveSessions">当前活动会话总数。</param>
    public sealed record DiagnoseResult(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("dataDirectory")] string DataDirectory,
        [property: JsonPropertyName("databasePath")] string DatabasePath,
        [property: JsonPropertyName("kernelReady")] bool KernelReady,
        [property: JsonPropertyName("kernelVersion")] string? KernelVersion,
        [property: JsonPropertyName("kernelCodec")] string? KernelCodec,
        [property: JsonPropertyName("kernelPath")] string? KernelPath,
        [property: JsonPropertyName("daemonRunning")] bool DaemonRunning,
        [property: JsonPropertyName("daemonBaseUrl")] string? DaemonBaseUrl,
        [property: JsonPropertyName("daemonProcessId")] int? DaemonProcessId,
        [property: JsonPropertyName("profileCount")] int ProfileCount,
        [property: JsonPropertyName("proxyCount")] int ProxyCount,
        [property: JsonPropertyName("activeSessions")] int ActiveSessions);

    /// <summary>
    /// 表示 <c>isles serve</c> 启动就绪通知（不含明文鉴权令牌，指向本地发现文件）。
    /// </summary>
    /// <param name="Ready">服务是否已就绪。</param>
    /// <param name="BaseUrl">本地回环 API 基础地址。</param>
    /// <param name="Port">监听回环端口。</param>
    /// <param name="ProcessId">当前守护进程 PID。</param>
    /// <param name="DiscoveryFile">运行时发现文件绝对路径。</param>
    public sealed record ServeReadyResult(
        [property: JsonPropertyName("ready")] bool Ready,
        [property: JsonPropertyName("baseUrl")] string BaseUrl,
        [property: JsonPropertyName("port")] int Port,
        [property: JsonPropertyName("processId")] int ProcessId,
        [property: JsonPropertyName("discoveryFile")] string DiscoveryFile);

    /// <summary>
    /// 表示截图保存到文件后的结果摘要。
    /// </summary>
    /// <param name="TargetId">被截图的 CDP 目标标识。</param>
    /// <param name="OutputPath">PNG 文件保存路径。</param>
    /// <param name="Bytes">文件字节大小。</param>
    public sealed record ScreenshotFileResult(
        [property: JsonPropertyName("targetId")] string TargetId,
        [property: JsonPropertyName("outputPath")] string OutputPath,
        [property: JsonPropertyName("bytes")] int Bytes);

    /// <summary>
    /// 表示 Cookie 导出至磁盘文件后的摘要。
    /// </summary>
    /// <param name="ProfileId">来源环境标识。</param>
    /// <param name="CookieCount">导出的 Cookie 数量。</param>
    /// <param name="OutputPath">导出文件路径。</param>
    public sealed record CookieExportFileResult(
        [property: JsonPropertyName("profileId")] Guid ProfileId,
        [property: JsonPropertyName("cookieCount")] int CookieCount,
        [property: JsonPropertyName("outputPath")] string OutputPath);

    /// <summary>
    /// 表示 <c>isles batch run</c> 中单个隔离环境的脚本执行结果。
    /// </summary>
    /// <param name="ProfileId">环境标识。</param>
    /// <param name="ProfileName">环境显示名称。</param>
    /// <param name="ExitCode">子脚本进程退出码。</param>
    /// <param name="Succeeded">是否以 0 退出码成功完成。</param>
    /// <param name="DurationMs">本次执行耗时（毫秒）。</param>
    /// <param name="ArtifactsDirectory">该环境独立产物输出目录。</param>
    /// <param name="Error">可选错误摘要。</param>
    public sealed record BatchRunProfileResult(
        [property: JsonPropertyName("profileId")] Guid ProfileId,
        [property: JsonPropertyName("profileName")] string ProfileName,
        [property: JsonPropertyName("exitCode")] int ExitCode,
        [property: JsonPropertyName("succeeded")] bool Succeeded,
        [property: JsonPropertyName("durationMs")] long DurationMs,
        [property: JsonPropertyName("artifactsDirectory")] string ArtifactsDirectory,
        [property: JsonPropertyName("error")] string? Error = null);

    /// <summary>
    /// 表示 <c>isles batch run</c> 批量自动化执行的汇总报告。
    /// </summary>
    /// <param name="ScriptPath">执行的自动化脚本绝对路径。</param>
    /// <param name="TotalProfiles">参与批量执行的环境总数。</param>
    /// <param name="SucceededCount">成功环境数。</param>
    /// <param name="FailedCount">失败环境数。</param>
    /// <param name="Concurrency">最大并发度。</param>
    /// <param name="DurationMs">整体总耗时（毫秒）。</param>
    /// <param name="ReportPath">可选 JSON 汇总报告输出路径。</param>
    /// <param name="MarkdownPath">可选 Markdown 汇总表格输出路径。</param>
    /// <param name="Results">各环境明细结果列表。</param>
    public sealed record BatchRunSummary(
        [property: JsonPropertyName("scriptPath")] string ScriptPath,
        [property: JsonPropertyName("totalProfiles")] int TotalProfiles,
        [property: JsonPropertyName("succeededCount")] int SucceededCount,
        [property: JsonPropertyName("failedCount")] int FailedCount,
        [property: JsonPropertyName("concurrency")] int Concurrency,
        [property: JsonPropertyName("durationMs")] long DurationMs,
        [property: JsonPropertyName("reportPath")] string? ReportPath,
        [property: JsonPropertyName("markdownPath")] string? MarkdownPath,
        [property: JsonPropertyName("results")] IReadOnlyList<BatchRunProfileResult> Results);
}
