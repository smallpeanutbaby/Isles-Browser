namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 表示一次隔离浏览器环境启动调用的结果。
/// </summary>
/// <param name="Succeeded">
/// 是否成功拉起并通过早期健康检查。
/// </param>
/// <param name="Session">
/// 启动成功时的运行会话快照；失败时为 <see langword="null"/>。
/// </param>
/// <param name="ErrorMessage">
/// 启动失败时的可读错误描述；成功时为 <see langword="null"/>。
/// </param>
/// <param name="ExitCode">
/// 若浏览器进程在启动早期异常退出（例如退出码 78 表示配置被拒），记录其进程退出码。
/// </param>
public sealed record ProfileLaunchResult(
    bool Succeeded,
    ProfileSessionInfo? Session,
    string? ErrorMessage = null,
    int? ExitCode = null);
