using IslesBrowser.Core.Fingerprints;

namespace IslesBrowser.Infrastructure.Networking;

/// <summary>
/// 基于 <see cref="EgressIpLookupService"/> 的默认出口 IP 探测客户端实现。
/// </summary>
public sealed class HttpEgressIpLookupClient : IEgressIpLookupClient
{
    /// <inheritdoc />
    public Task<EgressNetworkInfo?> LookupAsync(
        string lookupUrl,
        int? localSocks5Port,
        CancellationToken cancellationToken = default) =>
        EgressIpLookupService.LookupAsync(lookupUrl, localSocks5Port, cancellationToken);
}
