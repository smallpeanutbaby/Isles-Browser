using IslesBrowser.Core.Proxies;
using Microsoft.Extensions.Logging;

namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 基于 .NET 源生成器的桌面表现层高性能脱敏日志消息定义（零装箱、NativeAOT 兼容）。
/// </summary>
internal static partial class DesktopLog
{
    /// <summary>
    /// 记录新建浏览器环境。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境标识。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Created browser profile {ProfileId}")]
    public static partial void ProfileCreated(ILogger logger, Guid profileId);

    /// <summary>
    /// 记录更新浏览器环境基础信息与自定义指纹微调配置。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境标识。</param>
    /// <param name="hasCustomFingerprint">是否包含非空自定义指纹覆写。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Updated browser profile {ProfileId} (customFingerprint={HasCustomFingerprint})")]
    public static partial void ProfileUpdated(ILogger logger, Guid profileId, bool hasCustomFingerprint);

    /// <summary>
    /// 记录删除环境记录后磁盘目录清理失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">IO 异常。</param>
    /// <param name="profileId">环境标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleted database row for profile {ProfileId}, but disk cleanup failed")]
    public static partial void ProfileDiskCleanupFailed(ILogger logger, Exception exception, Guid profileId);

    /// <summary>
    /// 记录已删除浏览器环境。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="profileId">环境标识。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted browser profile {ProfileId}")]
    public static partial void ProfileDeleted(ILogger logger, Guid profileId);

    /// <summary>
    /// 记录新增上游代理。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="proxyId">代理标识。</param>
    /// <param name="protocol">代理协议。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Created upstream proxy {ProxyId} ({Protocol})")]
    public static partial void ProxyCreated(ILogger logger, Guid proxyId, ProxyProtocol protocol);

    /// <summary>
    /// 记录已删除上游代理。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="proxyId">代理标识。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted upstream proxy {ProxyId}")]
    public static partial void ProxyDeleted(ILogger logger, Guid proxyId);

    /// <summary>
    /// 记录持久化主题偏好失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">IO 异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to persist theme preference")]
    public static partial void PersistThemeFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录持久化语言偏好失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">IO 异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to persist language preference")]
    public static partial void PersistLanguageFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录停机阶段等待全部受管浏览器会话退出超时。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Timed out waiting for all managed browser sessions to stop during shutdown")]
    public static partial void ShutdownTimedOut(ILogger logger);

    /// <summary>
    /// 记录停机阶段停止受管浏览器会话异常。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Error while stopping managed browser sessions during shutdown")]
    public static partial void ShutdownError(ILogger logger, Exception exception);

    /// <summary>
    /// 记录初始工作区数据加载失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to load initial workspace data")]
    public static partial void LoadInitialFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录刷新列表失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to refresh workspace lists")]
    public static partial void RefreshListsFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录创建环境表单提交失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to create browser profile")]
    public static partial void CreateProfileUiFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录更新环境与自定义指纹表单提交失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="profileId">环境标识。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to update browser profile {ProfileId}")]
    public static partial void UpdateProfileUiFailed(ILogger logger, Exception exception, Guid profileId);

    /// <summary>
    /// 记录删除环境失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="profileId">环境标识。</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to delete browser profile {ProfileId}")]
    public static partial void DeleteProfileUiFailed(ILogger logger, Exception exception, Guid profileId);

    /// <summary>
    /// 记录创建代理失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to create upstream proxy")]
    public static partial void CreateProxyUiFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录删除代理失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="proxyId">代理标识。</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to delete upstream proxy {ProxyId}")]
    public static partial void DeleteProxyUiFailed(ILogger logger, Exception exception, Guid proxyId);

    /// <summary>
    /// 记录保存设置失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to save kernel and egress settings")]
    public static partial void SaveSettingsFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录批量导入代理 UI 操作失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Batch proxy import failed")]
    public static partial void BatchProxyUiFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录备份包解密或格式解析失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to decrypt or parse backup archive")]
    public static partial void BackupDecryptFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录备份或恢复操作失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Workspace backup action failed")]
    public static partial void BackupActionFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录启动环境发生未预期异常。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="profileId">环境标识。</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected failure while launching profile {ProfileId}")]
    public static partial void LaunchUiFailed(ILogger logger, Exception exception, Guid profileId);

    /// <summary>
    /// 记录停止环境失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    /// <param name="profileId">环境标识。</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to stop profile {ProfileId}")]
    public static partial void StopUiFailed(ILogger logger, Exception exception, Guid profileId);

    /// <summary>
    /// 记录本地自动化控制 API 启动、重载或停机失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to start or reconfigure local automation HTTP API")]
    public static partial void AutomationApiFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录克隆浏览器环境成功。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="sourceId">源环境标识。</param>
    /// <param name="clonedId">新建克隆环境标识。</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Cloned browser profile {SourceId} -> {ClonedId}")]
    public static partial void ProfileCloned(ILogger logger, Guid sourceId, Guid clonedId);

    /// <summary>
    /// 记录代理健康检查失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Proxy health check operation failed")]
    public static partial void ProxyHealthCheckFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录批量环境操作异常。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Bulk profile operation failed")]
    public static partial void BulkOperationFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录受控 CDP 多窗口同步器操作失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Controlled CDP window synchronizer operation failed")]
    public static partial void WindowSyncFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录持久化系统托盘偏好失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">IO 异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to persist system tray preference")]
    public static partial void PersistTrayPreferenceFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录自动化任务中心加载或执行操作失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Automation task center operation failed")]
    public static partial void AutomationTaskCenterFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录启动时整理 Agent 任务记录失败。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to clean up agent run history on startup")]
    public static partial void AgentMaintenanceFailed(ILogger logger, Exception exception);
}
