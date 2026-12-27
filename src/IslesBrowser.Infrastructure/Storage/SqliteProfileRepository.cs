using System.Globalization;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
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
            SELECT id, name, group_name, proxy_id, notes, created_at, updated_at, fingerprint_overrides, startup_urls, bookmarks, extension_paths_json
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
            SELECT id, name, group_name, proxy_id, notes, created_at, updated_at, fingerprint_overrides, startup_urls, bookmarks, extension_paths_json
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
        ArgumentNullException.ThrowIfNull(draft);
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            var created = await CreateCoreAsync(conn, tx, draft, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return created;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public Task<BrowserProfile> UpdateAsync(Guid id, ProfileDraft draft, CancellationToken cancellationToken = default) =>
        UpdateAsync(id, draft, expectedUpdatedAt: null, cancellationToken);

    /// <inheritdoc />
    public async Task<BrowserProfile> UpdateAsync(
        Guid id,
        ProfileDraft draft,
        DateTimeOffset? expectedUpdatedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var clean = draft.NormalizeAndValidate();
        var serializedOverrides = clean.FingerprintOverrides?.Serialize();
        var serializedUrls = ProfileStartupValidator.SerializeStartupUrls(clean.StartupUrls);
        var serializedBookmarks = ProfileStartupValidator.SerializeBookmarks(clean.Bookmarks);
        var serializedExtensions = ProfileExtensionValidator.SerializeExtensionPaths(clean.ExtensionPaths);

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            var currentUpdatedAtText = await ReadUpdatedAtTextAsync(conn, tx, id, cancellationToken).ConfigureAwait(false)
                ?? throw new KeyNotFoundException($"Profile '{id}' was not found.");
            var currentUpdatedAt = DateTimeOffset.Parse(currentUpdatedAtText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

            if (expectedUpdatedAt.HasValue && currentUpdatedAt != expectedUpdatedAt.Value)
            {
                throw new ProfileConcurrencyException(id, expectedUpdatedAt.Value, currentUpdatedAt);
            }

            if (clean.ProxyId is Guid proxyId)
            {
                await EnsureProxyExistsAsync(conn, tx, proxyId, cancellationToken).ConfigureAwait(false);
            }

            // 单调递增 updated_at，确保同一时钟滴答内的连续更新也拥有严格不同的并发版本令牌。
            var nextUpdatedAt = DateTimeOffset.UtcNow;
            if (nextUpdatedAt <= currentUpdatedAt)
            {
                nextUpdatedAt = currentUpdatedAt.AddTicks(1);
            }

            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE profiles
                SET name = $name,
                    group_name = $group_name,
                    proxy_id = $proxy_id,
                    notes = $notes,
                    fingerprint_overrides = $fingerprint_overrides,
                    startup_urls = $startup_urls,
                    bookmarks = $bookmarks,
                    extension_paths_json = $extension_paths_json,
                    updated_at = $updated_at
                WHERE id = $id AND updated_at = $expected_updated_at
                RETURNING id, name, group_name, proxy_id, notes, created_at, updated_at, fingerprint_overrides, startup_urls, bookmarks, extension_paths_json;
                """;
            cmd.Parameters.AddWithValue("$id", id.ToString("D"));
            cmd.Parameters.AddWithValue("$expected_updated_at", currentUpdatedAtText);
            cmd.Parameters.AddWithValue("$name", clean.Name);
            cmd.Parameters.AddWithValue("$group_name", (object?)clean.GroupName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$proxy_id", (object?)clean.ProxyId?.ToString("D") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$notes", (object?)clean.Notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$fingerprint_overrides", (object?)serializedOverrides ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$startup_urls", (object?)serializedUrls ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$bookmarks", (object?)serializedBookmarks ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$extension_paths_json", (object?)serializedExtensions ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$updated_at", nextUpdatedAt.ToString("O", CultureInfo.InvariantCulture));

            BrowserProfile updated;
            try
            {
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var latestText = await ReadUpdatedAtTextAsync(conn, tx, id, cancellationToken).ConfigureAwait(false)
                        ?? throw new KeyNotFoundException($"Profile '{id}' was not found.");
                    var latest = DateTimeOffset.Parse(latestText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                    throw new ProfileConcurrencyException(id, expectedUpdatedAt ?? currentUpdatedAt, latest);
                }

                updated = ReadRow(reader);
            }
            catch (SqliteException ex) when (IsForeignKeyViolation(ex) && clean.ProxyId is Guid missingProxyId)
            {
                throw new ProxyReferenceNotFoundException(missingProxyId);
            }

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return updated;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            // 外键会把任务的目标环境置空，而空目标表示“全部环境”；必须先停用并标记，避免任务改为对所有环境执行。
            await using (var orphan = conn.CreateCommand())
            {
                orphan.Transaction = tx;
                orphan.CommandText = """
                    UPDATE automation_schedules
                    SET enabled = 0,
                        target_deleted = 1,
                        updated_at = $updated_at
                    WHERE target_profile_id = $id;
                    """;
                orphan.Parameters.AddWithValue("$id", id.ToString("D"));
                orphan.Parameters.AddWithValue("$updated_at", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                await orphan.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM profiles WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id.ToString("D"));
            var deleted = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return deleted;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<int> BulkUpdateProxyAsync(
        IReadOnlyCollection<Guid> profileIds,
        Guid? proxyId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profileIds);
        var uniqueIds = profileIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (uniqueIds.Count == 0)
        {
            return 0;
        }

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            if (proxyId is Guid targetProxy)
            {
                await EnsureProxyExistsAsync(conn, tx, targetProxy, cancellationToken).ConfigureAwait(false);
            }

            var affected = 0;
            foreach (var profileId in uniqueIds)
            {
                var currentText = await ReadUpdatedAtTextAsync(conn, tx, profileId, cancellationToken).ConfigureAwait(false);
                if (currentText is null)
                {
                    continue;
                }

                var current = DateTimeOffset.Parse(currentText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                var next = DateTimeOffset.UtcNow;
                if (next <= current)
                {
                    next = current.AddTicks(1);
                }

                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE profiles SET proxy_id = $proxy_id, updated_at = $updated_at WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", profileId.ToString("D"));
                cmd.Parameters.AddWithValue("$proxy_id", (object?)proxyId?.ToString("D") ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$updated_at", next.ToString("O", CultureInfo.InvariantCulture));
                try
                {
                    affected += await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (SqliteException ex) when (IsForeignKeyViolation(ex) && proxyId is Guid missingProxy)
                {
                    throw new ProxyReferenceNotFoundException(missingProxy);
                }
            }

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return affected;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<int> BulkUpdateGroupAsync(
        IReadOnlyCollection<Guid> profileIds,
        string? groupName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profileIds);
        var cleanGroup = string.IsNullOrWhiteSpace(groupName) ? null : groupName.Trim();
        if (cleanGroup is not null && cleanGroup.Length > ProfileDraft.MaxGroupLength)
        {
            throw new ArgumentException($"Group name cannot exceed {ProfileDraft.MaxGroupLength} characters.", nameof(groupName));
        }

        var uniqueIds = profileIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (uniqueIds.Count == 0)
        {
            return 0;
        }

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            var affected = 0;
            foreach (var profileId in uniqueIds)
            {
                var currentText = await ReadUpdatedAtTextAsync(conn, tx, profileId, cancellationToken).ConfigureAwait(false);
                if (currentText is null)
                {
                    continue;
                }

                var current = DateTimeOffset.Parse(currentText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                var next = DateTimeOffset.UtcNow;
                if (next <= current)
                {
                    next = current.AddTicks(1);
                }

                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE profiles SET group_name = $group_name, updated_at = $updated_at WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", profileId.ToString("D"));
                cmd.Parameters.AddWithValue("$group_name", (object?)cleanGroup ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$updated_at", next.ToString("O", CultureInfo.InvariantCulture));
                affected += await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return affected;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<int> BulkUpdateExtensionsAsync(
        IReadOnlyCollection<Guid> profileIds,
        IReadOnlyList<string>? extensionPaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profileIds);
        var serializedExtensions = ProfileExtensionValidator.SerializeExtensionPaths(extensionPaths);
        var uniqueIds = profileIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (uniqueIds.Count == 0)
        {
            return 0;
        }

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            var affected = 0;
            foreach (var profileId in uniqueIds)
            {
                var currentText = await ReadUpdatedAtTextAsync(conn, tx, profileId, cancellationToken).ConfigureAwait(false);
                if (currentText is null)
                {
                    continue;
                }

                var current = DateTimeOffset.Parse(currentText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                var next = DateTimeOffset.UtcNow;
                if (next <= current)
                {
                    next = current.AddTicks(1);
                }

                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE profiles SET extension_paths_json = $ext, updated_at = $updated_at WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", profileId.ToString("D"));
                cmd.Parameters.AddWithValue("$ext", (object?)serializedExtensions ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$updated_at", next.ToString("O", CultureInfo.InvariantCulture));
                affected += await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return affected;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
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
        var serializedOverrides = clean.FingerprintOverrides?.Serialize();
        var serializedUrls = ProfileStartupValidator.SerializeStartupUrls(clean.StartupUrls);
        var serializedBookmarks = ProfileStartupValidator.SerializeBookmarks(clean.Bookmarks);
        var serializedExtensions = ProfileExtensionValidator.SerializeExtensionPaths(clean.ExtensionPaths);
        if (clean.ProxyId is Guid proxyId)
        {
            await EnsureProxyExistsAsync(conn, transaction, proxyId, cancellationToken).ConfigureAwait(false);
        }

        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO profiles (id, name, group_name, proxy_id, notes, fingerprint_overrides, startup_urls, bookmarks, extension_paths_json, created_at, updated_at)
            VALUES ($id, $name, $group_name, $proxy_id, $notes, $fingerprint_overrides, $startup_urls, $bookmarks, $extension_paths_json, $created_at, $updated_at);
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        cmd.Parameters.AddWithValue("$name", clean.Name);
        cmd.Parameters.AddWithValue("$group_name", (object?)clean.GroupName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$proxy_id", (object?)clean.ProxyId?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$notes", (object?)clean.Notes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fingerprint_overrides", (object?)serializedOverrides ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$startup_urls", (object?)serializedUrls ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$bookmarks", (object?)serializedBookmarks ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$extension_paths_json", (object?)serializedExtensions ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created_at", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$updated_at", now.ToString("O", CultureInfo.InvariantCulture));
        try
        {
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException ex) when (IsForeignKeyViolation(ex) && clean.ProxyId is Guid missingProxyId)
        {
            throw new ProxyReferenceNotFoundException(missingProxyId);
        }

        return new BrowserProfile(id, clean.Name, clean.GroupName, clean.ProxyId, clean.Notes, now, now, clean.FingerprintOverrides, clean.StartupUrls, clean.Bookmarks, clean.ExtensionPaths);
    }

    /// <summary>在活动事务内读取指定环境的原始 <c>updated_at</c> 文本。</summary>
    /// <param name="conn">SQLite 连接。</param>
    /// <param name="transaction">活动事务。</param>
    /// <param name="id">环境标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在时返回 <c>updated_at</c> 文本，否则返回 <see langword="null"/>。</returns>
    private static async Task<string?> ReadUpdatedAtTextAsync(
        SqliteConnection conn,
        SqliteTransaction transaction,
        Guid id,
        CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT updated_at FROM profiles WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        var scalar = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return scalar is string text ? text : null;
    }

    /// <summary>在同一写事务内校验被引用的上游代理行仍然存在。</summary>
    /// <param name="conn">SQLite 连接。</param>
    /// <param name="transaction">可选活动事务。</param>
    /// <param name="proxyId">代理唯一标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步校验任务。</returns>
    private static async Task EnsureProxyExistsAsync(
        SqliteConnection conn,
        SqliteTransaction? transaction,
        Guid proxyId,
        CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT 1 FROM proxies WHERE id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", proxyId.ToString("D"));
        var found = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (found is null or DBNull)
        {
            throw new ProxyReferenceNotFoundException(proxyId);
        }
    }

    /// <summary>判断 <see cref="SqliteException"/> 是否为 SQLite 外键约束错误（<c>SQLITE_CONSTRAINT_FOREIGNKEY = 787</c>）。</summary>
    /// <param name="ex">SQLite 异常。</param>
    /// <returns>外键约束违例返回 <see langword="true"/>。</returns>
    private static bool IsForeignKeyViolation(SqliteException ex) =>
        ex.SqliteErrorCode == 19 && ex.SqliteExtendedErrorCode == 787;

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
            SELECT id, name, group_name, proxy_id, notes, fingerprint_overrides, startup_urls, bookmarks, extension_paths_json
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
            var overrides = reader.IsDBNull(5) ? null : FingerprintOverrides.Deserialize(reader.GetString(5));
            var startupUrls = reader.IsDBNull(6) ? null : ProfileStartupValidator.DeserializeStartupUrls(reader.GetString(6));
            var bookmarks = reader.IsDBNull(7) ? null : ProfileStartupValidator.DeserializeBookmarks(reader.GetString(7));
            var extensions = reader.IsDBNull(8) ? null : ProfileExtensionValidator.DeserializeExtensionPaths(reader.GetString(8));
            result.Add(new ProfileTransferRecord(id, name, groupName, proxyId, notes, overrides, startupUrls, bookmarks, extensions));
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
        var overrides = reader.IsDBNull(7) ? null : FingerprintOverrides.Deserialize(reader.GetString(7));
        var startupUrls = reader.IsDBNull(8) ? null : ProfileStartupValidator.DeserializeStartupUrls(reader.GetString(8));
        var bookmarks = reader.IsDBNull(9) ? null : ProfileStartupValidator.DeserializeBookmarks(reader.GetString(9));
        var extensions = reader.IsDBNull(10) ? null : ProfileExtensionValidator.DeserializeExtensionPaths(reader.GetString(10));
        return new BrowserProfile(id, name, groupName, proxyId, notes, createdAt, updatedAt, overrides, startupUrls, bookmarks, extensions);
    }
}
