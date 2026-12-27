using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Infrastructure.Kernel;
using IslesBrowser.Infrastructure.Networking;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using Xunit;

namespace IslesBrowser.Tests.Kernel;

/// <summary>
/// 针对 <see cref="ProfileSessionManager"/> 的生命周期、并发串行化、取消补偿、早期退出 78、
/// 优雅关闭/超时强杀与宿主停机全量清理的单元测试。
/// </summary>
public sealed class ProfileSessionManagerTests : IDisposable
{
    private static readonly EgressNetworkInfo SampleEgress = new("203.0.113.55", "JP", "Asia/Tokyo", 35.68, 139.76);

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-session-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证正常启动绑定代理的环境会启动中继、探测出口 IP、拉起进程并登记运行态会话。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_StartsProxiedProfileAndTracksSession()
    {
        var ct = TestContext.Current.CancellationToken;
        var proxyId = Guid.NewGuid();
        var proxies = new InMemoryProxyRepository(proxyId, new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.1", 1080, "u", "p"));
        var relayFactory = new FakeProxyRelayFactory();
        var processLauncher = new FakeKernelProcessLauncher();
        var egress = new FakeEgressLookupClient(new EgressNetworkInfo("203.0.113.55", "JP", "Asia/Tokyo", 35.68, 139.76));

        using var manager = CreateManager(proxies, processLauncher, relayFactory, egress);
        var profile = CreateProfile(proxyId);
        var kernel = CreateKernelInfo();

        var result = await manager.LaunchAsync(profile, kernel, new AppSettings(), cancellationToken: ct);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.NotNull(result.Session);
        Assert.Equal("203.0.113.55", result.Session.PublicIp);
        Assert.Equal("Asia/Tokyo", result.Session.Timezone);
        Assert.True(manager.IsRunning(profile.Id));
        Assert.False(manager.IsLaunching(profile.Id));
        var relay = Assert.Single(relayFactory.CreatedRelays);
        Assert.True(relay.Started);
        Assert.False(relay.Disposed);
    }

    /// <summary>
    /// 验证代理出口查询失败时使用最近一次已知出口信息；没有任何已知信息时拒绝以默认美国人格启动。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_WhenProxyEgressLookupFails_UsesLastKnownExitOrRefuses()
    {
        var ct = TestContext.Current.CancellationToken;
        var proxyId = Guid.NewGuid();
        var proxies = new InMemoryProxyRepository(proxyId, new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.1", 1080, "u", "p"));
        var relayFactory = new FakeProxyRelayFactory();
        var processLauncher = new FakeKernelProcessLauncher();
        using var manager = CreateManager(proxies, processLauncher, relayFactory, new FakeEgressLookupClient((EgressNetworkInfo?)null));
        var profile = CreateProfile(proxyId);

        var refused = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);

        Assert.False(refused.Succeeded);
        Assert.Contains("exit region", refused.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(processLauncher.SpawnedProcesses);
        Assert.True(Assert.Single(relayFactory.CreatedRelays).Disposed);

        var pinned = profile with { Id = Guid.NewGuid(), FingerprintOverrides = new FingerprintOverrides { RegionCode = "DE" } };
        var pinnedLaunch = await manager.LaunchAsync(pinned, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(pinnedLaunch.Succeeded, pinnedLaunch.ErrorMessage);
        Assert.Equal("Europe/Berlin", pinnedLaunch.Session!.Timezone);
        Assert.NotNull(pinnedLaunch.Session.StartupWarning);

        proxies.LastHealth = new ProxyHealthSnapshot(false, null, "203.0.113.55", "JP", "Asia/Tokyo", DateTimeOffset.UtcNow.AddHours(-1), "timed out");
        var launched = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);

        Assert.True(launched.Succeeded, launched.ErrorMessage);
        Assert.Equal("Asia/Tokyo", launched.Session!.Timezone);
        Assert.Equal("ja-JP", launched.Session.Locale);
        Assert.Equal("203.0.113.55", launched.Session.PublicIp);
        Assert.Null(launched.Session.StartupWarning);
    }

    /// <summary>
    /// 验证代理启动时查询成功会更新已知出口信息，IPv6 出口沿用同一国家的已知 IPv4；直连查询失败时仍可启动但附带提示。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_StoresProxyExitAndWarnsWhenDirectRegionUnknown()
    {
        var ct = TestContext.Current.CancellationToken;
        var proxyId = Guid.NewGuid();
        var proxies = new InMemoryProxyRepository(proxyId, new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.1", 1080, "u", "p"));
        var egress = new FakeEgressLookupClient(SampleEgress);
        using var manager = CreateManager(proxies, new FakeKernelProcessLauncher(), new FakeProxyRelayFactory(), egress);

        var first = await manager.LaunchAsync(CreateProfile(proxyId), CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(first.Succeeded, first.ErrorMessage);
        Assert.True(proxies.LastHealth?.Ok);
        Assert.Equal("Asia/Tokyo", proxies.LastHealth?.Timezone);

        egress.Result = SampleEgress with { PublicIp = "2001:db8::1" };
        var ipv6 = await manager.LaunchAsync(CreateProfile(proxyId), CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(ipv6.Succeeded, ipv6.ErrorMessage);
        Assert.Equal("203.0.113.55", ipv6.Session!.PublicIp);
        Assert.Null(ipv6.Session.StartupWarning);

        egress.Result = null;
        var direct = await manager.LaunchAsync(CreateProfile(proxyId: null), CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(direct.Succeeded, direct.ErrorMessage);
        Assert.Contains("exit region", direct.Session!.StartupWarning, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证显式 CDP 端口已被其他程序占用时，在拉起内核前即返回明确错误。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_WhenRequestedCdpPortIsTaken_FailsBeforeStartingKernel()
    {
        using var occupant = new TcpListener(IPAddress.Loopback, 0);
        occupant.Start();
        var port = ((IPEndPoint)occupant.LocalEndpoint).Port;
        var processLauncher = new FakeKernelProcessLauncher();
        using var manager = CreateManager(new InMemoryProxyRepository(), processLauncher, new FakeProxyRelayFactory(), new FakeEgressLookupClient(SampleEgress));
        var profile = CreateProfile(proxyId: null);

        var result = await manager.LaunchAsync(
            profile,
            CreateKernelInfo(),
            new AppSettings(),
            new ProfileLaunchOptions(EnableRemoteDebugging: true, RemoteDebuggingPort: port),
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("in use by another program", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(processLauncher.SpawnedProcesses);
        using var lease = new FileProfileLeaseManager(new AppPaths(_tempDir)).TryAcquire(profile.Id);
        Assert.NotNull(lease);
    }

    /// <summary>
    /// 验证 Agent 会话运行期间普通启动得到明确失败且不会关闭该会话；不支持严格出网的启动器不得用于 Agent 会话。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_NormalLaunchOfAgentSession_FailsWithoutStoppingIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var resolver = new FakeCdpEndpointResolver(new CdpEndpointInfo(49321, "http://127.0.0.1:49321", "ws://127.0.0.1:49321/devtools/browser/a"));
        var process = new FakeKernelProcess(5150);
        using var manager = CreateManager(
            new InMemoryProxyRepository(),
            new StrictEgressKernelProcessLauncher(process),
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient(SampleEgress),
            cdpResolver: resolver);
        var profile = CreateProfile(proxyId: null);

        var agent = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), new ProfileLaunchOptions(AgentControlled: true), ct);
        Assert.True(agent.Succeeded, agent.ErrorMessage);

        var normal = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), options: null, ct);

        Assert.False(normal.Succeeded);
        Assert.Contains("agent mode", normal.ErrorMessage, StringComparison.Ordinal);
        Assert.True(manager.IsRunning(profile.Id));
        Assert.False(process.CloseMainWindowCalled);

        var legacyLauncher = new FakeKernelProcessLauncher();
        using var legacyManager = CreateManager(
            new InMemoryProxyRepository(),
            legacyLauncher,
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient(SampleEgress),
            cdpResolver: resolver);
        var unsupported = await legacyManager.LaunchAsync(
            CreateProfile(proxyId: null),
            CreateKernelInfo(),
            new AppSettings(),
            new ProfileLaunchOptions(AgentControlled: true),
            ct);
        Assert.False(unsupported.Succeeded);
        Assert.Contains("strict agent egress", unsupported.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(legacyLauncher.SpawnedProcesses);
    }

    /// <summary>
    /// 验证在出口 IP 探测阶段取消启动时，已经拉起的本地代理中继会被 <c>finally</c> 补偿释放而无泄漏。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_WhenCancelledDuringEgressLookup_DisposesRelay()
    {
        var proxyId = Guid.NewGuid();
        var proxies = new InMemoryProxyRepository(proxyId, new ProxyCredentials(ProxyProtocol.Http, "198.51.100.2", 8080, null, null));
        var relayFactory = new FakeProxyRelayFactory();
        var processLauncher = new FakeKernelProcessLauncher();
        using var cts = new CancellationTokenSource();
        var egress = new FakeEgressLookupClient(async token =>
        {
            await cts.CancelAsync();
            token.ThrowIfCancellationRequested();
            return null;
        });

        using var manager = CreateManager(proxies, processLauncher, relayFactory, egress);
        var profile = CreateProfile(proxyId);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: cts.Token));

        var relay = Assert.Single(relayFactory.CreatedRelays);
        Assert.True(relay.Disposed);
        Assert.Empty(processLauncher.SpawnedProcesses);
        Assert.False(manager.IsRunning(profile.Id));
        Assert.False(manager.IsLaunching(profile.Id));
    }

    /// <summary>
    /// 验证在拉起进程后的早期观察窗口内取消启动时，未登记的进程会被立即强杀并释放，同时代理中继一并销毁。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_WhenCancelledDuringEarlyExitWindow_KillsProcessAndDisposesRelay()
    {
        var proxyId = Guid.NewGuid();
        var proxies = new InMemoryProxyRepository(proxyId, new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.3", 1080, null, null));
        var relayFactory = new FakeProxyRelayFactory();
        using var cts = new CancellationTokenSource();
        var processLauncher = new FakeKernelProcessLauncher(() =>
        {
            cts.Cancel();
            return new FakeKernelProcess(4242);
        });
        var egress = new FakeEgressLookupClient(SampleEgress);

        using var manager = CreateManager(
            proxies,
            processLauncher,
            relayFactory,
            egress,
            earlyExitDelay: TimeSpan.FromSeconds(5));
        var profile = CreateProfile(proxyId);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: cts.Token));

        var proc = Assert.Single(processLauncher.SpawnedProcesses);
        Assert.True(proc.KilledEntireTree);
        Assert.True(proc.Disposed);
        var relay = Assert.Single(relayFactory.CreatedRelays);
        Assert.True(relay.Disposed);
        Assert.False(manager.IsRunning(profile.Id));
        Assert.False(manager.IsLaunching(profile.Id));
    }

    /// <summary>
    /// 验证内核因配置被拒立即以退出码 78 退出时，启动返回失败码 78 并彻底释放进程句柄与代理中继。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_WhenProcessExitsWithCode78_ReturnsRejectedAndDisposesRelay()
    {
        var ct = TestContext.Current.CancellationToken;
        var proxyId = Guid.NewGuid();
        var proxies = new InMemoryProxyRepository(proxyId, new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.4", 1080, null, null));
        var relayFactory = new FakeProxyRelayFactory();
        var processLauncher = new FakeKernelProcessLauncher(() =>
        {
            var p = new FakeKernelProcess(7800);
            p.SimulateExit(KernelSwitches.ConfigRejectedExitCode);
            return p;
        });

        using var manager = CreateManager(proxies, processLauncher, relayFactory, new FakeEgressLookupClient(SampleEgress));
        var profile = CreateProfile(proxyId);

        var result = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);

        Assert.False(result.Succeeded);
        Assert.Equal(KernelSwitches.ConfigRejectedExitCode, result.ExitCode);
        Assert.True(Assert.Single(processLauncher.SpawnedProcesses).Disposed);
        Assert.True(Assert.Single(relayFactory.CreatedRelays).Disposed);
        Assert.False(manager.IsRunning(profile.Id));
    }

    /// <summary>
    /// 验证对同一环境并发调用两次 <see cref="ProfileSessionManager.LaunchAsync(BrowserProfile, KernelInfo, AppSettings, string?, CancellationToken)"/> 时按环境锁串行化，仅拉起一个浏览器进程。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_WhenCalledConcurrentlyForSameProfile_SpawnsOnlyOneProcess()
    {
        var ct = TestContext.Current.CancellationToken;
        var enteredLookup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLookup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var egress = new FakeEgressLookupClient(async _ =>
        {
            enteredLookup.TrySetResult();
            await releaseLookup.Task;
            return null;
        });
        var processLauncher = new FakeKernelProcessLauncher();
        using var manager = CreateManager(new InMemoryProxyRepository(), processLauncher, new FakeProxyRelayFactory(), egress);
        var profile = CreateProfile(proxyId: null);
        var kernel = CreateKernelInfo();

        var first = manager.LaunchAsync(profile, kernel, new AppSettings(), cancellationToken: ct);
        await enteredLookup.Task;
        Assert.True(manager.IsLaunching(profile.Id));

        var second = manager.LaunchAsync(profile, kernel, new AppSettings(), cancellationToken: ct);
        releaseLookup.SetResult();

        var results = await Task.WhenAll(first, second);
        Assert.All(results, r => Assert.True(r.Succeeded));
        Assert.Single(processLauncher.SpawnedProcesses);
        Assert.Equal(results[0].Session!.ProcessId, results[1].Session!.ProcessId);
    }

    /// <summary>
    /// 验证优雅关闭成功时返回 <see langword="true"/>、不强杀进程并释放本地中继。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StopAsync_GracefulExit_ReturnsTrueAndDisposesRelay()
    {
        var ct = TestContext.Current.CancellationToken;
        var proxyId = Guid.NewGuid();
        var proxies = new InMemoryProxyRepository(proxyId, new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.5", 1080, null, null));
        var relayFactory = new FakeProxyRelayFactory();
        var fakeProc = new FakeKernelProcess(5100) { ExitOnCloseMainWindow = true };
        var processLauncher = new FakeKernelProcessLauncher(() => fakeProc);

        using var manager = CreateManager(proxies, processLauncher, relayFactory, new FakeEgressLookupClient(SampleEgress));
        var profile = CreateProfile(proxyId);
        await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);

        var stopped = await manager.StopAsync(profile.Id, ct);

        Assert.True(stopped);
        Assert.True(fakeProc.CloseMainWindowCalled);
        Assert.False(fakeProc.KilledEntireTree);
        Assert.True(fakeProc.Disposed);
        Assert.True(Assert.Single(relayFactory.CreatedRelays).Disposed);
        Assert.False(manager.IsRunning(profile.Id));
    }

    /// <summary>
    /// 验证优雅关闭超时后升级为强杀进程树并在确认退出后返回 <see langword="true"/>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StopAsync_WhenGracefulWaitTimesOut_KillsProcessTreeAndReturnsTrue()
    {
        var ct = TestContext.Current.CancellationToken;
        var fakeProc = new FakeKernelProcess(5200) { ExitOnCloseMainWindow = false, ExitOnKill = true };
        var processLauncher = new FakeKernelProcessLauncher(() => fakeProc);

        using var manager = CreateManager(
            new InMemoryProxyRepository(),
            processLauncher,
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient((EgressNetworkInfo?)null),
            gracefulTimeout: TimeSpan.FromMilliseconds(30));
        var profile = CreateProfile(proxyId: null);
        await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);

        var stopped = await manager.StopAsync(profile.Id, ct);

        Assert.True(stopped);
        Assert.True(fakeProc.CloseMainWindowCalled);
        Assert.True(fakeProc.KilledEntireTree);
        Assert.False(manager.IsRunning(profile.Id));
    }

    /// <summary>
    /// 验证调用方主动取消 <see cref="ProfileSessionManager.StopAsync(Guid, CancellationToken)"/> 时不会强杀运行中浏览器，并保留会话跟踪状态。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StopAsync_WhenExternallyCancelled_ThrowsWithoutKillingProcess()
    {
        var ct = TestContext.Current.CancellationToken;
        var fakeProc = new FakeKernelProcess(5300) { ExitOnCloseMainWindow = false, ExitOnKill = true };
        var processLauncher = new FakeKernelProcessLauncher(() => fakeProc);

        using var manager = CreateManager(
            new InMemoryProxyRepository(),
            processLauncher,
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient((EgressNetworkInfo?)null),
            gracefulTimeout: TimeSpan.FromSeconds(10));
        var profile = CreateProfile(proxyId: null);
        await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);

        using var stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.StopAsync(profile.Id, stopCts.Token));

        Assert.False(fakeProc.KilledEntireTree);
        Assert.True(manager.IsRunning(profile.Id));
        fakeProc.SimulateExit(0);
    }

