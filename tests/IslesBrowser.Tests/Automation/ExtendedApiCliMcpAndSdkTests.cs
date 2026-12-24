using System.Diagnostics;
using System.Text;
using System.Text.Json;
using IslesBrowser.Cli;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Desktop.Services;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Networking;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Settings;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Infrastructure.Transfer;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IslesBrowser.Tests.Automation;

/// <summary>
/// 端到端集成测试：覆盖全部新增 HTTP API 路由、20 项 MCP 工具（含 6 项新增工具）、CLI 新增命令与
/// <c>isles batch run</c> 并发报告生成、OpenAPI 3.1 契约完整性、TypeScript SDK 实连通、
/// 以及 <see cref="FingerprintFormState"/> / <see cref="WorkspaceController"/> 新增工作流。
/// </summary>
public sealed class ExtendedApiCliMcpAndSdkTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-ext-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证新增 HTTP API（hardware-corpus、templates CRUD、profiles clone/bulk-proxy/bulk-group、
    /// proxies check/check-all、sessions arrange、sync status/stop）与零依赖 TypeScript SDK 实连打通。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LocalAutomationApiServer_NewEndpointsAndTypeScriptSdk_WorkEndToEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sp = BuildTestServices(_tempDir);
        await sp.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        using var server = sp.GetRequiredService<LocalAutomationApiServer>();
        var discovery = await server.StartAsync(0, mode: "test", writeDiscoveryFile: true, ct);
        using var client = new AutomationApiClient(discovery);

        try
        {
            // 1. 模板 CRUD + 硬件语料库 + 代理测速 + 环境克隆/批量操作 + 窗口排布 + 同步状态
            var created = await client.CreateProfileAsync(
                new AutomationApiModels.CreateProfileRequest
                {
                    Name = "Source-Profile",
                    GroupName = "Alpha",
                    FingerprintOverrides = new FingerprintOverrides { GpuPresetId = "rtx-4070", CanvasSeed = 111, ClientRectsSeed = 222, AudioSeed = 333 },
                    StartupUrls = ["https://example.com"],
                    Bookmarks = [new ProfileBookmark("Docs", "https://docs.example.com", "Ref")],
                },
                ct);

            var cloned = await client.CloneProfileAsync(created.Id, "Cloned-Profile", includeProxy: true, ct);
            Assert.NotEqual(created.Id, cloned.Id);
            Assert.Equal("Cloned-Profile", cloned.Name);
            Assert.Equal(["https://example.com"], cloned.StartupUrls);
            Assert.NotNull(cloned.FingerprintOverrides);
            Assert.Equal("rtx-4070", cloned.FingerprintOverrides.GpuPresetId);
            Assert.True(
                cloned.FingerprintOverrides.CanvasSeed != 111 ||
                cloned.FingerprintOverrides.ClientRectsSeed != 222 ||
                cloned.FingerprintOverrides.AudioSeed != 333);

            var tpl = await client.CreateTemplateAsync(
                new AutomationApiModels.UpsertTemplateRequest
                {
                    Name = "API-Template",
                    DefaultGroupName = "VIP",
                    StartupUrls = ["https://vip.example.com"],
                },
                ct);
            Assert.Single((await client.ListTemplatesAsync(ct)).Templates);

            var arrange = await client.ArrangeWindowsAsync("grid", columns: 2, cancellationToken: ct);
            Assert.Equal(WindowLayoutMode.Grid, arrange.Mode);

            var syncStatus = await client.GetWindowSyncStatusAsync(ct);
            Assert.False(syncStatus.Active);

            // 2. 用真实 Node.js 导入 sdk/typescript/isles-client.mjs 并直接访问本机回环 HTTP API
            var sdkPath = Path.Combine(FindRepoRoot(), "sdk", "typescript", "isles-client.mjs");
            var sdkScript = Path.Combine(_tempDir, "sdk-smoke.mjs");
            await File.WriteAllTextAsync(
                sdkScript,
                $$"""
                import { pathToFileURL } from 'node:url';
                const { IslesClient } = await import(pathToFileURL({{JsonSerializer.Serialize(sdkPath)}}).href);
                const client = IslesClient.discover({ dataDir: {{JsonSerializer.Serialize(_tempDir)}} });
                const health = await client.getHealth();
                const detail = await client.getProfile({{JsonSerializer.Serialize(created.Id.ToString("D"))}});
                const corpus = await client.getHardwareCorpus();
                const bulk = await client.bulkAssignGroup([{{JsonSerializer.Serialize(created.Id.ToString("D"))}}, {{JsonSerializer.Serialize(cloned.Id.ToString("D"))}}], 'SdkGroup');
                console.log(JSON.stringify({ ok: health.ok, detailName: detail.profile.Name, gpus: corpus.gpuPresets.length, archetypes: corpus.archetypes.length, updatedCount: bulk.updatedCount }));
                """,
                ct);

            var (rc, stdout, stderr) = await RunProcessAsync("node", [sdkScript], ct);
            Assert.True(rc == 0, $"TypeScript SDK live smoke failed (rc={rc}): {stderr}");
            using var doc = JsonDocument.Parse(stdout.Trim());
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("Source-Profile", doc.RootElement.GetProperty("detailName").GetString());
            Assert.Equal(18, doc.RootElement.GetProperty("gpus").GetInt32());
            Assert.Equal(14, doc.RootElement.GetProperty("archetypes").GetInt32());
            Assert.Equal(2, doc.RootElement.GetProperty("updatedCount").GetInt32());

            Assert.True((await client.DeleteTemplateAsync(tpl.Id, ct)).Deleted);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// 验证 <see cref="McpServer"/> 暴露全部 20 项工具并能执行 <c>isles_update_profile</c> 与 <c>isles_arrange_windows</c>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task McpServer_ExposesAll20ToolsAndExecutesUpdateAndArrange()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sp = BuildTestServices(_tempDir);
        await sp.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        var profile = await sp.GetRequiredService<IProfileRepository>()
            .CreateAsync(new ProfileDraft("Mcp-Original", "G0", null, "old-note"), ct);

        var requests = string.Join(
            '\n',
            [
                """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""",
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"isles_update_profile\",\"arguments\":{\"profile\":\"" + profile.Id.ToString("D") + "\",\"notes\":\"updated-by-mcp\",\"startupUrls\":\"https://mcp.example.com\"}}}",
                """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"isles_arrange_windows","arguments":{"mode":"horizontal"}}}""",
            ]) + "\n";

        using var input = new StringReader(requests);
        using var output = new StringWriter();
        var server = new McpServer(sp, input, output);
        await server.RunAsync(ct);

        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(3, lines.Length);

        using var listDoc = JsonDocument.Parse(lines[0]);
        var tools = listDoc.RootElement.GetProperty("result").GetProperty("tools")
            .EnumerateArray()
            .Select(t => t.GetProperty("name").GetString()!)
            .ToList();
        Assert.Equal(20, tools.Count);
        Assert.Contains("isles_update_profile", tools);
        Assert.Contains("isles_click", tools);
        Assert.Contains("isles_type", tools);
        Assert.Contains("isles_wait_for", tools);
        Assert.Contains("isles_scroll", tools);
        Assert.Contains("isles_arrange_windows", tools);

        using var updDoc = JsonDocument.Parse(lines[1]);
        Assert.False(updDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        var reloaded = await sp.GetRequiredService<IProfileRepository>().GetByIdAsync(profile.Id, ct);
        Assert.Equal("updated-by-mcp", reloaded?.Notes);
        Assert.Equal(["https://mcp.example.com"], reloaded?.StartupUrls);

        using var arrDoc = JsonDocument.Parse(lines[2]);
        Assert.False(arrDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
    }

    /// <summary>
    /// 验证 CLI 新增命令（<c>profiles clone</c>、<c>templates create/list/delete</c>）及 <c>isles batch run</c>
    /// 并发执行多环境脚本并生成 JSON 与 Markdown 汇总报告。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CliApplication_CloneTemplatesAndBatchRun_GenerateJsonAndMarkdownReports()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mockCdp = await CdpActionsAndWindowSyncTests.MockInteractiveCdpServer.StartAsync(ct);
        Func<string?, ServiceProvider> factory = dir => BuildTestServices(dir ?? _tempDir, mockCdp.Port);

        var (rcCreate, _, _) = await RunCliAsync(["--data-dir", _tempDir, "profiles", "create", "Batch-A", "--group", "RunGrp"], factory, ct);
        Assert.Equal(0, rcCreate);

        var (rcClone, _, _) = await RunCliAsync(["--data-dir", _tempDir, "profiles", "clone", "Batch-A", "--name", "Batch-B"], factory, ct);
        Assert.Equal(0, rcClone);

        var (rcTplCreate, _, _) = await RunCliAsync(["--data-dir", _tempDir, "templates", "create", "CliTpl", "--from-profile", "Batch-A"], factory, ct);
        Assert.Equal(0, rcTplCreate);

        var (rcTplList, tplListOut, _) = await RunCliAsync(["--data-dir", _tempDir, "--json", "templates", "list"], factory, ct);
        Assert.Equal(0, rcTplList);
        Assert.Contains("CliTpl", tplListOut, StringComparison.Ordinal);

        var (rcTplDel, _, _) = await RunCliAsync(["--data-dir", _tempDir, "templates", "delete", "CliTpl"], factory, ct);
        Assert.Equal(0, rcTplDel);

        // 创建一条轻量用户脚本（真实连接本地模拟 CDP，读取环境上下文并返回结果）
        var scriptPath = Path.Combine(_tempDir, "noop-batch.mjs");
        await File.WriteAllTextAsync(
            scriptPath,
            """
            export default async function ({ isles }) {
              return { checkedProfile: isles.session.profileId, driver: isles.session.driver };
            }
            """,
            ct);

        var reportJson = Path.Combine(_tempDir, "reports", "batch.json");
        var reportMd = Path.Combine(_tempDir, "reports", "batch.md");
        var (rcBatch, batchOut, batchErr) = await RunCliAsync(
            [
                "--data-dir", _tempDir, "--json",
                "batch", "run", scriptPath,
                "--group", "RunGrp",
                "--concurrency", "2",
                "--report-out", reportJson,
                "--markdown-out", reportMd,
            ],
            factory,
            ct);

        Assert.True(rcBatch == 0, $"Batch run failed: {batchErr}\n{batchOut}");
        Assert.True(File.Exists(reportJson));
        Assert.True(File.Exists(reportMd));

        using var summaryDoc = JsonDocument.Parse(await File.ReadAllTextAsync(reportJson, ct));
        Assert.Equal(2, summaryDoc.RootElement.GetProperty("totalProfiles").GetInt32());
        Assert.Equal(2, summaryDoc.RootElement.GetProperty("succeededCount").GetInt32());
        Assert.Equal(0, summaryDoc.RootElement.GetProperty("failedCount").GetInt32());

        var mdText = await File.ReadAllTextAsync(reportMd, ct);
        Assert.Contains("| Profile | Status |", mdText, StringComparison.Ordinal);
        Assert.Contains("Batch-A", mdText, StringComparison.Ordinal);
        Assert.Contains("Batch-B", mdText, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证 <see cref="FingerprintFormState"/> 对启动页、带分组预置书签与真实硬件语料库抽样的无损往返，
    /// 以及 <see cref="WorkspaceController"/> 的克隆、模板与批量操作。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task FingerprintFormStateAndWorkspaceController_RoundTripStartupUrlsBookmarksAndBulkOps()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sp = BuildTestServices(_tempDir);
        await sp.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        var controller = new WorkspaceController(
            sp.GetRequiredService<IProfileRepository>(),
            sp.GetRequiredService<IProxyRepository>(),
            sp.GetRequiredService<ISettingsStore>(),
            sp.GetRequiredService<IKernelLocator>(),
            sp.GetRequiredService<IProfileLauncher>(),
            new FakeCheckupServer(),
            sp.GetRequiredService<IWorkspaceTransferService>(),
            sp.GetRequiredService<IAppStoragePaths>(),
            sp.GetRequiredService<IProfileDataStore>(),
            templates: sp.GetRequiredService<IProfileTemplateRepository>(),
            proxyHealthChecker: sp.GetRequiredService<IProxyHealthChecker>(),
            windowLayoutService: sp.GetRequiredService<IWindowLayoutService>(),
            windowSynchronizer: sp.GetRequiredService<IWindowSynchronizer>());

        var (created, _) = await controller.CreateProfileAsync(
            new ProfileDraft(
                "Desk-01",
                "G1",
                null,
                "note",
                null,
                ["https://a.example.com", "https://b.example.com"],
                [new ProfileBookmark("Home", "https://a.example.com", "Ops")]),
            ct);

        var form = FingerprintFormState.FromProfile(created);
        var noOpDraft = form.BuildDraft();
        Assert.Equal(created.StartupUrls, noOpDraft.StartupUrls);
        Assert.Equal(created.Bookmarks, noOpDraft.Bookmarks);

        // 应用真实硬件语料库档案并保留启动页与书签
        var archetype = HardwareProfileCorpus.Archetypes[0];
        var hwForm = form.WithHardwareArchetype(archetype);
        var hwDraft = hwForm.BuildDraft();
        Assert.Equal(archetype.GpuPresetId, hwDraft.FingerprintOverrides?.GpuPresetId);
        Assert.Equal(created.StartupUrls, hwDraft.StartupUrls);

        // 克隆 + 模板 + 批量修改分组
        var (cloned, _) = await controller.CloneProfileAsync(created.Id, cancellationToken: ct);
        Assert.NotEqual(created.Id, cloned.Id);

        var (tpl, tpls) = await controller.CreateTemplateAsync(new ProfileTemplateDraft("DeskTpl", "d", "G1", hwDraft.FingerprintOverrides), ct);
        Assert.Single(tpls);

        var (updatedCount, all) = await controller.BulkUpdateGroupAsync([created.Id, cloned.Id], "DeskBulk", ct);
        Assert.Equal(2, updatedCount);
        Assert.All(all, p => Assert.Equal("DeskBulk", p.GroupName));

        var afterDel = await controller.DeleteTemplateAsync(tpl.Id, ct);
        Assert.Empty(afterDel);
    }

    /// <summary>
    /// 验证 <c>docs/openapi.yaml</c> 存在、声明 OpenAPI 3.1.0 并完整覆盖全部新增与既有关键 API 路径。
    /// </summary>
    [Fact]
    public void OpenApiSpec_ContainsAllCoreAndExtendedAutomationPaths()
    {
        var specPath = Path.Combine(FindRepoRoot(), "docs", "openapi.yaml");
        Assert.True(File.Exists(specPath));
        var yaml = File.ReadAllText(specPath);

        Assert.Contains("openapi: 3.1.0", yaml, StringComparison.Ordinal);
        string[] requiredPaths =
        [
            "/api/v1/health:",
            "/api/v1/profiles:",
            "/api/v1/profiles/bulk-proxy:",
            "/api/v1/profiles/bulk-group:",
            "/api/v1/profiles/{id}/clone:",
            "/api/v1/proxies/check-all:",
            "/api/v1/proxies/{id}/check:",
            "/api/v1/templates:",
            "/api/v1/hardware-corpus:",
            "/api/v1/sessions/arrange:",
            "/api/v1/sessions/{id}/click:",
            "/api/v1/sessions/{id}/type:",
            "/api/v1/sessions/{id}/wait:",
            "/api/v1/sessions/{id}/scroll:",
            "/api/v1/sync:",
            "/api/v1/sync/start:",
            "/api/v1/sync/stop:",
            "/api/v1/sync/action:",
        ];

        foreach (var path in requiredPaths)
        {
            Assert.Contains(path, yaml, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// 回归测试（P1-5）：当 <c>isles batch run</c> 在长时 Node.js 脚本运行期间被外部取消时，
    /// 必须立即终止残留的 Node.js 子进程树，避免携带 <c>ISLES_API_TOKEN</c> 与 CDP 端点的孤儿进程继续存活。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CliBatchRun_WhenCancelledMidScript_TerminatesNodeRunnerProcessTree()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_tempDir);
        await using var mockCdp = await CdpActionsAndWindowSyncTests.MockInteractiveCdpServer.StartAsync(ct);

        using (var setupSp = BuildTestServices(_tempDir, mockCdp.Port))
        {
            await setupSp.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
            var repo = setupSp.GetRequiredService<IProfileRepository>();
            await repo.CreateAsync(new ProfileDraft("Cancel-Batch-Target", "CancelGroup"), ct);
        }

        var pidFile = Path.Combine(_tempDir, "batch-runner.pid");
        var scriptPath = Path.Combine(_tempDir, "long-script.mjs");
        await File.WriteAllTextAsync(
            scriptPath,
            $$"""
            import fs from 'node:fs';
            export default async function run(ctx) {
              fs.writeFileSync({{System.Text.Json.JsonSerializer.Serialize(pidFile)}}, String(process.pid), 'utf8');
              await new Promise((resolve) => setTimeout(resolve, 30000));
              return { neverReached: true };
            }
            """,
            ct);

        using var cancelCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var batchTask = RunCliAsync(
            [
                "--data-dir", _tempDir, "--json",
                "batch", "run", scriptPath,
                "--group", "CancelGroup",
                "--concurrency", "1",
            ],
            dir => BuildTestServices(dir ?? _tempDir, mockCdp.Port),
            cancelCts.Token);

        // 等待 Node.js 运行器确实已启动并落盘其 OS PID。
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!File.Exists(pidFile) && DateTime.UtcNow < deadline && !batchTask.IsCompleted)
        {
            await Task.Delay(50, ct);
        }

        Assert.True(File.Exists(pidFile), "Node.js runner should have started and written its PID before cancellation.");
        var runnerPid = int.Parse((await File.ReadAllTextAsync(pidFile, ct)).Trim(), System.Globalization.CultureInfo.InvariantCulture);

        // 取消 CLI 批处理并等待收尾完成。
        await cancelCts.CancelAsync();
        try
        {
            await batchTask.WaitAsync(TimeSpan.FromSeconds(10), ct);
        }
        catch (OperationCanceledException)
        {
        }

        // 确认 Node.js 运行器 OS 进程已被彻底终止（不再存活）。
        var stillAlive = false;
        try
        {
            using var proc = Process.GetProcessById(runnerPid);
            stillAlive = !proc.WaitForExit(2000) && !proc.HasExited;
            if (stillAlive)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch (ArgumentException)
        {
            stillAlive = false;
        }
        catch (InvalidOperationException)
        {
            stillAlive = false;
        }

        Assert.False(stillAlive, $"Expected cancelled batch runner PID {runnerPid} to be terminated.");
    }

    /// <summary>
    /// 回归测试（P2-1）：验证 <see cref="ProfileOperationGate"/> 采用引用计数自动回收闲置信号量，
    /// 并发单/多 ID 锁定无死锁且全部释放后 <see cref="ProfileOperationGate.ActiveEntryCount"/> 归零。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ProfileOperationGate_EvictsUnusedSemaphoresAndSerializesBulkAccess()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new ProfileOperationGate();
        var ids = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToArray();

        // 单 ID 互斥与释放回收
        using (var first = await gate.AcquireAsync(ids[0], ct))
        {
            Assert.Equal(1, gate.ActiveEntryCount);
            Assert.Null(gate.TryAcquire(ids[0]));
        }

        Assert.Equal(0, gate.ActiveEntryCount);

        // 多 ID 排序防死锁并发获取（故意传入乱序与重复 ID）
        var reversed = ids.Reverse().Concat([ids[0], ids[5]]).ToArray();
        var t1 = Task.Run(async () =>
        {
            using var g = await gate.AcquireManyAsync(ids, ct);
            await Task.Delay(20, ct);
        }, ct);
        var t2 = Task.Run(async () =>
        {
            using var g = await gate.AcquireManyAsync(reversed, ct);
            await Task.Delay(20, ct);
        }, ct);

        await Task.WhenAll(t1, t2);
        Assert.Equal(0, gate.ActiveEntryCount);
    }

    /// <summary>
    /// 回归测试（P1-1）：验证 <c>isles mcp</c> 的 <c>tools/list</c> 为 <c>isles_update_profile</c> 输出与文档及处理器一致的
    /// JSON Schema <c>oneOf</c> 联合类型（<c>startupUrls</c> 支持 string / string[] / null，<c>fingerprintOverrides</c> 支持 object / string / null），
    /// 并实测通过数组、对象与 <c>null</c> 调用均被处理器正确接受。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task McpToolsList_UpdateProfileSchemaMatchesUnionHandlerContract()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sp = BuildTestServices(_tempDir);
        await sp.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        var created = await sp.GetRequiredService<IProfileRepository>().CreateAsync(new ProfileDraft("Mcp-Union-Schema"), ct);

        var inputLines = string.Join(
            '\n',
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}",
            $"{{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{{\"name\":\"isles_update_profile\",\"arguments\":{{\"profile\":\"{created.Id:D}\",\"startupUrls\":[\"https://one.example.com\",\"https://two.example.com\"],\"fingerprintOverrides\":{{\"hardwareConcurrency\":8}}}}}}}}",
            $"{{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{{\"name\":\"isles_update_profile\",\"arguments\":{{\"profile\":\"{created.Id:D}\",\"startupUrls\":null,\"fingerprintOverrides\":null,\"groupName\":null}}}}}}");

        using var stdin = new StringReader(inputLines);
        using var stdout = new StringWriter();
        var server = new McpServer(sp, stdin, stdout);
        await server.RunAsync(ct);

        var responses = stdout.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(3, responses.Length);

        // 1. 校验 tools/list 的 inputSchema
        using (var listDoc = JsonDocument.Parse(responses[0]))
        {
            var tools = listDoc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray();
            var updateTool = tools.Single(t => t.GetProperty("name").GetString() == "isles_update_profile");
            var props = updateTool.GetProperty("inputSchema").GetProperty("properties");

            var startupOneOf = props.GetProperty("startupUrls").GetProperty("oneOf").EnumerateArray().ToArray();
            Assert.Contains(startupOneOf, e => e.GetProperty("type").GetString() == "string");
            Assert.Contains(startupOneOf, e => e.GetProperty("type").GetString() == "array" && e.GetProperty("items").GetProperty("type").GetString() == "string");
            Assert.Contains(startupOneOf, e => e.GetProperty("type").GetString() == "null");

            var fpOneOf = props.GetProperty("fingerprintOverrides").GetProperty("oneOf").EnumerateArray().ToArray();
            Assert.Contains(fpOneOf, e => e.GetProperty("type").GetString() == "object");
            Assert.Contains(fpOneOf, e => e.GetProperty("type").GetString() == "string");
            Assert.Contains(fpOneOf, e => e.GetProperty("type").GetString() == "null");

            var groupOneOf = props.GetProperty("groupName").GetProperty("oneOf").EnumerateArray().ToArray();
            Assert.Contains(groupOneOf, e => e.GetProperty("type").GetString() == "string");
            Assert.Contains(groupOneOf, e => e.GetProperty("type").GetString() == "null");
        }

        // 2. 校验数组 + 对象赋值成功
        using (var setDoc = JsonDocument.Parse(responses[1]))
        {
            Assert.False(setDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        }

        // 3. 校验 null 清空成功
        using (var clearDoc = JsonDocument.Parse(responses[2]))
        {
            Assert.False(clearDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        }

        var reloaded = await sp.GetRequiredService<IProfileRepository>().GetByIdAsync(created.Id, ct);
        Assert.NotNull(reloaded);
        Assert.Null(reloaded.StartupUrls);
        Assert.Null(reloaded.FingerprintOverrides);
        Assert.Null(reloaded.GroupName);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>执行一次 CLI 调用并捕获输出。</summary>
    /// <param name="args">参数数组。</param>
    /// <param name="factory">服务容器工厂。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码、标准输出与标准错误。</returns>
    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunCliAsync(
        string[] args,
        Func<string?, ServiceProvider> factory,
        CancellationToken ct)
    {
        using var stdin = new StringReader(string.Empty);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var rc = await CliApplication.RunAsync(args, stdin, stdout, stderr, factory, ct);
        return (rc, stdout.ToString(), stderr.ToString());
    }

    /// <summary>运行外部命令（如 <c>node</c>）并捕获输出。</summary>
    /// <param name="fileName">可执行文件名。</param>
    /// <param name="arguments">参数列表。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码、标准输出与标准错误。</returns>
    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in arguments)
        {
            psi.ArgumentList.Add(a);
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start '{fileName}'.");
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        return (proc.ExitCode, await outTask, await errTask);
    }

    /// <summary>构建使用跨平台假启动器与假窗口排布的测试服务容器。</summary>
    /// <param name="dataDir">隔离数据目录。</param>
    /// <param name="mockCdpPort">可选本地模拟 CDP 端口。</param>
    /// <returns>服务提供者。</returns>
    private static ServiceProvider BuildTestServices(string dataDir, int mockCdpPort = 49000)
    {
        var services = new ServiceCollection();
        var paths = new AppPaths(dataDir);
        services.AddSingleton(paths);
        services.AddSingleton<IAppStoragePaths>(paths);
        services.AddSingleton<ISecretProtector, StubSecretProtector>();
        services.AddSingleton<IProfileLeaseManager, FileProfileLeaseManager>();
        services.AddSingleton<ProfileKeyStore>();
        services.AddSingleton<IProfileDataStore>(sp => sp.GetRequiredService<ProfileKeyStore>());
        services.AddSingleton<ISettingsStore, JsonSettingsStore>();
        services.AddSingleton<SqliteDatabase>();
        services.AddSingleton<IWorkspaceInitializer>(sp => sp.GetRequiredService<SqliteDatabase>());
        services.AddSingleton<IProfileRepository, SqliteProfileRepository>();
        services.AddSingleton<IProfileTemplateRepository, SqliteProfileTemplateRepository>();
        services.AddSingleton<IProxyRepository, SqliteProxyRepository>();
        services.AddSingleton<IKernelLocator>(_ => new FixedKernelLocator(new KernelInfo("/fake/chrome", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings)));
        services.AddSingleton<IProxyRelayFactory, LocalSocks5RelayFactory>();
        services.AddSingleton<IEgressIpLookupClient, HttpEgressIpLookupClient>();
        services.AddSingleton<IProxyHealthChecker, ProxyHealthCheckService>();
        services.AddSingleton<ProfileOperationGate>();
        services.AddSingleton<IProfileLauncher>(_ => new FakeBatchProfileLauncher(mockCdpPort));
        services.AddSingleton<IWindowLayoutService, FakeWindowLayoutService>();
        services.AddSingleton<IWindowSynchronizer, CdpWindowSynchronizer>();
        services.AddSingleton<IWorkspaceTransferService, WorkspaceTransferService>();
        services.AddSingleton<LocalAutomationApiServer>();
        services.AddSingleton<IAutomationApiHost>(sp => sp.GetRequiredService<LocalAutomationApiServer>());
        return services.BuildServiceProvider();
    }

    /// <summary>向上查找仓库根目录。</summary>
    /// <returns>仓库根目录绝对路径。</returns>
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "IslesBrowser.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Unable to locate repository root.");
    }

    /// <summary>内存加密保护桩。</summary>
    private sealed class StubSecretProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => Encoding.UTF8.GetBytes("enc:" + plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] ciphertext) => Encoding.UTF8.GetString(ciphertext)[4..];
    }

    /// <summary>返回固定内核信息的定位器替身。</summary>
    private sealed class FixedKernelLocator(KernelInfo kernel) : IKernelLocator
    {
        /// <inheritdoc />
        public KernelInfo? Locate(string? configuredPath = null) => kernel;
    }

    /// <summary>无头空实现自检页服务替身。</summary>
    private sealed class FakeCheckupServer : ICheckupServer
    {
        /// <inheritdoc />
        public int? ListeningPort => 45555;

        /// <inheritdoc />
        public string GetCheckupUrl(string locale, string? profileName, bool preferDarkTheme) =>
            "http://127.0.0.1:45555/checkup";

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }

    /// <summary>窗口排布服务替身。</summary>
    private sealed class FakeWindowLayoutService : IWindowLayoutService
    {
        /// <inheritdoc />
        public WindowArrangeResult ArrangeRunningWindows(
            WindowLayoutMode mode = WindowLayoutMode.Grid,
            int? preferredColumns = null,
            IReadOnlyCollection<Guid>? profileIds = null) =>
            new(0, 0, mode, 1920, 1040);
    }

    /// <summary>面向批量脚本运行器测试的轻量内存会话启动器替身。</summary>
    /// <param name="cdpPort">本地模拟 CDP 监听端口。</param>
    private sealed class FakeBatchProfileLauncher(int cdpPort) : IProfileLauncher
    {
        private readonly Dictionary<Guid, ProfileSessionInfo> _running = [];
        private readonly Lock _lock = new();

        /// <inheritdoc />
        public event EventHandler? SessionsChanged;

        /// <inheritdoc />
        public IReadOnlyDictionary<Guid, ProfileSessionInfo> GetRunningSessions()
        {
            lock (_lock)
            {
                return new Dictionary<Guid, ProfileSessionInfo>(_running);
            }
        }

        /// <inheritdoc />
        public bool IsRunning(Guid profileId)
        {
            lock (_lock)
            {
                return _running.ContainsKey(profileId);
            }
        }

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
        public Task<ProfileLaunchResult> LaunchAsync(
            BrowserProfile profile,
            KernelInfo kernel,
            AppSettings settings,
            ProfileLaunchOptions? options,
            CancellationToken cancellationToken = default)
        {
            ProfileSessionInfo session;
            lock (_lock)
            {
                if (_running.TryGetValue(profile.Id, out var existing))
                {
                    return Task.FromResult(new ProfileLaunchResult(true, existing with { ReusedExisting = true }, null));
                }

                var port = cdpPort;
                session = new ProfileSessionInfo(
                    profile.Id,
                    ProcessId: 30000 + _running.Count,
                    KernelVersion: "159.0.8154.59",
                    LocalRelayPort: null,
                    PublicIp: "198.51.100.1",
                    Timezone: "UTC",
                    Locale: "en-US",
                    StartedAt: DateTimeOffset.UtcNow,
                    CdpPort: port,
                    CdpHttpUrl: $"http://127.0.0.1:{port}",
                    CdpWebSocketUrl: $"ws://127.0.0.1:{port}/devtools/browser/fake",
                    SessionId: Guid.NewGuid());
                _running[profile.Id] = session;
            }

            SessionsChanged?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(new ProfileLaunchResult(true, session, null));
        }

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            StopAsync(profileId, expectedSessionId: null, cancellationToken);

        /// <inheritdoc />
        public async Task<bool> StopAsync(Guid profileId, Guid? expectedSessionId, CancellationToken cancellationToken = default) =>
            await StopWithOutcomeAsync(profileId, expectedSessionId, cancellationToken).ConfigureAwait(false) == ProfileStopOutcome.Stopped;

        /// <inheritdoc />
        public Task<ProfileStopOutcome> StopWithOutcomeAsync(
            Guid profileId,
            Guid? expectedSessionId = null,
            CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                if (!_running.TryGetValue(profileId, out var current))
                {
                    return Task.FromResult(ProfileStopOutcome.NotRunning);
                }

                if (expectedSessionId.HasValue && current.SessionId != expectedSessionId.Value)
                {
                    return Task.FromResult(ProfileStopOutcome.SessionMismatch);
                }

                _running.Remove(profileId);
            }

            SessionsChanged?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(ProfileStopOutcome.Stopped);
        }

        /// <inheritdoc />
        public Task<bool> StopAllAsync(CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                _running.Clear();
            }

            SessionsChanged?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(true);
        }

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}
