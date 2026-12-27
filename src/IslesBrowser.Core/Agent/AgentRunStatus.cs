namespace IslesBrowser.Core.Agent;

/// <summary>
/// 表示单次内置 Agent 任务运行所处的状态机阶段。
/// </summary>
public enum AgentRunStatus
{
    /// <summary>已排队等待获取环境动作租约。</summary>
    Queued = 0,

    /// <summary>正在执行 Observe → Think → Guard → Act 循环。</summary>
    Running = 1,

    /// <summary>因命中阶段 A 风险策略或阶段 B 后置网络复核而暂停等待人工审批（已撤销动作租约与中继心跳）。</summary>
    WaitingApproval = 2,

    /// <summary>用户主动暂停、遇到验证码/2FA 需人工接管或触发连续失败熔断（已撤销动作租约与中继心跳）。</summary>
    Paused = 3,

    /// <summary>任务已由模型显式完成并写入脱敏审计汇总。</summary>
    Completed = 4,

    /// <summary>任务超出预算或遇到不可恢复错误而失败。</summary>
    Failed = 5,

    /// <summary>任务已被用户急停取消。</summary>
    Cancelled = 6,
}