    /// <summary>
    /// 验证强杀失败且进程仍然存活时，<see cref="ProfileSessionManager.StopAsync(Guid, CancellationToken)"/> 返回 <see langword="false"/> 并保留会话记录。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StopAsync_WhenKillFailsAndProcessRemainsAlive_ReturnsFalseAndKeepsSession()
    {
        var ct = TestContext.Current.CancellationToken;
        var fakeProc = new FakeKernelProcess(5400)
        {
            ExitOnCloseMainWindow = false,
            ExitOnKill = false,
            ThrowOnKill = true,
        };
        var processLauncher = new FakeKernelProcessLauncher(() => fakeProc);

        using var manager = CreateManager(
            new InMemoryProxyRepository(),
            processLauncher,
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient((EgressNetworkInfo?)null),
            gracefulTimeout: TimeSpan.FromMilliseconds(20));
        var profile = CreateProfile(proxyId: null);
        await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);

        var stopped = await manager.StopAsync(profile.Id, ct);

        Assert.False(stopped);
        Assert.True(manager.IsRunning(profile.Id));
        fakeProc.SimulateExit(0);
    }

    /// <summary>
    /// 验证释放 <see cref="ProfileSessionManager"/> 时会优雅停止所有仍在运行的受管浏览器进程与中继。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Dispose_GracefullyStopsAllManagedSessionsAndDisposesRelays()
    {
        var ct = TestContext.Current.CancellationToken;
        var proxyId = Guid.NewGuid();
        var proxies = new InMemoryProxyRepository(proxyId, new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.6", 1080, null, null));
        var relayFactory = new FakeProxyRelayFactory();
        var fakeProc = new FakeKernelProcess(5500) { ExitOnCloseMainWindow = true };
        var processLauncher = new FakeKernelProcessLauncher(() => fakeProc);

        var manager = CreateManager(proxies, processLauncher, relayFactory, new FakeEgressLookupClient(SampleEgress));
        var profile = CreateProfile(proxyId);
        await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);

        manager.Dispose();

        Assert.True(fakeProc.CloseMainWindowCalled);
        Assert.True(fakeProc.Disposed);
        Assert.True(Assert.Single(relayFactory.CreatedRelays).Disposed);
    }

    /// <summary>
    /// 并发回归测试：当 <see cref="ProfileSessionManager.LaunchAsync(BrowserProfile, KernelInfo, AppSettings, string?, CancellationToken)"/> 暂停在出口探测阶段时调用 <see cref="ProfileSessionManager.Dispose"/>，
    /// 管理器必须取消在途启动并阻止其继续拉起或登记孤儿进程。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Dispose_WhileLaunchPausedInEgressLookup_CancelsLaunchAndLeavesZeroOrphans()
    {
        var enteredLookup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var egress = new FakeEgressLookupClient(async token =>
        {
            enteredLookup.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return null;
        });

        var proxyId = Guid.NewGuid();
        var proxies = new InMemoryProxyRepository(proxyId, new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.7", 1080, null, null));
        var relayFactory = new FakeProxyRelayFactory();
        var processLauncher = new FakeKernelProcessLauncher();
        var manager = CreateManager(proxies, processLauncher, relayFactory, egress);
        var profile = CreateProfile(proxyId);

        var launchTask = manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: TestContext.Current.CancellationToken);
        await enteredLookup.Task;

        manager.Dispose();

        var result = await launchTask;
        Assert.False(result.Succeeded);
        Assert.Empty(processLauncher.SpawnedProcesses);
        Assert.True(Assert.Single(relayFactory.CreatedRelays).Disposed);
        Assert.Empty(manager.GetRunningSessions());
    }

    /// <summary>
    /// 竞态回归测试：在 <see cref="ProfileSessionManager.StopAsync(Guid, CancellationToken)"/> 调用 <c>CloseMainWindow</c> 瞬间触发 <c>Exited</c> 事件时，
    /// 不会引发底层进程句柄提前释放导致的 <see cref="ObjectDisposedException"/>，且返回时中继已完整释放。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StopAsync_WhenExitedFiresImmediately_DoesNotThrowObjectDisposedAndDisposesRelay()
    {
        var ct = TestContext.Current.CancellationToken;
        var proxyId = Guid.NewGuid();
        var proxies = new InMemoryProxyRepository(proxyId, new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.8", 1080, null, null));
        var relayFactory = new FakeProxyRelayFactory();
        var fakeProc = new FakeKernelProcess(5600) { ExitOnCloseMainWindow = true };
        var processLauncher = new FakeKernelProcessLauncher(() => fakeProc);

        using var manager = CreateManager(proxies, processLauncher, relayFactory, new FakeEgressLookupClient(SampleEgress));
        var profile = CreateProfile(proxyId);
        await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);

        var stopped = await manager.StopAsync(profile.Id, ct);

        Assert.True(stopped);
        Assert.True(fakeProc.Disposed);
        Assert.True(Assert.Single(relayFactory.CreatedRelays).Disposed);
    }

    /// <summary>
    /// 重叠停机回归测试：当调用方 A 的 <see cref="ProfileSessionManager.StopAllAsync"/> 仍在等待旧会话关闭时，
    /// 并发调用方 B 进入 <see cref="ProfileSessionManager.StopAllAsync"/> 后取消自身令牌，
    /// 绝不可提前清除 <c>_stoppingAll</c> 放行新会话；只有共享停机彻底完成后才允许新启动，确保 A 返回时运行中会话数为 0。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StopAllAsync_WhenSecondConcurrentCallerCancels_KeepsRejectingNewLaunchesUntilFirstCompletes()
    {
        var ct = TestContext.Current.CancellationToken;
        var proxies = new InMemoryProxyRepository();
        var relayFactory = new FakeProxyRelayFactory();
        var closeRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowProc = new FakeKernelProcess(6100)
        {
            ExitOnCloseMainWindow = false,
            OnCloseMainWindowCalled = () => closeRequested.TrySetResult(),
        };
        var nextProc = new FakeKernelProcess(6101) { ExitOnCloseMainWindow = true };
        var launchCount = 0;
        var processLauncher = new FakeKernelProcessLauncher(() => Interlocked.Increment(ref launchCount) == 1 ? slowProc : nextProc);

        using var manager = CreateManager(
            proxies,
            processLauncher,
            relayFactory,
            new FakeEgressLookupClient((EgressNetworkInfo?)null),
            gracefulTimeout: TimeSpan.FromSeconds(5));

        var p1 = CreateProfile(null);
        var p2 = CreateProfile(null);
        var r1 = await manager.LaunchAsync(p1, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(r1.Succeeded);

        // A 发起 StopAllAsync 并阻塞在等待 slowProc 优雅退出。
        var stopA = manager.StopAllAsync(ct);
        await closeRequested.Task;

        // B 并发进入 StopAllAsync 并立即取消自身令牌。
        using var ctsB = new CancellationTokenSource();
        var stopB = manager.StopAllAsync(ctsB.Token);
        await ctsB.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopB);

        // 此时 A 仍在收尾中：新启动必须仍被拒绝，不可绕过 A 的快照偷偷接入新会话。
        var rejectedDuringStopA = await manager.LaunchAsync(p2, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.False(rejectedDuringStopA.Succeeded);
        Assert.Contains("shutting down", rejectedDuringStopA.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // 放行 slowProc 退出，等待 A 完成并断言运行中会话为 0。
        slowProc.SimulateExit(0);
        await stopA;
        Assert.Empty(manager.GetRunningSessions());

        // 停机彻底结束后应恢复接纳新启动。
        var r2 = await manager.LaunchAsync(p2, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(r2.Succeeded);
        await manager.StopAllAsync(ct);
        Assert.Empty(manager.GetRunningSessions());
        Assert.True(nextProc.CloseMainWindowCalled);
        Assert.True(nextProc.Disposed);
    }

    /// <summary>
    /// 同步完成回归测试：在无任何运行会话时先调用一次 <see cref="ProfileSessionManager.StopAllAsync"/>（同步完成路径），
    /// 随后正常启动带代理中继的新会话并再次调用 <see cref="ProfileSessionManager.StopAllAsync"/>，
    /// 绝不可复用上一次已完成的缓存任务，必须在退出 <c>using</c> 前真实关闭窗口、释放进程句柄与代理中继。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StopAllAsync_AfterEmptyStopAndSubsequentLaunch_StopsNewlyLaunchedSession()
    {
        var ct = TestContext.Current.CancellationToken;
        var proxyId = Guid.NewGuid();
        var proxies = new InMemoryProxyRepository(proxyId, new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.11", 1080, null, null));
        var relayFactory = new FakeProxyRelayFactory();
        var fakeProc = new FakeKernelProcess(6200) { ExitOnCloseMainWindow = true };
        var processLauncher = new FakeKernelProcessLauncher(() => fakeProc);

        using var manager = CreateManager(proxies, processLauncher, relayFactory, new FakeEgressLookupClient(SampleEgress));

        // 1. 空集合同步完成一次 StopAllAsync。
        await manager.StopAllAsync(ct);
        Assert.Empty(manager.GetRunningSessions());

        // 2. 启动带代理中继的新环境并再次调用 StopAllAsync。
        var profile = CreateProfile(proxyId);
        var launched = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(launched.Succeeded);
        Assert.Single(manager.GetRunningSessions());

        await manager.StopAllAsync(ct);

        // 必须在离开 using（触发 Dispose）之前即全部关闭与释放完毕。
        Assert.Empty(manager.GetRunningSessions());
        Assert.True(fakeProc.CloseMainWindowCalled);
        Assert.True(fakeProc.Disposed);
        Assert.True(Assert.Single(relayFactory.CreatedRelays).Disposed);
    }

    /// <summary>
    /// 多轮同步退出回归测试：连续三轮每次新增一个同步立即退出型假会话并调用 <see cref="ProfileSessionManager.StopAllAsync"/>，
    /// 验证每轮结束后残留会话数恒为 0，且每个进程与代理中继均在离开 <c>using</c> 前被完整关闭释放。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StopAllAsync_RepeatedSyncExitRounds_NeverReusesCompletedStopTask()
    {
        var ct = TestContext.Current.CancellationToken;
        var proxyId = Guid.NewGuid();
        var proxies = new InMemoryProxyRepository(proxyId, new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.12", 1080, null, null));
        var relayFactory = new FakeProxyRelayFactory();
        var procs = new List<FakeKernelProcess>();
        var nextPid = 6300;
        var processLauncher = new FakeKernelProcessLauncher(() =>
        {
            var proc = new FakeKernelProcess(Interlocked.Increment(ref nextPid)) { ExitOnCloseMainWindow = true };
            procs.Add(proc);
            return proc;
        });

        using var manager = CreateManager(proxies, processLauncher, relayFactory, new FakeEgressLookupClient(SampleEgress));

        for (var round = 0; round < 3; round++)
        {
            var profile = CreateProfile(proxyId);
            var launched = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
            Assert.True(launched.Succeeded);
            Assert.Single(manager.GetRunningSessions());

            await manager.StopAllAsync(ct);

            Assert.Empty(manager.GetRunningSessions());
            Assert.Equal(round + 1, procs.Count);
            Assert.True(procs[round].CloseMainWindowCalled);
            Assert.True(procs[round].Disposed);
            Assert.Equal(round + 1, relayFactory.CreatedRelays.Count);
            Assert.True(relayFactory.CreatedRelays[round].Disposed);
        }
    }

    /// <summary>
    /// 验证启用本地 CDP 时会话管理器会在启动前清理旧端口文件、向启动器传递端口并将解析出的回环 CDP 端点写入会话快照。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_WithRemoteDebuggingEnabled_ResolvesAndExposesLoopbackCdpEndpoint()
    {
        var ct = TestContext.Current.CancellationToken;
        var processLauncher = new FakeKernelProcessLauncher();
        var resolver = new FakeCdpEndpointResolver(new CdpEndpointInfo(
            45678,
            "http://127.0.0.1:45678",
            "ws://127.0.0.1:45678/devtools/browser/test-id"));

        using var manager = CreateManager(
            new InMemoryProxyRepository(),
            processLauncher,
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient((EgressNetworkInfo?)null),
            cdpResolver: resolver);

        var profile = CreateProfile(null);
        var options = new ProfileLaunchOptions(EnableRemoteDebugging: true, Headless: true);
        var result = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), options, ct);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.NotNull(result.Session);
        Assert.Equal(45678, result.Session.CdpPort);
        Assert.Equal("http://127.0.0.1:45678", result.Session.CdpHttpUrl);
        Assert.Equal("ws://127.0.0.1:45678/devtools/browser/test-id", result.Session.CdpWebSocketUrl);
        Assert.True(resolver.PreparedBeforeLaunch);
        Assert.Equal(0, processLauncher.LastRemoteDebuggingPort);
        Assert.True(processLauncher.LastHeadless);
    }

    /// <summary>
    /// 验证当 CDP 端点等待超时时，会话管理器会立即强杀已启动进程、释放本地代理中继且不登记损坏会话。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_WhenCdpDiscoveryTimesOut_KillsProcessAndDisposesRelay()
    {
        var ct = TestContext.Current.CancellationToken;
        var proxyId = Guid.NewGuid();
        var proxies = new InMemoryProxyRepository(proxyId, new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.9", 1080, null, null));
        var relayFactory = new FakeProxyRelayFactory();
        var processLauncher = new FakeKernelProcessLauncher();
        var resolver = new FakeCdpEndpointResolver(result: null);

        using var manager = CreateManager(
            proxies,
            processLauncher,
            relayFactory,
            new FakeEgressLookupClient(SampleEgress),
            cdpResolver: resolver);

        var profile = CreateProfile(proxyId);
        var result = await manager.LaunchAsync(
            profile,
            CreateKernelInfo(),
            new AppSettings(),
            new ProfileLaunchOptions(EnableRemoteDebugging: true),
            ct);

        Assert.False(result.Succeeded);
        Assert.Contains("CDP", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.True(Assert.Single(processLauncher.SpawnedProcesses).KilledEntireTree);
        Assert.True(Assert.Single(relayFactory.CreatedRelays).Disposed);
        Assert.False(manager.IsRunning(profile.Id));
    }

    /// <summary>
    /// 验证对已无 CDP 运行中的环境请求带 CDP 启动，或对另一环境复用已占用的显式 CDP 端口时均会被明确拒绝。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_RejectsCdpUpgradeOnNonCdpRunningSessionAndDuplicateExplicitPort()
    {
        var ct = TestContext.Current.CancellationToken;
        var processLauncher = new FakeKernelProcessLauncher();
        var resolver = new FakeCdpEndpointResolver(new CdpEndpointInfo(
            9333,
            "http://127.0.0.1:9333",
            "ws://127.0.0.1:9333/devtools/browser/p2"));

        using var manager = CreateManager(
            new InMemoryProxyRepository(),
            processLauncher,
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient((EgressNetworkInfo?)null),
            cdpResolver: resolver);

        var p1 = CreateProfile(null);
        var p2 = CreateProfile(null);
        var p3 = CreateProfile(null);

        // p1 不开启 CDP 启动；随后请求带 CDP 启动同一环境必须失败而非静默返回无 CDP 会话。
        var r1 = await manager.LaunchAsync(p1, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(r1.Succeeded);
        var r1Upgrade = await manager.LaunchAsync(p1, CreateKernelInfo(), new AppSettings(), new ProfileLaunchOptions(EnableRemoteDebugging: true), ct);
        Assert.False(r1Upgrade.Succeeded);
        Assert.Contains("without CDP", r1Upgrade.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // p2 占用显式端口 9333；随后 p3 请求同一端口 9333 必须被拦截。
        var r2 = await manager.LaunchAsync(p2, CreateKernelInfo(), new AppSettings(), new ProfileLaunchOptions(EnableRemoteDebugging: true, RemoteDebuggingPort: 9333), ct);
        Assert.True(r2.Succeeded);
        var r3 = await manager.LaunchAsync(p3, CreateKernelInfo(), new AppSettings(), new ProfileLaunchOptions(EnableRemoteDebugging: true, RemoteDebuggingPort: 9333), ct);
        Assert.False(r3.Succeeded);
        Assert.Contains("9333", r3.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：空闲状态下调用一次 <see cref="ProfileSessionManager.StopAllAsync"/> 后再次启动新环境，
    /// 第二轮调用 <see cref="ProfileSessionManager.StopAllAsync"/> 必须真实执行关闭并调用 <c>CloseMainWindow</c>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StopAllAsync_MultiRoundAfterIdleStop_ClosesNewSessionProperly()
    {
        var ct = TestContext.Current.CancellationToken;
        var processLauncher = new FakeKernelProcessLauncher();
        using var manager = CreateManager(
            new InMemoryProxyRepository(),
            processLauncher,
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient((EgressNetworkInfo?)null));

        // 第一轮：空会话同步完成全停。
        Assert.True(await manager.StopAllAsync(ct));

        // 随后启动新环境并执行第二轮全停。
        var profile = CreateProfile(null);
        var launched = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(launched.Succeeded);
        Assert.True(manager.IsRunning(profile.Id));

        var proc = Assert.Single(processLauncher.SpawnedProcesses);
        Assert.True(await manager.StopAllAsync(ct));
        Assert.True(proc.CloseMainWindowCalled);
        Assert.False(manager.IsRunning(profile.Id));
        Assert.Empty(manager.GetRunningSessions());
    }

    /// <summary>
    /// 回归测试：当受管进程既不响应优雅关闭又在强杀时失败，
    /// <see cref="ProfileSessionManager.StopAllAsync"/> 必须如实返回 <see langword="false"/> 并保留会话登记与跨进程租约。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StopAllAsync_WhenProcessCannotBeTerminated_ReturnsFalseAndKeepsLeaseHeld()
    {
        var ct = TestContext.Current.CancellationToken;
        var stubbornProc = new FakeKernelProcess(4100)
        {
            ExitOnCloseMainWindow = false,
            ThrowOnKill = true,
        };
        var processLauncher = new FakeKernelProcessLauncher(() => stubbornProc);
        using var manager = CreateManager(
            new InMemoryProxyRepository(),
            processLauncher,
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient((EgressNetworkInfo?)null),
            gracefulTimeout: TimeSpan.FromMilliseconds(40));

        var profile = CreateProfile(null);
        var launched = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(launched.Succeeded);

        var allStopped = await manager.StopAllAsync(ct);
        Assert.False(allStopped);
        Assert.True(manager.IsRunning(profile.Id));

        // 未确认进程已停止前，其他进程仍不能获取该环境租约。
        var externalLeaseManager = new FileProfileLeaseManager(new AppPaths(_tempDir));
        Assert.Null(externalLeaseManager.TryAcquire(profile.Id));

        // 进程最终退出后自动清理会话并归还租约。
        stubbornProc.SimulateExit(0);
        await Task.Delay(100, ct);
        Assert.False(manager.IsRunning(profile.Id));
        using var acquired = externalLeaseManager.TryAcquire(profile.Id);
        Assert.NotNull(acquired);
    }

    /// <summary>
    /// 回归测试：全局开启 <see cref="AppSettings.EnableRemoteDebugging"/> 时，单次启动显式传入
    /// <c>EnableRemoteDebugging = false</c> 必须覆盖全局设置、禁止传入调试端口；且与显式端口同时传入时应抛出 <see cref="ArgumentException"/>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_ExplicitDisableRemoteDebugging_OverridesGlobalSetting()
    {
        var ct = TestContext.Current.CancellationToken;
        var processLauncher = new FakeKernelProcessLauncher();
        var resolver = new FakeCdpEndpointResolver(new CdpEndpointInfo(
            9444,
            "http://127.0.0.1:9444",
            "ws://127.0.0.1:9444/devtools/browser/ignored"));

        using var manager = CreateManager(
            new InMemoryProxyRepository(),
            processLauncher,
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient((EgressNetworkInfo?)null),
            cdpResolver: resolver);

        Assert.Throws<ArgumentException>(() =>
            new ProfileLaunchOptions(EnableRemoteDebugging: false, RemoteDebuggingPort: 9222).Validate());

        var profile = CreateProfile(null);
        var globalCdpSettings = new AppSettings { EnableRemoteDebugging = true };
        var result = await manager.LaunchAsync(
            profile,
            CreateKernelInfo(),
            globalCdpSettings,
            new ProfileLaunchOptions(EnableRemoteDebugging: false),
            ct);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Session);
        Assert.Null(processLauncher.LastRemoteDebuggingPort);
        Assert.Null(result.Session.CdpPort);
        Assert.False(resolver.PreparedBeforeLaunch);
    }

    /// <summary>
    /// 回归测试：<see cref="ProfileSessionManager.StopAsync(Guid, Guid?, CancellationToken)"/> 传入不匹配的
    /// <c>expectedSessionId</c> 时不得误关已被替换的新会话。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StopAsync_WithMismatchedExpectedSessionId_DoesNotStopReplacementSession()
    {
        var ct = TestContext.Current.CancellationToken;
        var processLauncher = new FakeKernelProcessLauncher();
        using var manager = CreateManager(
            new InMemoryProxyRepository(),
            processLauncher,
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient((EgressNetworkInfo?)null));

        var profile = CreateProfile(null);
        var first = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(first.Succeeded);
        Assert.NotNull(first.Session);
        Assert.False(first.Session.ReusedExisting);
        Assert.NotEqual(Guid.Empty, first.Session.SessionId);

        // 复用检查应原子返回 ReusedExisting=true 且会话 ID 一致。
        var reused = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(reused.Succeeded);
        Assert.True(reused.Session!.ReusedExisting);
        Assert.Equal(first.Session.SessionId, reused.Session.SessionId);

        // 停止会话 A 并启动替换会话 B。
        Assert.True(await manager.StopAsync(profile.Id, first.Session.SessionId, ct));
        var second = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(second.Succeeded);
        Assert.NotEqual(first.Session.SessionId, second.Session!.SessionId);

        // 持有旧会话 A ID 的清理调用不得关闭会话 B。
        Assert.False(await manager.StopAsync(profile.Id, first.Session.SessionId, ct));
        Assert.True(manager.IsRunning(profile.Id));

        // 使用正确会话 B ID 可成功关闭。
        Assert.True(await manager.StopAsync(profile.Id, second.Session.SessionId, ct));
        Assert.False(manager.IsRunning(profile.Id));
    }

    /// <summary>
    /// 回归测试（P0 #1 失败启动强杀失败）：CDP 发现超时后强杀抛 <see cref="Win32Exception"/> 且进程未退出时，
    /// 必须保留可追踪的进程句柄、代理中继与跨进程租约（阻断并发删库/删目录），直至进程真实退出后才自动释放。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_CdpDiscoveryTimeoutWhenKillFails_RetainsTrackableProcessLeaseAndRelay()
    {
        var ct = TestContext.Current.CancellationToken;
        var stubbornProc = new FakeKernelProcess(6101)
        {
            ExitOnCloseMainWindow = false,
            ExitOnKill = false,
            ThrowOnKill = true,
        };
        var proxyId = Guid.NewGuid();
        var creds = new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.1", 1080, "u", "p");
        var relayFactory = new FakeProxyRelayFactory();
        var processLauncher = new FakeKernelProcessLauncher(() => stubbornProc);
        var resolver = new FakeCdpEndpointResolver(result: null);

        using var manager = CreateManager(
            new InMemoryProxyRepository(proxyId, creds),
            processLauncher,
            relayFactory,
            new FakeEgressLookupClient(SampleEgress),
            cdpResolver: resolver);

        var profile = CreateProfile(proxyId);
        var res = await manager.LaunchAsync(
            profile,
            CreateKernelInfo(),
            new AppSettings(),
            new ProfileLaunchOptions(EnableRemoteDebugging: true),
            ct);

        Assert.False(res.Succeeded);
        Assert.Contains("CDP", res.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // 进程未退出前：不得释放进程句柄、中继与跨进程租约，且应保留在可追踪运行集合中。
        var relay = Assert.Single(relayFactory.CreatedRelays);
        Assert.False(stubbornProc.Disposed);
        Assert.False(relay.Disposed);
        Assert.True(manager.IsRunning(profile.Id));

        var externalLeaseManager = new FileProfileLeaseManager(new AppPaths(_tempDir));
        Assert.Null(externalLeaseManager.TryAcquire(profile.Id));

        // 进程最终退出后，Exited 回调应自动清理会话、释放中继与句柄并归还跨进程租约。
        stubbornProc.SimulateExit(0);
        await Task.Delay(120, ct);

        Assert.False(manager.IsRunning(profile.Id));
        Assert.True(stubbornProc.Disposed);
        Assert.True(relay.Disposed);
        using var acquired = externalLeaseManager.TryAcquire(profile.Id);
        Assert.NotNull(acquired);
    }

    /// <summary>
    /// 回归测试（P0 #1 销毁路径强杀失败）：<see cref="ProfileSessionManager.Dispose"/> 关闭受管会话时若强杀失败且进程仍存活，
    /// 不得提前释放进程句柄、代理中继与跨进程租约，直至进程真实退出后才释放。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Dispose_WhenKillFails_RetainsTrackableProcessLeaseAndRelayUntilExit()
    {
        var ct = TestContext.Current.CancellationToken;
        var stubbornProc = new FakeKernelProcess(6102)
        {
            ExitOnCloseMainWindow = false,
            ExitOnKill = false,
            ThrowOnKill = true,
        };
        var proxyId = Guid.NewGuid();
        var creds = new ProxyCredentials(ProxyProtocol.Socks5, "198.51.100.2", 1080, "u", "p");
        var relayFactory = new FakeProxyRelayFactory();
        var processLauncher = new FakeKernelProcessLauncher(() => stubbornProc);

        var manager = CreateManager(
            new InMemoryProxyRepository(proxyId, creds),
            processLauncher,
            relayFactory,
            new FakeEgressLookupClient(SampleEgress),
            gracefulTimeout: TimeSpan.FromMilliseconds(40));

        var profile = CreateProfile(proxyId);
        var launched = await manager.LaunchAsync(profile, CreateKernelInfo(), new AppSettings(), cancellationToken: ct);
        Assert.True(launched.Succeeded);

        manager.Dispose();

        // 进程未退出前：仍被追踪、句柄与中继未提前销毁、跨进程租约仍被持有。
        var relay = Assert.Single(relayFactory.CreatedRelays);
        Assert.False(stubbornProc.Disposed);
        Assert.False(relay.Disposed);
        Assert.True(manager.IsRunning(profile.Id));

        var externalLeaseManager = new FileProfileLeaseManager(new AppPaths(_tempDir));
        Assert.Null(externalLeaseManager.TryAcquire(profile.Id));

        // 进程真实退出后自动释放中继、进程句柄并归还租约。
        stubbornProc.SimulateExit(0);
        await Task.Delay(120, ct);

        Assert.False(manager.IsRunning(profile.Id));
        Assert.True(stubbornProc.Disposed);
        Assert.True(relay.Disposed);
        using var acquired = externalLeaseManager.TryAcquire(profile.Id);
        Assert.NotNull(acquired);
    }

    /// <summary>
    /// 回归测试（P1 #5）：当环境已携带 CDP 运行时，显式请求 <c>EnableRemoteDebugging = false</c>（<c>--no-cdp</c>）
    /// 必须明确拒绝并提示先停止，不得静默返回已有 CDP 会话，也不得擅自关闭既有会话。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_ExplicitNoCdpOnRunningCdpSession_RejectsWithoutStoppingSession()
    {
        var ct = TestContext.Current.CancellationToken;
        var processLauncher = new FakeKernelProcessLauncher();
        var resolver = new FakeCdpEndpointResolver(new CdpEndpointInfo(
            9555,
            "http://127.0.0.1:9555",
            "ws://127.0.0.1:9555/devtools/browser/cdp-active"));

        using var manager = CreateManager(
            new InMemoryProxyRepository(),
            processLauncher,
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient((EgressNetworkInfo?)null),
            cdpResolver: resolver);

        var profile = CreateProfile(null);
        var first = await manager.LaunchAsync(
            profile,
            CreateKernelInfo(),
            new AppSettings(),
            new ProfileLaunchOptions(EnableRemoteDebugging: true),
            ct);
        Assert.True(first.Succeeded);
        Assert.Equal(9555, first.Session!.CdpPort);

        var conflict = await manager.LaunchAsync(
            profile,
            CreateKernelInfo(),
            new AppSettings(),
            new ProfileLaunchOptions(EnableRemoteDebugging: false),
            ct);

        Assert.False(conflict.Succeeded);
        Assert.Contains("CDP", conflict.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("stop", conflict.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // 原会话必须保持运行且未被关闭或篡改。
        Assert.True(manager.IsRunning(profile.Id));
        var active = Assert.Single(manager.GetRunningSessions()).Value;
        Assert.Equal(first.Session.SessionId, active.SessionId);
        Assert.Equal(9555, active.CdpPort);
    }

    /// <summary>
    /// 回归测试（P1 #1）：CDP 发现超时后 <c>Kill</c> 与后续 <c>HasExited</c> 均抛出 <see cref="Win32Exception"/> 时，
    /// <see cref="ProfileSessionManager.LaunchAsync(BrowserProfile, KernelInfo, AppSettings, ProfileLaunchOptions?, CancellationToken)"/>
    /// 与 <see cref="ProfileSessionManager.GetRunningSessions"/> 不得抛出未捕获异常，启动中标记必须正确清理，
    /// 显式 CDP 端口 46213 持续被占用直至进程真实退出后才释放给其他环境。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_CdpTimeoutWhenKillAndHasExitedThrowWin32Exception_CleansLaunchStateAndBlocksPortUntilExit()
    {
        var ct = TestContext.Current.CancellationToken;
        var p1Proc = new FakeKernelProcess(6601)
        {
            ExitOnCloseMainWindow = false,
            ExitOnKill = false,
            ThrowOnKill = true,
            ThrowOnHasExited = true,
        };
        var p2Proc = new FakeKernelProcess(6602);
        var spawnIdx = 0;
        var processLauncher = new FakeKernelProcessLauncher(() => Interlocked.Increment(ref spawnIdx) == 1 ? p1Proc : p2Proc);
        var resolver = new FakeCdpEndpointResolver(result: null);

        using var manager = CreateManager(
            new InMemoryProxyRepository(),
            processLauncher,
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient((EgressNetworkInfo?)null),
            cdpResolver: resolver);

        var p1 = CreateProfile(null);
        var p2 = CreateProfile(null);

        var r1 = await manager.LaunchAsync(
            p1,
            CreateKernelInfo(),
            new AppSettings(),
            new ProfileLaunchOptions(EnableRemoteDebugging: true, RemoteDebuggingPort: 46213),
            ct);

        Assert.False(r1.Succeeded);
        Assert.False(manager.IsLaunching(p1.Id));
        Assert.True(manager.IsRunning(p1.Id));

        // GetRunningSessions 必须将状态未知的进程保守视为占用，且绝不抛 Win32Exception。
        var running = manager.GetRunningSessions();
        Assert.True(running.ContainsKey(p1.Id));

        // 进程仍存活期间，另一环境不得复用显式端口 46213。
        var r2Blocked = await manager.LaunchAsync(
            p2,
            CreateKernelInfo(),
            new AppSettings(),
            new ProfileLaunchOptions(EnableRemoteDebugging: true, RemoteDebuggingPort: 46213),
            ct);
        Assert.False(r2Blocked.Succeeded);
        Assert.Contains("46213", r2Blocked.ErrorMessage, StringComparison.Ordinal);
        Assert.Single(processLauncher.SpawnedProcesses);

        // 进程真实退出后自动清理，端口 46213 可重新分配给 p2。
        p1Proc.ThrowOnHasExited = false;
        p1Proc.SimulateExit(0);
        await Task.Delay(120, ct);

        Assert.False(manager.IsRunning(p1.Id));
        resolver.Result = new CdpEndpointInfo(46213, "http://127.0.0.1:46213", "ws://127.0.0.1:46213/devtools/browser/p2");
        var r2AfterExit = await manager.LaunchAsync(
            p2,
            CreateKernelInfo(),
            new AppSettings(),
            new ProfileLaunchOptions(EnableRemoteDebugging: true, RemoteDebuggingPort: 46213),
            ct);
        Assert.True(r2AfterExit.Succeeded);
        Assert.Equal(46213, r2AfterExit.Session!.CdpPort);
    }

    /// <summary>
    /// 回归测试（P1 #2）：显式 CDP 端口 46214 启动超时且强杀失败后保留的待清理进程，
    /// 既不得在同环境再次以 <c>--no-cdp</c> 启动时被当作健康无 CDP 会话复用，也不得丢失对 46214 端口的占用保护。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchAsync_FailedLaunchRetainedProcess_IsNotReusedAndKeepsExplicitPortReserved()
    {
        var ct = TestContext.Current.CancellationToken;
        var p1Proc = new FakeKernelProcess(6610)
        {
            ExitOnCloseMainWindow = false,
            ExitOnKill = false,
            ThrowOnKill = true,
        };
        var p2Proc = new FakeKernelProcess(6611);
        var spawnIdx = 0;
        var processLauncher = new FakeKernelProcessLauncher(() => Interlocked.Increment(ref spawnIdx) == 1 ? p1Proc : p2Proc);
        var resolver = new FakeCdpEndpointResolver(result: null);

        using var manager = CreateManager(
            new InMemoryProxyRepository(),
            processLauncher,
            new FakeProxyRelayFactory(),
            new FakeEgressLookupClient((EgressNetworkInfo?)null),
            cdpResolver: resolver);

        var p1 = CreateProfile(null);
        var p2 = CreateProfile(null);

        var r1 = await manager.LaunchAsync(
            p1,
            CreateKernelInfo(),
            new AppSettings(),
            new ProfileLaunchOptions(EnableRemoteDebugging: true, RemoteDebuggingPort: 46214),
            ct);
        Assert.False(r1.Succeeded);
        Assert.Single(processLauncher.SpawnedProcesses);

        // 同环境以 --no-cdp 再次启动必须拒绝，绝不可把失败残留进程当作健康无 CDP 会话复用。
        var reuseAttempt = await manager.LaunchAsync(
            p1,
            CreateKernelInfo(),
            new AppSettings(),
            new ProfileLaunchOptions(EnableRemoteDebugging: false),
            ct);
        Assert.False(reuseAttempt.Succeeded);
        Assert.Null(reuseAttempt.Session);
        Assert.Single(processLauncher.SpawnedProcesses);

        // 另一环境请求 46214 必须被拦截，不得拉起第二个进程。
        var portSteal = await manager.LaunchAsync(
            p2,
            CreateKernelInfo(),
            new AppSettings(),
            new ProfileLaunchOptions(EnableRemoteDebugging: true, RemoteDebuggingPort: 46214),
            ct);
        Assert.False(portSteal.Succeeded);
        Assert.Contains("46214", portSteal.ErrorMessage, StringComparison.Ordinal);
        Assert.Single(processLauncher.SpawnedProcesses);

        // 残留进程退出后，端口 46214 释放，p2 启动成功。
        p1Proc.SimulateExit(0);
        await Task.Delay(120, ct);

        resolver.Result = new CdpEndpointInfo(46214, "http://127.0.0.1:46214", "ws://127.0.0.1:46214/devtools/browser/p2");
        var r2Ok = await manager.LaunchAsync(
            p2,
            CreateKernelInfo(),
            new AppSettings(),
            new ProfileLaunchOptions(EnableRemoteDebugging: true, RemoteDebuggingPort: 46214),
            ct);
        Assert.True(r2Ok.Succeeded);
        Assert.Equal(2, processLauncher.SpawnedProcesses.Count);
    }

    /// <summary>
    /// 清理测试临时目录。
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// 使用测试替身与可控超时构造 <see cref="ProfileSessionManager"/>。
    /// </summary>
    /// <param name="proxies">代理仓储替身。</param>
    /// <param name="processLauncher">进程启动器替身。</param>
    /// <param name="relayFactory">代理中继工厂替身。</param>
    /// <param name="egress">出口 IP 探测客户端替身。</param>
    /// <param name="earlyExitDelay">早期退出观察窗口时长。</param>
    /// <param name="gracefulTimeout">优雅关闭超时时长。</param>
    /// <param name="cdpResolver">可选 CDP 发现器替身。</param>
    /// <returns>会话管理器实例。</returns>
    private ProfileSessionManager CreateManager(
        IProxyRepository proxies,
        IKernelProcessLauncher processLauncher,
        IProxyRelayFactory relayFactory,
        IEgressIpLookupClient egress,
        TimeSpan? earlyExitDelay = null,
        TimeSpan? gracefulTimeout = null,
        ICdpEndpointResolver? cdpResolver = null)
    {
        var paths = new AppPaths(_tempDir);
        var keyStore = new ProfileKeyStore(paths, new FakeSecretProtector());
        return new ProfileSessionManager(
            proxies,
            keyStore,
            processLauncher,
            relayFactory,
            egress,
            logger: null,
            earlyExitCheckDelay: earlyExitDelay ?? TimeSpan.Zero,
            gracefulStopTimeout: gracefulTimeout ?? TimeSpan.FromMilliseconds(50),
            cdpResolver: cdpResolver);
    }

    /// <summary>
    /// 构造测试用浏览器环境元数据。
    /// </summary>
    /// <param name="proxyId">可选关联代理标识。</param>
    /// <returns>环境记录。</returns>
    private static BrowserProfile CreateProfile(Guid? proxyId) =>
        new(Guid.NewGuid(), "Session-Test", "QA", proxyId, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    /// <summary>
    /// 构造测试用内核元数据。
    /// </summary>
    /// <returns>内核信息对象。</returns>
    private static KernelInfo CreateKernelInfo() =>
        new(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings);

    /// <summary>
    /// 可控内存密钥保护器替身。
    /// </summary>
    private sealed class FakeSecretProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => Encoding.UTF8.GetBytes("k:" + plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] ciphertext) => Encoding.UTF8.GetString(ciphertext)[2..];
    }

    /// <summary>
    /// 内存代理仓储替身。
    /// </summary>
    private sealed class InMemoryProxyRepository : IProxyRepository
    {
        private readonly Dictionary<Guid, ProxyCredentials> _creds = [];

        /// <summary>
        /// 初始化空仓储或单条预设代理凭据。
        /// </summary>
        /// <param name="id">可选预设代理标识。</param>
        /// <param name="credentials">可选预设代理凭据。</param>
        public InMemoryProxyRepository(Guid? id = null, ProxyCredentials? credentials = null)
        {
            if (id.HasValue && credentials is not null)
            {
                _creds[id.Value] = credentials;
            }
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<ProxyServer>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProxyServer>>([]);

        /// <summary>
        /// 获取或设置最近一次写入的健康快照。
        /// </summary>
        public ProxyHealthSnapshot? LastHealth { get; set; }

        /// <inheritdoc />
        public Task<ProxyServer?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_creds.TryGetValue(id, out var c)
                ? new ProxyServer(id, "Proxy", c.Protocol, c.Host, c.Port, c.Username, c.Password is not null, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, LastHealth)
                : null);

        /// <inheritdoc />
        public Task<ProxyCredentials?> GetCredentialsByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_creds.TryGetValue(id, out var c) ? c : null);

        /// <inheritdoc />
        public Task<ProxyServer> CreateAsync(ProxyDraft draft, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        /// <inheritdoc />
        public Task<IReadOnlyList<Guid>> ListBoundProfileIdsAsync(Guid proxyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        /// <inheritdoc />
        public Task<ProxyDeleteCheckResult> DeleteIfBindingsMatchAsync(
            Guid proxyId,
            IReadOnlyCollection<Guid> expectedBoundProfileIds,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProxyDeleteCheckResult(ProxyDeleteStatus.NotFound, []));

        /// <inheritdoc />
        public Task<bool> UpdateHealthAsync(
            Guid id,
            ProxyHealthSnapshot snapshot,
            CancellationToken cancellationToken = default)
        {
            LastHealth = snapshot;
            return Task.FromResult(true);
        }
    }

    /// <summary>
    /// 本地代理中继替身。
    /// </summary>
    private sealed class FakeProxyRelay : IProxyRelay
    {
        /// <summary>
        /// 获取中继是否已启动。
        /// </summary>
        public bool Started { get; private set; }

        /// <summary>
        /// 获取中继是否已释放。
        /// </summary>
        public bool Disposed { get; private set; }

        /// <inheritdoc />
        public int Port => 18080;

        /// <inheritdoc />
        public void Start() => Started = true;

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }

        /// <inheritdoc />
        public void Dispose() => Disposed = true;
    }

    /// <summary>
    /// 本地代理中继工厂替身。
    /// </summary>
    private sealed class FakeProxyRelayFactory : IProxyRelayFactory
    {
        /// <summary>
        /// 获取已创建的全部中继替身列表。
        /// </summary>
        public List<FakeProxyRelay> CreatedRelays { get; } = [];

        /// <inheritdoc />
        public IProxyRelay Create(ProxyCredentials credentials)
        {
            var relay = new FakeProxyRelay();
            CreatedRelays.Add(relay);
            return relay;
        }
    }

    /// <summary>
    /// 出口 IP 地理探测替身。
    /// </summary>
    private sealed class FakeEgressLookupClient : IEgressIpLookupClient
    {
        private readonly Func<CancellationToken, Task<EgressNetworkInfo?>>? _handler;

        /// <summary>
        /// 使用固定返回值构造替身。
        /// </summary>
        /// <param name="fixedResult">固定返回的出口信息。</param>
        public FakeEgressLookupClient(EgressNetworkInfo? fixedResult)
        {
            Result = fixedResult;
        }

        /// <summary>
        /// 使用异步委托构造替身。
        /// </summary>
        /// <param name="handler">查询回调。</param>
        public FakeEgressLookupClient(Func<CancellationToken, Task<EgressNetworkInfo?>> handler)
        {
            _handler = handler;
        }

        /// <summary>
        /// 获取或设置未提供委托时返回的出口信息。
        /// </summary>
        public EgressNetworkInfo? Result { get; set; }

        /// <inheritdoc />
        public Task<EgressNetworkInfo?> LookupAsync(string lookupUrl, int? localSocks5Port, CancellationToken cancellationToken = default) =>
            _handler is null ? Task.FromResult(Result) : _handler(cancellationToken);
    }

    /// <summary>
    /// 可控的内核进程句柄替身。
    /// </summary>
    private sealed class FakeKernelProcess : IKernelProcess
    {
        private readonly TaskCompletionSource _exitTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _hasExited;
        private int _exitCode;

        /// <summary>
        /// 初始化假进程句柄。
        /// </summary>
        /// <param name="processId">模拟 PID。</param>
        public FakeKernelProcess(int processId)
        {
            ProcessId = processId;
        }

        /// <inheritdoc />
        public event EventHandler? Exited;

        /// <inheritdoc />
        public int ProcessId { get; }

        /// <inheritdoc />
        public bool HasExited
        {
            get
            {
                ObjectDisposedException.ThrowIf(Disposed, this);
                if (ThrowOnHasExited)
                {
                    throw new Win32Exception(5, "Access is denied.");
                }

                return _hasExited;
            }
        }

        /// <inheritdoc />
        public int ExitCode
        {
            get
            {
                ObjectDisposedException.ThrowIf(Disposed, this);
                return _exitCode;
            }
        }

        /// <summary>
        /// 获取或设置收到 <see cref="CloseMainWindow"/> 时是否立即模拟正常退出。
        /// </summary>
        public bool ExitOnCloseMainWindow { get; set; } = true;

        /// <summary>
        /// 获取或设置收到 <see cref="Kill"/> 时是否立即模拟退出。
        /// </summary>
        public bool ExitOnKill { get; set; } = true;

        /// <summary>
        /// 获取或设置调用 <see cref="Kill"/> 时是否抛出 <see cref="Win32Exception"/>。
        /// </summary>
        public bool ThrowOnKill { get; set; }

        /// <summary>
        /// 获取或设置查询 <see cref="HasExited"/> 时是否抛出 <see cref="Win32Exception"/>（模拟进程状态查询受限）。
        /// </summary>
        public bool ThrowOnHasExited { get; set; }

        /// <summary>
        /// 获取或设置调用 <see cref="CloseMainWindow"/> 时触发的可选通知回调。
        /// </summary>
        public Action? OnCloseMainWindowCalled { get; set; }

        /// <summary>
        /// 获取是否曾调用过 <see cref="CloseMainWindow"/>。
        /// </summary>
        public bool CloseMainWindowCalled { get; private set; }

        /// <summary>
        /// 获取是否曾调用过强杀进程树。
        /// </summary>
        public bool KilledEntireTree { get; private set; }

        /// <summary>
        /// 获取是否已释放句柄。
        /// </summary>
        public bool Disposed { get; private set; }

        /// <summary>
        /// 主动模拟进程以指定退出码退出。
        /// </summary>
        /// <param name="exitCode">进程退出码。</param>
        public void SimulateExit(int exitCode)
        {
            if (_hasExited)
            {
                return;
            }

            _exitCode = exitCode;
            _hasExited = true;
            _exitTcs.TrySetResult();
            Exited?.Invoke(this, EventArgs.Empty);
        }

        /// <inheritdoc />
        public bool CloseMainWindow()
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
            CloseMainWindowCalled = true;
            OnCloseMainWindowCalled?.Invoke();
            if (ExitOnCloseMainWindow)
            {
                SimulateExit(0);
            }

            return true;
        }

        /// <inheritdoc />
        public async Task WaitForExitAsync(CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
            if (_hasExited)
            {
                return;
            }

            await _exitTcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public bool WaitForExit(TimeSpan timeout)
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
            return _hasExited || _exitTcs.Task.Wait(timeout);
        }

        /// <inheritdoc />
        public void Kill(bool entireProcessTree)
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
            if (entireProcessTree)
            {
                KilledEntireTree = true;
            }

            if (ThrowOnKill)
            {
                throw new Win32Exception(5, "Access is denied.");
            }

            if (ExitOnKill)
            {
                SimulateExit(-1);
            }
        }

        /// <inheritdoc />
        public void Dispose() => Disposed = true;
    }

    /// <summary>
    /// 内核进程启动器替身。
    /// </summary>
    private sealed class FakeKernelProcessLauncher : IKernelProcessLauncher
    {
        private readonly Func<FakeKernelProcess> _factory;
        private int _nextPid = 1000;

        /// <summary>
        /// 使用默认或自定义假进程工厂初始化启动器替身。
        /// </summary>
        /// <param name="factory">可选进程生成委托。</param>
        public FakeKernelProcessLauncher(Func<FakeKernelProcess>? factory = null)
        {
            _factory = factory ?? (() => new FakeKernelProcess(Interlocked.Increment(ref _nextPid)));
        }

        /// <summary>
        /// 获取所有已启动的假进程列表。
        /// </summary>
        public List<FakeKernelProcess> SpawnedProcesses { get; } = [];

        /// <summary>
        /// 获取最近一次调用传入的本地 CDP 端口参数。
        /// </summary>
        public int? LastRemoteDebuggingPort { get; private set; }

        /// <summary>
        /// 获取最近一次调用传入的无头模式参数。
        /// </summary>
        public bool LastHeadless { get; private set; }

        /// <inheritdoc />
        public IKernelProcess StartWithPipes(
            string executablePath,
            string userDataDirectory,
            string fingerprintJson,
            byte[] osCryptKey,
            int? localSocks5Port,
            string? initialUrl = null,
            int? remoteDebuggingPort = null,
            bool headless = false)
        {
            LastRemoteDebuggingPort = remoteDebuggingPort;
            LastHeadless = headless;
            var proc = _factory();
            SpawnedProcesses.Add(proc);
            return proc;
        }
    }

    /// <summary>
    /// 支持 Agent 严格出网重载的内核进程启动器替身。
    /// </summary>
    private sealed class StrictEgressKernelProcessLauncher(FakeKernelProcess process) : IKernelProcessLauncher
    {
        /// <inheritdoc />
        public IKernelProcess StartWithPipes(
            string executablePath,
            string userDataDirectory,
            string fingerprintJson,
            byte[] osCryptKey,
            int? localSocks5Port,
            string? initialUrl = null,
            int? remoteDebuggingPort = null,
            bool headless = false) => process;

        /// <inheritdoc />
        public IKernelProcess StartWithPipes(
            string executablePath,
            string userDataDirectory,
            string fingerprintJson,
            byte[] osCryptKey,
            int? localSocks5Port,
            IReadOnlyList<string>? startupUrls,
            int? remoteDebuggingPort,
            bool headless,
            IReadOnlyList<string>? extensionPaths,
            bool agentStrictEgress) => process;
    }

    /// <summary>
    /// 可控返回值的本地 CDP 端点发现器替身。
    /// </summary>
    private sealed class FakeCdpEndpointResolver(CdpEndpointInfo? result) : ICdpEndpointResolver
    {
        /// <summary>
        /// 获取或设置当前返回给调用方的模拟 CDP 端点信息。
        /// </summary>
        public CdpEndpointInfo? Result { get; set; } = result;

        /// <summary>
        /// 获取启动前是否已调用清理旧端口文件方法。
        /// </summary>
        public bool PreparedBeforeLaunch { get; private set; }

        /// <inheritdoc />
        public void PrepareBeforeLaunch(string userDataDirectory) => PreparedBeforeLaunch = true;

        /// <inheritdoc />
        public Task<CdpEndpointInfo?> WaitForEndpointAsync(
            string userDataDirectory,
            int requestedPort,
            IKernelProcess process,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);

        /// <inheritdoc />
        public Task<bool> TryCloseGracefullyAsync(string browserWebSocketUrl, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }
}
