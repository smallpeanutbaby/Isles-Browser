namespace IslesBrowser.Core.Agent;

/// <summary>
/// 定义进程级能力令牌（Capability Token）允许使用的目标通道受众，防止跨通道或跨进程转交重放。
/// </summary>
public enum AgentCapabilityAudience
{
    /// <summary>
    /// 本地回环 HTTP API 通道。
    /// </summary>
    Api = 0,

    /// <summary>
    /// MCP stdio 协议通道。
    /// </summary>
    Mcp = 1,

    /// <summary>
    /// 进程内内置 Agent 编排运行时通道。
    /// </summary>
    AgentRuntime = 2,

    /// <summary>
    /// 浏览器内置 MV3 Side Panel 侧边栏通道（仅限单环境物理绑定）。
    /// </summary>
    SidePanel = 3,
}
