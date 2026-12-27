namespace IslesBrowser.Core.Agent;

/// <summary>
/// Agent 模型预设、信任根、技能模板及任务/步骤审计仓储契约。
/// </summary>
public interface IAgentRepository
{
    /// <summary>列出全部模型接入预设。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>模型预设列表。</returns>
    Task<IReadOnlyList<AgentProviderConfig>> ListProvidersAsync(CancellationToken cancellationToken = default);

    /// <summary>按 ID 查询单个模型预设。</summary>
    /// <param name="id">预设 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在返回配置，否则返回 <see langword="null"/>。</returns>
    Task<AgentProviderConfig?> GetProviderAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>创建新模型预设。</summary>
    /// <param name="draft">经校验的草稿。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已落盘的配置。</returns>
    Task<AgentProviderConfig> CreateProviderAsync(AgentProviderDraft draft, CancellationToken cancellationToken = default);

    /// <summary>更新模型预设。</summary>
    /// <param name="id">预设 ID。</param>
    /// <param name="draft">更新草稿。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>更新后配置，不存在返回 <see langword="null"/>。</returns>
    Task<AgentProviderConfig?> UpdateProviderAsync(Guid id, AgentProviderDraft draft, CancellationToken cancellationToken = default);

    /// <summary>删除模型预设。</summary>
    /// <param name="id">预设 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在并删除返回 <see langword="true"/>。</returns>
    Task<bool> DeleteProviderAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>列出全部 AI 供应商。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>供应商列表。</returns>
    Task<IReadOnlyList<AgentOperatorConfig>> ListOperatorsAsync(CancellationToken cancellationToken = default);

    /// <summary>按 ID 查询单个 AI 供应商。</summary>
    /// <param name="id">供应商 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在返回配置，否则返回 <see langword="null"/>。</returns>
    Task<AgentOperatorConfig?> GetOperatorAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>创建或更新 AI 供应商，并在同一事务内把名称、接口地址与密钥引用同步到其下全部模型。</summary>
    /// <param name="operatorConfig">供应商配置。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已落盘的供应商配置。</returns>
    Task<AgentOperatorConfig> UpsertOperatorAsync(AgentOperatorConfig operatorConfig, CancellationToken cancellationToken = default);

    /// <summary>删除 AI 供应商（通过外键 <c>ON DELETE CASCADE</c> 级联删除其下全部模型）。</summary>
    /// <param name="id">供应商 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在并删除返回 <see langword="true"/>。</returns>
    Task<bool> DeleteOperatorAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>列出全部技能信任根。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>信任根列表。</returns>
    Task<IReadOnlyList<AgentTrustRoot>> ListTrustRootsAsync(CancellationToken cancellationToken = default);

    /// <summary>新增或轮换技能信任根。</summary>
    /// <param name="root">信任根记录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>写入完成任务。</returns>
    Task UpsertTrustRootAsync(AgentTrustRoot root, CancellationToken cancellationToken = default);

    /// <summary>吊销指定信任根。目前只作记录：技能只是用户自己保存的任务文字，运行时不核验签名与信任根。</summary>
    /// <param name="trustRootId">信任根 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在并吊销返回 <see langword="true"/>。</returns>
    Task<bool> RevokeTrustRootAsync(string trustRootId, CancellationToken cancellationToken = default);

    /// <summary>列出全部技能模板。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>技能列表。</returns>
    Task<IReadOnlyList<AgentSkill>> ListSkillsAsync(CancellationToken cancellationToken = default);

    /// <summary>创建或更新技能模板。</summary>
    /// <param name="skill">技能记录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>落盘技能记录。</returns>
    Task<AgentSkill> UpsertSkillAsync(AgentSkill skill, CancellationToken cancellationToken = default);

    /// <summary>删除技能模板。</summary>
    /// <param name="id">技能 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在并删除返回 <see langword="true"/>。</returns>
    Task<bool> DeleteSkillAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>插入一条新的任务运行记录。</summary>
    /// <param name="run">运行记录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>写入完成任务。</returns>
    Task CreateRunAsync(AgentRun run, CancellationToken cancellationToken = default);

    /// <summary>更新任务运行的状态、步数、Token 与摘要。</summary>
    /// <param name="run">最新运行状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>更新完成任务。</returns>
    Task UpdateRunAsync(AgentRun run, CancellationToken cancellationToken = default);

    /// <summary>
    /// 把程序异常退出时没来得及结束的任务记为失败，否则它们会一直显示为“运行中”。
    /// 只能在取得工作区宿主锁之后、开始任何任务之前调用。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>改记为失败的任务数。</returns>
    Task<int> MarkInterruptedRunsAsync(CancellationToken cancellationToken = default);

    /// <summary>按 ID 查询任务运行记录。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务记录或 <see langword="null"/>。</returns>
    Task<AgentRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>按时间倒序列出最近的 Agent 任务运行记录。</summary>
    /// <param name="limit">最大条数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>运行记录列表。</returns>
    Task<IReadOnlyList<AgentRun>> ListRunsAsync(int limit = 100, CancellationToken cancellationToken = default);

    /// <summary>列出指定协调者父任务下的全部子 Worker 运行记录。</summary>
    /// <param name="parentRunId">父协调者任务 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>子运行记录列表。</returns>
    Task<IReadOnlyList<AgentRun>> ListChildRunsAsync(Guid parentRunId, CancellationToken cancellationToken = default);

    /// <summary>删除指定运行记录（通过外键 <c>ON DELETE CASCADE</c> 级联清理子运行与全部步骤）。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在并删除返回 <see langword="true"/>。</returns>
    Task<bool> DeleteRunAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>追加单条任务执行步骤记录（受 <c>UNIQUE(run_id, step_index)</c> 约束）。</summary>
    /// <param name="runStep">步骤记录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>写入完成任务。</returns>
    Task AppendStepAsync(AgentRunStep runStep, CancellationToken cancellationToken = default);

    /// <summary>按步骤序号升序列出指定任务的全部执行步骤。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>步骤列表。</returns>
    Task<IReadOnlyList<AgentRunStep>> ListStepsAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 按严格恢复安全顺序清理早于 <paramref name="cutoffUtc"/> 的已完成/失败/取消任务：
    /// 先删磁盘 <paramref name="artifactStore"/> 产物目录 → 再于事务内删除数据库 <c>agent_runs</c>（级联清理步骤）→ 执行 <c>PRAGMA wal_checkpoint(TRUNCATE)</c>。
    /// </summary>
    /// <param name="cutoffUtc">保留截止 UTC 时间。</param>
    /// <param name="artifactStore">沙箱产物存储。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>清理的过期任务数量。</returns>
    Task<int> PurgeExpiredRunsAsync(
        DateTimeOffset cutoffUtc,
        IAgentArtifactStore artifactStore,
        CancellationToken cancellationToken = default);
}
