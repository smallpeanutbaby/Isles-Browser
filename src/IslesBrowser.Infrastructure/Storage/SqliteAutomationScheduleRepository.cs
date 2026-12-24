using System.Globalization;
using IslesBrowser.Core.Automation;
using Microsoft.Data.Sqlite;

namespace IslesBrowser.Infrastructure.Storage;

/// <summary>
/// 基于本地 SQLite 的轻量级本地定时自动化任务仓储实现。
/// </summary>
public sealed class SqliteAutomationScheduleRepository : IAutomationScheduleRepository
{
    private readonly SqliteDatabase _database;

    /// <summary>初始化定时自动化任务仓储。</summary>
    /// <param name="database">本地 SQLite 数据库实例。</param>
    public SqliteAutomationScheduleRepository(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AutomationSchedule>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, script_path, target_profile_id, target_group_name, interval_minutes,
                   headless, enabled, last_run_at, last_run_succeeded, last_error, created_at, updated_at
            FROM automation_schedules
            ORDER BY created_at DESC, name ASC;
            """;

        var list = new List<AutomationSchedule>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadRow(reader));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<AutomationSchedule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, script_path, target_profile_id, target_group_name, interval_minutes,
                   headless, enabled, last_run_at, last_run_succeeded, last_error, created_at, updated_at
            FROM automation_schedules
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRow(reader)
            : null;
    }

    /// <inheritdoc />
    public async Task<AutomationSchedule> CreateAsync(AutomationScheduleDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var clean = draft.NormalizeAndValidate();
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO automation_schedules (
                id, name, script_path, target_profile_id, target_group_name, interval_minutes,
                headless, enabled, last_run_at, last_run_succeeded, last_error, created_at, updated_at)
            VALUES (
                $id, $name, $script_path, $target_profile_id, $target_group_name, $interval_minutes,
                $headless, $enabled, NULL, NULL, NULL, $created_at, $updated_at);
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        cmd.Parameters.AddWithValue("$name", clean.Name);
        cmd.Parameters.AddWithValue("$script_path", clean.ScriptPath);
        cmd.Parameters.AddWithValue("$target_profile_id", (object?)clean.TargetProfileId?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$target_group_name", (object?)clean.TargetGroupName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$interval_minutes", clean.IntervalMinutes);
        cmd.Parameters.AddWithValue("$headless", clean.Headless ? 1 : 0);
        cmd.Parameters.AddWithValue("$enabled", clean.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$created_at", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$updated_at", now.ToString("O", CultureInfo.InvariantCulture));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return new AutomationSchedule(
            id,
            clean.Name,
            clean.ScriptPath,
            clean.TargetProfileId,
            clean.TargetGroupName,
            clean.IntervalMinutes,
            clean.Headless,
            clean.Enabled,
            null,
            null,
            null,
            now,
            now);
    }

    /// <inheritdoc />
    public async Task<AutomationSchedule> UpdateAsync(Guid id, AutomationScheduleDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var clean = draft.NormalizeAndValidate();
        var now = DateTimeOffset.UtcNow;

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE automation_schedules
            SET name = $name,
                script_path = $script_path,
                target_profile_id = $target_profile_id,
                target_group_name = $target_group_name,
                interval_minutes = $interval_minutes,
                headless = $headless,
                enabled = $enabled,
                updated_at = $updated_at
            WHERE id = $id
            RETURNING id, name, script_path, target_profile_id, target_group_name, interval_minutes,
                      headless, enabled, last_run_at, last_run_succeeded, last_error, created_at, updated_at;
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        cmd.Parameters.AddWithValue("$name", clean.Name);
        cmd.Parameters.AddWithValue("$script_path", clean.ScriptPath);
        cmd.Parameters.AddWithValue("$target_profile_id", (object?)clean.TargetProfileId?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$target_group_name", (object?)clean.TargetGroupName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$interval_minutes", clean.IntervalMinutes);
        cmd.Parameters.AddWithValue("$headless", clean.Headless ? 1 : 0);
        cmd.Parameters.AddWithValue("$enabled", clean.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$updated_at", now.ToString("O", CultureInfo.InvariantCulture));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new KeyNotFoundException($"Automation schedule '{id}' was not found.");
        }

        return ReadRow(reader);
    }

    /// <inheritdoc />
    public async Task RecordRunResultAsync(
        Guid id,
        DateTimeOffset ranAtUtc,
        bool succeeded,
        string? errorMessage,
        CancellationToken cancellationToken = default)
    {
        var cleanError = string.IsNullOrWhiteSpace(errorMessage)
            ? null
            : errorMessage.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
        if (cleanError is { Length: > 500 })
        {
            cleanError = cleanError[..500];
        }

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE automation_schedules
            SET last_run_at = $ran_at,
                last_run_succeeded = $ok,
                last_error = $err
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        cmd.Parameters.AddWithValue("$ran_at", ranAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$ok", succeeded ? 1 : 0);
        cmd.Parameters.AddWithValue("$err", (object?)cleanError ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM automation_schedules WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>将游标行反序列化为 <see cref="AutomationSchedule"/>。</summary>
    /// <param name="reader">SQLite 数据读取器。</param>
    /// <returns>任务记录。</returns>
    private static AutomationSchedule ReadRow(SqliteDataReader reader)
    {
        var id = Guid.Parse(reader.GetString(0));
        var name = reader.GetString(1);
        var scriptPath = reader.GetString(2);
        Guid? targetProfileId = reader.IsDBNull(3) ? null : Guid.Parse(reader.GetString(3));
        var targetGroupName = reader.IsDBNull(4) ? null : reader.GetString(4);
        var intervalMinutes = reader.GetInt32(5);
        var headless = reader.GetInt32(6) != 0;
        var enabled = reader.GetInt32(7) != 0;
        DateTimeOffset? lastRunAt = reader.IsDBNull(8)
            ? null
            : DateTimeOffset.Parse(reader.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        bool? lastRunOk = reader.IsDBNull(9) ? null : reader.GetInt32(9) != 0;
        var lastError = reader.IsDBNull(10) ? null : reader.GetString(10);
        var createdAt = DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        var updatedAt = DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        return new AutomationSchedule(
            id,
            name,
            scriptPath,
            targetProfileId,
            targetGroupName,
            intervalMinutes,
            headless,
            enabled,
            lastRunAt,
            lastRunOk,
            lastError,
            createdAt,
            updatedAt);
    }
}
