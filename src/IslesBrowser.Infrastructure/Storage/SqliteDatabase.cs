using IslesBrowser.Core.Storage;
using Microsoft.Data.Sqlite;

namespace IslesBrowser.Infrastructure.Storage;

/// <summary>
/// 管理本地 SQLite 数据库连接工厂、外键与忙等待超时配置，以及基于 <c>PRAGMA user_version</c> 的幂等结构迁移。
/// </summary>
public sealed class SqliteDatabase : IWorkspaceInitializer
{
    /// <summary>
    /// 当前支持的最新本地数据库结构版本号（v2 新增 <c>profiles.fingerprint_overrides</c> 细粒度指纹覆写列）。
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    private const int BusyTimeoutMilliseconds = 5000;

    private readonly AppPaths _paths;
    private readonly string _connectionString;

    /// <summary>
    /// 初始化本地 SQLite 数据库包装器。
    /// </summary>
    /// <param name="paths">
    /// 本机路径解析器，用于定位 <c>isles.db</c>。
    /// </param>
    public SqliteDatabase(AppPaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _paths.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false,
            DefaultTimeout = 5,
        }.ToString();
    }

    /// <summary>
    /// 打开一条已启用外键约束与 5 秒忙等待超时的新 SQLite 连接。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 已处于打开状态的 <see cref="SqliteConnection"/> 实例（由调用方负责释放）。
    /// </returns>
    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        _paths.EnsureDirectories();
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var pragma = connection.CreateCommand();
        pragma.CommandText = $"PRAGMA foreign_keys = ON; PRAGMA busy_timeout = {BusyTimeoutMilliseconds};";
        await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>
    /// 幂等初始化数据库表结构、索引并按 <c>PRAGMA user_version</c> 顺序执行事务迁移。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 初始化与迁移完成后的异步任务。
    /// </returns>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using (var walCmd = conn.CreateCommand())
        {
            walCmd.CommandText = "PRAGMA journal_mode = WAL;";
            await walCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var version = await ReadSchemaVersionAsync(conn, cancellationToken).ConfigureAwait(false);
        if (version > CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"Local database schema version {version} is newer than supported version {CurrentSchemaVersion}.");
        }

        if (version < 1)
        {
            await ApplyMigrationV1Async(conn, cancellationToken).ConfigureAwait(false);
        }

        if (version < 2)
        {
            await ApplyMigrationV2Async(conn, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 读取当前数据库记录的 <c>PRAGMA user_version</c> 结构版本号。
    /// </summary>
    /// <param name="conn">
    /// 已打开的 SQLite 连接。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 数据库结构版本号。
    /// </returns>
    public static async Task<int> ReadSchemaVersionAsync(SqliteConnection conn, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conn);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        var scalar = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(scalar, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 在单个事务中执行 v1 初始表结构与索引创建，并写入 <c>user_version = 1</c>。
    /// </summary>
    /// <param name="conn">
    /// 已打开的 SQLite 连接。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 迁移完成后的异步任务。
    /// </returns>
    private static async Task ApplyMigrationV1Async(SqliteConnection conn, CancellationToken cancellationToken)
    {
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS proxies (
                id                 TEXT PRIMARY KEY,
                name               TEXT NOT NULL,
                protocol           INTEGER NOT NULL,
                host               TEXT NOT NULL,
                port               INTEGER NOT NULL,
                username           TEXT NULL,
                password_protected BLOB NULL,
                notes              TEXT NULL,
                created_at         TEXT NOT NULL,
                updated_at         TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS profiles (
                id          TEXT PRIMARY KEY,
                name        TEXT NOT NULL,
                group_name  TEXT NULL,
                proxy_id    TEXT NULL REFERENCES proxies(id) ON DELETE SET NULL,
                notes       TEXT NULL,
                created_at  TEXT NOT NULL,
                updated_at  TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_profiles_created_at ON profiles(created_at DESC);
            CREATE INDEX IF NOT EXISTS idx_proxies_created_at ON proxies(created_at DESC);
            PRAGMA user_version = 1;
            """;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 在单个事务中执行 v2 结构迁移：为 <c>profiles</c> 表幂等添加 <c>fingerprint_overrides</c> 列并写入 <c>user_version = 2</c>。
    /// </summary>
    /// <param name="conn">
    /// 已打开的 SQLite 连接。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 迁移完成后的异步任务。
    /// </returns>
    private static async Task ApplyMigrationV2Async(SqliteConnection conn, CancellationToken cancellationToken)
    {
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var hasColumn = false;
        await using (var infoCmd = conn.CreateCommand())
        {
            infoCmd.Transaction = tx;
            infoCmd.CommandText = "PRAGMA table_info(profiles);";
            await using var reader = await infoCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(1), "fingerprint_overrides", StringComparison.OrdinalIgnoreCase))
                {
                    hasColumn = true;
                    break;
                }
            }
        }

        await using (var alterCmd = conn.CreateCommand())
        {
            alterCmd.Transaction = tx;
            alterCmd.CommandText = hasColumn
                ? "PRAGMA user_version = 2;"
                : """
                  ALTER TABLE profiles ADD COLUMN fingerprint_overrides TEXT NULL;
                  PRAGMA user_version = 2;
                  """;
            await alterCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
