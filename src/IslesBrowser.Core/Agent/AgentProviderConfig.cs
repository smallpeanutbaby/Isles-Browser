namespace IslesBrowser.Core.Agent;

/// <summary>
/// 持久化在 SQLite <c>agent_providers</c> 表中的大模型接入预设（仅存 <see cref="SecretRef"/>，绝不保存明文 API Key）。
/// </summary>
/// <param name="Id">模型预设唯一标识。</param>
/// <param name="Name">显示名称。</param>
/// <param name="Protocol">协议类型（首版为 <c>openai-compatible</c>）。</param>
/// <param name="BaseUrl">API 基础地址（如 <c>https://api.openai.com/v1</c> 或本地 <c>http://127.0.0.1:11434/v1</c>）。</param>
/// <param name="Model">模型标识符。</param>
/// <param name="SecretRef">关联 <see cref="IAgentSecretStore"/> 的密钥引用（本地免鉴权 Ollama 时可为空）。</param>
/// <param name="DefaultMaxSteps">单次任务默认最大步数上限。</param>
/// <param name="TimeoutSeconds">单步模型请求超时秒数。</param>
/// <param name="LlmProxyUrl">可选独立于浏览器业务代理的 LLM 网络代理地址。</param>
/// <param name="CreatedAtUtc">创建 UTC 时间。</param>
/// <param name="UpdatedAtUtc">更新 UTC 时间。</param>
/// <param name="OperatorId">所属 <see cref="AgentOperatorConfig"/> 标识；为空表示独立创建（如 CLI）且自行持有密钥引用的模型。</param>
public sealed record AgentProviderConfig(
    Guid Id,
    string Name,
    string Protocol,
    string BaseUrl,
    string Model,
    string? SecretRef,
    int DefaultMaxSteps,
    int TimeoutSeconds,
    string? LlmProxyUrl,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    Guid? OperatorId = null);
