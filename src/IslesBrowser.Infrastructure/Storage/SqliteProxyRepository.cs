using System.Globalization;
using IslesBrowser.Core.Proxies;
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
            SELECT id, name, protocol, host, port, username, password_protected IS NOT NULL, notes, created_at, updated_at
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
            SELECT id, name, protocol, host, port, username, password_protected IS NOT NULL, notes, created_at, updated_at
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
        ArgumentNullException.ThrowIfNull(draft);
        var clean = draft.NormalizeAndValidate();
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        byte[]? protectedPassword = clean.Password is null ? null : _protector.Protect(clean.Password);

        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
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

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM proxies WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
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
        return new ProxyServer(id, name, protocol, host, port, username, hasPassword, notes, createdAt, updatedAt);
    }
}
