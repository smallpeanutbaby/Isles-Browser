namespace IslesBrowser.Core.Agent;

/// <summary>
/// 表示发往大模型的单条对话消息（支持 <c>system</c> / <c>user</c> / <c>assistant</c> / <c>tool</c> 角色及工具调用关联）。
/// </summary>
/// <param name="Role">消息角色（<c>system</c>、<c>user</c>、<c>assistant</c> 或 <c>tool</c>）。</param>
/// <param name="Content">消息正文（所有来自网页的内容必须作为 <c>tool</c> 角色且经不可信边界包裹）。</param>
/// <param name="ToolCallId">当 <see cref="Role"/> 为 <c>tool</c> 时对应的工具调用 ID。</param>
/// <param name="ToolCalls">当 <see cref="Role"/> 为 <c>assistant</c> 时模型发起的工具调用列表。</param>
public sealed record AgentChatMessage(
    string Role,
    string? Content,
    string? ToolCallId = null,
    IReadOnlyList<AgentToolCall>? ToolCalls = null);
