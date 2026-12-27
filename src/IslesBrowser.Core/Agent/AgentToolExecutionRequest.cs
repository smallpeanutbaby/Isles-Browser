namespace IslesBrowser.Core.Agent;

/// <summary>
/// 提交给唯一总闸 <see cref="IBrowserToolRuntime"/> 的强类型工具执行请求。
/// </summary>
/// <param name="RunId">任务标识（独立管理调用时可传 <see cref="Guid.Empty"/>）。</param>
/// <param name="StepIndex">当前步骤序号。</param>
/// <param name="ToolName">请求执行的规范工具名（须登记于 <see cref="AgentToolManifest"/>）。</param>
/// <param name="CanonicalArgsJson">规范化后的工具参数 JSON（用于计算 <c>ActionHash</c> 与脱敏审计）。</param>
/// <param name="CapabilityToken">调用方持有的进程级 HMAC 能力令牌。</param>
/// <param name="Audience">当前入口受众通道。</param>
/// <param name="ConnectionNonce">当前传输连接绑定的防转交随机数。</param>
/// <param name="AgentMode">是否处于受限 Agent 模型调用模式（该模式下物理禁止 Tier 3 工具）。</param>
/// <param name="ProfileId">目标隔离环境标识。</param>
/// <param name="SessionId">目标运行会话标识。</param>
/// <param name="IsAgentControlledSession">目标运行会话是否自启动起即处于 Agent 受控模式（含 Relay Kill Switch 与禁 QUIC/PAC，禁止热接管非受控普通会话）。</param>
/// <param name="SessionGeneration">目标运行会话代次。</param>
/// <param name="RelayIdentity">目标会话绑定的中继身份标识。</param>
/// <param name="TargetId">目标标签页 Target 标识。</param>
/// <param name="InitialUrl">执行前页面 URL。</param>
/// <param name="RefId">可选交互元素短引用（如 <c>g3:e12</c>）。</param>
/// <param name="DocumentEpoch">当前快照代次。</param>
/// <param name="TargetAccessibleName">可选目标元素无障碍名称/文本（用于风险策略表评估）。</param>
/// <param name="TargetRole">可选目标元素无障碍角色。</param>
/// <param name="FormActionUrl">可选表单提交目标 URL。</param>
/// <param name="NavigationUrl">当工具为 <c>navigate</c> / <c>new_tab</c> 时的目标 URL。</param>
/// <param name="AllowedDomains">当前任务绑定的允许域名集合（默认拒绝）。</param>
/// <param name="ActionLease">调用方持有的环境串行动作租约。</param>
/// <param name="PreActionGrantId">可选阶段 A 人工审批一次性授权 ID。</param>
/// <param name="NetworkReleaseGrantId">可选阶段 B 后置网络副作用放行授权 ID。</param>
/// <param name="RequireEntryPointAdminCheck">Tier 3 管理员调用是否已完成入口二次复核。</param>
/// <param name="TargetTag">可选目标元素标签名（用于识别会激活目标的 <c>type</c> 调用）。</param>
/// <param name="TargetInputType">可选目标输入控件类型。</param>
/// <param name="ImplicitSubmitLabel">可选目标输入框所在表单的默认提交按钮文案（在输入框内按回车等于点击它）。</param>
/// <param name="FocusUnidentified">按键将作用于快照之外的焦点元素（如 iframe 内），无法判断后果，必须人工审批。</param>
/// <param name="SkipRoutineAudit">是否不逐条记录执行结果（用于高频的实时镜像，避免挤掉有界审计中的其他记录；拒绝仍会记录）。</param>
/// <param name="EnforcePublicEgress">是否强制按公网出网策略拦截本机回环与内网地址（多窗口广播同步等放大扇出入口须设为 <see langword="true"/>）。</param>
public sealed record AgentToolExecutionRequest(
    Guid RunId,
    int StepIndex,
    string ToolName,
    string CanonicalArgsJson,
    string? CapabilityToken,
    AgentCapabilityAudience Audience,
    string ConnectionNonce,
    bool AgentMode,
    Guid ProfileId,
    string SessionId,
    bool IsAgentControlledSession,
    long SessionGeneration,
    string? RelayIdentity,
    string TargetId,
    string InitialUrl,
    string? RefId,
    long DocumentEpoch,
    string? TargetAccessibleName,
    string? TargetRole,
    string? FormActionUrl,
    string? NavigationUrl,
    AllowedDomainSet AllowedDomains,
    ProfileActionLease? ActionLease,
    string? PreActionGrantId = null,
    string? NetworkReleaseGrantId = null,
    bool RequireEntryPointAdminCheck = false,
    string? TargetTag = null,
    string? TargetInputType = null,
    string? ImplicitSubmitLabel = null,
    bool FocusUnidentified = false,
    bool SkipRoutineAudit = false,
    bool EnforcePublicEgress = false);
