using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using IslesBrowser.Cli;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Settings;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Infrastructure.Transfer;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IslesBrowser.Tests.Automation;

/// <summary>
/// 通过真实本地回环 HTTP + RFC 6455 WebSocket 模拟 CDP 服务端，在无外部内核依赖的纯离线环境下端到端验证：
/// <see cref="CdpClient"/>、<see cref="LocalAutomationApiServer"/>、<see cref="CliApplication"/>（含 <c>cookies</c>/<c>navigate</c>/<c>observe</c>/<c>eval</c>/<c>screenshot</c>/<c>run</c>）、
/// <see cref="McpServer"/> 页面工具以及零依赖 Node.js 自动化运行器（<c>automation/runner.mjs</c>）。
/// </summary>
public sealed class CdpClientAndRunnerIntegrationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-cdp-mock-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证 <see cref="CdpClient.ValidateLoopbackWebSocketUri"/> 严格拒绝非回环主机与非 <c>ws://</c> 协议，防止 SSRF。
    /// </summary>
    [Fact]
    public void CdpClient_ValidateLoopbackWebSocketUri_RejectsNonLoopbackAndNonWsSchemes()
    {
        var ok = CdpClient.ValidateLoopbackWebSocketUri("ws://127.0.0.1:9222/devtools/browser/abc");
        Assert.Equal("127.0.0.1", ok.Host);
        Assert.Equal(9222, ok.Port);

        Assert.Throws<ArgumentException>(() => CdpClient.ValidateLoopbackWebSocketUri("ws://192.168.1.50:9222/devtools/browser/abc"));
        Assert.Throws<ArgumentException>(() => CdpClient.ValidateLoopbackWebSocketUri("ws://example.com:9222/devtools/browser/abc"));
        Assert.Throws<ArgumentException>(() => CdpClient.ValidateLoopbackWebSocketUri("wss://127.0.0.1:9222/devtools/browser/abc"));
        Assert.Throws<ArgumentException>(() => CdpClient.ValidateLoopbackWebSocketUri("http://127.0.0.1:9222/json/version"));
    }

    /// <summary>
    /// 验证完整页面级 CDP 链路（<c>targets</c>、<c>navigate</c>、<c>observe</c>、<c>eval</c>、<c>screenshot</c>、<c>cookies import/export</c>、
    /// <c>isles mcp</c> 页面工具调用以及 <c>isles run</c> Node.js 运行器 + <c>receipt.json</c> 产物生成）。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task FullAutomationPipeline_MockLoopbackCdp_VerifiesApiCliMcpAndJsRunner()
    {
        var ct = TestContext.Current.CancellationToken;
        using var mockCdp = new LoopbackMockCdpServer();
        mockCdp.Start();

        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new MemoryProtector();
        var profiles = new SqliteProfileRepository(db);
        var proxies = new SqliteProxyRepository(db, protector);
        var settingsStore = new JsonSettingsStore(paths);
        var keyStore = new ProfileKeyStore(paths, protector);
        var transfer = new WorkspaceTransferService(db, protector, profiles, proxies);
        var launcher = new MockCdpProfileLauncher(mockCdp.Port);
        var kernelLocator = new FixedKernelLocator();

        using var apiServer = new LocalAutomationApiServer(
            profiles,
            proxies,
            settingsStore,
            kernelLocator,
            launcher,
            keyStore,
            transfer,
            paths);

        var discovery = await apiServer.StartAsync(0, mode: "daemon", writeDiscoveryFile: true, ct);
        try
        {
            using var client = new AutomationApiClient(discovery);
            var created = await client.CreateProfileAsync(
                new AutomationApiModels.CreateProfileRequest { Name = "Mock-CDP-Profile" },
                ct);
            var session = await client.LaunchProfileAsync(created.Id, cancellationToken: ct);
            Assert.Equal(mockCdp.Port, session.CdpPort);

            // 1. 验证 API 导航、观测、JS 求值、截图与 Cookie 导入导出。
            var nav = await client.NavigateAsync(created.Id, "https://example.org/dashboard", cancellationToken: ct);
            Assert.Equal("PAGE-1", nav.TargetId);
            Assert.Null(nav.ErrorText);

            var obs = await client.ObserveAsync(created.Id, includeScreenshot: true, cancellationToken: ct);
            Assert.Equal("https://example.org/dashboard", obs.Url);
            Assert.Equal("Example Dashboard", obs.Title);
            Assert.Single(obs.Elements);
            Assert.False(string.IsNullOrWhiteSpace(obs.ScreenshotBase64));

            var eval = await client.EvaluateAsync(created.Id, "navigator.webdriver", cancellationToken: ct);
            Assert.Equal(JsonValueKind.False, eval.Value.ValueKind);

            var shot = await client.CaptureScreenshotAsync(created.Id, fullPage: true, cancellationToken: ct);
            var png = Convert.FromBase64String(shot.DataBase64);
            Assert.Equal(0x89, png[0]);
            Assert.Equal((byte)'P', png[1]);

            const string netscapeCookies = "#HttpOnly_.example.org\tTRUE\t/\tTRUE\t2051222400\tsess\tval_999\n";
            var imp = await client.ImportCookiesAsync(created.Id, netscapeCookies, ct);
            Assert.Equal(1, imp.ImportedCount);
            var exp = await client.ExportCookiesAsync(created.Id, ct);
            Assert.Contains(exp.Cookies, c => c.Name == "sess" && c.Value == "val_999" && c.HttpOnly);

            // 2. 验证 CLI 命令（cookies export/import、observe、screenshot）通过存活守护进程闭环工作。
            var cookieOut = Path.Combine(_tempDir, "exported-cookies.json");
            var shotOut = Path.Combine(_tempDir, "cli-shot.png");

            using (var sr = new StringReader(string.Empty))
            using (var sw = new StringWriter())
            using (var se = new StringWriter())
            {
                var c1 = await CliApplication.RunAsync(
                    ["--data-dir", _tempDir, "--json", "cookies", "export", "Mock-CDP-Profile", "--out", cookieOut],
                    sr,
                    sw,
                    se,
                    ct);
                Assert.Equal(0, c1);
                Assert.True(File.Exists(cookieOut));
            }

            using (var sr = new StringReader(string.Empty))
            using (var sw = new StringWriter())
            using (var se = new StringWriter())
            {
                var c2 = await CliApplication.RunAsync(
                    ["--data-dir", _tempDir, "--json", "screenshot", "Mock-CDP-Profile", "--out", shotOut],
                    sr,
                    sw,
                    se,
                    ct);
                Assert.Equal(0, c2);
                Assert.True(File.Exists(shotOut));
            }

            // 3. 验证默认安全模式 MCP 放行受管 isles_observe 并拒绝 Tier 3 isles_export_cookies；
            //    显式 --allow-admin-tools 时经宿主签发能力票据验签后正常执行 isles_export_cookies。
            var mcpIn = string.Join(
                '\n',
                [
                    """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"isles_observe","arguments":{"profile":"Mock-CDP-Profile"}}}""",
                    """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"isles_export_cookies","arguments":{"profile":"Mock-CDP-Profile"}}}""",
                ]);
            using (var sr = new StringReader(mcpIn))
            using (var sw = new StringWriter())
            using (var se = new StringWriter())
            {
                var safeCode = await CliApplication.RunAsync(["--data-dir", _tempDir, "mcp"], sr, sw, se, ct);
                Assert.Equal(0, safeCode);
                var safeLines = sw.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                Assert.Equal(2, safeLines.Length);
                Assert.Contains("Example Dashboard", safeLines[0], StringComparison.Ordinal);
                Assert.Contains("\"isError\":true", safeLines[1], StringComparison.Ordinal);
            }

            using (var sr = new StringReader(mcpIn))
            using (var sw = new StringWriter())
            using (var se = new StringWriter())
            {
                var mcpCode = await CliApplication.RunAsync(["--data-dir", _tempDir, "mcp", "--allow-admin-tools"], sr, sw, se, ct);
                Assert.Equal(0, mcpCode);
                var lines = sw.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                Assert.Equal(2, lines.Length);
                Assert.Contains("Example Dashboard", lines[0], StringComparison.Ordinal);
                Assert.Contains("val_999", lines[1], StringComparison.Ordinal);
            }

            // 4. 验证 `isles run` 调用零依赖 Node.js 运行器执行 page.goto/evaluate/screenshot + isles.observe/cookies + expect 并生成 receipt.json。
            var scriptPath = Path.Combine(_tempDir, "mock-run.mjs");
            var artifactsDir = Path.Combine(_tempDir, "run-artifacts");
            await File.WriteAllTextAsync(
                scriptPath,
                """
                export default async function ({ page, isles, expect }) {
                  await page.goto('https://example.org/dashboard');
                  const wd = await page.evaluate(() => navigator.webdriver);
                  expect(wd).toBe(false);
                  const obs = await isles.observe();
                  expect(obs.title).toBe('Example Dashboard');
                  const shotPath = isles.artifactPath('runner.png');
                  await page.screenshot({ path: shotPath });
                  const cookies = await isles.cookies.export();
                  expect(cookies.length).toBe(1);
                  return { okFlag: true, title: obs.title, driver: isles.session.driver };
                }
                """,
                ct);

            using (var sr = new StringReader(string.Empty))
            using (var sw = new StringWriter())
            using (var se = new StringWriter())
            {
                var runCode = await CliApplication.RunAsync(
                    ["--data-dir", _tempDir, "--json", "run", scriptPath, "--profile", "Mock-CDP-Profile", "--artifacts", artifactsDir, "--keep-open"],
                    sr,
                    sw,
                    se,
                    ct);
                Assert.True(runCode == 0, $"isles run failed: stderr={se} stdout={sw}");
                var receiptPath = Path.Combine(artifactsDir, "receipt.json");
                Assert.True(File.Exists(receiptPath));
                Assert.True(File.Exists(Path.Combine(artifactsDir, "runner.png")));

                using var receiptDoc = JsonDocument.Parse(await File.ReadAllTextAsync(receiptPath, ct));
                Assert.True(receiptDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("Example Dashboard", receiptDoc.RootElement.GetProperty("result").GetProperty("title").GetString());
            }
        }
        finally
        {
            await apiServer.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// 回归测试（P1 #2）：<c>isles run</c> 自行启动会话 A，脚本执行期间同一环境被停掉 A 并启动替换会话 B，
    /// 脚本退出后的清理流程必须按会话实例 ID 条件停止，绝不能误杀替换会话 B。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task IslesRun_WhenSessionReplacedMidRun_DoesNotCloseReplacementSession()
    {
        var ct = TestContext.Current.CancellationToken;
        using var mockCdp = new LoopbackMockCdpServer();
        mockCdp.Start();

        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new MemoryProtector();
        var profiles = new SqliteProfileRepository(db);
        var proxies = new SqliteProxyRepository(db, protector);
        var settingsStore = new JsonSettingsStore(paths);
        var keyStore = new ProfileKeyStore(paths, protector);
        var transfer = new WorkspaceTransferService(db, protector, profiles, proxies);
        var launcher = new MockCdpProfileLauncher(mockCdp.Port);
        var kernelLocator = new FixedKernelLocator();

        using var apiServer = new LocalAutomationApiServer(
            profiles,
            proxies,
            settingsStore,
            kernelLocator,
            launcher,
            keyStore,
            transfer,
            paths);

        var discovery = await apiServer.StartAsync(0, mode: "daemon", writeDiscoveryFile: true, ct);
        try
        {
            using var client = new AutomationApiClient(discovery);
            var created = await client.CreateProfileAsync(
                new AutomationApiModels.CreateProfileRequest { Name = "Replace-MidRun" },
                ct);

            var scriptPath = Path.Combine(_tempDir, "replace-session.mjs");
            var artifactsDir = Path.Combine(_tempDir, "replace-artifacts");
            await File.WriteAllTextAsync(
                scriptPath,
                """
                export default async function ({ isles }) {
                  const baseUrl = process.env.ISLES_API_URL;
                  const token = process.env.ISLES_API_TOKEN;
                  const profileId = process.env.ISLES_PROFILE_ID;
                  const headers = {
                    Authorization: `Bearer ${token}`,
                    'Content-Type': 'application/json',
                  };

                  const stopRes = await fetch(`${baseUrl}/api/v1/profiles/${profileId}/stop`, {
                    method: 'POST',
                    headers,
                    body: '{}',
                  });
                  if (!stopRes.ok) throw new Error(`stop failed: ${stopRes.status}`);

                  const launchRes = await fetch(`${baseUrl}/api/v1/profiles/${profileId}/launch`, {
                    method: 'POST',
                    headers,
                    body: JSON.stringify({ enableCdp: true, headless: true }),
                  });
                  if (!launchRes.ok) throw new Error(`relaunch failed: ${launchRes.status}`);
                  const replacement = await launchRes.json();
                  return {
                    profileId,
                    replacementPid: replacement.ProcessId,
                    replacementSessionId: replacement.SessionId,
                  };
                }
                """,
                ct);

            using var sr = new StringReader(string.Empty);
            using var sw = new StringWriter();
            using var se = new StringWriter();
            var runCode = await CliApplication.RunAsync(
                ["--data-dir", _tempDir, "--json", "run", scriptPath, "--profile", created.Id.ToString("D"), "--artifacts", artifactsDir],
                sr,
                sw,
                se,
                ct);
            Assert.True(runCode == 0, $"isles run failed: stderr={se} stdout={sw}");

            using var receiptDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(artifactsDir, "receipt.json"), ct));
            var replacementSessionId = receiptDoc.RootElement.GetProperty("result").GetProperty("replacementSessionId").GetGuid();
            var replacementPid = receiptDoc.RootElement.GetProperty("result").GetProperty("replacementPid").GetInt32();

            // 替换会话 B 必须依然存活且就是脚本启动的那条新会话（PID 1002）。
            var activeSessions = launcher.GetRunningSessions();
            Assert.True(activeSessions.TryGetValue(created.Id, out var stillRunning));
            Assert.Equal(replacementSessionId, stillRunning.SessionId);
            Assert.Equal(replacementPid, stillRunning.ProcessId);
            Assert.Equal(1002, stillRunning.ProcessId);
        }
        finally
        {
            await apiServer.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// 回归测试（P1 #6）：验证 <c>automation/isles-runtime.mjs</c> 并发首次调用
    /// <c>Promise.all([page.title(), page.url()])</c> 仅建立 1 条页面 WebSocket 连接不泄漏，
    /// 以及当 <c>document.readyState</c> 持续保持 <c>loading</c> 时 <c>page.goto({ timeout })</c> 明确超时失败并产出失败回执。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task JsRuntime_ConcurrentPageCallsShareSingleSocket_AndGotoTimeoutFailsWithErrorReceipt()
    {
        var ct = TestContext.Current.CancellationToken;
        using var mockCdp = new LoopbackMockCdpServer();
        mockCdp.Start();

        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new MemoryProtector();
        var profiles = new SqliteProfileRepository(db);
        var proxies = new SqliteProxyRepository(db, protector);
        var settingsStore = new JsonSettingsStore(paths);
        var keyStore = new ProfileKeyStore(paths, protector);
        var transfer = new WorkspaceTransferService(db, protector, profiles, proxies);
        var launcher = new MockCdpProfileLauncher(mockCdp.Port);
        var kernelLocator = new FixedKernelLocator();

        using var apiServer = new LocalAutomationApiServer(
            profiles,
            proxies,
            settingsStore,
            kernelLocator,
            launcher,
            keyStore,
            transfer,
            paths);

        var discovery = await apiServer.StartAsync(0, mode: "daemon", writeDiscoveryFile: true, ct);
        try
        {
            using var client = new AutomationApiClient(discovery);
            var created = await client.CreateProfileAsync(
                new AutomationApiModels.CreateProfileRequest { Name = "Runtime-Edge" },
                ct);
            _ = await client.LaunchProfileAsync(created.Id, cancellationToken: ct);

            // 1. 首次并发 Promise.all([page.title(), page.url()]) 必须共享同一条页面 WS 连接。
            var concurrentScript = Path.Combine(_tempDir, "concurrent-page.mjs");
            var concurrentArtifacts = Path.Combine(_tempDir, "concurrent-artifacts");
            await File.WriteAllTextAsync(
                concurrentScript,
                """
                export default async function ({ page }) {
                  const [title, url] = await Promise.all([page.title(), page.url()]);
                  return { title, url };
                }
                """,
                ct);

            using (var sr = new StringReader(string.Empty))
            using (var sw = new StringWriter())
            using (var se = new StringWriter())
            {
                var code = await CliApplication.RunAsync(
                    ["--data-dir", _tempDir, "--json", "run", concurrentScript, "--profile", created.Id.ToString("D"), "--artifacts", concurrentArtifacts, "--keep-open"],
                    sr,
                    sw,
                    se,
                    ct);
                Assert.True(code == 0, $"concurrent script failed: stderr={se} stdout={sw}");
                Assert.Equal(1, mockCdp.PageWebSocketAcceptCount);
            }

            // 2. readyState 始终为 loading 时，page.goto({ timeout: 80 }) 必须抛出超时错误并写入 ok=false 的 receipt.json。
            mockCdp.ForceLoadingReadyState = true;
            var timeoutScript = Path.Combine(_tempDir, "goto-timeout.mjs");
            var timeoutArtifacts = Path.Combine(_tempDir, "timeout-artifacts");
            await File.WriteAllTextAsync(
                timeoutScript,
                """
                export default async function ({ page }) {
                  await page.goto('https://example.org/slow', { timeout: 80 });
                  return { unexpectedSuccess: true };
                }
                """,
                ct);

            using (var sr = new StringReader(string.Empty))
            using (var sw = new StringWriter())
            using (var se = new StringWriter())
            {
                var code = await CliApplication.RunAsync(
                    ["--data-dir", _tempDir, "--json", "run", timeoutScript, "--profile", created.Id.ToString("D"), "--artifacts", timeoutArtifacts, "--keep-open"],
                    sr,
                    sw,
                    se,
                    ct);
                Assert.Equal(1, code);
                var receiptPath = Path.Combine(timeoutArtifacts, "receipt.json");
                Assert.True(File.Exists(receiptPath));
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(receiptPath, ct));
                Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Contains("timed out", doc.RootElement.GetProperty("error").GetString(), StringComparison.OrdinalIgnoreCase);
            }

            // 3. 回归测试（P1 #6）：当 CDP 响应本身延迟 180ms 才返回 complete 时，timeout=50ms 必须遵守共享总预算并超时失败，绝不采纳迟到的成功值。
            mockCdp.ForceLoadingReadyState = false;
            mockCdp.ResponseDelayMs = 180;
            var slowScript = Path.Combine(_tempDir, "goto-slow-complete.mjs");
            var slowArtifacts = Path.Combine(_tempDir, "slow-complete-artifacts");
            await File.WriteAllTextAsync(
                slowScript,
                """
                export default async function ({ page }) {
                  await page.goto('https://example.org/delayed-complete', { timeout: 50 });
                  return { unexpectedSuccess: true };
                }
                """,
                ct);

            using (var sr = new StringReader(string.Empty))
            using (var sw = new StringWriter())
            using (var se = new StringWriter())
            {
                var code = await CliApplication.RunAsync(
                    ["--data-dir", _tempDir, "--json", "run", slowScript, "--profile", created.Id.ToString("D"), "--artifacts", slowArtifacts, "--keep-open"],
                    sr,
                    sw,
                    se,
                    ct);
                Assert.Equal(1, code);
                var receiptPath = Path.Combine(slowArtifacts, "receipt.json");
                Assert.True(File.Exists(receiptPath));
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(receiptPath, ct));
                Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Contains("timed out", doc.RootElement.GetProperty("error").GetString(), StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            await apiServer.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// 回归测试（P2 #3 / #4）：在无存活自动化守护进程时，临时 <c>isles run</c> 传入 <c>--keep-open</c> 必须明确拒绝，
    /// 不传 <c>--keep-open</c> 时应自动起停临时本机 API 与会话、写出成功 <c>receipt.json</c> 且不残留发现文件。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task IslesRun_WithoutDaemon_RunsEphemerallyAndRejectsKeepOpen()
    {
        var ct = TestContext.Current.CancellationToken;
        using var mockCdp = new LoopbackMockCdpServer();
        mockCdp.Start();

        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);
        var profileRepo = new SqliteProfileRepository(db);
        var created = await profileRepo.CreateAsync(new ProfileDraft("Ephemeral-Run"), ct);

        var scriptPath = Path.Combine(_tempDir, "ephemeral-script.mjs");
        var artifactsDir = Path.Combine(_tempDir, "ephemeral-artifacts");
        await File.WriteAllTextAsync(
            scriptPath,
            """
            export default async function ({ page, isles, expect }) {
              await page.goto('https://example.org/ephemeral');
              const obs = await isles.observe();
              expect(obs.url).toBe('https://example.org/ephemeral');
              return { title: obs.title, url: obs.url };
            }
            """,
            ct);

        var launcher = new MockCdpProfileLauncher(mockCdp.Port);
        ServiceProvider BuildEphemeralServices(string? dir)
        {
            var p = new AppPaths(dir);
            var services = new ServiceCollection();
            var prot = new MemoryProtector();
            var localDb = new SqliteDatabase(p);
            var profiles = new SqliteProfileRepository(localDb);
            var proxies = new SqliteProxyRepository(localDb, prot);
            var ks = new ProfileKeyStore(p, prot);
            var leases = new FileProfileLeaseManager(p);

            services.AddSingleton(p);
            services.AddSingleton<IAppStoragePaths>(p);
            services.AddSingleton<ISecretProtector>(prot);
            services.AddSingleton<IProfileLeaseManager>(leases);
            services.AddSingleton(ks);
            services.AddSingleton<IProfileDataStore>(ks);
            services.AddSingleton<ISettingsStore>(new JsonSettingsStore(p));
            services.AddSingleton(localDb);
            services.AddSingleton<IWorkspaceInitializer>(localDb);
            services.AddSingleton<IProfileRepository>(profiles);
            services.AddSingleton<IProxyRepository>(proxies);
            services.AddSingleton<IKernelLocator>(new FixedKernelLocator());
            services.AddSingleton<IProfileLauncher>(launcher);
            services.AddSingleton(new ProfileOperationGate());
            services.AddSingleton<IWorkspaceTransferService>(new WorkspaceTransferService(localDb, prot, profiles, proxies));
            services.AddSingleton<IAutomationApiHost>(sp => new LocalAutomationApiServer(
                sp.GetRequiredService<IProfileRepository>(),
                sp.GetRequiredService<IProxyRepository>(),
                sp.GetRequiredService<ISettingsStore>(),
                sp.GetRequiredService<IKernelLocator>(),
                sp.GetRequiredService<IProfileLauncher>(),
                sp.GetRequiredService<IProfileDataStore>(),
                sp.GetRequiredService<IWorkspaceTransferService>(),
                sp.GetRequiredService<IAppStoragePaths>(),
                sp.GetRequiredService<ProfileOperationGate>(),
                leaseManager: sp.GetRequiredService<IProfileLeaseManager>()));
            return services.BuildServiceProvider();
        }

        // 1. 无守护进程时 --keep-open 必须立即拒绝。
        using (var sr = new StringReader(string.Empty))
        using (var sw = new StringWriter())
        using (var se = new StringWriter())
        {
            var keepOpenCode = await CliApplication.RunAsync(
                ["--data-dir", _tempDir, "run", scriptPath, "--profile", created.Id.ToString("D"), "--keep-open"],
                sr,
                sw,
                se,
                BuildEphemeralServices,
                ct);
            Assert.Equal(1, keepOpenCode);
            Assert.Contains("--keep-open", se.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        // 2. 正常临时运行应成功生成 receipt.json、自动关闭临时会话且不写 automation-api.json。
        using (var sr = new StringReader(string.Empty))
        using (var sw = new StringWriter())
        using (var se = new StringWriter())
        {
            var runCode = await CliApplication.RunAsync(
                ["--data-dir", _tempDir, "--json", "run", scriptPath, "--profile", created.Id.ToString("D"), "--artifacts", artifactsDir],
                sr,
                sw,
                se,
                BuildEphemeralServices,
                ct);
            Assert.True(runCode == 0, $"ephemeral run failed: stderr={se} stdout={sw}");
            Assert.False(File.Exists(paths.AutomationDiscoveryPath));
            Assert.Empty(launcher.GetRunningSessions());

            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(artifactsDir, "receipt.json"), ct));
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("https://example.org/ephemeral", doc.RootElement.GetProperty("result").GetProperty("url").GetString());
        }
    }

    /// <summary>
    /// 回归测试：等待元素的请求按调用方要求的时长等待，不会被普通请求上限提前截断；等待期间同一环境的其他操作照常执行。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task WaitForSelector_OutlivesRequestLimit_AndDoesNotBlockOtherActions()
    {
        var ct = TestContext.Current.CancellationToken;
        using var mockCdp = new LoopbackMockCdpServer();
        mockCdp.Start();

        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new MemoryProtector();
        var profiles = new SqliteProfileRepository(db);
        var proxies = new SqliteProxyRepository(db, protector);
        using var apiServer = new LocalAutomationApiServer(
            profiles,
            proxies,
            new JsonSettingsStore(paths),
            new FixedKernelLocator(),
            new MockCdpProfileLauncher(mockCdp.Port),
            new ProfileKeyStore(paths, protector),
            new WorkspaceTransferService(db, protector, profiles, proxies),
            paths,
            requestTimeout: TimeSpan.FromSeconds(2));

        var discovery = await apiServer.StartAsync(0, mode: "daemon", writeDiscoveryFile: false, ct);
        using var client = new AutomationApiClient(discovery);
        var created = await client.CreateProfileAsync(new AutomationApiModels.CreateProfileRequest { Name = "Long-Wait" }, ct);
        await client.LaunchProfileAsync(created.Id, cancellationToken: ct);

        var waiting = client.WaitForSelectorAsync(created.Id, "#never", timeoutMs: 3000, cancellationToken: ct);
        while (mockCdp.PageWebSocketAcceptCount == 0)
        {
            await Task.Delay(20, ct);
        }

        var navigated = await client.NavigateAsync(created.Id, "https://example.org/next", cancellationToken: ct);
        Assert.Equal("PAGE-1", navigated.TargetId);
        Assert.False(waiting.IsCompleted);

        var result = await waiting;
        Assert.False(result.Found);
    }

    /// <summary>
    /// 清理测试临时目录。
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
    /// 最小可用本机回环 HTTP + RFC 6455 WebSocket 模拟 CDP 服务端（支持 <c>/json/version</c>、<c>/json/list</c>、
    /// <c>Storage.setCookies/getCookies</c>、<c>Page.navigate/captureScreenshot</c> 与 <c>Runtime.evaluate</c>）。
    /// </summary>
    private sealed class LoopbackMockCdpServer : IDisposable
    {
        // 最小合法 1x1 透明 PNG 图片的 Base64 载荷。
        private const string OneByOnePngBase64 =
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";

        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly Lock _stateLock = new();
        private readonly List<JsonElement> _cookies = [];
        private string _currentUrl = "about:blank";
        private int _pageWsAcceptCount;
        private Task? _loop;

        /// <summary>获取监听端口。</summary>
        public int Port { get; private set; }

        /// <summary>获取累计接受的页面目标 WebSocket 连接数。</summary>
        public int PageWebSocketAcceptCount => Volatile.Read(ref _pageWsAcceptCount);

        /// <summary>获取或设置是否强制返回 <c>document.readyState = "loading"</c> 以模拟导航超时。</summary>
        public bool ForceLoadingReadyState { get; set; }

        /// <summary>获取或设置每次 CDP 响应前的可选人为延迟毫秒数（用于验证共享超时预算）。</summary>
        public int ResponseDelayMs { get; set; }

        /// <summary>启动本地回环模拟 CDP 服务器。</summary>
        public void Start()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            _listener.Prefixes.Add($"http://127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}/");
            _listener.Start();
            _loop = Task.Run(() => AcceptLoopAsync(_cts.Token), CancellationToken.None);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _cts.Cancel();
            try
            {
                _listener.Stop();
                _listener.Close();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                _loop?.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
            }

            _cts.Dispose();
        }

        /// <summary>
        /// 接收 HTTP 与 WebSocket 升级请求并分派。
        /// </summary>
        /// <param name="ct">取消令牌。</param>
        /// <returns>监听任务。</returns>
        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    break;
                }

                _ = Task.Run(() => HandleContextAsync(ctx, ct), CancellationToken.None);
            }
        }

        /// <summary>
        /// 处理单次模拟 CDP HTTP 发现或 WebSocket JSON-RPC 会话。
        /// </summary>
        /// <param name="ctx">HTTP 上下文。</param>
        /// <param name="ct">取消令牌。</param>
        /// <returns>处理任务。</returns>
        private async Task HandleContextAsync(HttpListenerContext ctx, CancellationToken ct)
        {
            try
            {
                var path = ctx.Request.Url?.AbsolutePath ?? "/";
                if (ctx.Request.IsWebSocketRequest)
                {
                    if (path.StartsWith("/devtools/page/", StringComparison.Ordinal))
                    {
                        Interlocked.Increment(ref _pageWsAcceptCount);
                    }

                    var wsCtx = await ctx.AcceptWebSocketAsync(subProtocol: null).ConfigureAwait(false);
                    await HandleWebSocketAsync(wsCtx.WebSocket, ct).ConfigureAwait(false);
                    return;
                }

                string json;
                if (path == "/json/version")
                {
                    json = $$"""{"Browser":"Chrome/159.0.8154.59","Protocol-Version":"1.3","webSocketDebuggerUrl":"ws://127.0.0.1:{{Port}}/devtools/browser/mock"}""";
                }
                else if (path == "/json/list")
                {
                    string url;
                    lock (_stateLock)
                    {
                        url = _currentUrl;
                    }

                    json = $$"""[{"id":"PAGE-1","type":"page","title":"Example Dashboard","url":{{JsonSerializer.Serialize(url)}},"webSocketDebuggerUrl":"ws://127.0.0.1:{{Port}}/devtools/page/PAGE-1"}]""";
                }
                else
                {
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                    return;
                }

                var bytes = Encoding.UTF8.GetBytes(json);
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/json; charset=utf-8";
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);
                ctx.Response.Close();
            }
            catch (Exception ex) when (ex is IOException or HttpListenerException or WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }

        /// <summary>
        /// 处理模拟 CDP WebSocket 命令循环。
        /// </summary>
        /// <param name="ws">已升级 WebSocket 实例。</param>
        /// <param name="ct">取消令牌。</param>
        /// <returns>处理任务。</returns>
        private async Task HandleWebSocketAsync(WebSocket ws, CancellationToken ct)
        {
            using (ws)
            {
                var buf = new byte[65536];
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var received = await ws.ReceiveAsync(buf, ct).ConfigureAwait(false);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", ct).ConfigureAwait(false);
                        break;
                    }

                    var text = Encoding.UTF8.GetString(buf, 0, received.Count);
                    using var doc = JsonDocument.Parse(text);
                    var id = doc.RootElement.GetProperty("id").GetInt32();
                    var method = doc.RootElement.GetProperty("method").GetString() ?? string.Empty;
                    doc.RootElement.TryGetProperty("params", out var p);

                    var responseJson = DispatchMockCdp(id, method, p);
                    var delayMs = ResponseDelayMs;
                    if (delayMs > 0)
                    {
                        await Task.Delay(delayMs, ct).ConfigureAwait(false);
                    }

                    var outBytes = Encoding.UTF8.GetBytes(responseJson);
                    await ws.SendAsync(outBytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// 为常见 CDP 命令生成标准 JSON-RPC 响应。
        /// </summary>
        /// <param name="id">请求 ID。</param>
        /// <param name="method">CDP 方法名。</param>
        /// <param name="p">参数对象。</param>
        /// <returns>JSON 响应文本。</returns>
        private string DispatchMockCdp(int id, string method, JsonElement p)
        {
            switch (method)
            {
                case "Page.enable":
                case "Runtime.enable":
                    return $$$"""{"id":{{{id}}},"result":{}}""";

                case "Page.navigate":
                    var targetUrl = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("url", out var u)
                        ? u.GetString() ?? "about:blank"
                        : "about:blank";
                    lock (_stateLock)
                    {
                        _currentUrl = targetUrl;
                    }

                    return $$$"""{"id":{{{id}}},"result":{"frameId":"FRAME-1"}}""";

                case "Page.captureScreenshot":
                    return $$$"""{"id":{{{id}}},"result":{"data":"{{{OneByOnePngBase64}}}"}}""";

                case "Storage.setCookies":
                    if (p.ValueKind == JsonValueKind.Object &&
                        p.TryGetProperty("cookies", out var arr) &&
                        arr.ValueKind == JsonValueKind.Array)
                    {
                        lock (_stateLock)
                        {
                            foreach (var item in arr.EnumerateArray())
                            {
                                _cookies.Add(item.Clone());
                            }
                        }
                    }

                    return $$$"""{"id":{{{id}}},"result":{}}""";

                case "Storage.getCookies":
                    string cookiesArray;
                    lock (_stateLock)
                    {
                        cookiesArray = "[" + string.Join(",", _cookies.Select(c => c.GetRawText())) + "]";
                    }

                    return $$$"""{"id":{{{id}}},"result":{"cookies":{{{cookiesArray}}}}}""";

                case "Runtime.evaluate":
                    var expr = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("expression", out var e)
                        ? e.GetString() ?? string.Empty
                        : string.Empty;
                    if (expr.Contains("webdriver", StringComparison.Ordinal))
                    {
                        return "{\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"result\":{\"result\":{\"type\":\"boolean\",\"value\":false}}}";
                    }

                    if (expr.Contains("readyState", StringComparison.Ordinal) && !expr.Contains("viewportWidth", StringComparison.Ordinal))
                    {
                        var state = ForceLoadingReadyState ? "loading" : "complete";
                        return "{\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"result\":{\"result\":{\"type\":\"string\",\"value\":\"" + state + "\"}}}";
                    }

                    if (expr.Contains("document.title", StringComparison.Ordinal) && !expr.Contains("viewportWidth", StringComparison.Ordinal))
                    {
                        return "{\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"result\":{\"result\":{\"type\":\"string\",\"value\":\"Example Dashboard\"}}}";
                    }

                    if (expr.Contains("location.href", StringComparison.Ordinal) && !expr.Contains("viewportWidth", StringComparison.Ordinal))
                    {
                        string href;
                        lock (_stateLock)
                        {
                            href = _currentUrl;
                        }

                        return "{\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"result\":{\"result\":{\"type\":\"string\",\"value\":" + JsonSerializer.Serialize(href) + "}}}";
                    }

                    string url;
                    lock (_stateLock)
                    {
                        url = _currentUrl;
                    }

                    var obsVal = $$$"""{"url":{{{JsonSerializer.Serialize(url)}}},"title":"Example Dashboard","readyState":"complete","viewportWidth":1280,"viewportHeight":720,"textSnippet":"Welcome to Example Dashboard","elements":[{"index":0,"tag":"button","role":"button","type":"button","text":"Continue","id":"btn-go","name":null,"href":null,"placeholder":null,"visible":true}]}""";
                    return "{\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"result\":{\"result\":{\"type\":\"object\",\"value\":" + obsVal + "}}}";

                default:
                    return $$$"""{"id":{{{id}}},"result":{}}""";
            }
        }
    }

    /// <summary>
    /// 内存密钥保护器测试桩。
    /// </summary>
    private sealed class MemoryProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => Encoding.UTF8.GetBytes("m:" + plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] ciphertext) => Encoding.UTF8.GetString(ciphertext)[2..];
    }

    /// <summary>
    /// 固定返回测试内核元数据的定位器桩。
    /// </summary>
    private sealed class FixedKernelLocator : IKernelLocator
    {
        /// <inheritdoc />
        public KernelInfo? Locate(string? configuredPath = null) =>
            new(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings);
    }

    /// <summary>
    /// 指向模拟回环 CDP 端口的启动器测试桩（支持原子复用标记、唯一会话 ID 与条件停止）。
    /// </summary>
    private sealed class MockCdpProfileLauncher(int mockCdpPort) : IProfileLauncher
    {
        private readonly Dictionary<Guid, ProfileSessionInfo> _sessions = [];
        private int _nextPid = 1000;

        /// <inheritdoc />
        public event EventHandler? SessionsChanged
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<Guid, ProfileSessionInfo> GetRunningSessions() =>
            new Dictionary<Guid, ProfileSessionInfo>(_sessions);

        /// <inheritdoc />
        public bool IsRunning(Guid profileId) => _sessions.ContainsKey(profileId);

        /// <inheritdoc />
        public bool IsLaunching(Guid profileId) => false;

        /// <inheritdoc />
        public Task<ProfileLaunchResult> LaunchAsync(
            BrowserProfile profile,
            KernelInfo kernel,
            AppSettings settings,
            string? initialUrl = null,
            CancellationToken cancellationToken = default) =>
            LaunchAsync(profile, kernel, settings, new ProfileLaunchOptions(initialUrl, EnableRemoteDebugging: true), cancellationToken);

        /// <inheritdoc />
        public Task<ProfileLaunchResult> LaunchAsync(
            BrowserProfile profile,
            KernelInfo kernel,
            AppSettings settings,
            ProfileLaunchOptions? options,
            CancellationToken cancellationToken = default)
        {
            if (_sessions.TryGetValue(profile.Id, out var existing))
            {
                return Task.FromResult(new ProfileLaunchResult(true, existing with { ReusedExisting = true }));
            }

            var pid = Interlocked.Increment(ref _nextPid);
            var info = new ProfileSessionInfo(
                profile.Id,
                pid,
                kernel.Version,
                null,
                "198.51.100.88",
                "America/New_York",
                "en-US",
                DateTimeOffset.UtcNow,
                mockCdpPort,
                $"http://127.0.0.1:{mockCdpPort}",
                $"ws://127.0.0.1:{mockCdpPort}/devtools/browser/mock",
                SessionId: Guid.NewGuid(),
                ReusedExisting: false);
            _sessions[profile.Id] = info;
            return Task.FromResult(new ProfileLaunchResult(true, info));
        }

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            StopAsync(profileId, expectedSessionId: null, cancellationToken);

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, Guid? expectedSessionId, CancellationToken cancellationToken = default)
        {
            if (!_sessions.TryGetValue(profileId, out var existing))
            {
                return Task.FromResult(false);
            }

            if (expectedSessionId.HasValue && existing.SessionId != expectedSessionId.Value)
            {
                return Task.FromResult(false);
            }

            return Task.FromResult(_sessions.Remove(profileId));
        }

        /// <inheritdoc />
        public Task<bool> StopAllAsync(CancellationToken cancellationToken = default)
        {
            _sessions.Clear();
            return Task.FromResult(true);
        }

        /// <inheritdoc />
        public void Dispose() => _sessions.Clear();
    }
}
