using System.Globalization;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Transfer;
using Microsoft.Data.Sqlite;

namespace IslesBrowser.Infrastructure.Storage;

/// <summary>
/// 基于本地 SQLite 的浏览器环境仓储实现。
/// </summary>
public sealed class SqliteProfileRepository : IProfileRepository
{
    private readonly SqliteDatabase _database;

    /// <summary>
    /// 初始化浏览器环境 SQLite 仓储。
    /// </summary>
    /// <param name="database">
    /// 本地 SQLite 数据库实例。
    /// </param>
    public SqliteProfileRepository(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BrowserProfile>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, group_name, proxy_id, notes, created_at, updated_at
            FROM profiles
            ORDER BY created_at DESC, name ASC;
            """;

        var result = new List<BrowserProfile>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(ReadRow(reader));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<BrowserProfile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, group_name, proxy_id, notes, created_at, updated_at
            FROM profiles
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRow(reader)
            : null;
    }

    /// <inheritdoc />
    public async Task<BrowserProfile> CreateAsync(ProfileDraft draft, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await CreateCoreAsync(conn, null, draft, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<BrowserProfile> UpdateAsync(Guid id, ProfileDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var clean = draft.NormalizeAndValidate();
        var now = DateTimeOffset.UtcNow;

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE profiles
            SET name = $name,
                group_name = $group_name,
                proxy_id = $proxy_id,
                notes = $notes,
                updated_at = $updated_at
            WHERE id = $id
            RETURNING id, name, group_name, proxy_id, notes, created_at, updated_at;
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        cmd.Parameters.AddWithValue("$name", clean.Name);
        cmd.Parameters.AddWithValue("$group_name", (object?)clean.GroupName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$proxy_id", (object?)clean.ProxyId?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$notes", (object?)clean.Notes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$updated_at", now.ToString("O", CultureInfo.InvariantCulture));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new KeyNotFoundException($"Profile '{id}' was not found.");
        }

        return ReadRow(reader);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM profiles WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>
    /// 在调用方提供的连接与可选事务上插入单条浏览器环境记录（供跨仓储原子导入复用）。
    /// </summary>
    /// <param name="conn">
    /// 已打开的 SQLite 连接。
    /// </param>
    /// <param name="transaction">
    /// 可选活动事务。
    /// </param>
    /// <param name="draft">
    /// 环境创建草稿。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 已持久化的环境对象。
    /// </returns>
    internal static async Task<BrowserProfile> CreateCoreAsync(
        SqliteConnection conn,
        SqliteTransaction? transaction,
        ProfileDraft draft,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(draft);
        var clean = draft.NormalizeAndValidate();
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO profiles (id, name, group_name, proxy_id, notes, created_at, updated_at)
            VALUES ($id, $name, $group_name, $proxy_id, $notes, $created_at, $updated_at);
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        cmd.Parameters.AddWithValue("$name", clean.Name);
        cmd.Parameters.AddWithValue("$group_name", (object?)clean.GroupName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$proxy_id", (object?)clean.ProxyId?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$notes", (object?)clean.Notes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created_at", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$updated_at", now.ToString("O", CultureInfo.InvariantCulture));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return new BrowserProfile(id, clean.Name, clean.GroupName, clean.ProxyId, clean.Notes, now, now);
    }

    /// <summary>
    /// 在调用方提供的只读事务快照中导出全部浏览器环境记录。
    /// </summary>
    /// <param name="conn">已打开的 SQLite 连接。</param>
    /// <param name="transaction">活动只读事务。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>按创建时间倒序的环境导出记录列表。</returns>
    internal static async Task<List<ProfileTransferRecord>> ListAllForExportAsync(
        SqliteConnection conn,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(transaction);

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT id, name, group_name, proxy_id, notes
            FROM profiles
            ORDER BY created_at DESC, name ASC;
            """;

        var result = new List<ProfileTransferRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = Guid.Parse(reader.GetString(0));
            var name = reader.GetString(1);
            var groupName = reader.IsDBNull(2) ? null : reader.GetString(2);
            Guid? proxyId = reader.IsDBNull(3) ? null : Guid.Parse(reader.GetString(3));
            var notes = reader.IsDBNull(4) ? null : reader.GetString(4);
            result.Add(new ProfileTransferRecord(id, name, groupName, proxyId, notes));
        }

        return result;
    }

    /// <summary>
    /// 将当前游标行反序列化为 <see cref="BrowserProfile"/> 记录。
    /// </summary>
    /// <param name="reader">
    /// 已定位到有效行的 SQLite 数据读取器。
    /// </param>
    /// <returns>
    /// 对应的 <see cref="BrowserProfile"/> 实例。
    /// </returns>
    private static BrowserProfile ReadRow(SqliteDataReader reader)
    {
        var id = Guid.Parse(reader.GetString(0));
        var name = reader.GetString(1);
        var groupName = reader.IsDBNull(2) ? null : reader.GetString(2);
        Guid? proxyId = reader.IsDBNull(3) ? null : Guid.Parse(reader.GetString(3));
        var notes = reader.IsDBNull(4) ? null : reader.GetString(4);
        var createdAt = DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        var updatedAt = DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        return new BrowserProfile(id, name, groupName, proxyId, notes, createdAt, updatedAt);
    }
}
