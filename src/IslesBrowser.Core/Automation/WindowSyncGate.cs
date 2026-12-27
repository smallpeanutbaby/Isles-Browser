using IslesBrowser.Core.Runtime;

namespace IslesBrowser.Core.Automation;

/// <summary>
/// 多窗口同步的逐窗口闸门：在每个窗口执行动作前调用，供对外入口核验权限、互斥与审计，核验通过后才可调用 <paramref name="execute"/>。
/// 抛出 <see cref="InvalidOperationException"/> 表示仅拒绝当前窗口；抛出 <see cref="UnauthorizedAccessException"/> 则终止整次广播或实时镜像。
/// </summary>
/// <param name="session">目标窗口会话。</param>
/// <param name="action">即将执行的动作。</param>
/// <param name="execute">真正执行动作的委托。</param>
/// <param name="cancellationToken">取消令牌。</param>
/// <returns>异步任务。</returns>
public delegate Task WindowSyncGate(
    ProfileSessionInfo session,
    WindowSyncAction action,
    Func<CancellationToken, Task> execute,
    CancellationToken cancellationToken);
