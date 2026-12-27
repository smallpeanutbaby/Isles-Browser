namespace IslesBrowser.Core.Agent;

/// <summary>
/// 启动单环境内置 Agent 任务的完整请求参数。
/// </summary>
/// <param name="ProfileId">目标隔离环境标识。</param>
/// <param name="SessionId">目标运行中浏览器会话标识。</param>
/// <param name="SessionGeneration">会话代次。</param>
/// <param name="RelayIdentity">绑定的独立 Relay Kill Switch 身份标识。</param>
/// <param name="IsAgentControlledSession">是否已确认为 Agent 受控模式启动的会话。</param>
/// <param name="Provider">选定的大模型预设。</param>
/// <param name="Goal">用户的自然语言任务目标。</param>
/// <param name="AllowedDomains">允许访问的域名集合（默认严格）。</param>
/// <param name="CapabilityToken">已签发的进程级能力令牌（仅限 Tier 0–2）。</param>
/// <param name="Audience">调用方受众通道。</param>
/// <param name="ConnectionNonce">传输连接防转交随机数。</param>
/// <param name="MaxSteps">可选单次最大步数上限（为空时取模型预设默认值）。</param>
/// <param name="MaxTotalTokens">可选单次最大总 Token 预算（默认 400000）；每一步都要重新发送当前页面，累计用量约为单次对话长度乘以步数。</param>
/// <param name="RunTimeout">可选任务工作时长上限（默认 10 分钟）；等人工审批或暂停的时间不计入。</param>
/// <param name="ParentRunId">可选 Phase 4 协调者父任务标识。</param>
/// <param name="SkillId">可选来源技能模板标识。</param>
/// <param name="OwnerId">宿主归属标识。</param>
/// <param name="Unattended">是否无人值守（命令行与本地接口发起的任务）：没有人能审批或恢复，因此需要审批的动作直接拒绝，需要暂停时直接结束。</param>
public sealed record AgentRunRequest(
    Guid ProfileId,
    string SessionId,
    long SessionGeneration,
    string RelayIdentity,
    bool IsAgentControlledSession,
    AgentProviderConfig Provider,
    string Goal,
    AllowedDomainSet AllowedDomains,
    string CapabilityToken,
    AgentCapabilityAudience Audience,
    string ConnectionNonce,
    int? MaxSteps = null,
    int MaxTotalTokens = AgentRunRequest.DefaultMaxTotalTokens,
    TimeSpan? RunTimeout = null,
    Guid? ParentRunId = null,
    Guid? SkillId = null,
    string OwnerId = "desktop",
    bool Unattended = false)
{
    /// <summary>未指定 <see cref="MaxTotalTokens"/> 时的总 Token 预算，足够走完默认步数。</summary>
    public const int DefaultMaxTotalTokens = 400_000;

    /// <summary>未指定 <see cref="RunTimeout"/> 时的工作时长上限。</summary>
    public static readonly TimeSpan DefaultRunTimeout = TimeSpan.FromMinutes(10);
}
