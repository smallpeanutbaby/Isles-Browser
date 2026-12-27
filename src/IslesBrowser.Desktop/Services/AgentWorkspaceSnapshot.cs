using IslesBrowser.Core.Agent;

namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 桌面端 Agent 工作台聚合快照（已配置模型提供方、已保存技能与近期任务记录）。
/// </summary>
/// <param name="Providers">已配置的 AI 模型 Provider 列表。</param>
/// <param name="Skills">已保存的 Agent 技能列表。</param>
/// <param name="Runs">近期 Agent 任务运行历史。</param>
/// <param name="Operators">已配置的 AI 供应商列表。</param>
public sealed record AgentWorkspaceSnapshot(
    IReadOnlyList<AgentProviderConfig> Providers,
    IReadOnlyList<AgentSkill> Skills,
    IReadOnlyList<AgentRun> Runs,
    IReadOnlyList<AgentOperatorConfig> Operators);
