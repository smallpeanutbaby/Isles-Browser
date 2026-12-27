namespace IslesBrowser.Core.Agent;

/// <summary>
/// Phase 4 受限 Subagent 批量任务请求（严格 <c>depth = 1</c>：1 个 Coordinator 调度 N 个独立单环境 Worker，
/// 禁止单环境递归与跨环境查询）。
/// </summary>
/// <param name="ProfileIds">目标浏览器环境 ID 列表（内部自动去重，严格保证每环境并发度 = 1）。</param>
/// <param name="Provider">本次批量任务使用的 AI 模型 Provider。</param>
/// <param name="Goal">向各环境 Worker 下发的自然语言任务目标。</param>
/// <param name="AllowedDomains">绑定的出网允许域名白名单策略。</param>
/// <param name="MaxConcurrency">期望并发池上限（默认 2，硬顶 4，遇 429/SQLite 忙自动动态降级至 1）。</param>
/// <param name="MaxStepsPerProfile">每个独立 Worker 的步数上限（独立预算隔离）。</param>
/// <param name="MaxTokensPerProfile">每个独立 Worker 的 Token 总预算上限（独立预算隔离）。</param>
/// <param name="OwnerId">宿主归属标识。</param>
/// <param name="SkillId">可选关联技能 ID。</param>
public sealed record MultiProfileBatchRequest(
    IReadOnlyList<Guid> ProfileIds,
    AgentProviderConfig Provider,
    string Goal,
    AllowedDomainSet AllowedDomains,
    int MaxConcurrency = 2,
    int MaxStepsPerProfile = 20,
    int MaxTokensPerProfile = AgentRunRequest.DefaultMaxTotalTokens,
    string OwnerId = "coordinator",
    Guid? SkillId = null);
