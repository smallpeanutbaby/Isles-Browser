namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 表示停止单个受管浏览器环境会话的详细结果，用于准确区分正常停机、未运行、会话实例不匹配以及停机失败。
/// </summary>
public enum ProfileStopOutcome
{
    /// <summary>目标环境原本在运行且已确认进程退出并释放资源。</summary>
    Stopped = 0,

    /// <summary>目标环境当前未处于运行态。</summary>
    NotRunning = 1,

    /// <summary>目标环境仍在运行，但当前活动会话实例与期望的 <c>expectedSessionId</c> 不一致（未执行停机）。</summary>
    SessionMismatch = 2,

    /// <summary>目标环境正在运行，但尝试关闭与强杀后仍无法确认进程退出（会话与跨进程租约继续保留）。</summary>
    Failed = 3,
}
