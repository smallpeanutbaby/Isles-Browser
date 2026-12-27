namespace IslesBrowser.Core.Agent;

/// <summary>
/// 不可绕过的 Agent 与高权限工具脱敏审计接收器契约。
/// </summary>
public interface IAgentAuditSink
{
    /// <summary>
    /// 写入一条已脱敏的审计事件记录。
    /// </summary>
    /// <param name="record">审计记录。</param>
    void Record(AgentAuditRecord record);

    /// <summary>
    /// 获取最近的审计记录只读快照（用于诊断与测试校验）。
    /// </summary>
    /// <param name="maxCount">最多返回条数。</param>
    /// <returns>按时间先后排列的审计快照，最新的在最后。</returns>
    IReadOnlyList<AgentAuditRecord> GetRecent(int maxCount = 200);
}
