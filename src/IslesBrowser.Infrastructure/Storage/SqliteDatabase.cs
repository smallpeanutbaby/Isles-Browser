using Microsoft.Data.Sqlite;

namespace IslesBrowser.Infrastructure.Storage;

/// <summary>
/// 管理本地 SQLite 数据库连接工厂与表结构初始化（启用 WAL 日志模式与外键约束）。
/// </summary>
public sealed class SqliteDatabase
{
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
        }.ToString();
    }

    /// <summary>
    /// 打开一条已启用外键约束的新 SQLite 连接。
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
        return connection;
    }

    /// <summary>
    /// 幂等初始化数据库表结构与索引（<c>proxies</c>、<c>profiles</c>）。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 初始化完成后的异步任务。
    /// </returns>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;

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
            """;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
