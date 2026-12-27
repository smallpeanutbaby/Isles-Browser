namespace IslesBrowser.Core.Agent;

/// <summary>
/// 声明式风险策略表中的单条规则定义（用于替代不可审计的硬编码启发式判断）。
/// </summary>
/// <param name="RuleId">规则唯一标识（写入脱敏审计日志与误报/漏报指标）。</param>
/// <param name="Category">风险分类（如 <c>payment</c>、<c>destructive</c>、<c>auth</c>、<c>submit</c>、<c>side_effect</c>）。</param>
/// <param name="TargetTier">命中后升级到的目标安全级别。</param>
/// <param name="ToolNames">适用的工具名集合（为空表示适用于全部可交互工具）。</param>
/// <param name="SemanticKeywords">匹配元素无障碍名称、角色描述或按钮文本的关键字集合（忽略大小写）。</param>
/// <param name="UrlPathKeywords">匹配当前页面或跳转目标路径/查询参数的高危关键字集合。</param>
/// <param name="Reason">向人工审批卡片展示的简明风险原因。</param>
public sealed record RiskPolicyRule(
    string RuleId,
    string Category,
    AgentToolTier TargetTier,
    IReadOnlyList<string> ToolNames,
    IReadOnlyList<string> SemanticKeywords,
    IReadOnlyList<string> UrlPathKeywords,
    string Reason);
