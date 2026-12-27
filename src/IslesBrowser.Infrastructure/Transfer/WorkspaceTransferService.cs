using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Infrastructure.Logging;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace IslesBrowser.Infrastructure.Transfer;

/// <summary>
/// 提供多行批量代理导入以及基于 PBKDF2-SHA256 + AES-256-GCM 口令加密的工作区备份/恢复实现。
/// 导出在单一只读事务中读取一致性快照；导入在内存中严格预检代理 ID 唯一性与外键引用完整性后，
/// 于单一 SQLite 事务内原子提交全部代理与环境记录，中途取消或异常自动整体回滚。
/// </summary>
public sealed class WorkspaceTransferService : IWorkspaceTransferService
{
    private readonly SqliteDatabase _database;
    private readonly ISecretProtector _protector;
    private readonly IProxyRepository _proxies;
    private readonly ILogger<WorkspaceTransferService> _logger;

    /// <summary>
    /// 初始化工作区批量导入与加密迁移服务。
    /// </summary>
    /// <param name="database">
    /// 本地 SQLite 数据库（提供一致只读快照导出与跨仓储单一原子导入事务）。
    /// </param>
    /// <param name="protector">
    /// 本机密钥保护器（用于导出解密与目标机事务内重新加密代理密码）。
    /// </param>
    /// <param name="profiles">
    /// 本地浏览器环境仓储（保留依赖注入对称性校验）。
    /// </param>
    /// <param name="proxies">
    /// 本地代理池仓储（供多行批量导入逐条写入）。
    /// </param>
    /// <param name="logger">
    /// 可选诊断日志记录器。
    /// </param>
    public WorkspaceTransferService(
        SqliteDatabase database,
        ISecretProtector protector,
        IProfileRepository profiles,
        IProxyRepository proxies,
        ILogger<WorkspaceTransferService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _proxies = proxies ?? throw new ArgumentNullException(nameof(proxies));
        _logger = logger ?? NullLogger<WorkspaceTransferService>.Instance;
    }

    /// <inheritdoc />
    public async Task<BatchProxyImportOutcome> ImportProxiesFromTextAsync(
        string rawLines,
        CancellationToken cancellationToken = default)
    {
        var (validEntries, parseErrors, _) = BatchProxyParser.ParseEntries(rawLines);
        var errors = new List<BatchProxyLineError>(parseErrors);
        var imported = 0;

        for (var i = 0; i < validEntries.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = validEntries[i];
            var draft = entry.Draft;
            try
            {
                await _proxies.CreateAsync(draft, cancellationToken).ConfigureAwait(false);
                imported++;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException or System.Security.Cryptography.CryptographicException or PlatformNotSupportedException or SqliteException)
            {
                InfrastructureLog.BatchProxyImportFailed(_logger, ex, draft.Host, draft.Port);
                errors.Add(new BatchProxyLineError(entry.LineNumber, $"{draft.Host}:{draft.Port}", ex.Message));
            }
        }

        return new BatchProxyImportOutcome(imported, errors);
    }

