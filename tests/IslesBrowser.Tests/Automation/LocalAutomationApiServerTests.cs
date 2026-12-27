using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using IslesBrowser.Cli;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Kernel;
using IslesBrowser.Infrastructure.Networking;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Settings;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Infrastructure.Transfer;
using Xunit;

namespace IslesBrowser.Tests.Automation;

/// <summary>
/// 验证 <see cref="LocalAutomationApiServer"/> 的本地回环安全护栏（Bearer 鉴权、Host 防 DNS Rebinding、
/// Origin 拒绝、分块与超长请求拦截）、发现文件原子生命周期及完整环境/会话控制 REST API。
/// </summary>
public sealed partial class LocalAutomationApiServerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-api-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证服务端严格拦截无令牌、错误令牌、非法 Host（DNS Rebinding）、携带 Origin 头与分块传输请求。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SecurityGuards_RejectUnauthorizedBadHostOriginAndChunkedRequests()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = await CreateServerFixtureAsync(ct);
        var discovery = await fixture.Server.StartAsync(0, mode: "daemon", writeDiscoveryFile: true, ct);

        // 1. 缺少 Bearer 令牌 -> 401
        var noAuth = await SendRawHttpAsync(
            discovery.Port,
            $"GET /api/v1/health HTTP/1.1\r\nHost: 127.0.0.1:{discovery.Port}\r\nConnection: close\r\n\r\n",
            ct);
        Assert.StartsWith("HTTP/1.1 401 ", noAuth, StringComparison.Ordinal);

        // 2. 错误 Bearer 令牌 -> 401
        var badAuth = await SendRawHttpAsync(
            discovery.Port,
            $"GET /api/v1/health HTTP/1.1\r\nHost: 127.0.0.1:{discovery.Port}\r\nAuthorization: Bearer deadbeef\r\nConnection: close\r\n\r\n",
            ct);
        Assert.StartsWith("HTTP/1.1 401 ", badAuth, StringComparison.Ordinal);

        // 3. 伪造 Host（DNS Rebinding）-> 403
        var badHost = await SendRawHttpAsync(
            discovery.Port,
            $"GET /api/v1/health HTTP/1.1\r\nHost: evil.example.com:{discovery.Port}\r\nAuthorization: Bearer {discovery.Token}\r\nConnection: close\r\n\r\n",
            ct);
        Assert.StartsWith("HTTP/1.1 403 ", badHost, StringComparison.Ordinal);

        // 4. 浏览器跨源/同源 Origin 头 -> 403
        var withOrigin = await SendRawHttpAsync(
            discovery.Port,
            $"GET /api/v1/health HTTP/1.1\r\nHost: 127.0.0.1:{discovery.Port}\r\nOrigin: https://evil.example\r\nAuthorization: Bearer {discovery.Token}\r\nConnection: close\r\n\r\n",
            ct);
        Assert.StartsWith("HTTP/1.1 403 ", withOrigin, StringComparison.Ordinal);

        // 5. 分块传输编码 -> 411
        var chunked = await SendRawHttpAsync(
            discovery.Port,
            $"POST /api/v1/profiles HTTP/1.1\r\nHost: 127.0.0.1:{discovery.Port}\r\nAuthorization: Bearer {discovery.Token}\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n",
            ct);
        Assert.StartsWith("HTTP/1.1 411 ", chunked, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：宿主一直不答复时客户端报告超时，不与调用方主动取消混淆。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ApiClient_WhenHostDoesNotAnswer_ReportsTimeoutInsteadOfCancellation()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new AutomationApiClient($"http://127.0.0.1:{port}", "synthetic-token")
        {
            RequestTimeout = TimeSpan.FromMilliseconds(200),
        };

        var timedOut = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetHealthAsync(ct));
        Assert.Contains("did not answer", timedOut.Message, StringComparison.Ordinal);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetHealthAsync(cancelled.Token));
    }

    /// <summary>
    /// 回归测试：未授权请求带有大正文时，调用方仍能读到完整的 401 答复，而不是连接被重置。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task UnauthorizedRequestWithLargeBody_StillReceivesTheErrorResponse()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = await CreateServerFixtureAsync(ct);
        var discovery = await fixture.Server.StartAsync(0, mode: "daemon", writeDiscoveryFile: false, ct);

        var body = new string('x', 2 * 1024 * 1024);
        var response = await SendRawHttpAsync(
            discovery.Port,
            $"POST /api/v1/profiles HTTP/1.1\r\nHost: 127.0.0.1:{discovery.Port}\r\nAuthorization: Bearer deadbeef\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}",
            ct);

        Assert.StartsWith("HTTP/1.1 401 ", response, StringComparison.Ordinal);
        Assert.Contains("bearer token", response, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 回归测试：正文为 <c>null</c> 或集合字段为 <c>null</c> 时返回 400；处理器意外失败时返回不含内部细节的 500，且服务端继续工作。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task UnexpectedInputAndFailures_ReturnJsonErrorsAndServerKeepsRunning()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = await CreateServerFixtureAsync(ct);
        var discovery = await fixture.Server.StartAsync(0, mode: "daemon", writeDiscoveryFile: false, ct);
        string BuildPost(string path, string body) =>
            $"POST {path} HTTP/1.1\r\nHost: 127.0.0.1:{discovery.Port}\r\nAuthorization: Bearer {discovery.Token}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";

        foreach (var path in new[] { "bulk-proxy", "bulk-group", "bulk-extensions" })
        {
            foreach (var body in new[] { "null", """{"profileIds":null}""" })
            {
                var rejected = await SendRawHttpAsync(discovery.Port, BuildPost($"/api/v1/profiles/{path}", body), ct);
                Assert.StartsWith("HTTP/1.1 400 ", rejected, StringComparison.Ordinal);
            }
        }

        using var client = new AutomationApiClient(discovery);
        var created = await client.CreateProfileAsync(new AutomationApiModels.CreateProfileRequest { Name = "Unexpected" }, ct);
        fixture.Launcher.LaunchFailure = new UnauthorizedAccessException("internal detail");

        var failed = await SendRawHttpAsync(discovery.Port, BuildPost($"/api/v1/profiles/{created.Id:D}/launch", "{}"), ct);
        Assert.StartsWith("HTTP/1.1 500 ", failed, StringComparison.Ordinal);
        Assert.DoesNotContain("internal detail", failed, StringComparison.Ordinal);

        var health = await client.GetHealthAsync(ct);
        Assert.True(health.Ok);
    }

    /// <summary>
    /// 验证 <c>docs/openapi.yaml</c> 与服务端一致：服务端源码里的路由名都写进了文档，文档里的操作都存在，没写进文档的方法都被拒绝。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task OpenApiSpec_MatchesTheRoutesOfTheServer()
    {
        var ct = TestContext.Current.CancellationToken;
        var repoRoot = FindRepoRoot();
        var documented = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var currentPath = string.Empty;
        foreach (var line in await File.ReadAllLinesAsync(Path.Combine(repoRoot, "docs", "openapi.yaml"), ct))
        {
            var match = OpenApiPathOrMethodRegex().Match(line);
            if (match.Groups["path"].Success)
            {
                currentPath = match.Groups["path"].Value;
                documented.Add(currentPath, []);
            }
            else if (match.Success)
            {
                documented[currentPath].Add(match.Groups["method"].Value.ToUpperInvariant());
            }
        }

        var source = await File.ReadAllTextAsync(
            Path.Combine(repoRoot, "src", "IslesBrowser.Infrastructure", "Automation", "LocalAutomationApiServer.cs"),
            ct);
        var serverNames = ServerRouteNameRegex().Matches(source).Select(static m => m.Groups["name"].Value).Distinct().Order(StringComparer.Ordinal);
        var documentedNames = documented.Keys
            .SelectMany(static path => path.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(2))
            .Where(static name => name != "{id}")
            .Distinct()
            .Order(StringComparer.Ordinal);
        Assert.Equal(serverNames, documentedNames);

        using var fixture = await CreateServerFixtureAsync(ct);
        var discovery = await fixture.Server.StartAsync(0, mode: "daemon", writeDiscoveryFile: false, ct);
        using var client = new AutomationApiClient(discovery);
        var profile = await client.CreateProfileAsync(new AutomationApiModels.CreateProfileRequest { Name = "Contract" }, ct);
        await client.LaunchProfileAsync(profile.Id, new AutomationApiModels.LaunchProfileRequest { EnableCdp = true }, ct);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri($"http://127.0.0.1:{discovery.Port}") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", discovery.Token);

        // 会话操作需要运行中的浏览器，先测；排布窗口放在会话都关闭之后，避免移动真实窗口。
        foreach (var path in documented.Keys.OrderBy(static path =>
            path.Contains("/sessions/{id}/", StringComparison.Ordinal) ? 0 : path.EndsWith("/arrange", StringComparison.Ordinal) ? 2 : 1))
        {
            foreach (var method in new[] { "GET", "POST", "PUT", "DELETE" })
            {
                using var request = new HttpRequestMessage(
                    new HttpMethod(method),
                    path.Replace("{id}", profile.Id.ToString("D"), StringComparison.Ordinal));
                if (method != "GET")
                {
                    request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                }

                using var response = await http.SendAsync(request, ct);
                var answer = await response.Content.ReadAsStringAsync(ct);
                if (documented[path].Contains(method))
                {
                    Assert.True(
                        response.StatusCode != HttpStatusCode.MethodNotAllowed && !answer.Contains("Unknown ", StringComparison.Ordinal),
                        $"{method} {path}: {(int)response.StatusCode} {answer}");
                }
                else
                {
                    // 未配置相应服务的宿主先答 503，同样不会执行。
                    Assert.True(
                        response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.ServiceUnavailable,
                        $"{method} {path}: {(int)response.StatusCode} {answer}");
                }
            }
        }
    }

    /// <summary>
    /// 验证通过 <see cref="AutomationApiClient"/> 可完成健康查询、环境 CRUD、启动/停止会话、运行中防删拦截以及停机自动清理发现文件。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task RestApi_EndToEndLifecycle_ManagesProfilesSessionsAndDiscoveryFile()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = await CreateServerFixtureAsync(ct);
        var discovery = await fixture.Server.StartAsync(0, mode: "daemon", writeDiscoveryFile: true, ct);

        Assert.True(File.Exists(fixture.Paths.AutomationDiscoveryPath));
        var live = AutomationDiscoveryStore.TryReadLive(fixture.Paths.AutomationDiscoveryPath);
        Assert.NotNull(live);
        Assert.Equal(discovery.Port, live.Port);
        Assert.Equal(discovery.Token, live.Token);

        using var client = new AutomationApiClient(live);
        var health = await client.GetHealthAsync(ct);
        Assert.True(health.Ok);
        Assert.True(health.KernelReady);
        Assert.Equal("daemon", health.Mode);

        var created = await client.CreateProfileAsync(
            new AutomationApiModels.CreateProfileRequest { Name = "API-Profile-01", GroupName = "Auto" },
            ct);
        Assert.Equal("API-Profile-01", created.Name);

        var session = await client.LaunchProfileAsync(
            created.Id,
            new AutomationApiModels.LaunchProfileRequest { EnableCdp = true, Headless = true },
            ct);
        Assert.Equal(created.Id, session.ProfileId);
        Assert.Equal(49222, session.CdpPort);
        Assert.Equal("ws://127.0.0.1:49222/devtools/browser/fake", session.CdpWebSocketUrl);

        var sessions = await client.ListSessionsAsync(ct);
        Assert.Single(sessions.Sessions);

        // 运行中环境必须拒绝删除（409 Conflict）。
        var deleteConflict = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.DeleteProfileAsync(created.Id, ct));
        Assert.Contains("running", deleteConflict.Message, StringComparison.OrdinalIgnoreCase);

        var stop = await client.StopProfileAsync(created.Id, ct);
        Assert.True(stop.Stopped);

        var deleted = await client.DeleteProfileAsync(created.Id, ct);
        Assert.True(deleted.Deleted);

        // 停止服务后应自动移除发现文件。
        await fixture.Server.StopAsync(ct);
        Assert.False(File.Exists(fixture.Paths.AutomationDiscoveryPath));
    }

    /// <summary>
    /// 回归测试：当底层启动器未能停止全部会话时，<c>POST /api/v1/sessions/stop-all</c> 必须返回 <c>stopped=false</c>，
    /// 且 CLI <c>isles stop --all</c> 必须以非零退出码向调用方报错。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StopAllSessions_WhenLauncherFailsToStopSession_ReturnsStoppedFalseAndCliExitsNonZero()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = await CreateServerFixtureAsync(ct);
        var discovery = await fixture.Server.StartAsync(0, mode: "daemon", writeDiscoveryFile: true, ct);

        using var client = new AutomationApiClient(discovery);
        var created = await client.CreateProfileAsync(
            new AutomationApiModels.CreateProfileRequest { Name = "Stubborn-StopAll" },
            ct);
        _ = await client.LaunchProfileAsync(created.Id, new AutomationApiModels.LaunchProfileRequest { EnableCdp = true }, ct);

        fixture.Launcher.FailStopAll = true;
        var apiResp = await client.StopAllSessionsAsync(ct);
        Assert.False(apiResp.Stopped);

        using var stdin = new StringReader(string.Empty);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var cliExit = await CliApplication.RunAsync(["--data-dir", _tempDir, "stop", "--all"], stdin, stdout, stderr, ct);
        Assert.Equal(1, cliExit);
        Assert.False(string.IsNullOrWhiteSpace(stderr.ToString()));

        fixture.Launcher.FailStopAll = false;
        var retryResp = await client.StopAllSessionsAsync(ct);
        Assert.True(retryResp.Stopped);
    }

    /// <summary>
    /// 回归测试：当请求等待操作锁或启动超过服务端单次请求超时窗口时，服务端必须写回标准 <c>504 Gateway Timeout</c> JSON（而非直接断开连接导致 <c>ResponseEnded</c>），
    /// 且 CLI 必须打印错误并以退出码 <c>1</c> 返回（绝不静默返回 <c>0</c>）。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task RequestTimeout_Returns504JsonInsteadOfDroppedSocketAndCliExitsNonZero()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = await CreateServerFixtureAsync(ct, requestTimeout: TimeSpan.FromMilliseconds(200));
        var discovery = await fixture.Server.StartAsync(0, mode: "daemon", writeDiscoveryFile: true, ct);

        using var client = new AutomationApiClient(discovery);
        var created = await client.CreateProfileAsync(
            new AutomationApiModels.CreateProfileRequest { Name = "Slow-Launch" },
            ct);

        fixture.Launcher.LaunchDelay = TimeSpan.FromSeconds(5);

        // 1. 原始 TCP 请求应收到完整 504 Gateway Timeout JSON 响应而非静默断链。
        var body = "{}";
        var rawResp = await SendRawHttpAsync(
            discovery.Port,
            $"POST /api/v1/profiles/{created.Id:D}/launch HTTP/1.1\r\n" +
            $"Host: 127.0.0.1:{discovery.Port}\r\n" +
            $"Authorization: Bearer {discovery.Token}\r\n" +
            "Content-Type: application/json\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Connection: close\r\n\r\n" +
            body,
            ct);
        Assert.StartsWith("HTTP/1.1 504 ", rawResp, StringComparison.Ordinal);
        Assert.Contains("timed out", rawResp, StringComparison.OrdinalIgnoreCase);

        // 2. AutomationApiClient 应解析服务端 504 JSON 抛出业务异常而非底层 ResponseEnded。
        var clientEx = await Assert.ThrowsAsync<InvalidOperationException>(() => client.LaunchProfileAsync(created.Id, cancellationToken: ct));
        Assert.Contains("timed out", clientEx.Message, StringComparison.OrdinalIgnoreCase);

        // 3. CLI 应向 stderr 输出错误并退出码 1（不得因超时取消而静默 exit 0）。
        using var stdin = new StringReader(string.Empty);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var cliExit = await CliApplication.RunAsync(["--data-dir", _tempDir, "launch", created.Id.ToString("D")], stdin, stdout, stderr, ct);
        Assert.Equal(1, cliExit);
        Assert.Contains("timed out", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 回归测试：同一数据目录同时只允许存在一个对外发布发现文件的自动化 API 宿主；
    /// 第二个发布者启动必须失败且不得覆盖或误删首个存活宿主的 <c>automation-api.json</c>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StartAsync_SecondPublisherOnSameDataDirectory_IsRejectedAndPreservesFirstDiscoveryFile()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixtureA = await CreateServerFixtureAsync(ct);
        var discoveryA = await fixtureA.Server.StartAsync(0, mode: "desktop", writeDiscoveryFile: true, ct);

        using var fixtureB = await CreateServerFixtureAsync(ct);
        var conflict = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixtureB.Server.StartAsync(0, mode: "daemon", writeDiscoveryFile: true, ct));
        Assert.Contains("already running", conflict.Message, StringComparison.OrdinalIgnoreCase);

        // 停机/释放被拒的 B 不得删除 A 的发现文件，A 必须继续可发现且正常响应。
        await fixtureB.Server.StopAsync(ct);
        var liveAfterB = AutomationDiscoveryStore.TryReadLive(fixtureA.Paths.AutomationDiscoveryPath);
        Assert.NotNull(liveAfterB);
        Assert.Equal(discoveryA.Port, liveAfterB.Port);
        Assert.Equal(discoveryA.Token, liveAfterB.Token);

        using (var clientA = new AutomationApiClient(liveAfterB))
        {
            var healthA = await clientA.GetHealthAsync(ct);
            Assert.True(healthA.Ok);
            Assert.Equal("desktop", healthA.Mode);
        }

        // 停止 A 后自动清理发现文件，此时 B 可正常接管启动。
        await fixtureA.Server.StopAsync(ct);
        Assert.False(File.Exists(fixtureA.Paths.AutomationDiscoveryPath));

        var discoveryB = await fixtureB.Server.StartAsync(0, mode: "daemon", writeDiscoveryFile: true, ct);
        var liveB = AutomationDiscoveryStore.TryReadLive(fixtureB.Paths.AutomationDiscoveryPath);
        Assert.NotNull(liveB);
        Assert.Equal(discoveryB.Port, liveB.Port);
    }

    /// <summary>
    /// 回归测试（P1 #1）：未发布发现文件的临时 API 宿主的启动请求在 <see cref="ISettingsStore.LoadAsync"/> 阶段暂停期间，
    /// 另一独立 CLI 进程完成 <c>profiles delete</c> 删除数据库行与磁盘目录；启动恢复后必须原子复核记录不存在并拒绝启动，
    /// 不得拉起浏览器，也不得重建 <c>profiles/&lt;guid&gt;/</c> 目录。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchPausedDuringSettingsLoad_WhenDeletedByAnotherCli_FailsWithoutRecreatingProfileDir()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new MemorySecretProtector();
        var profiles = new SqliteProfileRepository(db);
        var proxies = new SqliteProxyRepository(db, protector);
        var keyStore = new ProfileKeyStore(paths, protector);
        var transfer = new WorkspaceTransferService(db, protector, profiles, proxies);
        var leaseManager = new FileProfileLeaseManager(paths);
        var enteredSettings = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSettings = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingSettings = new BlockingSettingsStore(enteredSettings, releaseSettings);

        var created = await profiles.CreateAsync(new ProfileDraft("Interleaved-Delete"), ct);
        _ = await keyStore.GetOrCreateKeyAsync(created.Id, ct);
        var profileRoot = keyStore.GetProfileRootDirectory(created.Id);
        Assert.True(Directory.Exists(profileRoot));

        var stubProc = new StubbornKernelProcess(7201) { ThrowOnKill = false, ExitOnCloseMainWindow = true };
        var procLauncher = new SingleKernelProcessLauncher(stubProc);
        using var realManager = new ProfileSessionManager(
            proxies,
            keyStore,
            procLauncher,
            new NoopRelayFactory(),
            new NoopEgressLookup(),
            earlyExitCheckDelay: TimeSpan.Zero,
            gracefulStopTimeout: TimeSpan.FromMilliseconds(50),
            leaseManager: leaseManager,
            profileRepository: profiles);

        using var ephemeralServer = new LocalAutomationApiServer(
            profiles,
            proxies,
            blockingSettings,
            new FixedKernelLocator(new KernelInfo(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings)),
            realManager,
            keyStore,
            transfer,
            paths,
            leaseManager: leaseManager);

        // 未写发现文件，模拟临时宿主场景。
        var discovery = await ephemeralServer.StartAsync(0, mode: "run", writeDiscoveryFile: false, ct);
        try
        {
            using var client = new AutomationApiClient(discovery);
            var launchTask = client.LaunchProfileAsync(
                created.Id,
                new AutomationApiModels.LaunchProfileRequest { EnableCdp = false },
                ct);

            await enteredSettings.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);

            // 另一 CLI 进程删除该环境（成功删库 + 删目录）。
            using (var sr = new StringReader(string.Empty))
            using (var sw = new StringWriter())
            using (var se = new StringWriter())
            {
                var delExit = await CliApplication.RunAsync(
                    ["--data-dir", _tempDir, "profiles", "delete", created.Id.ToString("D")],
                    sr,
                    sw,
                    se,
                    ct);
                Assert.Equal(0, delExit);
            }

            Assert.Null(await profiles.GetByIdAsync(created.Id, ct));
            Assert.False(Directory.Exists(profileRoot));

            // 放行 LoadAsync：启动必须失败且绝不重建目录或启动进程。
            releaseSettings.SetResult();
            await Assert.ThrowsAsync<InvalidOperationException>(() => launchTask);

            Assert.False(realManager.IsRunning(created.Id));
            Assert.Equal(0, procLauncher.StartedCount);
            Assert.Null(await profiles.GetByIdAsync(created.Id, ct));
            Assert.False(Directory.Exists(profileRoot));

            // 进一步直测 ProfileSessionManager.LaunchAsync 绕过上层直接传入过期对象：拿租约后同样必须复核拒绝且不建目录。
            var directRes = await realManager.LaunchAsync(
                created,
                new KernelInfo(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings),
                new AppSettings(),
                new ProfileLaunchOptions(EnableRemoteDebugging: false),
                ct);
            Assert.False(directRes.Succeeded);
            Assert.False(Directory.Exists(profileRoot));
            Assert.Equal(0, procLauncher.StartedCount);
        }
        finally
        {
            await ephemeralServer.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// 回归测试（P1 #3）：当单环境进程拒绝退出时，<c>POST /api/v1/profiles/{id}/stop</c> 必须返回
    /// <c>status="failed"</c> 而非误报未运行，且 <c>isles stop &lt;name&gt;</c> 必须返回非零退出码并在 <c>stderr</c> 报错；
    /// 对真正未运行的环境则返回 <c>status="not_running"</c> 与退出码 <c>0</c>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StopSingleProfile_WhenProcessRefusesToExit_ReturnsFailedAndCliExitsNonZero()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new MemorySecretProtector();
        var profiles = new SqliteProfileRepository(db);
        var proxies = new SqliteProxyRepository(db, protector);
        var settings = new JsonSettingsStore(paths);
        var keyStore = new ProfileKeyStore(paths, protector);
        var transfer = new WorkspaceTransferService(db, protector, profiles, proxies);
        var leaseManager = new FileProfileLeaseManager(paths);

        var stubbornProc = new StubbornKernelProcess(7301)
        {
            ExitOnCloseMainWindow = false,
            ThrowOnKill = true,
        };
        var procLauncher = new SingleKernelProcessLauncher(stubbornProc);
        using var realManager = new ProfileSessionManager(
            proxies,
            keyStore,
            procLauncher,
            new NoopRelayFactory(),
            new NoopEgressLookup(),
            earlyExitCheckDelay: TimeSpan.Zero,
            gracefulStopTimeout: TimeSpan.FromMilliseconds(40),
            leaseManager: leaseManager,
            profileRepository: profiles);

        using var server = new LocalAutomationApiServer(
            profiles,
            proxies,
            settings,
            new FixedKernelLocator(new KernelInfo(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings)),
            realManager,
            keyStore,
            transfer,
            paths,
            leaseManager: leaseManager);

        var discovery = await server.StartAsync(0, mode: "daemon", writeDiscoveryFile: true, ct);
        try
        {
            using var client = new AutomationApiClient(discovery);
            var runningProfile = await client.CreateProfileAsync(new AutomationApiModels.CreateProfileRequest { Name = "Stubborn-One" }, ct);
            var idleProfile = await client.CreateProfileAsync(new AutomationApiModels.CreateProfileRequest { Name = "Idle-One" }, ct);

            _ = await client.LaunchProfileAsync(
                runningProfile.Id,
                new AutomationApiModels.LaunchProfileRequest { EnableCdp = false },
                ct);
            Assert.True(realManager.IsRunning(runningProfile.Id));

            // 1. 文本模式 isles stop Stubborn-One：进程拒绝退出 -> 必须 exit=1 且绝不打印 "was not running"。
            using (var sr = new StringReader(string.Empty))
            using (var sw = new StringWriter())
            using (var se = new StringWriter())
            {
                var exit = await CliApplication.RunAsync(["--data-dir", _tempDir, "stop", "Stubborn-One"], sr, sw, se, ct);
                Assert.Equal(1, exit);
                Assert.DoesNotContain("was not running", sw.ToString(), StringComparison.OrdinalIgnoreCase);
                Assert.False(string.IsNullOrWhiteSpace(se.ToString()));
                Assert.True(realManager.IsRunning(runningProfile.Id));
            }

            // 2. JSON 模式 isles --json stop Stubborn-One -> exit=1 且 status="failed"。
            using (var sr = new StringReader(string.Empty))
            using (var sw = new StringWriter())
            using (var se = new StringWriter())
            {
                var exit = await CliApplication.RunAsync(["--data-dir", _tempDir, "--json", "stop", "Stubborn-One"], sr, sw, se, ct);
                Assert.Equal(1, exit);
                using var doc = JsonDocument.Parse(sw.ToString().Trim());
                Assert.False(doc.RootElement.GetProperty("stopped").GetBoolean());
                Assert.Equal("failed", doc.RootElement.GetProperty("status").GetString());
            }

            // 3. 真正未运行的环境 -> exit=0 且 status="not_running"。
            using (var sr = new StringReader(string.Empty))
            using (var sw = new StringWriter())
            using (var se = new StringWriter())
            {
                var exit = await CliApplication.RunAsync(["--data-dir", _tempDir, "stop", idleProfile.Name], sr, sw, se, ct);
                Assert.Equal(0, exit);
                Assert.Contains("was not running", sw.ToString(), StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            stubbornProc.SimulateExit(0);
            await Task.Delay(80, CancellationToken.None);
            await server.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// 验证 <c>POST /api/v1/profiles</c> 与 <c>PUT /api/v1/profiles/{id}</c> 支持细粒度自定义指纹覆写持久化、
    /// 无效指纹参数拦截（400）、不存在的代理引用拦截（400）以及不存在的环境更新拦截（404）。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ProfilesApi_CreateAndUpdateWithFingerprintOverrides_ValidatesAndPersists()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = await CreateServerFixtureAsync(ct);
        var discovery = await fixture.Server.StartAsync(0, mode: "daemon", writeDiscoveryFile: true, ct);
        using var client = new AutomationApiClient(discovery);

        var initialOverrides = new FingerprintOverrides
        {
            HardwareConcurrency = 12,
            DeviceMemory = 16,
            ScreenWidth = 2560,
            ScreenHeight = 1440,
            DevicePixelRatio = 1.5,
            NoWebGpuAdapter = true,
            RegionCode = "JP",
            Timezone = "Asia/Tokyo",
            Locale = "ja-JP",
            NetEffectiveType = "3g",
            CanvasSeed = 123456,
        };

        var created = await client.CreateProfileAsync(
            new AutomationApiModels.CreateProfileRequest
            {
                Name = "Custom-FP-API",
                GroupName = "Tier1",
                FingerprintOverrides = initialOverrides,
            },
            ct);

        Assert.NotNull(created.FingerprintOverrides);
        Assert.Equal(12, created.FingerprintOverrides.HardwareConcurrency);
        Assert.True(created.FingerprintOverrides.NoWebGpuAdapter);
        Assert.Equal("JP", created.FingerprintOverrides.RegionCode);
        Assert.Equal("3g", created.FingerprintOverrides.NetEffectiveType);

        var updatedOverrides = new FingerprintOverrides
        {
            HardwareConcurrency = 8,
            DeviceMemory = 8,
            GpuPresetId = "rx-6600",
            NoWebGpuAdapter = false,
            WebRtcPublicIp = "203.0.113.42",
        };

        var updated = await client.UpdateProfileAsync(
            created.Id,
            new AutomationApiModels.CreateProfileRequest
            {
                Name = "Custom-FP-API-Updated",
                GroupName = "Tier2",
                Notes = "Updated via PUT",
                FingerprintOverrides = updatedOverrides,
            },
            ct);

        Assert.Equal("Custom-FP-API-Updated", updated.Name);
        Assert.Equal("Tier2", updated.GroupName);
        Assert.NotNull(updated.FingerprintOverrides);
        Assert.Equal("rx-6600", updated.FingerprintOverrides.GpuPresetId);
        Assert.Equal("203.0.113.42", updated.FingerprintOverrides.WebRtcPublicIp);

        // 过期 expectedUpdatedAt 乐观并发令牌 -> 409 Conflict（绝不覆盖较新修改）。
        var stalePutBody = $"{{\"name\":\"Stale\",\"expectedUpdatedAt\":\"{created.UpdatedAt:O}\"}}";
        var stalePutResp = await SendRawHttpAsync(
            discovery.Port,
            $"PUT /api/v1/profiles/{created.Id:D} HTTP/1.1\r\n" +
            $"Host: 127.0.0.1:{discovery.Port}\r\n" +
            $"Authorization: Bearer {discovery.Token}\r\n" +
            "Content-Type: application/json\r\n" +
            $"Content-Length: {stalePutBody.Length}\r\n" +
            "Connection: close\r\n\r\n" +
            stalePutBody,
            ct);
        Assert.StartsWith("HTTP/1.1 409 ", stalePutResp, StringComparison.Ordinal);

        // 未知误拼键与重复键 -> 400 Bad Request（不得静默忽略或按末值接受）。
        var typoBody = """{"name":"TypoFP","fingerprintOverrides":{"hardwareConcurreny":8}}""";
        var typoResp = await SendRawHttpAsync(
            discovery.Port,
            $"POST /api/v1/profiles HTTP/1.1\r\n" +
            $"Host: 127.0.0.1:{discovery.Port}\r\n" +
            $"Authorization: Bearer {discovery.Token}\r\n" +
            "Content-Type: application/json\r\n" +
            $"Content-Length: {typoBody.Length}\r\n" +
            "Connection: close\r\n\r\n" +
            typoBody,
            ct);
        Assert.StartsWith("HTTP/1.1 400 ", typoResp, StringComparison.Ordinal);

        var dupKeyBody = """{"name":"DupFP","fingerprintOverrides":{"hardwareConcurrency":0,"hardwareConcurrency":12}}""";
        var dupKeyResp = await SendRawHttpAsync(
            discovery.Port,
            $"POST /api/v1/profiles HTTP/1.1\r\n" +
            $"Host: 127.0.0.1:{discovery.Port}\r\n" +
            $"Authorization: Bearer {discovery.Token}\r\n" +
            "Content-Type: application/json\r\n" +
            $"Content-Length: {dupKeyBody.Length}\r\n" +
            "Connection: close\r\n\r\n" +
            dupKeyBody,
            ct);
        Assert.StartsWith("HTTP/1.1 400 ", dupKeyResp, StringComparison.Ordinal);

        // 非法 CPU 核数（超出 isles-0010 允许枚举）-> 400 Bad Request。
        var badFpBody = """{"name":"BadFP","fingerprintOverrides":{"hardwareConcurrency":999}}""";
        var badFpResp = await SendRawHttpAsync(
            discovery.Port,
            $"PUT /api/v1/profiles/{created.Id:D} HTTP/1.1\r\n" +
            $"Host: 127.0.0.1:{discovery.Port}\r\n" +
            $"Authorization: Bearer {discovery.Token}\r\n" +
            "Content-Type: application/json\r\n" +
            $"Content-Length: {badFpBody.Length}\r\n" +
            "Connection: close\r\n\r\n" +
            badFpBody,
            ct);
        Assert.StartsWith("HTTP/1.1 400 ", badFpResp, StringComparison.Ordinal);

        // 不存在的代理 ID 引用（含 POST 与 PUT）-> 400 Bad Request（绝不因 SQLite 787 断开连接）。
        var badProxyBody = $"{{\"name\":\"BadProxy\",\"proxyId\":\"{Guid.NewGuid():D}\"}}";
        var badProxyPostResp = await SendRawHttpAsync(
            discovery.Port,
            $"POST /api/v1/profiles HTTP/1.1\r\n" +
            $"Host: 127.0.0.1:{discovery.Port}\r\n" +
            $"Authorization: Bearer {discovery.Token}\r\n" +
            "Content-Type: application/json\r\n" +
            $"Content-Length: {badProxyBody.Length}\r\n" +
            "Connection: close\r\n\r\n" +
            badProxyBody,
            ct);
        Assert.StartsWith("HTTP/1.1 400 ", badProxyPostResp, StringComparison.Ordinal);

        var badProxyResp = await SendRawHttpAsync(
            discovery.Port,
            $"PUT /api/v1/profiles/{created.Id:D} HTTP/1.1\r\n" +
            $"Host: 127.0.0.1:{discovery.Port}\r\n" +
            $"Authorization: Bearer {discovery.Token}\r\n" +
            "Content-Type: application/json\r\n" +
            $"Content-Length: {badProxyBody.Length}\r\n" +
            "Connection: close\r\n\r\n" +
            badProxyBody,
            ct);
        Assert.StartsWith("HTTP/1.1 400 ", badProxyResp, StringComparison.Ordinal);

        // 不存在的环境 ID -> 404 Not Found。
        var missingBody = """{"name":"Ghost"}""";
        var missingResp = await SendRawHttpAsync(
            discovery.Port,
            $"PUT /api/v1/profiles/{Guid.NewGuid():D} HTTP/1.1\r\n" +
            $"Host: 127.0.0.1:{discovery.Port}\r\n" +
            $"Authorization: Bearer {discovery.Token}\r\n" +
            "Content-Type: application/json\r\n" +
            $"Content-Length: {missingBody.Length}\r\n" +
            "Connection: close\r\n\r\n" +
            missingBody,
            ct);
        Assert.StartsWith("HTTP/1.1 404 ", missingResp, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证单次任务宿主：复用桌面已持有的宿主锁、不写发现文件，关闭时只停止由本任务新启动的浏览器，
    /// 用户自己打开（被任务复用）的会话必须保留。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AutomationTaskHost_ReusesDesktopLock_AndStopsOnlyItsOwnSessions()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = await CreateServerFixtureAsync(ct);
        using var desktopLock = WorkspaceHostLockManager.TryAcquire(fixture.Paths.LocksDirectory, WorkspaceHostMode.Desktop, "desktop", publishesDiscovery: false);
        Assert.NotNull(desktopLock);
        var userProfile = await fixture.Profiles.CreateAsync(new ProfileDraft("Opened-By-User"), ct);
        var taskProfile = await fixture.Profiles.CreateAsync(new ProfileDraft("Opened-By-Task"), ct);
        var kernel = new KernelInfo(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings);
        await fixture.Launcher.LaunchAsync(userProfile, kernel, new AppSettings(), new ProfileLaunchOptions(EnableRemoteDebugging: true), ct);

        var host = await fixture.StartTaskHostAsync(desktopLock, ct);
        try
        {
            using var client = new AutomationApiClient(host.Endpoint);
            var request = new AutomationApiModels.LaunchProfileRequest { EnableCdp = true, Headless = true };
            Assert.False((await client.LaunchProfileAsync(taskProfile.Id, request, ct)).ReusedExisting);
            Assert.True((await client.LaunchProfileAsync(userProfile.Id, request, ct)).ReusedExisting);
            Assert.Equal(2, fixture.Launcher.GetRunningSessions().Count);
            Assert.False(File.Exists(fixture.Paths.AutomationDiscoveryPath));
        }
        finally
        {
            await host.DisposeAsync();
        }

        Assert.Equal(userProfile.Id, Assert.Single(fixture.Launcher.GetRunningSessions()).Key);
    }

    /// <summary>
    /// 回归测试：桌面端持有宿主锁且本地自动化 API 未开启（默认设置）时，定时任务拉起的真实 <c>isles</c> 子进程
    /// 必须能经任务宿主启动目标环境，而不是因抢不到 <c>workspace-host.lock</c> 直接失败。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LocalAutomationTaskRunner_RunsScheduleWhileDesktopHoldsLock_WithoutLocalApi()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = await CreateServerFixtureAsync(ct);
        using var desktopLock = WorkspaceHostLockManager.TryAcquire(fixture.Paths.LocksDirectory, WorkspaceHostMode.Desktop, "desktop", publishesDiscovery: false);
        Assert.NotNull(desktopLock);
        var profile = await fixture.Profiles.CreateAsync(new ProfileDraft("Scheduled"), ct);
        var scriptPath = Path.Combine(fixture.Paths.DataDirectory, "job.mjs");
        await File.WriteAllTextAsync(scriptPath, "export default async () => {};", ct);
        var schedule = await fixture.Schedules.CreateAsync(new AutomationScheduleDraft("Job", scriptPath, profile.Id, null, 15), ct);

        var runner = new LocalAutomationTaskRunner(
            fixture.Paths,
            fixture.Schedules,
            TimeSpan.FromSeconds(60),
            token => fixture.StartTaskHostAsync(desktopLock, token));
        var result = await runner.RunScheduleAsync(schedule, ct);

        // 假启动器背后没有真实浏览器，脚本能否连上 CDP 不在此验证；关键是子进程确实经任务宿主启动了环境。
        Assert.DoesNotContain("workspace-host.lock", result.Summary, StringComparison.Ordinal);
        Assert.Equal(1, fixture.Launcher.LaunchCount);
        Assert.Empty(fixture.Launcher.GetRunningSessions());
        Assert.False(File.Exists(fixture.Paths.AutomationDiscoveryPath));
    }

    /// <summary>
    /// 清理临时目录。
    /// </summary>
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// 构造使用临时 SQLite 与可控假启动器的 API 服务端测试夹具。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <param name="requestTimeout">可选自定义单次请求处理超时。</param>
    /// <returns>服务端夹具。</returns>
    private async Task<ServerFixture> CreateServerFixtureAsync(CancellationToken ct, TimeSpan? requestTimeout = null)
    {
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new MemorySecretProtector();
        var profiles = new SqliteProfileRepository(db);
        var proxies = new SqliteProxyRepository(db, protector);
        var settings = new JsonSettingsStore(paths);
        var keyStore = new ProfileKeyStore(paths, protector);
        var transfer = new WorkspaceTransferService(db, protector, profiles, proxies);
        var kernelLocator = new FixedKernelLocator(new KernelInfo(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings));
        var launcher = new FakeProfileLauncher();
        LocalAutomationApiServer CreateServer(IProfileLauncher serverLauncher, WorkspaceHostLockHandle? hostLock) => new(
            profiles,
            proxies,
            settings,
            kernelLocator,
            serverLauncher,
            keyStore,
            transfer,
            paths,
            requestTimeout: requestTimeout,
            preAcquiredHostLock: hostLock);

        return new ServerFixture(paths, profiles, new SqliteAutomationScheduleRepository(db), CreateServer(launcher, null), launcher, CreateServer);
    }

    /// <summary>
    /// 通过原始 TCP 套接字发送定制 HTTP 请求并读取响应首段文本。
    /// </summary>
    /// <param name="port">目标回环端口。</param>
    /// <param name="rawRequest">原始 HTTP 文本。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>响应文本。</returns>
    private static async Task<string> SendRawHttpAsync(int port, string rawRequest, CancellationToken ct)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, ct);
        using var stream = client.GetStream();
        var bytes = Encoding.ASCII.GetBytes(rawRequest);
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);

        using var ms = new MemoryStream();
        var buf = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(buf, ct)) > 0)
        {
            ms.Write(buf, 0, read);
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>匹配接口文档中的路径行与方法行。</summary>
    /// <returns>正则表达式。</returns>
    [GeneratedRegex(@"^  (?<path>/api/v1/\S+):$|^    (?<method>get|post|put|delete|patch):$", RegexOptions.CultureInvariant)]
    private static partial Regex OpenApiPathOrMethodRegex();

    /// <summary>匹配服务端源码中用来判断路由的名称。</summary>
    /// <returns>正则表达式。</returns>
    [GeneratedRegex(
        @"(?:(?:segments\[[2-4]\]|resource|action) == |string\.Equals\(segments\[[2-4]\], |case (?=""[a-z-]+"":\s+if \(!?IsMethod))""(?<name>[a-z-]+)""",
        RegexOptions.CultureInvariant)]
    private static partial Regex ServerRouteNameRegex();

    /// <summary>从测试输出目录向上查找仓库根目录。</summary>
    /// <returns>仓库根目录。</returns>
    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "IslesBrowser.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Unable to locate repository root.");
    }

    /// <summary>
    /// 封装待测服务端、假启动器与路径对象的释放夹具。
    /// </summary>
    private sealed class ServerFixture(
        AppPaths paths,
        SqliteProfileRepository profiles,
        SqliteAutomationScheduleRepository schedules,
        LocalAutomationApiServer server,
        FakeProfileLauncher launcher,
        Func<IProfileLauncher, WorkspaceHostLockHandle?, LocalAutomationApiServer> createServer) : IDisposable
    {
        /// <summary>获取路径解析器。</summary>
        public AppPaths Paths { get; } = paths;

        /// <summary>获取待测服务端。</summary>
        public LocalAutomationApiServer Server { get; } = server;

        /// <summary>获取假启动器实例。</summary>
        public FakeProfileLauncher Launcher { get; } = launcher;

        /// <summary>获取环境仓储。</summary>
        public SqliteProfileRepository Profiles { get; } = profiles;

        /// <summary>获取定时任务仓储。</summary>
        public SqliteAutomationScheduleRepository Schedules { get; } = schedules;

        /// <summary>像桌面端那样，在已持有宿主锁的前提下启动单次任务宿主。</summary>
        /// <param name="hostLock">桌面端已持有的宿主锁。</param>
        /// <param name="ct">取消令牌。</param>
        /// <returns>已就绪的任务宿主。</returns>
        public Task<AutomationTaskHost> StartTaskHostAsync(WorkspaceHostLockHandle hostLock, CancellationToken ct) =>
            AutomationTaskHost.StartAsync(Launcher, serverLauncher => createServer(serverLauncher, hostLock), ct);

        /// <inheritdoc />
        public void Dispose() => Server.Dispose();
    }

    /// <summary>
    /// 测试用内存密钥保护器。
    /// </summary>
    private sealed class MemorySecretProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => Encoding.UTF8.GetBytes("m:" + plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] ciphertext) => Encoding.UTF8.GetString(ciphertext)[2..];
    }

    /// <summary>
    /// 固定返回测试内核的定位器桩。
    /// </summary>
    private sealed class FixedKernelLocator(KernelInfo? kernel) : IKernelLocator
    {
        /// <inheritdoc />
        public KernelInfo? Locate(string? configuredPath = null) => kernel;
    }

    /// <summary>
    /// 支持模拟 CDP 会话启停、超时延迟与部分停机失败的内存启动器桩。
    /// </summary>
    private sealed class FakeProfileLauncher : IProfileLauncher
    {
        private readonly Dictionary<Guid, ProfileSessionInfo> _running = [];

        /// <summary>
        /// 获取或设置 <see cref="StopAllAsync"/> 是否模拟部分停机失败并返回 <see langword="false"/>。
        /// </summary>
        public bool FailStopAll { get; set; }

        /// <summary>
        /// 获取或设置启动时的可选人为延迟（用于验证服务端请求超时与 504 写回）。
        /// </summary>
        public TimeSpan LaunchDelay { get; set; }

        /// <summary>
        /// 获取或设置启动时抛出的异常（用于验证意外故障的答复）。
        /// </summary>
        public Exception? LaunchFailure { get; set; }

        /// <summary>
        /// 获取真正新启动（非复用）的会话次数。
        /// </summary>
        public int LaunchCount { get; private set; }

        /// <inheritdoc />
        public event EventHandler? SessionsChanged
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<Guid, ProfileSessionInfo> GetRunningSessions() =>
            new Dictionary<Guid, ProfileSessionInfo>(_running);

        /// <inheritdoc />
        public bool IsRunning(Guid profileId) => _running.ContainsKey(profileId);

        /// <inheritdoc />
        public bool IsLaunching(Guid profileId) => false;

        /// <inheritdoc />
        public Task<ProfileLaunchResult> LaunchAsync(
            BrowserProfile profile,
            KernelInfo kernel,
            AppSettings settings,
            string? initialUrl = null,
            CancellationToken cancellationToken = default) =>
            LaunchAsync(profile, kernel, settings, new ProfileLaunchOptions(initialUrl), cancellationToken);

        /// <inheritdoc />
        public async Task<ProfileLaunchResult> LaunchAsync(
            BrowserProfile profile,
            KernelInfo kernel,
            AppSettings settings,
            ProfileLaunchOptions? options,
            CancellationToken cancellationToken = default)
        {
            if (LaunchDelay > TimeSpan.Zero)
            {
                await Task.Delay(LaunchDelay, cancellationToken).ConfigureAwait(false);
            }

            if (LaunchFailure is not null)
            {
                throw LaunchFailure;
            }

            if (_running.TryGetValue(profile.Id, out var existing))
            {
                return new ProfileLaunchResult(true, existing with { ReusedExisting = true });
            }

            var cdpEnabled = options?.EnableRemoteDebugging switch
            {
                true => true,
                false => false,
                null => options?.RemoteDebuggingPort.HasValue == true || settings.EnableRemoteDebugging,
            };
            var port = cdpEnabled ? (options?.RemoteDebuggingPort is > 0 ? options.RemoteDebuggingPort.Value : 49222) : (int?)null;
            var session = new ProfileSessionInfo(
                profile.Id,
                9999,
                kernel.Version,
                null,
                "198.51.100.10",
                "America/New_York",
                "en-US",
                DateTimeOffset.UtcNow,
                port,
                port.HasValue ? $"http://127.0.0.1:{port.Value}" : null,
                port.HasValue ? $"ws://127.0.0.1:{port.Value}/devtools/browser/fake" : null,
                SessionId: Guid.NewGuid(),
                ReusedExisting: false);
            _running[profile.Id] = session;
            LaunchCount++;
            return new ProfileLaunchResult(true, session);
        }

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            StopAsync(profileId, expectedSessionId: null, cancellationToken);

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, Guid? expectedSessionId, CancellationToken cancellationToken = default)
        {
            if (!_running.TryGetValue(profileId, out var existing))
            {
                return Task.FromResult(false);
            }

            if (expectedSessionId.HasValue && existing.SessionId != expectedSessionId.Value)
            {
                return Task.FromResult(false);
            }

            return Task.FromResult(_running.Remove(profileId));
        }

        /// <inheritdoc />
        public Task<bool> StopAllAsync(CancellationToken cancellationToken = default)
        {
            if (FailStopAll)
            {
                return Task.FromResult(false);
            }

            _running.Clear();
            return Task.FromResult(true);
        }

        /// <inheritdoc />
        public void Dispose() => _running.Clear();
    }

    /// <summary>
    /// 在读取设置时阻塞以复现启动与跨进程删除交错窗口的配置存储桩。
    /// </summary>
    private sealed class BlockingSettingsStore(TaskCompletionSource entered, TaskCompletionSource release) : ISettingsStore
    {
        /// <inheritdoc />
        public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new AppSettings();
        }

        /// <inheritdoc />
        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> updater, CancellationToken cancellationToken = default) =>
            Task.FromResult(updater(new AppSettings()));
    }

    /// <summary>
    /// 空代理中继工厂桩。
    /// </summary>
    private sealed class NoopRelayFactory : IProxyRelayFactory
    {
        /// <inheritdoc />
        public IProxyRelay Create(ProxyCredentials credentials) => throw new NotSupportedException();
    }

    /// <summary>
    /// 空出口地理查询桩。
    /// </summary>
    private sealed class NoopEgressLookup : IEgressIpLookupClient
    {
        /// <inheritdoc />
        public Task<EgressNetworkInfo?> LookupAsync(string lookupUrl, int? localSocks5Port, CancellationToken cancellationToken = default) =>
            Task.FromResult<EgressNetworkInfo?>(null);
    }

    /// <summary>
    /// 可控拒退行为的内核进程测试桩。
    /// </summary>
    private sealed class StubbornKernelProcess(int pid) : IKernelProcess
    {
        private readonly TaskCompletionSource _exitTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _hasExited;

        /// <inheritdoc />
        public event EventHandler? Exited;

        /// <inheritdoc />
        public int ProcessId { get; } = pid;

        /// <inheritdoc />
        public bool HasExited => _hasExited;

        /// <inheritdoc />
        public int ExitCode => 0;

        /// <summary>获取或设置收到关闭窗口信号时是否退出。</summary>
        public bool ExitOnCloseMainWindow { get; set; }

        /// <summary>获取或设置强杀时是否抛出 <see cref="Win32Exception"/>。</summary>
        public bool ThrowOnKill { get; set; }

        /// <summary>主动模拟进程退出。</summary>
        /// <param name="exitCode">退出码。</param>
        public void SimulateExit(int exitCode)
        {
            _ = exitCode;
            if (_hasExited)
            {
                return;
            }

            _hasExited = true;
            _exitTcs.TrySetResult();
            Exited?.Invoke(this, EventArgs.Empty);
        }

        /// <inheritdoc />
        public bool CloseMainWindow()
        {
            if (ExitOnCloseMainWindow)
            {
                SimulateExit(0);
            }

            return true;
        }

        /// <inheritdoc />
        public Task WaitForExitAsync(CancellationToken cancellationToken = default) =>
            _hasExited ? Task.CompletedTask : _exitTcs.Task.WaitAsync(cancellationToken);

        /// <inheritdoc />
        public bool WaitForExit(TimeSpan timeout) => _hasExited || _exitTcs.Task.Wait(timeout);

        /// <inheritdoc />
        public void Kill(bool entireProcessTree)
        {
            if (ThrowOnKill)
            {
                throw new Win32Exception(5, "Access is denied.");
            }

            SimulateExit(-1);
        }

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }

    /// <summary>
    /// 返回预设假进程的内核启动器桩。
    /// </summary>
    private sealed class SingleKernelProcessLauncher(StubbornKernelProcess process) : IKernelProcessLauncher
    {
        /// <summary>获取累计启动次数。</summary>
        public int StartedCount { get; private set; }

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
            StartedCount++;
            return process;
        }
    }
}
