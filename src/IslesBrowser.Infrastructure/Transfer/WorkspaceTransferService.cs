using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Transfer;

namespace IslesBrowser.Infrastructure.Transfer;

/// <summary>
/// 提供多行批量代理导入以及基于 PBKDF2-SHA256 + AES-256-GCM 口令加密的工作区备份/恢复实现。
/// </summary>
public sealed class WorkspaceTransferService : IWorkspaceTransferService
{
    private readonly IProfileRepository _profiles;
    private readonly IProxyRepository _proxies;

    /// <summary>
    /// 初始化工作区批量导入与加密迁移服务。
    /// </summary>
    /// <param name="profiles">
    /// 本地浏览器环境仓储。
    /// </param>
    /// <param name="proxies">
    /// 本地代理池仓储。
    /// </param>
    public WorkspaceTransferService(IProfileRepository profiles, IProxyRepository proxies)
    {
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _proxies = proxies ?? throw new ArgumentNullException(nameof(proxies));
    }

    /// <inheritdoc />
    public async Task<BatchProxyImportOutcome> ImportProxiesFromTextAsync(
        string rawLines,
        CancellationToken cancellationToken = default)
    {
        var parsed = BatchProxyParser.ParseLines(rawLines);
        var errors = new List<BatchProxyLineError>(parsed.Errors);
        var imported = 0;

        for (var i = 0; i < parsed.ValidDrafts.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var draft = parsed.ValidDrafts[i];
            try
            {
                await _proxies.CreateAsync(draft, cancellationToken).ConfigureAwait(false);
                imported++;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException or System.Security.Cryptography.CryptographicException or PlatformNotSupportedException or Microsoft.Data.Sqlite.SqliteException)
            {
                errors.Add(new BatchProxyLineError(0, $"{draft.Host}:{draft.Port}", ex.Message));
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
        var proxies = await _proxies.ListAsync(cancellationToken).ConfigureAwait(false);
        var profiles = await _profiles.ListAsync(cancellationToken).ConfigureAwait(false);

        var proxyRecords = new List<ProxyTransferRecord>(proxies.Count);
        foreach (var proxy in proxies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? password = null;
            if (includeProxyPasswords && proxy.HasPassword)
            {
                var creds = await _proxies.GetCredentialsByIdAsync(proxy.Id, cancellationToken).ConfigureAwait(false);
                password = creds?.Password;
            }

            proxyRecords.Add(new ProxyTransferRecord(
                proxy.Id,
                proxy.Name,
                proxy.Protocol,
                proxy.Host,
                proxy.Port,
                proxy.Username,
                password,
                proxy.Notes));
        }

        var profileRecords = profiles
            .Select(p => new ProfileTransferRecord(p.Id, p.Name, p.GroupName, p.ProxyId, p.Notes))
            .ToList();

        var package = new WorkspaceExportPackage(
            WorkspaceExportPackage.CurrentSchemaVersion,
            DateTimeOffset.UtcNow,
            proxyRecords,
            profileRecords);

        return BackupArchiveCrypto.Encrypt(package, passphrase);
    }

    /// <inheritdoc />
    public async Task<WorkspaceImportResult> ImportEncryptedBackupAsync(
        string archiveJson,
        string passphrase,
        CancellationToken cancellationToken = default)
    {
        var package = BackupArchiveCrypto.Decrypt(archiveJson, passphrase);

        var proxyIdMap = new Dictionary<Guid, Guid>();
        var importedProxies = 0;
        foreach (var proxy in package.Proxies ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            var draft = new ProxyDraft(
                proxy.Name,
                proxy.Protocol,
                proxy.Host,
                proxy.Port,
                proxy.Username,
                proxy.Password,
                proxy.Notes);
            var created = await _proxies.CreateAsync(draft, cancellationToken).ConfigureAwait(false);
            proxyIdMap[proxy.Id] = created.Id;
            importedProxies++;
        }

        var importedProfiles = 0;
        foreach (var profile in package.Profiles ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            Guid? remappedProxyId = profile.ProxyId is Guid oldId && proxyIdMap.TryGetValue(oldId, out var newId)
                ? newId
                : null;
            var draft = new ProfileDraft(
                profile.Name,
                profile.GroupName,
                remappedProxyId,
                profile.Notes);
            await _profiles.CreateAsync(draft, cancellationToken).ConfigureAwait(false);
            importedProfiles++;
        }

        return new WorkspaceImportResult(importedProfiles, importedProxies);
    }
}
