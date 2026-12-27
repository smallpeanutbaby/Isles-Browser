namespace IslesBrowser.Core.Agent;

/// <summary>
/// 描述版本化工具清单中的单个浏览器操作原语及其安全属性。
/// </summary>
/// <param name="Name">工具唯一规范名称。</param>
/// <param name="Tier">工具默认安全分级。</param>
/// <param name="Description">供能力协商与模型声明使用的简明描述。</param>
/// <param name="IsAgentExposed">是否允许暴露给内置 Agent 与默认安全模式下的 MCP 工具清单。</param>
/// <param name="RequiresActionLease">执行前是否必须持有目标环境的串行 <see cref="ProfileActionLease"/>；只读工具不必持有，但 Agent 任务内的调用一律必须持有。</param>
/// <param name="SupportsPostNavigationRecheck">执行后是否支持触发导航与网络副作用二次复核。</param>
public sealed record AgentToolDefinition(
    string Name,
    AgentToolTier Tier,
    string Description,
    bool IsAgentExposed,
    bool RequiresActionLease,
    bool SupportsPostNavigationRecheck);
