using Microsoft.Extensions.Logging;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 本地自动化 API 服务端的源生成日志消息（严禁输出令牌、请求正文与响应正文）。
/// </summary>
internal static partial class AutomationApiLog
{
    /// <summary>
    /// 记录接受连接时的网络错误；监听循环会在短暂等待后继续。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Automation API failed to accept a connection; retrying")]
    public static partial void AcceptFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录启动时整理 Agent 任务记录失败；API 照常提供服务。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to clean up agent run history on startup")]
    public static partial void AgentMaintenanceFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录处理请求时未预料到的异常。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Automation API request failed with an unexpected error")]
    public static partial void RequestFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录停机某一步失败；其余清理会继续执行。
    /// </summary>
    /// <param name="logger">目标日志记录器。</param>
    /// <param name="exception">关联异常。</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Automation API shutdown step failed; continuing with the remaining cleanup")]
    public static partial void ShutdownStepFailed(ILogger logger, Exception exception);
}
