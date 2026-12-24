using System.Globalization;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Transfer;
using Microsoft.Data.Sqlite;

namespace IslesBrowser.Infrastructure.Storage;

/// <summary>
/// 基于本地 SQLite 的可复用环境与细粒度指纹预设模板仓储实现。
/// </summary>
public sealed class SqliteProfileTemplateRepository : IProfileTemplateRepository
{
    private readonly SqliteDatabase _database;

    /// <summary>
    /// 初始化环境模板 SQLite 仓储。
    /// </summary>
    /// <param name="database">本地 SQLite 数据库实例。</param>
    public SqliteProfileTemplateRepository(SqliteDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProfileTemplate>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, description, default_group_name, fingerprint_overrides, startup_urls, bookmarks, created_at, updated_at, extension_paths_json
            FROM profile_templates
            ORDER BY created_at DESC, name ASC;
            """;

        var result = new List<ProfileTemplate>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(ReadRow(reader));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<ProfileTemplate?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, description, default_group_name, fingerprint_overrides, startup_urls, bookmarks, created_at, updated_at, extension_paths_json
            FROM profile_templates
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRow(reader)
            : null;
    }

    /// <inheritdoc />
    public async Task<ProfileTemplate> CreateAsync(ProfileTemplateDraft draft, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await CreateCoreAsync(conn, null, draft, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ProfileTemplate> UpdateAsync(Guid id, ProfileTemplateDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var clean = draft.NormalizeAndValidate();
        var serializedOverrides = clean.FingerprintOverrides?.Serialize();
        var serializedUrls = ProfileStartupValidator.SerializeStartupUrls(clean.StartupUrls);
        var serializedBookmarks = ProfileStartupValidator.SerializeBookmarks(clean.Bookmarks);
        var serializedExtensions = ProfileExtensionValidator.SerializeExtensionPaths(clean.ExtensionPaths);
        var now = DateTimeOffset.UtcNow;

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE profile_templates
            SET name = $name,
                description = $description,
                default_group_name = $default_group_name,
                fingerprint_overrides = $fingerprint_overrides,
                startup_urls = $startup_urls,
                bookmarks = $bookmarks,
                extension_paths_json = $extension_paths_json,
                updated_at = $updated_at
            WHERE id = $id
            RETURNING id, name, description, default_group_name, fingerprint_overrides, startup_urls, bookmarks, created_at, updated_at, extension_paths_json;
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        cmd.Parameters.AddWithValue("$name", clean.Name);
        cmd.Parameters.AddWithValue("$description", (object?)clean.Description ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$default_group_name", (object?)clean.DefaultGroupName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fingerprint_overrides", (object?)serializedOverrides ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$startup_urls", (object?)serializedUrls ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$bookmarks", (object?)serializedBookmarks ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$extension_paths_json", (object?)serializedExtensions ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$updated_at", now.ToString("O", CultureInfo.InvariantCulture));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new KeyNotFoundException($"Profile template '{id}' was not found.");
        }

        return ReadRow(reader);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM profile_templates WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>在给定连接与可选事务上插入单条模板记录（供备份恢复事务复用）。</summary>
    /// <param name="conn">已打开的 SQLite 连接。</param>
    /// <param name="transaction">可选活动事务。</param>
    /// <param name="draft">模板草稿。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>持久化后的模板对象。</returns>
    internal static async Task<ProfileTemplate> CreateCoreAsync(
        SqliteConnection conn,
        SqliteTransaction? transaction,
        ProfileTemplateDraft draft,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(draft);
        var clean = draft.NormalizeAndValidate();
        var serializedOverrides = clean.FingerprintOverrides?.Serialize();
        var serializedUrls = ProfileStartupValidator.SerializeStartupUrls(clean.StartupUrls);
        var serializedBookmarks = ProfileStartupValidator.SerializeBookmarks(clean.Bookmarks);
        var serializedExtensions = ProfileExtensionValidator.SerializeExtensionPaths(clean.ExtensionPaths);
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO profile_templates (id, name, description, default_group_name, fingerprint_overrides, startup_urls, bookmarks, extension_paths_json, created_at, updated_at)
            VALUES ($id, $name, $description, $default_group_name, $fingerprint_overrides, $startup_urls, $bookmarks, $extension_paths_json, $created_at, $updated_at);
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        cmd.Parameters.AddWithValue("$name", clean.Name);
        cmd.Parameters.AddWithValue("$description", (object?)clean.Description ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$default_group_name", (object?)clean.DefaultGroupName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fingerprint_overrides", (object?)serializedOverrides ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$startup_urls", (object?)serializedUrls ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$bookmarks", (object?)serializedBookmarks ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$extension_paths_json", (object?)serializedExtensions ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created_at", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$updated_at", now.ToString("O", CultureInfo.InvariantCulture));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return new ProfileTemplate(
            id,
            clean.Name,
            clean.Description,
            clean.DefaultGroupName,
            clean.FingerprintOverrides,
            clean.StartupUrls,
            clean.Bookmarks,
            now,
            now,
            clean.ExtensionPaths);
    }

    /// <summary>在只读事务快照中导出全部模板记录。</summary>
    /// <param name="conn">SQLite 连接。</param>
    /// <param name="transaction">活动只读事务。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>模板导出记录列表。</returns>
    internal static async Task<List<ProfileTemplateTransferRecord>> ListAllForExportAsync(
        SqliteConnection conn,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(transaction);

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT id, name, description, default_group_name, fingerprint_overrides, startup_urls, bookmarks, extension_paths_json
            FROM profile_templates
            ORDER BY created_at DESC, name ASC;
            """;

        var result = new List<ProfileTemplateTransferRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = Guid.Parse(reader.GetString(0));
            var name = reader.GetString(1);
            var description = reader.IsDBNull(2) ? null : reader.GetString(2);
            var defaultGroup = reader.IsDBNull(3) ? null : reader.GetString(3);
            var overrides = reader.IsDBNull(4) ? null : FingerprintOverrides.Deserialize(reader.GetString(4));
            var urls = reader.IsDBNull(5) ? null : ProfileStartupValidator.DeserializeStartupUrls(reader.GetString(5));
            var bookmarks = reader.IsDBNull(6) ? null : ProfileStartupValidator.DeserializeBookmarks(reader.GetString(6));
            var extensions = reader.IsDBNull(7) ? null : ProfileExtensionValidator.DeserializeExtensionPaths(reader.GetString(7));
            result.Add(new ProfileTemplateTransferRecord(id, name, description, defaultGroup, overrides, urls, bookmarks, extensions));
        }

