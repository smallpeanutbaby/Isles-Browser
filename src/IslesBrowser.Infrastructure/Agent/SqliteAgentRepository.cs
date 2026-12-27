using System.Globalization;
using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 基于本地 SQLite <c>v5</c> 的 Agent 模型预设、信任根、技能模板与运行/步骤审计仓储实现。
/// 保留期清理严格遵循恢复安全顺序：先删磁盘沙箱产物 → 再于 <c>BEGIN IMMEDIATE</c> 删库级联步骤 → 执行 <c>PRAGMA wal_checkpoint(TRUNCATE)</c>。
/// </summary>
public sealed class SqliteAgentRepository : IAgentRepository
{
    private readonly SqliteDatabase _database;

    /// <summary>
    /// 初始化 SQLite Agent 仓储。
    /// </summary>
    /// <param name="database">本地 SQLite 数据库实例。</param>
    public SqliteAgentRepository(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentProviderConfig>> ListProvidersAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, protocol, base_url, model, secret_ref, default_max_steps, timeout_seconds, llm_proxy_url, created_at, updated_at, operator_id
            FROM agent_providers
            ORDER BY created_at DESC;
            """;

        var list = new List<AgentProviderConfig>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadProvider(reader));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<AgentProviderConfig?> GetProviderAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, protocol, base_url, model, secret_ref, default_max_steps, timeout_seconds, llm_proxy_url, created_at, updated_at, operator_id
            FROM agent_providers
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadProvider(reader) : null;
    }

    /// <inheritdoc />
    public async Task<AgentProviderConfig> CreateProviderAsync(AgentProviderDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var clean = draft.NormalizeAndValidate();
        var now = DateTimeOffset.UtcNow;
        var entity = new AgentProviderConfig(
            Guid.NewGuid(),
            clean.Name,
            clean.Protocol,
            clean.BaseUrl,
            clean.Model,
            clean.SecretRef,
            clean.DefaultMaxSteps,
            clean.TimeoutSeconds,
            clean.LlmProxyUrl,
            now,
            now,
            clean.OperatorId);

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO agent_providers (
                id, name, protocol, base_url, model, secret_ref, default_max_steps, timeout_seconds, llm_proxy_url, created_at, updated_at, operator_id
            ) VALUES (
                $id, $name, $protocol, $baseUrl, $model, $secretRef, $maxSteps, $timeoutSec, $llmProxy, $createdAt, $updatedAt, $operatorId
            );
            """;
        cmd.Parameters.AddWithValue("$id", entity.Id.ToString("D"));
        cmd.Parameters.AddWithValue("$name", entity.Name);
        cmd.Parameters.AddWithValue("$protocol", entity.Protocol);
        cmd.Parameters.AddWithValue("$baseUrl", entity.BaseUrl);
        cmd.Parameters.AddWithValue("$model", entity.Model);
        cmd.Parameters.AddWithValue("$secretRef", (object?)entity.SecretRef ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$maxSteps", entity.DefaultMaxSteps);
        cmd.Parameters.AddWithValue("$timeoutSec", entity.TimeoutSeconds);
        cmd.Parameters.AddWithValue("$llmProxy", (object?)entity.LlmProxyUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$createdAt", entity.CreatedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$updatedAt", entity.UpdatedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$operatorId", (object?)entity.OperatorId?.ToString("D") ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return entity;
    }

    /// <inheritdoc />
    public async Task<AgentProviderConfig?> UpdateProviderAsync(Guid id, AgentProviderDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var clean = draft.NormalizeAndValidate();
        var existing = await GetProviderAsync(id, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return null;
        }

        var updated = existing with
        {
            Name = clean.Name,
            Protocol = clean.Protocol,
            BaseUrl = clean.BaseUrl,
            Model = clean.Model,
            SecretRef = clean.SecretRef,
            DefaultMaxSteps = clean.DefaultMaxSteps,
            TimeoutSeconds = clean.TimeoutSeconds,
            LlmProxyUrl = clean.LlmProxyUrl,
            OperatorId = clean.OperatorId,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE agent_providers SET
                name = $name,
                protocol = $protocol,
                base_url = $baseUrl,
                model = $model,
                secret_ref = $secretRef,
                default_max_steps = $maxSteps,
                timeout_seconds = $timeoutSec,
                llm_proxy_url = $llmProxy,
                operator_id = $operatorId,
                updated_at = $updatedAt
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", updated.Id.ToString("D"));
        cmd.Parameters.AddWithValue("$name", updated.Name);
        cmd.Parameters.AddWithValue("$protocol", updated.Protocol);
        cmd.Parameters.AddWithValue("$baseUrl", updated.BaseUrl);
        cmd.Parameters.AddWithValue("$model", updated.Model);
        cmd.Parameters.AddWithValue("$secretRef", (object?)updated.SecretRef ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$maxSteps", updated.DefaultMaxSteps);
        cmd.Parameters.AddWithValue("$timeoutSec", updated.TimeoutSeconds);
        cmd.Parameters.AddWithValue("$llmProxy", (object?)updated.LlmProxyUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$operatorId", (object?)updated.OperatorId?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$updatedAt", updated.UpdatedAtUtc.ToString("O"));
        var rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return rows > 0 ? updated : null;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteProviderAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM agent_providers WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentOperatorConfig>> ListOperatorsAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, base_url, secret_ref, created_at, updated_at FROM agent_operators ORDER BY created_at DESC;";

        var list = new List<AgentOperatorConfig>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadOperator(reader));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<AgentOperatorConfig?> GetOperatorAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, base_url, secret_ref, created_at, updated_at FROM agent_operators WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadOperator(reader) : null;
    }

    /// <inheritdoc />
    public async Task<AgentOperatorConfig> UpsertOperatorAsync(AgentOperatorConfig operatorConfig, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operatorConfig);
        var clean = operatorConfig.NormalizeAndValidate();

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = conn.BeginTransaction(deferred: false);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO agent_operators (id, name, base_url, secret_ref, created_at, updated_at)
            VALUES ($id, $name, $baseUrl, $secretRef, $createdAt, $updatedAt)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name,
                base_url = excluded.base_url,
                secret_ref = excluded.secret_ref,
                updated_at = excluded.updated_at;

            UPDATE agent_providers SET
                name = $name,
                base_url = $baseUrl,
                secret_ref = $secretRef,
                updated_at = $updatedAt
            WHERE operator_id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", clean.Id.ToString("D"));
        cmd.Parameters.AddWithValue("$name", clean.Name);
        cmd.Parameters.AddWithValue("$baseUrl", clean.BaseUrl);
        cmd.Parameters.AddWithValue("$secretRef", (object?)clean.SecretRef ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$createdAt", clean.CreatedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$updatedAt", clean.UpdatedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return clean;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteOperatorAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM agent_operators WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentTrustRoot>> ListTrustRootsAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, public_key_material, active, revoked_at, created_at FROM agent_trust_roots ORDER BY created_at DESC;";
        var list = new List<AgentTrustRoot>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new AgentTrustRoot(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3) != 0,
                reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture)));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task UpsertTrustRootAsync(AgentTrustRoot root, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO agent_trust_roots (id, name, public_key_material, active, revoked_at, created_at)
            VALUES ($id, $name, $pub, $active, $revokedAt, $createdAt)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name,
                public_key_material = excluded.public_key_material,
                active = excluded.active,
                revoked_at = excluded.revoked_at;
            """;
        cmd.Parameters.AddWithValue("$id", root.Id);
        cmd.Parameters.AddWithValue("$name", root.Name);
        cmd.Parameters.AddWithValue("$pub", root.PublicKeyMaterial);
        cmd.Parameters.AddWithValue("$active", root.Active ? 1 : 0);
        cmd.Parameters.AddWithValue("$revokedAt", (object?)root.RevokedAtUtc?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$createdAt", root.CreatedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> RevokeTrustRootAsync(string trustRootId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trustRootId);
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE agent_trust_roots SET active = 0, revoked_at = $now WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", trustRootId.Trim());
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentSkill>> ListSkillsAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, version, source, trust_root, prompt_template, allowed_domains_json, approval_policy, content_sha256, signature, revoked_at, created_at, updated_at
            FROM agent_skills
            ORDER BY created_at DESC;
            """;
        var list = new List<AgentSkill>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadSkill(reader));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<AgentSkill> UpsertSkillAsync(AgentSkill skill, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(skill);
        var hash = AgentSkill.ComputeContentSha256(
            skill.Name,
            skill.Version,
            skill.Source,
            skill.TrustRoot,
            skill.PromptTemplate,
            skill.AllowedDomains,
            skill.ApprovalPolicy);
        var normalized = skill with
        {
            Id = skill.Id == Guid.Empty ? Guid.NewGuid() : skill.Id,
            ContentSha256 = hash,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };

        var domainsJson = JsonSerializer.Serialize(normalized.AllowedDomains, AgentCoreJsonContext.Default.IReadOnlyListString);

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO agent_skills (
                id, name, version, source, trust_root, prompt_template, allowed_domains_json, approval_policy, content_sha256, signature, revoked_at, created_at, updated_at
            ) VALUES (
                $id, $name, $version, $source, $trustRoot, $prompt, $domains, $policy, $sha, $sig, $revokedAt, $createdAt, $updatedAt
            )
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name,
                version = excluded.version,
                source = excluded.source,
                trust_root = excluded.trust_root,
                prompt_template = excluded.prompt_template,
                allowed_domains_json = excluded.allowed_domains_json,
                approval_policy = excluded.approval_policy,
                content_sha256 = excluded.content_sha256,
                signature = excluded.signature,
                revoked_at = excluded.revoked_at,
                updated_at = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("$id", normalized.Id.ToString("D"));
        cmd.Parameters.AddWithValue("$name", normalized.Name);
        cmd.Parameters.AddWithValue("$version", normalized.Version);
        cmd.Parameters.AddWithValue("$source", normalized.Source);
        cmd.Parameters.AddWithValue("$trustRoot", normalized.TrustRoot);
        cmd.Parameters.AddWithValue("$prompt", normalized.PromptTemplate);
        cmd.Parameters.AddWithValue("$domains", domainsJson);
        cmd.Parameters.AddWithValue("$policy", normalized.ApprovalPolicy);
        cmd.Parameters.AddWithValue("$sha", normalized.ContentSha256);
        cmd.Parameters.AddWithValue("$sig", (object?)normalized.Signature ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$revokedAt", (object?)normalized.RevokedAtUtc?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$createdAt", normalized.CreatedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$updatedAt", normalized.UpdatedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return normalized;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteSkillAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM agent_skills WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async Task CreateRunAsync(AgentRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO agent_runs (
                id, parent_run_id, profile_id, provider_id, skill_id, goal, status, owner_id,
                current_step, max_steps, input_tokens, output_tokens, final_summary, last_error, started_at, finished_at
            ) VALUES (
                $id, $parentId, $profileId, $providerId, $skillId, $goal, $status, $ownerId,
                $step, $maxSteps, $inTok, $outTok, $summary, $err, $startedAt, $finishedAt
            );
            """;
        BindRunParameters(cmd, run);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task UpdateRunAsync(AgentRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE agent_runs SET
                goal = $goal,
                status = $status,
                current_step = $step,
                input_tokens = $inTok,
                output_tokens = $outTok,
                final_summary = $summary,
                last_error = $err,
                finished_at = $finishedAt
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", run.Id.ToString("D"));
        cmd.Parameters.AddWithValue("$goal", AgentRunSecretScrubber.RedactGoal(run.Goal));
        cmd.Parameters.AddWithValue("$status", run.Status.ToString());
        cmd.Parameters.AddWithValue("$step", run.CurrentStep);
        cmd.Parameters.AddWithValue("$inTok", run.InputTokens);
        cmd.Parameters.AddWithValue("$outTok", run.OutputTokens);
        cmd.Parameters.AddWithValue("$summary", (object?)AgentObservationSanitizer.RedactSecrets(run.FinalSummary) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$err", (object?)AgentObservationSanitizer.RedactSecrets(run.LastError) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$finishedAt", (object?)run.FinishedAtUtc?.ToString("O") ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> MarkInterruptedRunsAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE agent_runs SET
                status = $failed,
                last_error = COALESCE(last_error, $err),
                finished_at = $finishedAt
            WHERE status IN ($queued, $running, $waiting, $paused);
            """;
        cmd.Parameters.AddWithValue("$failed", nameof(AgentRunStatus.Failed));
        cmd.Parameters.AddWithValue("$queued", nameof(AgentRunStatus.Queued));
        cmd.Parameters.AddWithValue("$running", nameof(AgentRunStatus.Running));
        cmd.Parameters.AddWithValue("$waiting", nameof(AgentRunStatus.WaitingApproval));
        cmd.Parameters.AddWithValue("$paused", nameof(AgentRunStatus.Paused));
        cmd.Parameters.AddWithValue("$err", "The application exited before this task finished.");
        cmd.Parameters.AddWithValue("$finishedAt", DateTimeOffset.UtcNow.ToString("O"));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<AgentRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, parent_run_id, profile_id, provider_id, skill_id, goal, status, owner_id,
                   current_step, max_steps, input_tokens, output_tokens, final_summary, last_error, started_at, finished_at
            FROM agent_runs
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", runId.ToString("D"));
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadRun(reader) : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentRun>> ListRunsAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 500);
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, parent_run_id, profile_id, provider_id, skill_id, goal, status, owner_id,
                   current_step, max_steps, input_tokens, output_tokens, final_summary, last_error, started_at, finished_at
            FROM agent_runs
            ORDER BY started_at DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", take);
        var list = new List<AgentRun>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadRun(reader));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentRun>> ListChildRunsAsync(Guid parentRunId, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, parent_run_id, profile_id, provider_id, skill_id, goal, status, owner_id,
                   current_step, max_steps, input_tokens, output_tokens, final_summary, last_error, started_at, finished_at
            FROM agent_runs
            WHERE parent_run_id = $parentId
            ORDER BY started_at ASC;
            """;
        cmd.Parameters.AddWithValue("$parentId", parentRunId.ToString("D"));
        var list = new List<AgentRun>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadRun(reader));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM agent_runs WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", runId.ToString("D"));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async Task AppendStepAsync(AgentRunStep runStep, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runStep);
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO agent_run_steps (
                id, run_id, step_index, thought_summary, tool_name, tool_args_redacted_json,
                risk_tier, approval_state, result_redacted_json, screenshot_rel_path, duration_ms, created_at
            ) VALUES (
                $id, $runId, $stepIdx, $thought, $tool, $args,
                $tier, $approval, $result, $shot, $dur, $createdAt
            );
            """;
        cmd.Parameters.AddWithValue("$id", runStep.Id.ToString("D"));
        cmd.Parameters.AddWithValue("$runId", runStep.RunId.ToString("D"));
        cmd.Parameters.AddWithValue("$stepIdx", runStep.StepIndex);
        cmd.Parameters.AddWithValue("$thought", AgentObservationSanitizer.RedactSecrets(runStep.ThoughtSummary));
        cmd.Parameters.AddWithValue("$tool", runStep.ToolName);
        cmd.Parameters.AddWithValue("$args", AgentObservationSanitizer.RedactToolArguments(runStep.ToolName, runStep.ToolArgsRedactedJson));
        cmd.Parameters.AddWithValue("$tier", (int)runStep.RiskTier);
        cmd.Parameters.AddWithValue("$approval", runStep.ApprovalState);
        cmd.Parameters.AddWithValue("$result", AgentObservationSanitizer.RedactSecrets(runStep.ResultRedactedJson));
        cmd.Parameters.AddWithValue("$shot", (object?)runStep.ScreenshotRelPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$dur", runStep.DurationMs);
        cmd.Parameters.AddWithValue("$createdAt", runStep.CreatedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentRunStep>> ListStepsAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, run_id, step_index, thought_summary, tool_name, tool_args_redacted_json,
                   risk_tier, approval_state, result_redacted_json, screenshot_rel_path, duration_ms, created_at
            FROM agent_run_steps
            WHERE run_id = $runId
            ORDER BY step_index ASC;
            """;
        cmd.Parameters.AddWithValue("$runId", runId.ToString("D"));
        var list = new List<AgentRunStep>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new AgentRunStep(
                Guid.Parse(reader.GetString(0)),
                Guid.Parse(reader.GetString(1)),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                (AgentToolTier)reader.GetInt32(6),
                reader.GetString(7),
                reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.GetInt64(10),
                DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture)));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<int> PurgeExpiredRunsAsync(
        DateTimeOffset cutoffUtc,
        IAgentArtifactStore artifactStore,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(artifactStore);

        var expiredIds = new List<Guid>();
        await using (var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        await using (var queryCmd = conn.CreateCommand())
        {
            queryCmd.CommandText = """
                SELECT id FROM agent_runs
                WHERE status IN ('Completed', 'Failed', 'Cancelled')
                  AND started_at < $cutoff;
                """;
            queryCmd.Parameters.AddWithValue("$cutoff", cutoffUtc.ToString("O"));
            await using var reader = await queryCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                expiredIds.Add(Guid.Parse(reader.GetString(0)));
            }
        }

        if (expiredIds.Count == 0)
        {
            return 0;
        }

        // 严格恢复顺序 1：先清理磁盘沙箱产物目录（若此时崩溃，数据库记录仍存在，下次重启可再次清理，不会留下孤儿磁盘文件）。
        for (var i = 0; i < expiredIds.Count; i++)
        {
            artifactStore.DeleteRunArtifacts(expiredIds[i]);
        }

        // 严格恢复顺序 2：在 BEGIN IMMEDIATE 事务中删除 agent_runs（经 ON DELETE CASCADE 同步级联删除 agent_run_steps 与子运行）。
        var deleted = 0;
        await using (var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            await using (var tx = conn.BeginTransaction(deferred: false))
            {
                foreach (var runId in expiredIds)
                {
                    await using var delCmd = conn.CreateCommand();
                    delCmd.Transaction = tx;
                    delCmd.CommandText = "DELETE FROM agent_runs WHERE id = $id;";
                    delCmd.Parameters.AddWithValue("$id", runId.ToString("D"));
                    deleted += await delCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            // 严格恢复顺序 3：执行 WAL TRUNCATE 检查点收敛日志体积。
            await using var ckptCmd = conn.CreateCommand();
            ckptCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            await ckptCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return deleted;
    }

    /// <summary>绑定 <see cref="AgentRun"/> 插入参数。</summary>
    /// <param name="cmd">SQLite 命令。</param>
    /// <param name="run">运行记录。</param>
    private static void BindRunParameters(SqliteCommand cmd, AgentRun run)
    {
        cmd.Parameters.AddWithValue("$id", run.Id.ToString("D"));
        cmd.Parameters.AddWithValue("$parentId", (object?)run.ParentRunId?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$profileId", (object?)run.ProfileId?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$providerId", (object?)run.ProviderId?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$skillId", (object?)run.SkillId?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$goal", AgentRunSecretScrubber.RedactGoal(run.Goal));
        cmd.Parameters.AddWithValue("$status", run.Status.ToString());
        cmd.Parameters.AddWithValue("$ownerId", run.OwnerId);
        cmd.Parameters.AddWithValue("$step", run.CurrentStep);
        cmd.Parameters.AddWithValue("$maxSteps", run.MaxSteps);
        cmd.Parameters.AddWithValue("$inTok", run.InputTokens);
        cmd.Parameters.AddWithValue("$outTok", run.OutputTokens);
        cmd.Parameters.AddWithValue("$summary", (object?)AgentObservationSanitizer.RedactSecrets(run.FinalSummary) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$err", (object?)AgentObservationSanitizer.RedactSecrets(run.LastError) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$startedAt", run.StartedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$finishedAt", (object?)run.FinishedAtUtc?.ToString("O") ?? DBNull.Value);
    }

    /// <summary>从读取器物化 <see cref="AgentProviderConfig"/>。</summary>
    /// <param name="reader">数据读取器。</param>
    /// <returns>模型配置。</returns>
    private static AgentProviderConfig ReadProvider(SqliteDataReader reader) =>
        new(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetInt32(6),
            reader.GetInt32(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            DateTimeOffset.Parse(reader.GetString(9), CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(reader.GetString(10), CultureInfo.InvariantCulture),
            reader.IsDBNull(11) ? null : Guid.Parse(reader.GetString(11)));

    /// <summary>从读取器物化 <see cref="AgentOperatorConfig"/>。</summary>
    /// <param name="reader">数据读取器。</param>
    /// <returns>供应商配置。</returns>
    private static AgentOperatorConfig ReadOperator(SqliteDataReader reader) =>
        new(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture));

    /// <summary>从读取器物化 <see cref="AgentSkill"/>。</summary>
    /// <param name="reader">数据读取器。</param>
    /// <returns>技能模板。</returns>
    private static AgentSkill ReadSkill(SqliteDataReader reader)
    {
        var domainsJson = reader.GetString(6);
        var domains = JsonSerializer.Deserialize(domainsJson, AgentCoreJsonContext.Default.ListString) ?? [];
        return new AgentSkill(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            domains,
            reader.GetString(7),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : DateTimeOffset.Parse(reader.GetString(10), CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture));
    }

    /// <summary>从读取器物化 <see cref="AgentRun"/>。</summary>
    /// <param name="reader">数据读取器。</param>
    /// <returns>任务运行记录。</returns>
    private static AgentRun ReadRun(SqliteDataReader reader) =>
        new(
            Guid.Parse(reader.GetString(0)),
            reader.IsDBNull(1) ? null : Guid.Parse(reader.GetString(1)),
            reader.IsDBNull(2) ? null : Guid.Parse(reader.GetString(2)),
            reader.IsDBNull(3) ? null : Guid.Parse(reader.GetString(3)),
            reader.IsDBNull(4) ? null : Guid.Parse(reader.GetString(4)),
            reader.GetString(5),
            Enum.TryParse<AgentRunStatus>(reader.GetString(6), ignoreCase: true, out var st) ? st : AgentRunStatus.Failed,
            reader.GetString(7),
            reader.GetInt32(8),
            reader.GetInt32(9),
            reader.GetInt32(10),
            reader.GetInt32(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            DateTimeOffset.Parse(reader.GetString(14), CultureInfo.InvariantCulture),
            reader.IsDBNull(15) ? null : DateTimeOffset.Parse(reader.GetString(15), CultureInfo.InvariantCulture));
}
