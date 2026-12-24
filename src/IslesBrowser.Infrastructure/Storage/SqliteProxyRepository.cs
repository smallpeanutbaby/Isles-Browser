using System.Globalization;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Infrastructure.Security;
using Microsoft.Data.Sqlite;

namespace IslesBrowser.Infrastructure.Storage;

/// <summary>
/// 基于本地 SQLite 的上游代理池仓储实现，代理密码通过 <see cref="ISecretProtector"/> 加密后存储。
/// </summary>
public sealed class SqliteProxyRepository : IProxyRepository
{
    private readonly SqliteDatabase _database;
    private readonly ISecretProtector _protector;

    /// <summary>
    /// 初始化代理池 SQLite 仓储。
    /// </summary>
    /// <param name="database">
    /// 本地 SQLite 数据库实例。
    /// </param>
    /// <param name="protector">
    /// 用于加密代理密码的本机密钥保护器。
    /// </param>
    public SqliteProxyRepository(SqliteDatabase database, ISecretProtector protector)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProxyServer>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, protocol, host, port, username, password_protected IS NOT NULL, notes, created_at, updated_at,
                   last_check_ok, last_check_latency_ms, last_check_ip, last_check_country, last_check_timezone, last_checked_at, last_check_error
            FROM proxies
            ORDER BY created_at DESC, name ASC;
            """;

        var result = new List<ProxyServer>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(ReadRow(reader));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<ProxyServer?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, name, protocol, host, port, username, password_protected IS NOT NULL, notes, created_at, updated_at,
                   last_check_ok, last_check_latency_ms, last_check_ip, last_check_country, last_check_timezone, last_checked_at, last_check_error
            FROM proxies
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRow(reader)
            : null;
    }

    /// <inheritdoc />
    public async Task<ProxyCredentials?> GetCredentialsByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT protocol, host, port, username, password_protected
            FROM proxies
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var protocol = (ProxyProtocol)reader.GetInt32(0);
        var host = reader.GetString(1);
        var port = reader.GetInt32(2);
        var username = reader.IsDBNull(3) ? null : reader.GetString(3);
        string? password = null;
        if (!reader.IsDBNull(4))
        {
            var blob = (byte[])reader.GetValue(4);
            password = _protector.Unprotect(blob);
        }

        return new ProxyCredentials(protocol, host, port, username, password);
    }

    /// <inheritdoc />
    public async Task<ProxyServer> CreateAsync(ProxyDraft draft, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await CreateCoreAsync(conn, null, _protector, draft, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM proxies WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> ListBoundProfileIdsAsync(Guid proxyId, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await ReadBoundProfileIdsAsync(conn, null, proxyId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ProxyDeleteCheckResult> DeleteIfBindingsMatchAsync(
        Guid proxyId,
        IReadOnlyCollection<Guid> expectedBoundProfileIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedBoundProfileIds);

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            await using var existsCmd = conn.CreateCommand();
            existsCmd.Transaction = tx;
            existsCmd.CommandText = "SELECT COUNT(1) FROM proxies WHERE id = $id;";
            existsCmd.Parameters.AddWithValue("$id", proxyId.ToString("D"));
            var exists = Convert.ToInt64(await existsCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0;
            if (!exists)
            {
                await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new ProxyDeleteCheckResult(ProxyDeleteStatus.NotFound, []);
            }

            var currentBoundIds = await ReadBoundProfileIdsAsync(conn, tx, proxyId, cancellationToken).ConfigureAwait(false);
            var expectedSet = expectedBoundProfileIds.ToHashSet();
            if (currentBoundIds.Count != expectedSet.Count || !expectedSet.SetEquals(currentBoundIds))
            {
                await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new ProxyDeleteCheckResult(ProxyDeleteStatus.BindingsChanged, currentBoundIds);
            }

            await using var deleteCmd = conn.CreateCommand();
            deleteCmd.Transaction = tx;
            deleteCmd.CommandText = "DELETE FROM proxies WHERE id = $id;";
            deleteCmd.Parameters.AddWithValue("$id", proxyId.ToString("D"));
            var affected = await deleteCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return affected > 0
                ? new ProxyDeleteCheckResult(ProxyDeleteStatus.Deleted, currentBoundIds)
                : new ProxyDeleteCheckResult(ProxyDeleteStatus.NotFound, []);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<bool> UpdateHealthAsync(
        Guid proxyId,
        ProxyHealthSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE proxies
            SET last_check_ok = $ok,
                last_check_latency_ms = $latency_ms,
                last_check_ip = $ip,
                last_check_country = $country,
                last_check_timezone = $timezone,
                last_checked_at = $checked_at,
                last_check_error = $error
            WHERE id = $id
              AND (last_checked_at IS NULL OR last_checked_at <= $checked_at);
            """;
        cmd.Parameters.AddWithValue("$id", proxyId.ToString("D"));
        cmd.Parameters.AddWithValue("$ok", snapshot.Ok ? 1 : 0);
        cmd.Parameters.AddWithValue("$latency_ms", (object?)snapshot.LatencyMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ip", (object?)snapshot.EgressIp ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$country", (object?)snapshot.CountryCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$timezone", (object?)snapshot.Timezone ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$checked_at", snapshot.CheckedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$error", (object?)snapshot.ErrorMessage ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>
    /// 在给定连接与可选事务上按稳定顺序查询绑定指定代理的环境标识列表。
    /// </summary>
    /// <param name="conn">已打开的 SQLite 连接。</param>
    /// <param name="transaction">可选活动事务。</param>
    /// <param name="proxyId">代理唯一标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>绑定环境标识列表。</returns>
    private static async Task<IReadOnlyList<Guid>> ReadBoundProfileIdsAsync(
        SqliteConnection conn,
        SqliteTransaction? transaction,
        Guid proxyId,
        CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT id
            FROM profiles
            WHERE proxy_id = $proxy_id
            ORDER BY id ASC;
            """;
        cmd.Parameters.AddWithValue("$proxy_id", proxyId.ToString("D"));

        var result = new List<Guid>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(Guid.Parse(reader.GetString(0)));
        }

        return result;
    }

    /// <summary>
    /// 在调用方提供的连接与可选事务上插入单条代理记录（供跨仓储原子导入复用）。
    /// </summary>
    /// <param name="conn">
    /// 已打开的 SQLite 连接。
    /// </param>
    /// <param name="transaction">
    /// 可选活动事务。
    /// </param>
    /// <param name="protector">
    /// 本机密钥保护器。
    /// </param>
    /// <param name="draft">
    /// 代理创建草稿。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 已持久化的代理信息。
    /// </returns>
    internal static async Task<ProxyServer> CreateCoreAsync(
        SqliteConnection conn,
        SqliteTransaction? transaction,
        ISecretProtector protector,
        ProxyDraft draft,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(draft);
        var clean = draft.NormalizeAndValidate();
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        byte[]? protectedPassword = clean.Password is null ? null : protector.Protect(clean.Password);

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO proxies (id, name, protocol, host, port, username, password_protected, notes, created_at, updated_at)
            VALUES ($id, $name, $protocol, $host, $port, $username, $password_protected, $notes, $created_at, $updated_at);
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        cmd.Parameters.AddWithValue("$name", clean.Name);
        cmd.Parameters.AddWithValue("$protocol", (int)clean.Protocol);
        cmd.Parameters.AddWithValue("$host", clean.Host);
        cmd.Parameters.AddWithValue("$port", clean.Port);
        cmd.Parameters.AddWithValue("$username", (object?)clean.Username ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$password_protected", (object?)protectedPassword ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$notes", (object?)clean.Notes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created_at", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$updated_at", now.ToString("O", CultureInfo.InvariantCulture));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return new ProxyServer(
            id,
            clean.Name,
            clean.Protocol,
            clean.Host,
            clean.Port,
            clean.Username,
            protectedPassword is not null,
            clean.Notes,
            now,
            now);
    }

    /// <summary>
    /// 在调用方提供的只读事务快照中导出全部代理记录并按需在内存中解密密码。
    /// </summary>
    /// <param name="conn">已打开的 SQLite 连接。</param>
    /// <param name="transaction">活动只读事务。</param>
    /// <param name="protector">本机密钥保护器。</param>
    /// <param name="includePasswords">是否解密并包含代理密码。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>按创建时间倒序的代理导出记录列表。</returns>
    internal static async Task<List<ProxyTransferRecord>> ListAllForExportAsync(
        SqliteConnection conn,
        SqliteTransaction transaction,
        ISecretProtector protector,
        bool includePasswords,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(protector);

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT id, name, protocol, host, port, username, password_protected, notes
            FROM proxies
            ORDER BY created_at DESC, name ASC;
            """;

        var result = new List<ProxyTransferRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = Guid.Parse(reader.GetString(0));
            var name = reader.GetString(1);
            var protocol = (ProxyProtocol)reader.GetInt32(2);
            var host = reader.GetString(3);
            var port = reader.GetInt32(4);
            var username = reader.IsDBNull(5) ? null : reader.GetString(5);
            string? password = null;
            if (includePasswords && !reader.IsDBNull(6))
            {
                var blob = (byte[])reader.GetValue(6);
                password = protector.Unprotect(blob);
            }

            var notes = reader.IsDBNull(7) ? null : reader.GetString(7);
            result.Add(new ProxyTransferRecord(id, name, protocol, host, port, username, password, notes));
        }

        return result;
    }

