using System.Text.Json;
using IslesBrowser.Cli;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IslesBrowser.Tests.Automation;

/// <summary>
/// 真实 Isles Chromium 159 内核端到端集成测试（完整启用 Chromium 沙箱，绝不传入 <c>--no-sandbox</c>）：
/// 当本机检测到有效 <c>kernel/current/chrome.exe</c> 时，全程走真实 Win32 匿名管道、独立 32 字节 <c>os_crypt</c> 密钥与受控回环 CDP，验证：
/// 1. <c>--remote-debugging-address=127.0.0.1 --remote-debugging-port=0</c> 与 <c>DevToolsActivePort</c> + <c>/json/version</c> 无竞态发现；
/// 2. 浏览器级 CDP 命令（<c>Browser.getVersion</c>）与 <c>/json/list</c> 目标枚举；
/// 3. Cookie 经 CDP（<c>Storage.setCookies</c> / <c>Storage.getCookies</c>）导入、导出及跨浏览器重启后的持久登录态保留（验证独立 32B <c>os_crypt</c> 密钥）；
/// 4. 通过 <c>isles run</c> 调用零依赖 Node.js 运行器连入真实 Chromium 159 CDP 并产出 <c>receipt.json</c> 与产物文件。
/// 无本地编译内核的环境（如纯 CI 构建机）会自动跳过。
/// </summary>
public sealed class RealKernelCdpEndToEndTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-e2e-{Guid.NewGuid():N}");

    /// <summary>
    /// 在完整沙箱化的真实 Isles Chromium 159 内核上执行 CDP 发现、Cookie 跨重启持久化与 <c>isles run</c> 端到端验证。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task RealChromium159_CdpDiscoveryCookiePersistenceAcrossRestartAndJsRunner_AllPass()
    {
        var ct = TestContext.Current.CancellationToken;
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Win32 anonymous-pipe kernel launch requires Windows x64.");
        }

        using var services = CliServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        var kernel = services.GetRequiredService<IKernelLocator>().Locate(null);
        if (kernel is null)
        {
            Assert.Skip("No local compiled Isles Chromium kernel found under kernel/current/; skipping real-kernel E2E test.");
        }

        // 关闭公网出口查询，保持端到端测试 100% 离线确定性。
        await services.GetRequiredService<ISettingsStore>().UpdateAsync(
            s => s with { IpLookupUrl = string.Empty, EnableRemoteDebugging = true },
            ct);

        var apiHost = services.GetRequiredService<IAutomationApiHost>();
        var launcher = services.GetRequiredService<IProfileLauncher>();
        var discovery = await apiHost.StartAsync(0, mode: "e2e-test", writeDiscoveryFile: true, ct);

        try
        {
            using var client = new AutomationApiClient(discovery);
            var created = await client.CreateProfileAsync(
                new AutomationApiModels.CreateProfileRequest { Name = "Real-CDP-E2E" },
                ct);

            // 1. 首次启动带 CDP 的真实 Isles Chromium 159 进程（完整沙箱 + Win32 匿名管道 + 无头模式）。
            var session1 = await client.LaunchProfileAsync(
                created.Id,
                new AutomationApiModels.LaunchProfileRequest
                {
                    EnableCdp = true,
                    Headless = true,
                },
                ct);

            Assert.NotNull(session1.CdpPort);
            Assert.NotNull(session1.CdpHttpUrl);
            Assert.NotNull(session1.CdpWebSocketUrl);
            Assert.StartsWith("http://127.0.0.1:", session1.CdpHttpUrl, StringComparison.Ordinal);
            Assert.StartsWith("ws://127.0.0.1:", session1.CdpWebSocketUrl, StringComparison.Ordinal);

            // 2. 验证浏览器级 CDP 与目标枚举（Browser.getVersion + /json/list）。
            var versionEl = await CdpClient.SendCommandAsync(session1.CdpWebSocketUrl, "Browser.getVersion", null, ct);
            Assert.Contains("159.0.8154.59", versionEl.GetProperty("product").GetString(), StringComparison.Ordinal);

            var targets = await client.ListTargetsAsync(created.Id, ct);
            Assert.NotEmpty(targets.Targets);

            // 3. 验证通过 CDP 导入 JSON 与 Netscape Cookie 并立即导回核对。
            const string importPayload = """
                [
                  {
                    "name": "isles_persist",
                    "value": "survived_restart_42",
                    "domain": "example.com",
                    "path": "/",
                    "expires": 2051222400,
                    "httpOnly": true,
                    "secure": true,
                    "sameSite": "Lax"
                  }
                ]
                """;
            var importResp = await client.ImportCookiesAsync(created.Id, importPayload, ct);
            Assert.Equal(1, importResp.ImportedCount);
            Assert.Equal(0, importResp.SkippedCount);

            var exportedBeforeRestart = await client.ExportCookiesAsync(created.Id, ct);
            Assert.Contains(
                exportedBeforeRestart.Cookies,
                c => c.Name == "isles_persist" && c.Value == "survived_restart_42" && c.Domain == "example.com");

            // 4. 关闭环境并重新启动同一环境：验证依托独立 32B os_crypt 密钥的持久登录态跨重启无损保留。
            var stopped = await client.StopProfileAsync(created.Id, ct);
            Assert.True(stopped.Stopped);

            var session2 = await client.LaunchProfileAsync(
                created.Id,
                new AutomationApiModels.LaunchProfileRequest
                {
                    EnableCdp = true,
                    Headless = true,
                },
                ct);
            Assert.NotNull(session2.CdpPort);

            var exportedAfterRestart = await client.ExportCookiesAsync(created.Id, ct);
            Assert.Contains(
                exportedAfterRestart.Cookies,
                c => c.Name == "isles_persist" && c.Value == "survived_restart_42");

            // 5. 验证通过 `isles run` 调用零依赖 Node.js 运行器复用运行中真实内核执行脚本并产出 receipt.json 与产物。
            var scriptPath = Path.Combine(_tempDir, "e2e-script.mjs");
            var artifactsDir = Path.Combine(_tempDir, "artifacts");
            await File.WriteAllTextAsync(
                scriptPath,
                """
                import fs from 'node:fs/promises';
                export default async function ({ isles, expect }) {
                  const version = await isles.cdp('Browser.getVersion');
                  expect(version.product).toContain('159.0.8154.59');
                  const cookies = await isles.cookies.export();
                  const hit = cookies.find((c) => c.name === 'isles_persist');
                  expect(hit?.value).toBe('survived_restart_42');
                  const reportPath = isles.artifactPath('browser-report.json');
                  await fs.writeFile(reportPath, JSON.stringify({ product: version.product, cookieCount: cookies.length }), 'utf8');
                  return { driver: isles.session.driver, product: version.product, cookieFound: true };
                }
                """,
                ct);

            using var stdin = new StringReader(string.Empty);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var runCode = await CliApplication.RunAsync(
                ["--data-dir", _tempDir, "--json", "run", scriptPath, "--profile", created.Id.ToString("D"), "--artifacts", artifactsDir, "--keep-open"],
                stdin,
                stdout,
                stderr,
                ct);

            Assert.True(runCode == 0, $"isles run failed (exit {runCode}). stderr={stderr} stdout={stdout}");
            var receiptPath = Path.Combine(artifactsDir, "receipt.json");
            Assert.True(File.Exists(receiptPath));
            Assert.True(File.Exists(Path.Combine(artifactsDir, "browser-report.json")));

            using var receiptDoc = JsonDocument.Parse(await File.ReadAllTextAsync(receiptPath, ct));
            Assert.True(receiptDoc.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(receiptDoc.RootElement.GetProperty("result").GetProperty("cookieFound").GetBoolean());
        }
        finally
        {
            await apiHost.StopAsync(CancellationToken.None);
            using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await launcher.StopAllAsync(stopCts.Token);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    /// <summary>
    /// 在无预先启动守护进程的独立临时目录下，直接调用 <c>isles run</c> 临时拉起真实 Isles Chromium 159 内核、
    /// 执行浏览器级 CDP 脚本并验证自动收尾且不残留 <c>automation-api.json</c> 发现文件。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task RealChromium159_EphemeralIslesRunWithoutDaemon_SucceedsAndCleansUp()
    {
        var ct = TestContext.Current.CancellationToken;
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Win32 anonymous-pipe kernel launch requires Windows x64.");
        }

        var ephemeralDir = Path.Combine(_tempDir, "ephemeral-real");
        Guid profileId;
        string discoveryPath;

        using (var setupServices = CliServices.Build(ephemeralDir))
        {
            await setupServices.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
            var kernel = setupServices.GetRequiredService<IKernelLocator>().Locate(null);
            if (kernel is null)
            {
                Assert.Skip("No local compiled Isles Chromium kernel found under kernel/current/; skipping real-kernel E2E test.");
            }

            await setupServices.GetRequiredService<ISettingsStore>().UpdateAsync(
                s => s with { IpLookupUrl = string.Empty, EnableRemoteDebugging = true },
                ct);
            var created = await setupServices.GetRequiredService<IProfileRepository>()
                .CreateAsync(new ProfileDraft("Real-Ephemeral-Run"), ct);
            profileId = created.Id;
            discoveryPath = setupServices.GetRequiredService<AppPaths>().AutomationDiscoveryPath;
        }

        Assert.False(File.Exists(discoveryPath));

        var scriptPath = Path.Combine(ephemeralDir, "ephemeral-real.mjs");
        var artifactsDir = Path.Combine(ephemeralDir, "artifacts");
        await File.WriteAllTextAsync(
            scriptPath,
            """
            export default async function ({ isles, expect }) {
              const version = await isles.cdp('Browser.getVersion');
              expect(version.product).toContain('159.0.8154.59');
              return { product: version.product, driver: isles.session.driver };
            }
            """,
            ct);

        using var stdin = new StringReader(string.Empty);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var runCode = await CliApplication.RunAsync(
            ["--data-dir", ephemeralDir, "--json", "run", scriptPath, "--profile", profileId.ToString("D"), "--artifacts", artifactsDir, "--headless"],
            stdin,
            stdout,
            stderr,
            ct);

        Assert.True(runCode == 0, $"Ephemeral real-kernel isles run failed (exit {runCode}). stderr={stderr} stdout={stdout}");
        Assert.False(File.Exists(discoveryPath));

        var receiptPath = Path.Combine(artifactsDir, "receipt.json");
        Assert.True(File.Exists(receiptPath));
        using var receiptDoc = JsonDocument.Parse(await File.ReadAllTextAsync(receiptPath, ct));
        Assert.True(receiptDoc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Contains("159.0.8154.59", receiptDoc.RootElement.GetProperty("result").GetProperty("product").GetString(), StringComparison.Ordinal);

        // 临时会话结束后环境跨进程租约应已归还，可直接获取。
        using var lease = new IslesBrowser.Infrastructure.Security.FileProfileLeaseManager(new AppPaths(ephemeralDir)).TryAcquire(profileId);
        Assert.NotNull(lease);
    }

    /// <summary>
    /// 清理测试临时目录。
    /// </summary>
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
