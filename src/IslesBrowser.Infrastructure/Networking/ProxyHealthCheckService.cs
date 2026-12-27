using System.Diagnostics;
using System.Net.Sockets;
using IslesBrowser.Core.Proxies;

namespace IslesBrowser.Infrastructure.Networking;

/// <summary>
/// 上游代理连通性测速与出口健康检查实现：
/// 复用 <see cref="IProxyRelayFactory"/> 拉起短暂的本地回环 SOCKS5 中继并经 <see cref="IEgressIpLookupClient"/>
/// 测量真实端到端往返延迟与出口 IP/国家/时区；当未配置外部查询地址时，自动执行纯 TCP 握手测速（严格零公网外联），
/// 并将脱敏后的最新健康快照持久化至 <see cref="IProxyRepository"/>。
/// </summary>
public sealed class ProxyHealthCheckService : IProxyHealthChecker
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(8);

    private readonly IProxyRepository _proxies;
    private readonly IProxyRelayFactory _relayFactory;
    private readonly IEgressIpLookupClient _egressLookup;
    private readonly TimeSpan _timeout;

    /// <summary>
    /// 初始化代理健康体检服务。
    /// </summary>
    /// <param name="proxies">代理池仓储。</param>
    /// <param name="relayFactory">本地 SOCKS5 中继工厂。</param>
    /// <param name="egressLookup">出口 IP 地理查询客户端。</param>
    /// <param name="timeout">单条代理检测超时时间（默认 8 秒）。</param>
    public ProxyHealthCheckService(
        IProxyRepository proxies,
        IProxyRelayFactory relayFactory,
        IEgressIpLookupClient egressLookup,
        TimeSpan? timeout = null)
    {
        _proxies = proxies ?? throw new ArgumentNullException(nameof(proxies));
        _relayFactory = relayFactory ?? throw new ArgumentNullException(nameof(relayFactory));
        _egressLookup = egressLookup ?? throw new ArgumentNullException(nameof(egressLookup));
        _timeout = timeout ?? DefaultTimeout;
    }

    /// <inheritdoc />
    public async Task<ProxyHealthCheckResult> CheckAsync(
        Guid proxyId,
        string? lookupUrl = null,
        CancellationToken cancellationToken = default)
    {
        var checkedAt = DateTimeOffset.UtcNow;
        var creds = await _proxies.GetCredentialsByIdAsync(proxyId, cancellationToken).ConfigureAwait(false);
        if (creds is null)
        {
            return new ProxyHealthCheckResult(
                proxyId,
                Ok: false,
                LatencyMs: null,
                EgressIp: null,
                CountryCode: null,
                Timezone: null,
                CheckedAtUtc: checkedAt,
                ErrorMessage: "Proxy not found.");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_timeout);
        var sw = Stopwatch.StartNew();

        ProxyHealthCheckResult result;
        if (string.IsNullOrWhiteSpace(lookupUrl))
        {
            // 纯离线模式：仅测试上游代理 TCP 连通性与握手延迟，不向第三方出口查询接口发任何公网请求。
            result = await CheckTcpOnlyAsync(proxyId, creds, sw, cts.Token, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            result = await CheckViaRelayAndEgressAsync(proxyId, creds, lookupUrl.Trim(), sw, cts.Token, cancellationToken).ConfigureAwait(false);
        }

        // 查询客户端会把取消吞成空结果；调用方主动取消不代表代理故障，不得写入健康快照。
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var snapshot = result.ToSnapshot();
            if (snapshot.EgressIp is null &&
                (await _proxies.GetByIdAsync(proxyId, cancellationToken).ConfigureAwait(false))?.LastHealth is { EgressIp: not null } known)
            {
                // 保留最近一次已知出口信息，供启动时出口查询失败后对齐地区人格。
                snapshot = snapshot with { EgressIp = known.EgressIp, CountryCode = known.CountryCode, Timezone = known.Timezone };
            }

            await _proxies.UpdateHealthAsync(proxyId, snapshot, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProxyHealthCheckResult>> CheckManyAsync(
        IReadOnlyList<Guid> proxyIds,
        string? lookupUrl = null,
        int maxConcurrency = 4,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proxyIds);
        if (proxyIds.Count == 0)
        {
            return [];
        }

        // 保持首次出现顺序去重，杜绝重复代理 ID 并发探测或交错写同一 SQLite 行。
        var uniqueIds = new List<Guid>(proxyIds.Count);
        var seen = new HashSet<Guid>();
        foreach (var pid in proxyIds)
        {
            if (seen.Add(pid))
            {
                uniqueIds.Add(pid);
            }
        }

        var limit = Math.Clamp(maxConcurrency, 1, 16);
        var results = new ProxyHealthCheckResult[uniqueIds.Count];
        using var gate = new SemaphoreSlim(limit, limit);

        var tasks = new Task[uniqueIds.Count];
        for (var i = 0; i < uniqueIds.Count; i++)
        {
            var idx = i;
            var id = uniqueIds[idx];
            tasks[idx] = Task.Run(async () =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    results[idx] = await CheckAsync(id, lookupUrl, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    gate.Release();
                }
            }, cancellationToken);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;
    }

    /// <summary>经本地临时 SOCKS5 中继发起真实出口探测并测量往返延迟。</summary>
    /// <param name="proxyId">代理标识。</param>
    /// <param name="creds">代理凭据。</param>
    /// <param name="lookupUrl">出口查询地址。</param>
    /// <param name="sw">计时器。</param>
    /// <param name="ct">含单条超时的取消令牌。</param>
    /// <param name="callerToken">调用方取消令牌。</param>
    /// <returns>检测结果。</returns>
    private async Task<ProxyHealthCheckResult> CheckViaRelayAndEgressAsync(
        Guid proxyId,
        ProxyCredentials creds,
        string lookupUrl,
        Stopwatch sw,
        CancellationToken ct,
        CancellationToken callerToken)
    {
        IProxyRelay? relay = null;
        try
        {
            relay = _relayFactory.Create(creds);
            relay.Start();
            var info = await _egressLookup.LookupAsync(lookupUrl, relay.Port, ct).ConfigureAwait(false);
            sw.Stop();
            var checkedAt = DateTimeOffset.UtcNow;

            if (info is not null)
            {
                return new ProxyHealthCheckResult(
                    proxyId,
                    Ok: true,
                    LatencyMs: (int)Math.Clamp(sw.ElapsedMilliseconds, 1, int.MaxValue),
                    EgressIp: info.PublicIp,
                    CountryCode: info.CountryCode,
                    Timezone: info.Timezone,
                    CheckedAtUtc: checkedAt,
                    ErrorMessage: null);
            }

            return new ProxyHealthCheckResult(
                proxyId,
                Ok: false,
                LatencyMs: (int)Math.Clamp(sw.ElapsedMilliseconds, 1, int.MaxValue),
                EgressIp: null,
                CountryCode: null,
                Timezone: null,
                CheckedAtUtc: checkedAt,
                ErrorMessage: "Proxy tunnel failed or egress lookup returned no valid IP address.");
        }
        catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
        {
            sw.Stop();
            return new ProxyHealthCheckResult(
                proxyId,
                Ok: false,
                LatencyMs: null,
                EgressIp: null,
                CountryCode: null,
                Timezone: null,
                CheckedAtUtc: DateTimeOffset.UtcNow,
                ErrorMessage: "Proxy health check timed out.");
        }
        catch (Exception ex) when (ex is IOException or SocketException or HttpRequestException or InvalidOperationException)
        {
            sw.Stop();
            return new ProxyHealthCheckResult(
                proxyId,
                Ok: false,
                LatencyMs: null,
                EgressIp: null,
                CountryCode: null,
                Timezone: null,
                CheckedAtUtc: DateTimeOffset.UtcNow,
                ErrorMessage: SanitizeErrorMessage(ex.Message, creds));
        }
        finally
        {
            if (relay is not null)
            {
                await relay.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>纯离线 TCP 连通性测速（不访问公网出口接口）。</summary>
    /// <param name="proxyId">代理标识。</param>
    /// <param name="creds">代理凭据。</param>
    /// <param name="sw">计时器。</param>
    /// <param name="ct">含单条超时的取消令牌。</param>
    /// <param name="callerToken">调用方取消令牌。</param>
    /// <returns>检测结果。</returns>
    private static async Task<ProxyHealthCheckResult> CheckTcpOnlyAsync(
        Guid proxyId,
        ProxyCredentials creds,
        Stopwatch sw,
        CancellationToken ct,
        CancellationToken callerToken)
    {
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(creds.Host, creds.Port, ct).ConfigureAwait(false);
            sw.Stop();
            return new ProxyHealthCheckResult(
                proxyId,
                Ok: true,
                LatencyMs: (int)Math.Clamp(sw.ElapsedMilliseconds, 1, int.MaxValue),
                EgressIp: null,
                CountryCode: null,
                Timezone: null,
                CheckedAtUtc: DateTimeOffset.UtcNow,
                ErrorMessage: null);
        }
        catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
        {
            sw.Stop();
            return new ProxyHealthCheckResult(
                proxyId,
                Ok: false,
                LatencyMs: null,
                EgressIp: null,
                CountryCode: null,
                Timezone: null,
                CheckedAtUtc: DateTimeOffset.UtcNow,
                ErrorMessage: "TCP connect to proxy timed out.");
        }
        catch (Exception ex) when (ex is SocketException or IOException or InvalidOperationException)
        {
            sw.Stop();
            return new ProxyHealthCheckResult(
                proxyId,
                Ok: false,
                LatencyMs: null,
                EgressIp: null,
                CountryCode: null,
                Timezone: null,
                CheckedAtUtc: DateTimeOffset.UtcNow,
                ErrorMessage: SanitizeErrorMessage(ex.Message, creds));
        }
    }

    /// <summary>脱敏错误信息，确保绝不将代理密码或换行符写入数据库与界面。</summary>
    /// <param name="message">原始错误文本。</param>
    /// <param name="creds">代理凭据。</param>
    /// <returns>脱敏后的单行摘要。</returns>
    private static string SanitizeErrorMessage(string? message, ProxyCredentials creds)
    {
        var clean = string.IsNullOrWhiteSpace(message) ? "Connection failed." : message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (!string.IsNullOrEmpty(creds.Password))
        {
            clean = clean.Replace(creds.Password, "***", StringComparison.Ordinal);
        }

        if (!string.IsNullOrEmpty(creds.Username))
        {
            clean = clean.Replace(creds.Username, "***", StringComparison.Ordinal);
        }

        return clean.Length > 200 ? clean[..200] : clean;
    }
}