        return result;
    }

    /// <summary>将游标行反序列化为 <see cref="ProfileTemplate"/>。</summary>
    /// <param name="reader">SQLite 读取器。</param>
    /// <returns>模板实例。</returns>
    private static ProfileTemplate ReadRow(SqliteDataReader reader)
    {
        var id = Guid.Parse(reader.GetString(0));
        var name = reader.GetString(1);
        var description = reader.IsDBNull(2) ? null : reader.GetString(2);
        var defaultGroup = reader.IsDBNull(3) ? null : reader.GetString(3);
        var overrides = reader.IsDBNull(4) ? null : FingerprintOverrides.Deserialize(reader.GetString(4));
        var urls = reader.IsDBNull(5) ? null : ProfileStartupValidator.DeserializeStartupUrls(reader.GetString(5));
        var bookmarks = reader.IsDBNull(6) ? null : ProfileStartupValidator.DeserializeBookmarks(reader.GetString(6));
        var createdAt = DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        var updatedAt = DateTimeOffset.Parse(reader.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        var extensions = reader.IsDBNull(9) ? null : ProfileExtensionValidator.DeserializeExtensionPaths(reader.GetString(9));
        return new ProfileTemplate(id, name, description, defaultGroup, overrides, urls, bookmarks, createdAt, updatedAt, extensions);
    }
}
