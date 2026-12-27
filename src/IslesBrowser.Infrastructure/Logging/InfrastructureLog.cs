using IslesBrowser.Core.Proxies;
using Microsoft.Extensions.Logging;

namespace IslesBrowser.Infrastructure.Logging;

/// <summary>
/// 基于 .NET 源生成器的基础设施层高性能脱敏日志消息定义（零装箱、NativeAOT 兼容，严禁输出密码与密钥）。
/// </summary>
internal static partial class InfrastructureLog
{
    /// <summary>
    /// 记录已删除环境磁盘隔离目录。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境唯一标识。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted local profile data directory for profile {ProfileId}")]
    public static partial void ProfileDataDeleted(ILogger logger, Guid profileId);

    /// <summary>
    /// 记录清理临时密钥文件失败告警。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="tempPath">临时文件路径。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to clean up temporary key file '{TempPath}'")]
    public static partial void TempKeyCleanupFailed(ILogger logger, Exception exception, string tempPath);

    /// <summary>
    /// 记录检测到损坏配置文件并准备备份恢复默认。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">JSON 解析异常。</param>
    /// <param name="settingsPath">配置文件路径。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Corrupt settings file detected at '{SettingsPath}'; backing up and restoring defaults")]
    public static partial void CorruptSettingsDetected(ILogger logger, Exception exception, string settingsPath);

    /// <summary>
    /// 记录改名备份损坏配置文件失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">IO 异常。</param>
    /// <param name="settingsPath">配置文件路径。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to rename corrupt settings file '{SettingsPath}'")]
    public static partial void CorruptSettingsBackupFailed(ILogger logger, Exception exception, string settingsPath);

    /// <summary>
    /// 记录代理中继停机等待在途客户端连接超时。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="count">未完成连接数。</param>
    /// <param name="port">本地中继端口。</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "Timed out draining {Count} active SOCKS5 relay client task(s) on port {Port}")]
    public static partial void RelayDrainTimedOut(ILogger logger, int count, int port);

    /// <summary>
    /// 记录上游代理隧道建立失败（脱敏，不含凭据、用户访问目标主机或上游原始响应正文）。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="protocol">上游代理协议。</param>
    /// <param name="errorType">失败异常类型名。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Upstream {Protocol} proxy tunnel negotiation failed ({ErrorType})")]
    public static partial void RelayUpstreamFailed(ILogger logger, ProxyProtocol protocol, string errorType);

    /// <summary>
    /// 记录启动中止（绑定的代理不存在）。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境唯一标识。</param>
    /// <param name="proxyId">缺失代理标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Launch aborted for profile {ProfileId}: bound proxy {ProxyId} not found")]
    public static partial void LaunchBoundProxyMissing(ILogger logger, Guid profileId, Guid proxyId);

    /// <summary>
    /// 记录指纹配置预检失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境唯一标识。</param>
    /// <param name="error">预检错误原因。</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Fingerprint pre-flight validation failed for profile {ProfileId}: {Error}")]
    public static partial void FingerprintValidationFailed(ILogger logger, Guid profileId, string? error);

    /// <summary>
    /// 记录内核进程早期退出。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境唯一标识。</param>
    /// <param name="exitCode">进程退出码。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Kernel process for profile {ProfileId} exited early with code {ExitCode}")]
    public static partial void KernelExitedEarly(ILogger logger, Guid profileId, int exitCode);

    /// <summary>
    /// 记录环境启动成功。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境唯一标识。</param>
    /// <param name="pid">浏览器进程 PID。</param>
    /// <param name="kernelVersion">内核版本。</param>
    /// <param name="timezone">生效时区。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Launched profile {ProfileId} (PID {Pid}, Kernel {KernelVersion}, Timezone {Timezone})")]
    public static partial void ProfileLaunched(ILogger logger, Guid profileId, int pid, string kernelVersion, string timezone);

    /// <summary>
    /// 记录环境启动异常失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="profileId">环境唯一标识。</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to launch profile {ProfileId}")]
    public static partial void ProfileLaunchFailed(ILogger logger, Exception exception, Guid profileId);

    /// <summary>
    /// 记录未能终止仍在运行的受管进程。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="pid">进程 PID。</param>
    /// <param name="profileId">环境唯一标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to terminate running process {Pid} for profile {ProfileId}; session remains tracked")]
    public static partial void ProfileTerminateFailed(ILogger logger, int pid, Guid profileId);

    /// <summary>
    /// 记录环境已手动停止。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境唯一标识。</param>
    /// <param name="pid">进程 PID。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Stopped profile {ProfileId} (PID {Pid})")]
    public static partial void ProfileStopped(ILogger logger, Guid profileId, int pid);

    /// <summary>
    /// 记录释放管理器时关闭受管会话异常。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="profileId">环境唯一标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Error while shutting down profile {ProfileId} during manager disposal")]
    public static partial void DisposalShutdownError(ILogger logger, Exception exception, Guid profileId);

    /// <summary>
    /// 记录浏览器主进程自行退出。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境唯一标识。</param>
    /// <param name="pid">进程 PID。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Profile {ProfileId} (PID {Pid}) exited")]
    public static partial void ProfileExited(ILogger logger, Guid profileId, int pid);

    /// <summary>
    /// 记录后台释放已退出会话资源时发生异常。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="profileId">环境唯一标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Error disposing exited session for profile {ProfileId}")]
    public static partial void ExitedSessionDisposeError(ILogger logger, Exception exception, Guid profileId);