    /// <inheritdoc />
    public async Task<string> ExportEncryptedBackupAsync(
        string passphrase,
        bool includeProxyPasswords = true,
        CancellationToken cancellationToken = default)
    {
        List<ProxyTransferRecord> proxyRecords;
        List<ProfileTransferRecord> profileRecords;
        List<ProfileTemplateTransferRecord> templateRecords;

        // 在同一 SQLite 事务快照中读取全部代理（含可选解密密码）、环境与模板，防止导出期间并发修改导致引用不一致。
        await using (var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        await using (var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            proxyRecords = await SqliteProxyRepository.ListAllForExportAsync(
                conn,
                tx,
                _protector,
                includeProxyPasswords,
                cancellationToken).ConfigureAwait(false);
            profileRecords = await SqliteProfileRepository.ListAllForExportAsync(
                conn,
                tx,
                cancellationToken).ConfigureAwait(false);
            templateRecords = await SqliteProfileTemplateRepository.ListAllForExportAsync(
                conn,
                tx,
                cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        var package = new WorkspaceExportPackage(
            WorkspaceExportPackage.CurrentSchemaVersion,
            DateTimeOffset.UtcNow,
            proxyRecords,
            profileRecords,
            templateRecords.Count == 0 ? null : templateRecords);

        InfrastructureLog.BackupExported(_logger, profileRecords.Count, proxyRecords.Count);
        return BackupArchiveCrypto.Encrypt(package, passphrase);
    }

    /// <inheritdoc />
    public async Task<WorkspaceImportResult> ImportEncryptedBackupAsync(
        string archiveJson,
        string passphrase,
        CancellationToken cancellationToken = default)
    {
        var package = BackupArchiveCrypto.Decrypt(archiveJson, passphrase);

        // 1. 内存全量预检：验证代理 ID 非空且唯一，以及所有非空 ProxyId 外键引用均存在于备份包中（拒绝静默降级为直连）。
        var seenProxyIds = new HashSet<Guid>();
        var validatedProxies = new List<(Guid OldId, ProxyDraft Draft)>();
        foreach (var proxy in package.Proxies ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (proxy.Id == Guid.Empty)
            {
                throw new FormatException("Backup archive contains a proxy record with an empty ID.");
            }

            if (!seenProxyIds.Add(proxy.Id))
            {
                throw new FormatException($"Backup archive contains duplicate proxy ID '{proxy.Id}'.");
            }

            var draft = new ProxyDraft(
                proxy.Name,
                proxy.Protocol,
                proxy.Host,
                proxy.Port,
                proxy.Username,
                proxy.Password,
                proxy.Notes).NormalizeAndValidate();
            validatedProxies.Add((proxy.Id, draft));
        }

        var validatedProfiles = new List<(Guid OldId, Guid? OldProxyId, ProfileDraft Draft)>();
        foreach (var profile in package.Profiles ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (profile.ProxyId is Guid referencedProxyId && !seenProxyIds.Contains(referencedProxyId))
            {
                throw new FormatException(
                    $"Backup archive profile '{profile.Name}' references missing proxy ID '{referencedProxyId}'.");
            }

            var draft = new ProfileDraft(
                profile.Name,
                profile.GroupName,
                null,
                profile.Notes,
                profile.FingerprintOverrides,
                profile.StartupUrls,
                profile.Bookmarks,
                profile.ExtensionPaths).NormalizeAndValidate();
            validatedProfiles.Add((profile.Id, profile.ProxyId, draft));
        }

        var validatedTemplates = new List<ProfileTemplateDraft>();
        foreach (var tpl in package.Templates ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tplDraft = new ProfileTemplateDraft(
                tpl.Name,
                tpl.Description,
                tpl.DefaultGroupName,
                tpl.FingerprintOverrides,
                tpl.StartupUrls,
                tpl.Bookmarks,
                tpl.ExtensionPaths).NormalizeAndValidate();
            validatedTemplates.Add(tplDraft);
        }

        // 2. 在单一 SQLite 事务内原子写入全部代理、环境与模板，任一环节失败或取消整体回滚。
        await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var proxyIdMap = new Dictionary<Guid, Guid>(validatedProxies.Count);
        foreach (var (oldId, draft) in validatedProxies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var created = await SqliteProxyRepository.CreateCoreAsync(conn, tx, _protector, draft, cancellationToken).ConfigureAwait(false);
            proxyIdMap[oldId] = created.Id;
        }

        var reidentified = new List<string>();
        foreach (var (oldId, oldProxyId, draft) in validatedProfiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Guid? remappedProxyId = oldProxyId is Guid referencedId ? proxyIdMap[referencedId] : null;
            var boundDraft = draft with { ProxyId = remappedProxyId };
            var created = await SqliteProfileRepository.CreateCoreAsync(conn, tx, boundDraft, cancellationToken).ConfigureAwait(false);
            if (!await TryRestoreProfileIdAsync(conn, tx, created.Id, oldId, cancellationToken).ConfigureAwait(false))
            {
                reidentified.Add(created.Name);
            }
        }

        foreach (var tplDraft in validatedTemplates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SqliteProfileTemplateRepository.CreateCoreAsync(conn, tx, tplDraft, cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        InfrastructureLog.BackupImported(_logger, validatedProfiles.Count, validatedProxies.Count);
        return new WorkspaceImportResult(
            validatedProfiles.Count,
            validatedProxies.Count,
            reidentified.Count == 0 ? null : reidentified);
    }

    /// <summary>
    /// 将刚插入的环境改回备份中的标识（确定性指纹由标识派生）；标识为空或已被占用时保留新标识。
    /// </summary>
    /// <param name="conn">SQLite 连接。</param>
    /// <param name="transaction">活动导入事务。</param>
    /// <param name="createdId">刚插入记录的临时标识。</param>
    /// <param name="archivedId">备份中记录的原标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已沿用原标识返回 <see langword="true"/>。</returns>
    private static async Task<bool> TryRestoreProfileIdAsync(
        SqliteConnection conn,
        SqliteTransaction transaction,
        Guid createdId,
        Guid archivedId,
        CancellationToken cancellationToken)
    {
        if (archivedId == Guid.Empty)
        {
            return false;
        }

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            UPDATE profiles
            SET id = $archived_id
            WHERE id = $created_id AND NOT EXISTS (SELECT 1 FROM profiles WHERE id = $archived_id);
            """;
        cmd.Parameters.AddWithValue("$archived_id", archivedId.ToString("D"));
        cmd.Parameters.AddWithValue("$created_id", createdId.ToString("D"));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }
}