    /// <summary>
    /// 将当前游标行反序列化为不含明文密码的 <see cref="ProxyServer"/> 记录。
    /// </summary>
    /// <param name="reader">
    /// 已定位到有效行的 SQLite 数据读取器。
    /// </param>
    /// <returns>
    /// 对应的 <see cref="ProxyServer"/> 实例。
    /// </returns>
    private static ProxyServer ReadRow(SqliteDataReader reader)
    {
        var id = Guid.Parse(reader.GetString(0));
        var name = reader.GetString(1);
        var protocol = (ProxyProtocol)reader.GetInt32(2);
        var host = reader.GetString(3);
        var port = reader.GetInt32(4);
        var username = reader.IsDBNull(5) ? null : reader.GetString(5);
        var hasPassword = reader.GetInt64(6) != 0;
        var notes = reader.IsDBNull(7) ? null : reader.GetString(7);
        var createdAt = DateTimeOffset.Parse(reader.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        var updatedAt = DateTimeOffset.Parse(reader.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        ProxyHealthSnapshot? lastHealth = null;
        if (!reader.IsDBNull(10) && !reader.IsDBNull(15))
        {
            lastHealth = new ProxyHealthSnapshot(
                Ok: reader.GetInt64(10) != 0,
                LatencyMs: reader.IsDBNull(11) ? null : reader.GetInt32(11),
                EgressIp: reader.IsDBNull(12) ? null : reader.GetString(12),
                CountryCode: reader.IsDBNull(13) ? null : reader.GetString(13),
                Timezone: reader.IsDBNull(14) ? null : reader.GetString(14),
                CheckedAtUtc: DateTimeOffset.Parse(reader.GetString(15), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                ErrorMessage: reader.IsDBNull(16) ? null : reader.GetString(16));
        }

        return new ProxyServer(id, name, protocol, host, port, username, hasPassword, notes, createdAt, updatedAt, lastHealth);
    }
}
