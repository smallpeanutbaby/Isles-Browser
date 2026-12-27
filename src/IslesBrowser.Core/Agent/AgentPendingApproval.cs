namespace IslesBrowser.Core.Agent;

/// <summary>
/// 表示某次运行正等待人工确认的一条待审批上下文（供桌面端 <c>AgentApprovalDialogView</c>、Side Panel 与 CLI 展示与回传审批代次）。
/// </summary>
/// <param name="RunId">任务标识。</param>
/// <param name="ProfileId">目标隔离环境标识。</param>
/// <param name="StepIndex">步骤序号。</param>
/// <param name="ApprovalGeneration">单调递增审批代次（前端确认按钮按代次重建并按值捕获，防陈旧回调与误批）。</param>
/// <param name="IsPostNavigationHold">是否为阶段 B 后置敏感跳转/网络副作用 Hold。</param>
/// <param name="ToolName">请求执行的工具名。</param>
/// <param name="ActionHash">阶段 A 规范化动作哈希。</param>
/// <param name="InitialOrigin">动作前页面规范来源。</param>
/// <param name="InitialUrl">动作前页面 URL。</param>
/// <param name="RefId">可选目标元素引用。</param>
/// <param name="DocumentEpoch">关联页面快照代次。</param>
/// <param name="TargetDescription">脱敏后的目标元素或目标 URL 说明。</param>
/// <param name="DestinationUrl">阶段 B 后置复核时的实际跳转/请求目标 URL。</param>
/// <param name="HttpMethod">阶段 B 后置复核时的 HTTP 方法。</param>
/// <param name="RiskTier">风险分级。</param>
/// <param name="MatchedRuleIds">命中的风险策略规则列表。</param>
/// <param name="Reason">向用户展示的风险说明。</param>
/// <param name="CreatedAtUtc">创建 UTC 时间。</param>
/// <param name="ActionDetail">动作的具体内容（如要输入多少字、按哪个键、上传哪些文件）；敏感内容只写长度，没有可补充的内容时为 <see langword="null"/>。</param>
public sealed record AgentPendingApproval(
    Guid RunId,
    Guid ProfileId,
    int StepIndex,
    long ApprovalGeneration,
    bool IsPostNavigationHold,
    string ToolName,
    string? ActionHash,
    string InitialOrigin,
    string InitialUrl,
    string? RefId,
    long DocumentEpoch,
    string TargetDescription,
    string? DestinationUrl,
    string? HttpMethod,
    AgentToolTier RiskTier,
    IReadOnlyList<string> MatchedRuleIds,
    string Reason,
    DateTimeOffset CreatedAtUtc,
    string? ActionDetail = null);
