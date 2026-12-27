namespace IslesBrowser.Core.Agent;

/// <summary>
/// 大模型单轮流式补全汇聚后的结构化响应结果。
/// </summary>
/// <param name="AssistantText">模型输出的思考摘要或最终回复文本（经脱敏处理）。</param>
/// <param name="ToolCalls">本轮请求调用的工具列表（可能为空）。</param>
/// <param name="PromptTokens">本轮消耗输入 Token 数。</param>
/// <param name="CompletionTokens">本轮消耗输出 Token 数。</param>
/// <param name="FinishReason">停止原因（如 <c>stop</c>、<c>tool_calls</c>）。</param>
public sealed record AgentLlmResponse(
    string AssistantText,
    IReadOnlyList<AgentToolCall> ToolCalls,
    int PromptTokens,
    int CompletionTokens,
    string? FinishReason);
