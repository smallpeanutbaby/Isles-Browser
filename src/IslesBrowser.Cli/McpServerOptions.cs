using IslesBrowser.Core.Agent;

namespace IslesBrowser.Cli;

/// <summary>
/// 配置 MCP 标准输入输出服务器的安全运行模式、单宿主锁策略与能力令牌校验上下文。
/// </summary>
/// <param name="AgentSafeMode">是否以默认安全 Agent Allowlist 模式运行（默认 <see langword="true"/>：隐藏并在入口拒绝全部 Tier 3 管理员工具、任意路径写截图、删除环境以及改动环境的扩展路径与代理）。</param>
/// <param name="RequireExplicitStandalone">无存活宿主发现时是否要求显式 <see cref="AllowStandalone"/>（为 <see langword="true"/> 且未开启 standalone 时 fail-closed）。</param>
/// <param name="AllowStandalone">是否允许在工作区无活跃宿主时原子抢占 <c>workspace-host.lock</c> 进入独立托管模式。</param>
/// <param name="CapabilityAuthority">可选进程级能力令牌校验权威（在显式非安全模式下校验 MCP Tier 3 能力令牌）。</param>
/// <param name="CapabilityToken">可选绑定当前 MCP 传输连接的能力令牌。</param>
/// <param name="ConnectionNonce">可选当前 MCP 连接防转交随机数。</param>
/// <param name="AuditSink">可选不可绕过脱敏审计接收器。</param>
/// <param name="AllowExplicitAdminCapabilityMint">是否允许在操作者显式指定 <c>--allow-admin-tools</c> 时，凭当前用户 ACL 保护的本地宿主管理员凭证向宿主申请真实短期 Tier 3 能力令牌（绝不绕过验签）。</param>
public sealed record McpServerOptions(
    bool AgentSafeMode = true,
    bool RequireExplicitStandalone = false,
    bool AllowStandalone = true,
    IAgentCapabilityAuthority? CapabilityAuthority = null,
    string? CapabilityToken = null,
    string? ConnectionNonce = null,
    IAgentAuditSink? AuditSink = null,
    bool AllowExplicitAdminCapabilityMint = false);
