namespace IslesBrowser.Core.Agent;

/// <summary>
/// 零反射、NativeAOT 兼容的大模型流式对话与工具调用客户端契约（首版为 OpenAI 兼容协议）。
/// </summary>
public interface ILlmProvider
{
    /// <summary>
    /// 发起一轮流式对话补全请求，将增量文本实时推送给 <paramref name="onTextDelta"/>，并在结束后返回完整汇聚结果与工具调用。
    /// </summary>
    /// <param name="provider">模型接入配置（仅引用 <c>SecretRef</c>，运行时瞬时解密并于请求结束后清零）。</param>
    /// <param name="messages">完整对话上下文。</param>
    /// <param name="exposedTools">允许模型调用的受限工具清单（严格仅含 Tier 0–2 + <c>finish</c>）。</param>
    /// <param name="onTextDelta">可选增量文本回调（用于流式推送给桌面端与侧边栏）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>汇聚后的模型响应。</returns>
    Task<AgentLlmResponse> CompleteStreamAsync(
        AgentProviderConfig provider,
        IReadOnlyList<AgentChatMessage> messages,
        IReadOnlyList<AgentToolDefinition> exposedTools,
        Action<string>? onTextDelta = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 探测指定模型配置的网络连通性与鉴权可用性（设置页一键测试按钮使用）。
    /// </summary>
    /// <param name="provider">待测模型预设。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>包含是否连通与简明诊断信息的元组。</returns>
    Task<(bool Ok, string Message)> TestConnectionAsync(
        AgentProviderConfig provider,
        CancellationToken cancellationToken = default);
}
