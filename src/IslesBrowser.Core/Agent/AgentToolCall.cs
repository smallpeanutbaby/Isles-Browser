namespace IslesBrowser.Core.Agent;

/// <summary>
/// 表示大模型在单步规划中请求执行的一个类型化工具调用。
/// </summary>
/// <param name="Id">模型生成的工具调用唯一标识。</param>
/// <param name="Name">工具规范名称。</param>
/// <param name="ArgumentsJson">模型输出的原始参数 JSON 字符串。</param>
public sealed record AgentToolCall(
    string Id,
    string Name,
    string ArgumentsJson);
