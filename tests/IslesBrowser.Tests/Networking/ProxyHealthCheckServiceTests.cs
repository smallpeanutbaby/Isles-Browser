using System.Net;
using System.Net.Sockets;
using System.Text;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Infrastructure.Networking;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using Xunit;

namespace IslesBrowser.Tests.Networking;

/// <summary>
/// 验证 <see cref="ProxyHealthCheckService"/> 的在线出口延迟测速、离线纯 TCP 探测、密码脱敏错误处理、
/// 并发批量检测以及 SQLite 健康快照持久化的集成测试。
/// </summary>
public sealed class ProxyHealthCheckServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-pxhc-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证存在出口查询客户端时返回延迟与地理位置、离线模式回退纯 TCP 连通性检测、不可达代理绝不泄露密码且批量检测全部落库。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CheckAsyncAndCheckManyAsync_PersistOnlineOfflineAndSanitizedFailureSnapshots()
    {
        var ct = TestContext.Current.CancellationToken;
        var db = new SqliteDatabase(new AppPaths(_tempDir));
        await db.InitializeAsync(ct);

        var repo = new SqliteProxyRepository(db, new StubProtector());

        // 启动本地回环监听套接字作为“存活上游代理端口”与一个立即关闭的“不可达端口”。
        using var liveListener = new TcpListener(IPAddress.Loopback, 0);
        liveListener.Start();
        var livePort = ((IPEndPoint)liveListener.LocalEndpoint).Port;
        using var acceptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var acceptLoop = Task.Run(async () =>
        {
            while (!acceptCts.Token.IsCancellationRequested)
            {
                try
                {
                    using var client = await liveListener.AcceptTcpClientAsync(acceptCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }
            }
        }, CancellationToken.None);

        int deadPort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            deadPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        try
        {
            var liveProxy = await repo.CreateAsync(
                new ProxyDraft("Live-SOCKS5", ProxyProtocol.Socks5, "127.0.0.1", livePort, "demo", "MyTopSecretPass#1"),
                ct);
            var deadProxy = await repo.CreateAsync(
                new ProxyDraft("Dead-SOCKS5", ProxyProtocol.Socks5, "127.0.0.1", deadPort, "demo", "MyTopSecretPass#2"),
                ct);

            var fakeLookup = new FakeEgressLookup(new EgressNetworkInfo("203.0.113.77", "US", "America/New_York", 40.71, -74.01));
            var service = new ProxyHealthCheckService(repo, new FakeRelayFactory(), fakeLookup);

            // 1. 在线出口测速模式
            var onlineRes = await service.CheckAsync(liveProxy.Id, "https://ipwho.is/", ct);
            Assert.True(onlineRes.Ok);
            Assert.NotNull(onlineRes.LatencyMs);
            Assert.Equal("203.0.113.77", onlineRes.EgressIp);
            Assert.Equal("US", onlineRes.CountryCode);
            Assert.Equal("America/New_York", onlineRes.Timezone);

            var reloadedLive = await repo.GetByIdAsync(liveProxy.Id, ct);
            Assert.NotNull(reloadedLive?.LastHealth);
            Assert.True(reloadedLive.LastHealth.Ok);
            Assert.Equal("203.0.113.77", reloadedLive.LastHealth.EgressIp);

            // 2. 离线模式（lookupUrl 为空）回退纯 TCP 探测
            var offlineRes = await service.CheckAsync(liveProxy.Id, lookupUrl: string.Empty, ct);
            Assert.True(offlineRes.Ok);
            Assert.Null(offlineRes.EgressIp);
            var afterOffline = await repo.GetByIdAsync(liveProxy.Id, ct);
            Assert.Equal("203.0.113.77", afterOffline?.LastHealth?.EgressIp);
            Assert.Equal("America/New_York", afterOffline?.LastHealth?.Timezone);

            // 3. 批量并发检测（存活 + 不可达 + 重复代理 ID），验证自动去重、错误脱敏绝不泄露密码且快照均持久化
            var batch = await service.CheckManyAsync(
                [liveProxy.Id, deadProxy.Id, liveProxy.Id],
                lookupUrl: string.Empty,
                maxConcurrency: 2,
                ct);
            Assert.Equal(2, batch.Count);
            Assert.Equal(liveProxy.Id, batch[0].ProxyId);
            Assert.Equal(deadProxy.Id, batch[1].ProxyId);
            Assert.True(batch[0].Ok);
            Assert.False(batch[1].Ok);
            Assert.NotNull(batch[1].ErrorMessage);
            Assert.DoesNotContain("MyTopSecretPass#2", batch[1].ErrorMessage, StringComparison.Ordinal);

            var reloadedDead = await repo.GetByIdAsync(deadProxy.Id, ct);
            Assert.NotNull(reloadedDead?.LastHealth);
            Assert.False(reloadedDead.LastHealth.Ok);

            // 4. 乱序旧时间戳写入不得覆盖更新的健康快照
            var olderSnapshot = new ProxyHealthSnapshot(
                Ok: true,
                LatencyMs: 999,
                EgressIp: "198.51.100.99",
                CountryCode: "JP",
                Timezone: "Asia/Tokyo",
                CheckedAtUtc: reloadedDead.LastHealth.CheckedAtUtc.AddMinutes(-5),
                ErrorMessage: null);
            await repo.UpdateHealthAsync(deadProxy.Id, olderSnapshot, ct);
            var afterStaleWrite = await repo.GetByIdAsync(deadProxy.Id, ct);
            Assert.NotNull(afterStaleWrite?.LastHealth);
            Assert.False(afterStaleWrite.LastHealth.Ok);
            Assert.Equal(reloadedDead.LastHealth.CheckedAtUtc, afterStaleWrite.LastHealth.CheckedAtUtc);
        }
        finally
        {
            await acceptCts.CancelAsync();
            liveListener.Stop();
            try
            {
                await acceptLoop;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    /// <summary>
    /// 验证调用方主动取消检测时向上抛出取消异常，且不会把可用代理记录为失败。
    /// </summary>
    /// <param name="lookupSwallowsCancellation">查询客户端是否把取消吞成空结果。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CheckAsync_WhenCallerCancels_ThrowsAndKeepsStoredHealth(bool lookupSwallowsCancellation)
    {
        var ct = TestContext.Current.CancellationToken;
        var db = new SqliteDatabase(new AppPaths(_tempDir));
        await db.InitializeAsync(ct);
        var repo = new SqliteProxyRepository(db, new StubProtector());
        var proxy = await repo.CreateAsync(new ProxyDraft("Good", ProxyProtocol.Socks5, "198.51.100.10", 1080), ct);
        await repo.UpdateHealthAsync(
            proxy.Id,
            new ProxyHealthSnapshot(true, 42, "203.0.113.77", "US", "America/New_York", DateTimeOffset.UtcNow.AddMinutes(-1)),
            ct);

        using var callerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var lookup = new CancellingEgressLookup(callerCts, lookupSwallowsCancellation);
        var service = new ProxyHealthCheckService(repo, new FakeRelayFactory(), lookup);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.CheckAsync(proxy.Id, "https://ipwho.is/", callerCts.Token));

        var stored = (await repo.GetByIdAsync(proxy.Id, ct))?.LastHealth;
        Assert.NotNull(stored);
        Assert.True(stored.Ok);
        Assert.Equal(42, stored.LatencyMs);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>测试专用内存密钥保护桩。</summary>
    private sealed class StubProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => Encoding.UTF8.GetBytes("enc:" + plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] ciphertext) => Encoding.UTF8.GetString(ciphertext)[4..];
    }

    /// <summary>测试专用中继工厂替身。</summary>
    private sealed class FakeRelayFactory : IProxyRelayFactory
    {
        /// <inheritdoc />
        public IProxyRelay Create(ProxyCredentials upstream) => new FakeRelay();
    }

    /// <summary>测试专用空操作中继替身。</summary>
    private sealed class FakeRelay : IProxyRelay
    {
        /// <inheritdoc />
        public int Port => 18080;

        /// <inheritdoc />
        public void Start()
        {
        }

        /// <inheritdoc />
        public void Dispose()
        {
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>在查询途中触发调用方取消的出口查询替身。</summary>
    private sealed class CancellingEgressLookup(CancellationTokenSource callerCts, bool swallowCancellation) : IEgressIpLookupClient
    {
        /// <inheritdoc />
        public async Task<EgressNetworkInfo?> LookupAsync(
            string lookupUrl,
            int? localSocks5Port,
            CancellationToken cancellationToken = default)
        {
            await callerCts.CancelAsync();
            if (!swallowCancellation)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            return null;
        }
    }

    /// <summary>测试专用固定出口信息查询替身。</summary>
    private sealed class FakeEgressLookup(EgressNetworkInfo? info) : IEgressIpLookupClient
    {
        /// <inheritdoc />
        public Task<EgressNetworkInfo?> LookupAsync(
            string lookupUrl,
            int? localSocks5Port,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(info);
    }
}