    /// <summary>
    /// 记录启动清理阶段终止未移交内核进程失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to terminate unhanded kernel process during launch cleanup")]
    public static partial void CleanupKillFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录启动清理阶段释放中继失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to dispose local SOCKS5 relay during launch cleanup")]
    public static partial void CleanupRelayFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录强杀进程树失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="profileId">环境唯一标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Kill(entireProcessTree: true) failed for profile {ProfileId}")]
    public static partial void KillProcessFailed(ILogger logger, Exception exception, Guid profileId);

    /// <summary>
    /// 记录批量导入代理单条失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="host">代理主机。</param>
    /// <param name="port">代理端口。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Batch proxy import failed for endpoint {Host}:{Port}")]
    public static partial void BatchProxyImportFailed(ILogger logger, Exception exception, string host, int port);

    /// <summary>
    /// 记录已导出工作区加密备份。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileCount">环境数量。</param>
    /// <param name="proxyCount">代理数量。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Exported encrypted workspace backup ({ProfileCount} profiles, {ProxyCount} proxies)")]
    public static partial void BackupExported(ILogger logger, int profileCount, int proxyCount);

    /// <summary>
    /// 记录已原子导入工作区加密备份。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileCount">环境数量。</param>
    /// <param name="proxyCount">代理数量。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Atomically imported encrypted workspace backup ({ProfileCount} profiles, {ProxyCount} proxies)")]
    public static partial void BackupImported(ILogger logger, int profileCount, int proxyCount);

    /// <summary>
    /// 记录出口查询缺失信息后改用代理最近一次已知出口信息。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境唯一标识。</param>
    /// <param name="checkedAt">已知出口信息的检测时间。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Egress lookup was incomplete for profile {ProfileId}; using the proxy's last known exit data from {CheckedAt}")]
    public static partial void EgressFallbackUsed(ILogger logger, Guid profileId, DateTimeOffset checkedAt);

    /// <summary>
    /// 记录出口地区未知而中止或以默认地区启动。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境唯一标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Exit region is unknown for profile {ProfileId}")]
    public static partial void EgressRegionUnknown(ILogger logger, Guid profileId);

    /// <summary>
    /// 记录保存代理出口快照失败（不影响启动）。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="proxyId">代理唯一标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to store the exit data of proxy {ProxyId}")]
    public static partial void ProxyEgressSaveFailed(ILogger logger, Exception exception, Guid proxyId);

    /// <summary>
    /// 记录等待本地回环 CDP 调试端点就绪超时。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境唯一标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Timed out waiting for local CDP endpoint for profile {ProfileId}")]
    public static partial void CdpDiscoveryTimedOut(ILogger logger, Guid profileId);

    /// <summary>
    /// 记录本地自动化控制 HTTP API 服务已启动（不含敏感鉴权令牌）。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="port">监听回环端口。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Local automation HTTP API listening on 127.0.0.1:{Port}")]
    public static partial void AutomationApiStarted(ILogger logger, int port);

    /// <summary>
    /// 记录本地自动化控制 HTTP API 服务已停止。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="port">原监听回环端口。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Stopped local automation HTTP API on 127.0.0.1:{Port}")]
    public static partial void AutomationApiStopped(ILogger logger, int port);

    /// <summary>
    /// 记录删除自动化 API 发现文件失败告警。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to remove automation discovery file during shutdown")]
    public static partial void AutomationDiscoveryCleanupFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录因现有 <c>Default/Bookmarks</c> 文件损坏或不可访问而跳过预置书签写入（Fail-Closed 保留原文件）。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="profileId">环境唯一标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipped seeding preset bookmarks for profile {ProfileId} to preserve existing Bookmarks file")]
    public static partial void BookmarksSeedSkipped(ILogger logger, Exception exception, Guid profileId);

    /// <summary>
    /// 记录初始窗口位置写入失败；浏览器将使用自身默认窗口大小。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="profileId">环境唯一标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not write the initial window placement for profile {ProfileId}; the browser default size is used")]
    public static partial void WindowPlacementSeedSkipped(ILogger logger, Exception exception, Guid profileId);

    /// <summary>
    /// 记录多窗口同步器因单字段超长或单轮 UTF-8 字节预算超限而丢弃主控页面事件（不记录原始文本或 URL）。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="reason">受控丢弃原因标识。</param>
    /// <param name="payloadBytes">估算 UTF-8 字节数。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped oversized window sync mirror event ({Reason}, {PayloadBytes} bytes)")]
    public static partial void WindowSyncEventDropped(ILogger logger, string reason, int payloadBytes);

    /// <summary>
    /// 记录多窗口同步中单个窗口超时未响应；其他窗口继续同步。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境唯一标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Window sync paused for unresponsive profile {ProfileId}; other windows keep syncing")]
    public static partial void WindowSyncWindowUnresponsive(ILogger logger, Guid profileId);

    /// <summary>
    /// 记录此前无响应的从属窗口已恢复并重新加入同步。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境唯一标识。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Window sync resumed for profile {ProfileId}")]
    public static partial void WindowSyncWindowRecovered(ILogger logger, Guid profileId);

    /// <summary>
    /// 记录本机定时自动化任务后台触发失败告警。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="scheduleId">定时任务标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduled automation task {ScheduleId} failed during background execution")]
    public static partial void AutomationScheduleRunFailed(ILogger logger, Exception exception, Guid scheduleId);

    /// <summary>
    /// 记录本机定时自动化调度循环轮询仓储时发生可恢复异常（循环将保持存活并在下一周期重试）。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Automation schedule background poll encountered a recoverable error; retrying on next tick")]
    public static partial void AutomationSchedulerPollFailed(ILogger logger, Exception exception);
}
