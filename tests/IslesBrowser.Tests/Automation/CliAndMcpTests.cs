using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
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
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Kernel;
using IslesBrowser.Infrastructure.Networking;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Settings;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Infrastructure.Transfer;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IslesBrowser.Tests.Automation;

/// <summary>
/// 验证 <see cref="CliApplication"/> 命令行路由、标识符匹配以及 <see cref="McpServer"/> 标准输入输出 JSON-RPC 2.0 协议行为。
/// </summary>
public sealed class CliAndMcpTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-cli-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证 CLI 可在独立数据目录下完成环境创建、列表、删除、代理导入与诊断 JSON 输出，并在无守护进程且未加 <c>--wait</c> 时给出明确提示。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CliApplication_ProfilesProxiesAndDiagnose_ExecuteCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_tempDir);

        // 1. 创建环境
        var (code1, out1, err1) = await RunCliAsync(["--data-dir", _tempDir, "--json", "profiles", "create", "CLI-Profile", "--group", "Auto"], ct);
        Assert.Equal(0, code1);
        Assert.True(string.IsNullOrWhiteSpace(err1), err1);
        using var createdDoc = JsonDocument.Parse(out1);
        var profileId = createdDoc.RootElement.GetProperty("Id").GetGuid();
        Assert.Equal("CLI-Profile", createdDoc.RootElement.GetProperty("Name").GetString());

        // 2. 列出环境
        var (code2, out2, _) = await RunCliAsync(["--data-dir", _tempDir, "--json", "profiles", "list"], ct);
        Assert.Equal(0, code2);
        Assert.Contains(profileId.ToString("D"), out2, StringComparison.Ordinal);

        // 3. 批量导入代理
        var proxyFile = Path.Combine(_tempDir, "proxies.txt");
        await File.WriteAllTextAsync(proxyFile, "socks5://198.51.100.10:1080\nhttp://198.51.100.11:8080\n", ct);
        var (code3, out3, _) = await RunCliAsync(["--data-dir", _tempDir, "--json", "proxies", "import", "--in", proxyFile], ct);
        Assert.Equal(0, code3);
        Assert.Contains("\"importedCount\":2", out3, StringComparison.Ordinal);

        // 4. 无守护进程且不加 --wait 时 launch 给出明确指引而非静默丢中继
        var (code4, _, err4) = await RunCliAsync(["--data-dir", _tempDir, "launch", "CLI-Profile"], ct);
        Assert.Equal(1, code4);
        Assert.Contains("isles serve", err4, StringComparison.OrdinalIgnoreCase);

        // 5. 按名称删除环境
        var (code5, out5, _) = await RunCliAsync(["--data-dir", _tempDir, "--json", "profiles", "delete", "CLI-Profile"], ct);
        Assert.Equal(0, code5);
        Assert.Contains("\"deleted\":true", out5, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证 <see cref="McpServer"/> 完整响应 <c>initialize</c>、<c>ping</c>、<c>tools/list</c>、<c>tools/call</c> 以及非法 JSON/未知方法错误码。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task McpServer_JsonRpcHandshakeToolsListAndProfileCrud_Succeeds()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_tempDir);

        var inputLines = string.Join(
            '\n',
            [
                "\uFEFF" + """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"test","version":"1.0"}}}""",
                """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
                """{"jsonrpc":"2.0","id":2,"method":"ping"}""",
                """{"jsonrpc":"2.0","id":3,"method":"tools/list"}""",
                """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"isles_create_profile","arguments":{"name":"MCP-Profile-1","groupName":"MCP"}}}""",
                """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"isles_list_profiles","arguments":{}}}""",
                """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"isles_delete_profile","arguments":{"profile":"MCP-Profile-1"}}}""",
                """{"jsonrpc":"2.0","id":7,"method":"unknown/method"}""",
                """{broken-json""",
            ]);

        using var stdin = new StringReader(inputLines);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await CliApplication.RunAsync(["--data-dir", _tempDir, "mcp"], stdin, stdout, stderr, ct);
        Assert.Equal(0, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stderr.ToString()), stderr.ToString());

        var responses = stdout.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // 9 条输入中有 1 条 notification 不应产生响应，共 8 条 JSON-RPC 响应；ping 与解析错误会立即应答，因此按 id 取响应。
        Assert.Equal(8, responses.Length);
        var responsesById = new Dictionary<int, string>();
        foreach (var response in responses)
        {
            using var responseDoc = JsonDocument.Parse(response);
            var responseId = responseDoc.RootElement.GetProperty("id");
            responsesById.Add(responseId.ValueKind == JsonValueKind.Null ? 0 : responseId.GetInt32(), response);
        }

        using (var initDoc = JsonDocument.Parse(responsesById[1]))
        {
            Assert.Equal("2024-11-05", initDoc.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
            Assert.Equal("isles-browser", initDoc.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
        }

        using (var toolsDoc = JsonDocument.Parse(responsesById[3]))
        {
            var tools = toolsDoc.RootElement.GetProperty("result").GetProperty("tools");
            Assert.Equal(16, tools.GetArrayLength());
            var toolNames = tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("isles_diagnose", toolNames);
            Assert.Contains("isles_launch_profile", toolNames);
            Assert.Contains("isles_observe", toolNames);
            Assert.DoesNotContain("isles_evaluate", toolNames);
            Assert.DoesNotContain("isles_export_cookies", toolNames);
            Assert.DoesNotContain("isles_import_cookies", toolNames);
            Assert.DoesNotContain("isles_delete_profile", toolNames);
        }

        // 显式传入 --allow-admin-tools 时额外暴露删除环境与受 Capability Token 保护的 Tier 3 管理员工具。
        using (var adminIn = new StringReader("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""))
        using (var adminOut = new StringWriter())
        using (var adminErr = new StringWriter())
        {
            var adminExit = await CliApplication.RunAsync(["--data-dir", _tempDir, "mcp", "--allow-admin-tools"], adminIn, adminOut, adminErr, ct);
            Assert.Equal(0, adminExit);
            using var adminToolsDoc = JsonDocument.Parse(adminOut.ToString().Trim());
            var adminTools = adminToolsDoc.RootElement.GetProperty("result").GetProperty("tools");
            Assert.Equal(20, adminTools.GetArrayLength());
            var adminNames = adminTools.EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("isles_evaluate", adminNames);
            Assert.Contains("isles_export_cookies", adminNames);
            Assert.Contains("isles_import_cookies", adminNames);
            Assert.Contains("isles_delete_profile", adminNames);
        }

        using (var listCallDoc = JsonDocument.Parse(responsesById[5]))
        {
            var result = listCallDoc.RootElement.GetProperty("result");
            Assert.False(result.GetProperty("isError").GetBoolean());
            var text = result.GetProperty("content")[0].GetProperty("text").GetString();
            Assert.Contains("MCP-Profile-1", text, StringComparison.Ordinal);
        }

        // 默认安全模式下即使直接调用隐藏的删除工具也必须被拒绝。
        using (var deleteDoc = JsonDocument.Parse(responsesById[6]))
        {
            Assert.True(deleteDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        }

        using (var methodNotFound = JsonDocument.Parse(responsesById[7]))
        {
            Assert.Equal(-32601, methodNotFound.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        using (var parseErr = JsonDocument.Parse(responsesById[0]))
        {
            Assert.Equal(-32700, parseErr.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }
    }

    /// <summary>
    /// 验证环境标识符匹配支持精确 GUID、名称与唯一短前缀，并正确拦截同名或前缀冲突。
    /// </summary>
    [Fact]
    public void MatchProfileIdentifier_ResolvesExactNamePrefixAndRejectsAmbiguity()
    {
        var p1 = new BrowserProfile(Guid.Parse("11111111-aaaa-4bbb-8ccc-000000000001"), "Alpha", null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var p2 = new BrowserProfile(Guid.Parse("11111111-bbbb-4bbb-8ccc-000000000002"), "Dup", null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var p3 = new BrowserProfile(Guid.Parse("22222222-cccc-4bbb-8ccc-000000000003"), "Dup", null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        IReadOnlyList<BrowserProfile> list = [p1, p2, p3];

        Assert.Equal(p1.Id, CliApplication.MatchProfileIdentifier(list, p1.Id.ToString("D")).Id);
        Assert.Equal(p1.Id, CliApplication.MatchProfileIdentifier(list, "alpha").Id);
        Assert.Equal(p3.Id, CliApplication.MatchProfileIdentifier(list, "22222222").Id);

        Assert.Throws<InvalidOperationException>(() => CliApplication.MatchProfileIdentifier(list, "Dup"));
        Assert.Throws<InvalidOperationException>(() => CliApplication.MatchProfileIdentifier(list, "11111111"));
        Assert.Throws<InvalidOperationException>(() => CliApplication.MatchProfileIdentifier(list, "missing"));
    }

    /// <summary>
    /// 回归测试（P0）：在无自动化 API 守护进程、由另一独立容器通过 <see cref="ProfileSessionManager"/> 保持环境运行时，
    /// 独立 CLI <c>profiles delete</c> 与 MCP <c>isles_delete_profile</c> 均必须被跨进程环境租约拦截，不得删库或删目录；
    /// 直至持有方停止会话后才允许成功删除。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CrossProcessLease_RunningProfileWithoutDaemon_BlocksCliAndMcpDeleteUntilStopped()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new MemoryProtector();
        var profileRepo = new SqliteProfileRepository(db);
        var proxyRepo = new SqliteProxyRepository(db, protector);
        var keyStore = new ProfileKeyStore(paths, protector);
        var created = await profileRepo.CreateAsync(new ProfileDraft("CrossProc-Active"), ct);

        var ownerProcess = new HoldKernelProcess(7701);
        var ownerLauncher = new HoldKernelProcessLauncher(ownerProcess);
        using var ownerManager = new ProfileSessionManager(
            proxyRepo,
            keyStore,
            ownerLauncher,
            new NoopRelayFactory(),
            new NoopEgressClient(),
            earlyExitCheckDelay: TimeSpan.Zero,
            gracefulStopTimeout: TimeSpan.FromMilliseconds(50),
            leaseManager: new FileProfileLeaseManager(paths));

        var kernel = new KernelInfo(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings);
        var launchRes = await ownerManager.LaunchAsync(created, kernel, new AppSettings(), cancellationToken: ct);
        Assert.True(launchRes.Succeeded);
        Assert.True(ownerManager.IsRunning(created.Id));
        var profileRoot = keyStore.GetProfileRootDirectory(created.Id);
        Assert.True(Directory.Exists(profileRoot));

        // 确认无 API 发现文件（模拟无守护进程场景）。
        Assert.False(File.Exists(paths.AutomationDiscoveryPath));

        // 1. 另一独立 CLI 容器执行 profiles delete 必须失败且保留数据库记录与磁盘目录。
        var (delCode, _, delErr) = await RunCliAsync(["--data-dir", _tempDir, "profiles", "delete", created.Id.ToString("D")], ct);
        Assert.Equal(1, delCode);
        Assert.Contains("locked", delErr, StringComparison.OrdinalIgnoreCase);
        Assert.True(ownerManager.IsRunning(created.Id));
        Assert.NotNull(await profileRepo.GetByIdAsync(created.Id, ct));
        Assert.True(Directory.Exists(profileRoot));

        // 2. 独立 MCP Server 执行 isles_delete_profile 同样必须返回 isError=true 并保留记录与目录。
        var mcpReq = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"isles_delete_profile\",\"arguments\":{\"profile\":\"" + created.Id.ToString("D") + "\"}}}";
        using (var sr = new StringReader(mcpReq))
        using (var sw = new StringWriter())
        using (var se = new StringWriter())
        {
            var mcpExit = await CliApplication.RunAsync(["--data-dir", _tempDir, "mcp", "--allow-admin-tools"], sr, sw, se, ct);
            Assert.Equal(0, mcpExit);
            using var doc = JsonDocument.Parse(sw.ToString().Trim());
            var deleteResult = doc.RootElement.GetProperty("result");
            Assert.True(deleteResult.GetProperty("isError").GetBoolean());
            Assert.Contains("locked", deleteResult.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.OrdinalIgnoreCase);
        }

        Assert.NotNull(await profileRepo.GetByIdAsync(created.Id, ct));
        Assert.True(Directory.Exists(profileRoot));

        // 3. 持有方正常停止会话并归还租约后，CLI 删除应成功并清理磁盘目录。
        Assert.True(await ownerManager.StopAsync(created.Id, ct));
        Assert.False(ownerManager.IsRunning(created.Id));

        var (delCodeAfter, delOutAfter, _) = await RunCliAsync(["--data-dir", _tempDir, "--json", "profiles", "delete", created.Id.ToString("D")], ct);
        Assert.Equal(0, delCodeAfter);
        Assert.Contains("\"deleted\":true", delOutAfter, StringComparison.Ordinal);
        Assert.Null(await profileRepo.GetByIdAsync(created.Id, ct));
        Assert.False(Directory.Exists(profileRoot));
    }

    /// <summary>
    /// 回归测试：全局启用 CDP 时，CLI 显式传入 <c>--no-cdp</c> 必须向启动器传入 <c>EnableRemoteDebugging = false</c> 覆盖全局配置，
    /// 且同时传入 <c>--no-cdp</c> 与 <c>--cdp-port</c> 必须明确拒绝。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CliApplication_LaunchWithNoCdpOverridesGlobalSetting_AndRejectsConflictingCdpPort()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var settingsStore = new JsonSettingsStore(paths);
        await settingsStore.UpdateAsync(s => s with { EnableRemoteDebugging = true }, ct);

        var profileRepo = new SqliteProfileRepository(db);
        var created = await profileRepo.CreateAsync(new ProfileDraft("NoCdp-Test"), ct);
        var processLauncher = new HoldKernelProcessLauncher(new HoldKernelProcess(7702) { ExitImmediately = false });

        ServiceProvider BuildInjectedServices(string? dir)
        {
            var p = new AppPaths(dir);
            var services = new ServiceCollection();
            var prot = new MemoryProtector();
            var localDb = new SqliteDatabase(p);
            var profiles = new SqliteProfileRepository(localDb);
            var proxies = new SqliteProxyRepository(localDb, prot);
            var ks = new ProfileKeyStore(p, prot);
            var leases = new FileProfileLeaseManager(p);
            var sessionMgr = new ProfileSessionManager(
                proxies,
                ks,
                processLauncher,
                new NoopRelayFactory(),
                new NoopEgressClient(),
                earlyExitCheckDelay: TimeSpan.Zero,
                gracefulStopTimeout: TimeSpan.FromMilliseconds(50),
                leaseManager: leases);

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
            services.AddSingleton<IProfileLauncher>(sessionMgr);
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

        // 1. 冲突参数 --no-cdp --cdp-port 9222 必须拒绝。
        using (var sr = new StringReader(string.Empty))
        using (var sw = new StringWriter())
        using (var se = new StringWriter())
        {
            var conflictCode = await CliApplication.RunAsync(
                ["--data-dir", _tempDir, "launch", created.Id.ToString("D"), "--wait", "--no-cdp", "--cdp-port", "9222"],
                sr,
                sw,
                se,
                BuildInjectedServices,
                ct);
            Assert.Equal(1, conflictCode);
            Assert.Contains("--no-cdp", se.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        // 2. 全局 CDP 开启时，显式 --no-cdp 必须不传调试端口给底层内核。
        using var cancelAfterLaunch = new CancellationTokenSource();
        processLauncher.OnStarted = () => _ = Task.Run(async () =>
        {
            await Task.Delay(80, CancellationToken.None);
            await cancelAfterLaunch.CancelAsync();
        });

        using (var sr = new StringReader(string.Empty))
        using (var sw = new StringWriter())
        using (var se = new StringWriter())
        {
            var code = await CliApplication.RunAsync(
                ["--data-dir", _tempDir, "--json", "launch", created.Id.ToString("D"), "--wait", "--no-cdp"],
                sr,
                sw,
                se,
                BuildInjectedServices,
                cancelAfterLaunch.Token);
            Assert.Equal(0, code);
            Assert.True(processLauncher.StartedCount == 1);
            Assert.Null(processLauncher.LastRemoteDebuggingPort);
        }
    }

    /// <summary>
    /// 回归测试（P1 #4）：<c>isles launch --wait</c> 必须在输出会话信息与 <c>FlushAsync</c> 之前订阅
    /// <c>SessionsChanged</c> 并在订阅后复核存活态；即使进程在首次 <c>FlushAsync</c> 期间退出，命令也应立即正常返回而不挂起。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CliApplication_LaunchWait_ExitsPromptlyWhenProcessExitsDuringStdoutFlush()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var profileRepo = new SqliteProfileRepository(db);
        var created = await profileRepo.CreateAsync(new ProfileDraft("Flush-Exit-Race"), ct);
        var holdProc = new HoldKernelProcess(7703);
        var processLauncher = new HoldKernelProcessLauncher(holdProc);

        ServiceProvider BuildServices(string? dir)
        {
            var p = new AppPaths(dir);
            var services = new ServiceCollection();
            var prot = new MemoryProtector();
            var localDb = new SqliteDatabase(p);
            var profiles = new SqliteProfileRepository(localDb);
            var proxies = new SqliteProxyRepository(localDb, prot);
            var ks = new ProfileKeyStore(p, prot);
            var leases = new FileProfileLeaseManager(p);
            var sessionMgr = new ProfileSessionManager(
                proxies,
                ks,
                processLauncher,
                new NoopRelayFactory(),
                new NoopEgressClient(),
                earlyExitCheckDelay: TimeSpan.Zero,
                gracefulStopTimeout: TimeSpan.FromMilliseconds(50),
                leaseManager: leases,
                profileRepository: profiles);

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
            services.AddSingleton<IProfileLauncher>(sessionMgr);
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

        using var stdin = new StringReader(string.Empty);
        using var stdout = new CallbackFlushingWriter(() => holdProc.TriggerExit());
        using var stderr = new StringWriter();
        using var hangGuard = CancellationTokenSource.CreateLinkedTokenSource(ct);
        hangGuard.CancelAfter(TimeSpan.FromSeconds(3));

        var exitCode = await CliApplication.RunAsync(
            ["--data-dir", _tempDir, "--json", "launch", created.Id.ToString("D"), "--wait", "--no-cdp"],
            stdin,
            stdout,
            stderr,
            BuildServices,
            hangGuard.Token);

        Assert.False(hangGuard.IsCancellationRequested, "launch --wait hung after process exited during stdout FlushAsync.");
        Assert.Equal(0, exitCode);
        Assert.True(holdProc.HasExited);
    }

    /// <summary>
    /// 回归测试（P1 #7 &amp; P2 #1）：MCP <c>isles_create_profile</c> 对显式空串/空白/非法格式/非字符串 <c>proxyId</c>
    /// 均必须返回 <c>isError=true</c> 且不落库；<c>isles_launch_profile</c> 对已有环境传入非法或越界 <c>cdpPort</c> 必须报出含 <c>cdpPort</c> 的参数错误。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task McpServer_InvalidExplicitArguments_ReturnsErrorAndCreatesNoRow()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_tempDir);

        var inputLines = string.Join(
            '\n',
            [
                """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"isles_create_profile","arguments":{"name":"Bad-Proxy-Profile","proxyId":"not-a-valid-guid"}}}""",
                """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"isles_create_profile","arguments":{"name":"Empty-Proxy-Profile","proxyId":""}}}""",
                """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"isles_create_profile","arguments":{"name":"Space-Proxy-Profile","proxyId":"   "}}}""",
                """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"isles_create_profile","arguments":{"name":"Bad-Type-Profile","proxyId":12345}}}""",
                """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"isles_list_profiles","arguments":{}}}""",
                """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"isles_create_profile","arguments":{"name":"Valid-For-Port-Check"}}}""",
                """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"isles_launch_profile","arguments":{"profile":"Valid-For-Port-Check","cdpPort":"not-a-number"}}}""",
                """{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"isles_launch_profile","arguments":{"profile":"Valid-For-Port-Check","cdpPort":70000}}}""",
            ]);

        using var stdin = new StringReader(inputLines);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = await CliApplication.RunAsync(["--data-dir", _tempDir, "mcp"], stdin, stdout, stderr, ct);
        Assert.Equal(0, exitCode);

        var responses = stdout.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(8, responses.Length);

        for (var i = 0; i < 4; i++)
        {
            using var errDoc = JsonDocument.Parse(responses[i]);
            var res = errDoc.RootElement.GetProperty("result");
            Assert.True(res.GetProperty("isError").GetBoolean(), $"Case {i + 1} should fail.");
            Assert.Contains("proxyId", res.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.OrdinalIgnoreCase);
        }

        // 前 4 次显式非法 proxyId 均不得落库。
        using (var r5 = JsonDocument.Parse(responses[4]))
        {
            var text = r5.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
            Assert.NotNull(text);
            using var listDoc = JsonDocument.Parse(text);
            Assert.Equal(0, listDoc.RootElement.GetProperty("profiles").GetArrayLength());
        }

        // 第 6 次省略 proxyId 的合法创建应成功。
        using (var r6 = JsonDocument.Parse(responses[5]))
        {
            Assert.False(r6.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        }

        // 第 7、8 次对真实存在环境传入非法与越界 cdpPort，必须实际命中 cdpPort 校验而非环境不存在。
        for (var i = 6; i < 8; i++)
        {
            using var portErrDoc = JsonDocument.Parse(responses[i]);
            var res = portErrDoc.RootElement.GetProperty("result");
            Assert.True(res.GetProperty("isError").GetBoolean());
            Assert.Contains("cdpPort", res.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// 回归测试（P2）：验证原生 MCP <c>isles_launch_profile</c> 与 <c>tools/list</c> 契约一致，
    /// 接受 <c>cdpPort=0</c>（自动分配端口）并明确拒绝负数（如 <c>-1</c>）与超界端口（如 <c>65536</c>）。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task McpServer_LaunchProfile_AcceptsZeroAutoPortAndRejectsOutOfRangePorts()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var profileRepo = new SqliteProfileRepository(db);
        var created = await profileRepo.CreateAsync(new ProfileDraft("Mcp-AutoPort"), ct);
        var holdProc = new HoldKernelProcess(7704);
        var procLauncher = new HoldKernelProcessLauncher(holdProc);
        var fixedCdp = new FixedCdpResolver(new CdpEndpointInfo(49100, "http://127.0.0.1:49100", "ws://127.0.0.1:49100/devtools/browser/auto"));

        ServiceProvider BuildMcpServices(string? dir)
        {
            var p = new AppPaths(dir);
            var services = new ServiceCollection();
            var prot = new MemoryProtector();
            var localDb = new SqliteDatabase(p);
            var profiles = new SqliteProfileRepository(localDb);
            var proxies = new SqliteProxyRepository(localDb, prot);
            var ks = new ProfileKeyStore(p, prot);
            var leases = new FileProfileLeaseManager(p);
            var sessionMgr = new ProfileSessionManager(
                proxies,
                ks,
                procLauncher,
                new NoopRelayFactory(),
                new NoopEgressClient(),
                earlyExitCheckDelay: TimeSpan.Zero,
                gracefulStopTimeout: TimeSpan.FromMilliseconds(50),
                cdpResolver: fixedCdp,
                leaseManager: leases,
                profileRepository: profiles);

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
            services.AddSingleton<IProfileLauncher>(sessionMgr);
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

        var inputLines = string.Join(
            '\n',
            [
                """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"isles_launch_profile","arguments":{"profile":"Mcp-AutoPort","cdpPort":-1}}}""",
                """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"isles_launch_profile","arguments":{"profile":"Mcp-AutoPort","cdpPort":65536}}}""",
                """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"isles_launch_profile","arguments":{"profile":"Mcp-AutoPort","cdpPort":0,"headless":true}}}""",
            ]);

        using var stdin = new StringReader(inputLines);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = await CliApplication.RunAsync(["--data-dir", _tempDir, "mcp"], stdin, stdout, stderr, BuildMcpServices, ct);
        Assert.Equal(0, exitCode);

        var responses = stdout.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(3, responses.Length);

        using (var r1 = JsonDocument.Parse(responses[0]))
        {
            var res = r1.RootElement.GetProperty("result");
            Assert.True(res.GetProperty("isError").GetBoolean());
            Assert.Contains("cdpPort", res.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.OrdinalIgnoreCase);
        }

        using (var r2 = JsonDocument.Parse(responses[1]))
        {
            var res = r2.RootElement.GetProperty("result");
            Assert.True(res.GetProperty("isError").GetBoolean());
            Assert.Contains("cdpPort", res.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.OrdinalIgnoreCase);
        }

        using (var r3 = JsonDocument.Parse(responses[2]))
        {
            var res = r3.RootElement.GetProperty("result");
            Assert.False(res.GetProperty("isError").GetBoolean(), res.GetProperty("content")[0].GetProperty("text").GetString());
            Assert.Equal(0, procLauncher.LastRemoteDebuggingPort);
            Assert.Equal(1, procLauncher.StartedCount);
        }
    }

    /// <summary>
    /// 真正跨三个操作系统进程的宿主退出边界回归测试（P0）：
    /// 进程 1 为真实存活子进程，进程 2 为独立宿主进程（启动环境并把子进程 PID 与创建时间写入跨进程租约，
    /// 随后模拟强杀抛 <see cref="Win32Exception"/> 后宿主正常退出码 0 释放文件句柄），
    /// 进程 3 为独立 <c>isles.exe profiles delete</c>：子进程存活期间必须拒绝删除（退出 1，库行与目录完好），
    /// 待子进程按信号真实退出后，再次执行 <c>isles.exe profiles delete</c> 必须成功清理（退出 0，库行、目录与锁文件均移除）。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CrossOsProcessHostExit_WithSurvivingChildProcess_BlocksDeleteUntilChildExits()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new MemoryProtector();
        var profileRepo = new SqliteProfileRepository(db);
        var keyStore = new ProfileKeyStore(paths, protector);
        var created = await profileRepo.CreateAsync(new ProfileDraft("HostExit-SurvivingChild"), ct);
        _ = await keyStore.GetOrCreateKeyAsync(created.Id, ct);
        var profileRoot = keyStore.GetProfileRootDirectory(created.Id);
        Assert.True(Directory.Exists(profileRoot));

        var stopSignalPath = Path.Combine(_tempDir, "stop-child.signal");
        var childPsi = new ProcessStartInfo
        {
            FileName = "node",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        childPsi.ArgumentList.Add("-e");
        childPsi.ArgumentList.Add(
            "const fs = require('node:fs');" +
            "const sig = process.argv[1];" +
            "const max = setTimeout(() => process.exit(0), 25000);" +
            "const poll = setInterval(() => { if (fs.existsSync(sig)) { clearInterval(poll); clearTimeout(max); process.exit(0); } }, 30);");
        childPsi.ArgumentList.Add(stopSignalPath);

        using var survivingChild = Process.Start(childPsi);
        Assert.NotNull(survivingChild);

        try
        {
            // 1. 启动独立 OS 宿主子进程（直接运行 xUnit v3 进程内宿主，跨平台兼容 Windows/Linux/macOS）：拉起会话、绑定真实子进程 PID 并模拟 Dispose 强杀失败后正常退出码 0。
            var hostPsi = CreateCrossPlatformAppStartInfo(
                "IslesBrowser.Tests",
                ["-method", $"{typeof(CliAndMcpTests).FullName}.{nameof(CrossOsHostExit_ChildHostWorker)}"]);
            hostPsi.Environment["ISLES_HOST_EXIT_DATA_DIR"] = _tempDir;
            hostPsi.Environment["ISLES_HOST_EXIT_PROFILE_ID"] = created.Id.ToString("D");
            hostPsi.Environment["ISLES_HOST_EXIT_CHILD_PID"] = survivingChild.Id.ToString(CultureInfo.InvariantCulture);

            using (var hostProc = Process.Start(hostPsi))
            {
                Assert.NotNull(hostProc);
                await hostProc.WaitForExitAsync(ct);
                Assert.Equal(0, hostProc.ExitCode);
            }

            // 宿主 OS 进程已彻底退出，测试子进程仍存活。
            Assert.False(survivingChild.HasExited);

            // 2. 启动独立 CLI OS 进程尝试删除：由于子进程仍在运行，必须拒绝删除。
            var (blockedExit, blockedOut, blockedErr) = await RunExternalCliProcessAsync(
                ["--data-dir", _tempDir, "--json", "profiles", "delete", created.Id.ToString("D")],
                ct);
            Assert.True(blockedExit == 1, $"Expected delete blocked (exit 1), got exit={blockedExit} out={blockedOut} err={blockedErr}");
            Assert.False(survivingChild.HasExited);
            Assert.NotNull(await profileRepo.GetByIdAsync(created.Id, ct));
            Assert.True(Directory.Exists(profileRoot));

            // 3. 通知测试子进程正常退出并确认其已结束。
            await File.WriteAllTextAsync(stopSignalPath, "exit", ct);
            await survivingChild.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.True(survivingChild.HasExited);

            // 4. 再次调用独立 CLI 删除：确认子进程已退出后必须成功删库、删目录并清空锁文件（Windows 上直接移除）。
            var (okExit, okOut, okErr) = await RunExternalCliProcessAsync(
                ["--data-dir", _tempDir, "--json", "profiles", "delete", created.Id.ToString("D")],
                ct);
            Assert.True(okExit == 0, $"Expected delete success after child exited (exit 0), got exit={okExit} out={okOut} err={okErr}");
            Assert.Contains("\"deleted\":true", okOut, StringComparison.Ordinal);
            Assert.Null(await profileRepo.GetByIdAsync(created.Id, ct));
            Assert.False(Directory.Exists(profileRoot));
            AssertLeaseReleased(Path.Combine(paths.LocksDirectory, $"{created.Id:D}.lock"));
        }
        finally
        {
            try
            {
                await File.WriteAllTextAsync(stopSignalPath, "exit", CancellationToken.None);
            }
            catch (IOException)
            {
            }

            try
            {
                if (!survivingChild.HasExited)
                {
                    survivingChild.Kill(entireProcessTree: true);
                    survivingChild.WaitForExit(3000);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
            }
        }
    }

    /// <summary>
    /// 跨 OS 进程回归测试（BoundaryEarly）：宿主在调用启动器已创建真实子进程、但尚未执行 <c>AttachProcess</c> 时
    /// 直接以退出码 31 异常终止；锁文件中仅含 <c>state=launching</c> 无 <c>childPid</c>。
    /// 子进程存活期间独立 <c>isles.exe profiles delete</c> 必须拒绝删除（退出 1，库行与目录保留），
    /// 待子进程退出后自动安全恢复并成功删除（退出 0）。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CrossOsProcessHostExit_InterruptedBeforeAttach_BlocksDeleteUntilChildExitsAndRecovers()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new MemoryProtector();
        var profileRepo = new SqliteProfileRepository(db);
        var keyStore = new ProfileKeyStore(paths, protector);
        var created = await profileRepo.CreateAsync(new ProfileDraft("BoundaryEarly-Profile"), ct);
        _ = await keyStore.GetOrCreateKeyAsync(created.Id, ct);
        var profileRoot = keyStore.GetProfileRootDirectory(created.Id);
        var lockPath = Path.Combine(paths.LocksDirectory, $"{created.Id:D}.lock");
        var stopSignalPath = Path.Combine(_tempDir, "stop-early-child.signal");
        var childPidFile = Path.Combine(_tempDir, "early-child.pid");
        int? spawnedChildPid = null;

        try
        {
            var hostPsi = CreateCrossPlatformAppStartInfo(
                "IslesBrowser.Tests",
                ["-method", $"{typeof(CliAndMcpTests).FullName}.{nameof(CrossOsHostExit_ChildHostWorker)}"]);
            hostPsi.Environment["ISLES_HOST_EXIT_DATA_DIR"] = _tempDir;
            hostPsi.Environment["ISLES_HOST_EXIT_PROFILE_ID"] = created.Id.ToString("D");
            hostPsi.Environment["ISLES_HOST_EXIT_MODE"] = "early-exit";
            hostPsi.Environment["ISLES_HOST_EXIT_SIGNAL_PATH"] = stopSignalPath;
            hostPsi.Environment["ISLES_HOST_EXIT_PID_FILE"] = childPidFile;

            using (var hostProc = Process.Start(hostPsi))
            {
                Assert.NotNull(hostProc);
                await hostProc.WaitForExitAsync(ct);
                Assert.Equal(31, hostProc.ExitCode);
            }

            Assert.True(File.Exists(childPidFile), "Host worker must have spawned child process before exiting 31.");
            spawnedChildPid = int.Parse((await File.ReadAllTextAsync(childPidFile, ct)).Trim(), CultureInfo.InvariantCulture);
            using var survivingChild = Process.GetProcessById(spawnedChildPid.Value);
            Assert.False(survivingChild.HasExited);

            // 锁文件仅含 state=launching，不含 childPid。
            var lockText = await File.ReadAllTextAsync(lockPath, ct);
            Assert.Contains("state=launching", lockText, StringComparison.Ordinal);
            Assert.DoesNotContain("childPid=", lockText, StringComparison.Ordinal);

            var (blockedExit, blockedOut, blockedErr) = await RunExternalCliProcessAsync(
                ["--data-dir", _tempDir, "--json", "profiles", "delete", created.Id.ToString("D")],
                ct);
            Assert.True(blockedExit == 1, $"Expected BoundaryEarly delete blocked (exit 1), got exit={blockedExit} out={blockedOut} err={blockedErr}");
            Assert.False(survivingChild.HasExited);
            Assert.NotNull(await profileRepo.GetByIdAsync(created.Id, ct));
            Assert.True(Directory.Exists(profileRoot));

            // 通知子进程正常退出后，应自动安全恢复并删除成功。
            await File.WriteAllTextAsync(stopSignalPath, "exit", ct);
            await survivingChild.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.True(survivingChild.HasExited);

            var (okExit, okOut, okErr) = await RunExternalCliProcessAsync(
                ["--data-dir", _tempDir, "--json", "profiles", "delete", created.Id.ToString("D")],
                ct);
            Assert.True(okExit == 0, $"Expected BoundaryEarly delete recovery (exit 0), got exit={okExit} out={okOut} err={okErr}");
            Assert.Contains("\"deleted\":true", okOut, StringComparison.Ordinal);
            Assert.Null(await profileRepo.GetByIdAsync(created.Id, ct));
            Assert.False(Directory.Exists(profileRoot));
            AssertLeaseReleased(lockPath);
        }
        finally
        {
            TrySignalAndKillChild(stopSignalPath, spawnedChildPid);
        }
    }

    /// <summary>
    /// 跨 OS 进程回归测试（BoundaryIO）：真实文件租约外包测试适配器在 <c>AttachProcess</c> 注入 <see cref="IOException"/>，
    /// 同时模拟强杀抛 <see cref="Win32Exception"/>；<see cref="ProfileSessionManager.LaunchAsync(BrowserProfile, KernelInfo, AppSettings, ProfileLaunchOptions?, CancellationToken)"/>
    /// 不得静默报启动成功，宿主正常退出码 0 后独立 <c>isles.exe profiles delete</c> 在子进程存活期间必须拒绝删除，待子进程退出后成功恢复。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CrossOsProcessHostExit_AttachProcessIoFailure_FailsLaunchAndBlocksDeleteUntilChildExits()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new MemoryProtector();
        var profileRepo = new SqliteProfileRepository(db);
        var keyStore = new ProfileKeyStore(paths, protector);
        var created = await profileRepo.CreateAsync(new ProfileDraft("BoundaryIO-Profile"), ct);
        _ = await keyStore.GetOrCreateKeyAsync(created.Id, ct);
        var profileRoot = keyStore.GetProfileRootDirectory(created.Id);
        var lockPath = Path.Combine(paths.LocksDirectory, $"{created.Id:D}.lock");
        var stopSignalPath = Path.Combine(_tempDir, "stop-io-child.signal");
        var childPidFile = Path.Combine(_tempDir, "io-child.pid");
        int? spawnedChildPid = null;

        try
        {
            var hostPsi = CreateCrossPlatformAppStartInfo(
                "IslesBrowser.Tests",
                ["-method", $"{typeof(CliAndMcpTests).FullName}.{nameof(CrossOsHostExit_ChildHostWorker)}"]);
            hostPsi.Environment["ISLES_HOST_EXIT_DATA_DIR"] = _tempDir;
            hostPsi.Environment["ISLES_HOST_EXIT_PROFILE_ID"] = created.Id.ToString("D");
            hostPsi.Environment["ISLES_HOST_EXIT_MODE"] = "attach-io-fail";
            hostPsi.Environment["ISLES_HOST_EXIT_SIGNAL_PATH"] = stopSignalPath;
            hostPsi.Environment["ISLES_HOST_EXIT_PID_FILE"] = childPidFile;

            using (var hostProc = Process.Start(hostPsi))
            {
                Assert.NotNull(hostProc);
                await hostProc.WaitForExitAsync(ct);
                Assert.Equal(0, hostProc.ExitCode);
            }

            Assert.True(File.Exists(childPidFile));
            spawnedChildPid = int.Parse((await File.ReadAllTextAsync(childPidFile, ct)).Trim(), CultureInfo.InvariantCulture);
            using var survivingChild = Process.GetProcessById(spawnedChildPid.Value);
            Assert.False(survivingChild.HasExited);

            var lockText = await File.ReadAllTextAsync(lockPath, ct);
            Assert.DoesNotContain("childPid=", lockText, StringComparison.Ordinal);

            var (blockedExit, blockedOut, blockedErr) = await RunExternalCliProcessAsync(
                ["--data-dir", _tempDir, "--json", "profiles", "delete", created.Id.ToString("D")],
                ct);
            Assert.True(blockedExit == 1, $"Expected BoundaryIO delete blocked (exit 1), got exit={blockedExit} out={blockedOut} err={blockedErr}");
            Assert.False(survivingChild.HasExited);
            Assert.NotNull(await profileRepo.GetByIdAsync(created.Id, ct));
            Assert.True(Directory.Exists(profileRoot));

            // 子进程退出后自动安全恢复并成功删除。
            await File.WriteAllTextAsync(stopSignalPath, "exit", ct);
            await survivingChild.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.True(survivingChild.HasExited);

            var (okExit, okOut, okErr) = await RunExternalCliProcessAsync(
                ["--data-dir", _tempDir, "--json", "profiles", "delete", created.Id.ToString("D")],
                ct);
            Assert.True(okExit == 0, $"Expected BoundaryIO delete recovery (exit 0), got exit={okExit} out={okOut} err={okErr}");
            Assert.Contains("\"deleted\":true", okOut, StringComparison.Ordinal);
            Assert.Null(await profileRepo.GetByIdAsync(created.Id, ct));
            Assert.False(Directory.Exists(profileRoot));
            AssertLeaseReleased(lockPath);
        }
        finally
        {
            TrySignalAndKillChild(stopSignalPath, spawnedChildPid);
        }
    }

    /// <summary>
    /// 回归测试：损坏或缺少可信宿主/子进程身份字段（含 <c>holding</c>、<c>launching</c>、<c>attached</c> 缺失或不可解析时间戳）
    /// 的非空跨进程锁文件均必须 Fail-Closed（返回 <see langword="null"/> 且原锁文件字节一字不改）。
    /// </summary>
    [Fact]
    public void FileProfileLeaseManager_CorruptOrIncompleteLaunchingLockFile_FailsClosed()
    {
        var paths = new AppPaths(_tempDir);
        Directory.CreateDirectory(paths.LocksDirectory);
        var leaseManager = new FileProfileLeaseManager(paths);
        var selfPid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);

        string[] invalidPayloads =
        [
            "corrupt-unparseable-bytes",
            $"state=holding\npid={selfPid}\n",
            $"state=holding\npid={selfPid}\nhostStartTicks=not-a-number\n",
            $"state=launching\npid={selfPid}\n",
            $"state=launching\npid={selfPid}\nhostStartTicks=invalid\n",
            $"state=attached\npid={selfPid}\n",
            $"state=attached\npid={selfPid}\nchildPid=bad\n",
        ];

        foreach (var payload in invalidPayloads)
        {
            var id = Guid.NewGuid();
            var lockPath = Path.Combine(paths.LocksDirectory, $"{id:D}.lock");
            var originalBytes = Encoding.UTF8.GetBytes(payload);
            File.WriteAllBytes(lockPath, originalBytes);

            Assert.Null(leaseManager.TryAcquire(id));
            Assert.Equal(originalBytes, File.ReadAllBytes(lockPath));
        }
    }

    /// <summary>
    /// 跨进程宿主退出测试的子宿主工作单元：根据环境变量模式执行正常登记强杀失败退出（<c>attached</c>）、
    /// 子进程已创建尚未登记即退出 31（<c>early-exit</c>）或登记 <c>IOException</c> 注入（<c>attach-io-fail</c>）。
    /// </summary>
    /// <returns>异步任务。</returns>
    [Fact]
    public async Task CrossOsHostExit_ChildHostWorker()
    {
        var dataDir = Environment.GetEnvironmentVariable("ISLES_HOST_EXIT_DATA_DIR");
        var rawProfileId = Environment.GetEnvironmentVariable("ISLES_HOST_EXIT_PROFILE_ID");
        if (string.IsNullOrWhiteSpace(dataDir) ||
            !Guid.TryParse(rawProfileId, out var profileId))
        {
            return;
        }

        var mode = Environment.GetEnvironmentVariable("ISLES_HOST_EXIT_MODE") ?? "attached";
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(dataDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var protector = new MemoryProtector();
        var profiles = new SqliteProfileRepository(db);
        var proxies = new SqliteProxyRepository(db, protector);
        var keyStore = new ProfileKeyStore(paths, protector);
        var realLeaseManager = new FileProfileLeaseManager(paths);
        var profile = await profiles.GetByIdAsync(profileId, ct);
        Assert.NotNull(profile);
        var kernel = new KernelInfo(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings);

        if (string.Equals(mode, "early-exit", StringComparison.Ordinal))
        {
            var signalPath = Environment.GetEnvironmentVariable("ISLES_HOST_EXIT_SIGNAL_PATH")!;
            var pidFile = Environment.GetEnvironmentVariable("ISLES_HOST_EXIT_PID_FILE")!;
            var earlyLauncher = new SpawningThenExitingLauncher(signalPath, pidFile, exitCode: 31);
            var manager = new ProfileSessionManager(
                proxies,
                keyStore,
                earlyLauncher,
                new NoopRelayFactory(),
                new NoopEgressClient(),
                earlyExitCheckDelay: TimeSpan.Zero,
                gracefulStopTimeout: TimeSpan.FromMilliseconds(40),
                leaseManager: realLeaseManager,
                profileRepository: profiles);

            _ = await manager.LaunchAsync(profile, kernel, new AppSettings(), new ProfileLaunchOptions(EnableRemoteDebugging: false), ct);
            return;
        }

        if (string.Equals(mode, "attach-io-fail", StringComparison.Ordinal))
        {
            var signalPath = Environment.GetEnvironmentVariable("ISLES_HOST_EXIT_SIGNAL_PATH")!;
            var pidFile = Environment.GetEnvironmentVariable("ISLES_HOST_EXIT_PID_FILE")!;
            var spawningLauncher = new SpawningStubbornLauncher(signalPath, pidFile);
            var failingLeaseManager = new FailingAttachLeaseManagerAdapter(realLeaseManager);
            var manager = new ProfileSessionManager(
                proxies,
                keyStore,
                spawningLauncher,
                new NoopRelayFactory(),
                new NoopEgressClient(),
                earlyExitCheckDelay: TimeSpan.Zero,
                gracefulStopTimeout: TimeSpan.FromMilliseconds(40),
                leaseManager: failingLeaseManager,
                profileRepository: profiles);

            var failedRes = await manager.LaunchAsync(profile, kernel, new AppSettings(), new ProfileLaunchOptions(EnableRemoteDebugging: false), ct);
            Assert.False(failedRes.Succeeded);

            manager.Dispose();
            Assert.True(manager.IsRunning(profileId));
            return;
        }

        var rawChildPid = Environment.GetEnvironmentVariable("ISLES_HOST_EXIT_CHILD_PID");
        if (!int.TryParse(rawChildPid, NumberStyles.Integer, CultureInfo.InvariantCulture, out var childPid))
        {
            return;
        }

        var stubborn = new StubbornAttachedPidProcess(childPid);
        var procLauncher = new SingleAttachedPidLauncher(stubborn);
        var attachedManager = new ProfileSessionManager(
            proxies,
            keyStore,
            procLauncher,
            new NoopRelayFactory(),
            new NoopEgressClient(),
            earlyExitCheckDelay: TimeSpan.Zero,
            gracefulStopTimeout: TimeSpan.FromMilliseconds(40),
            leaseManager: realLeaseManager,
            profileRepository: profiles);

        var launched = await attachedManager.LaunchAsync(profile, kernel, new AppSettings(), new ProfileLaunchOptions(EnableRemoteDebugging: false), ct);
        Assert.True(launched.Succeeded);

        attachedManager.Dispose();
        Assert.True(attachedManager.IsRunning(profileId));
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
    /// 进程内执行一次 CLI 命令并捕获退出码、标准输出与标准错误。
    /// </summary>
    /// <param name="args">参数数组。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码与输出元组。</returns>
    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunCliAsync(string[] args, CancellationToken ct)
    {
        using var stdin = new StringReader(string.Empty);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await CliApplication.RunAsync(args, stdin, stdout, stderr, ct);
        return (code, stdout.ToString(), stderr.ToString());
    }

    /// <summary>
    /// 测试用内存密钥保护器。
    /// </summary>
    private sealed class MemoryProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => Encoding.UTF8.GetBytes("c:" + plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] ciphertext) => Encoding.UTF8.GetString(ciphertext)[2..];
    }

    /// <summary>
    /// 固定内核定位器测试桩。
    /// </summary>
    private sealed class FixedKernelLocator : IKernelLocator
    {
        /// <inheritdoc />
        public KernelInfo? Locate(string? configuredPath = null) =>
            new(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings);
    }

    /// <summary>
    /// 空代理中继工厂测试桩。
    /// </summary>
    private sealed class NoopRelayFactory : IProxyRelayFactory
    {
        /// <inheritdoc />
        public IProxyRelay Create(ProxyCredentials credentials) => throw new NotSupportedException();
    }

    /// <summary>
    /// 空出口地理探测客户端测试桩。
    /// </summary>
    private sealed class NoopEgressClient : IEgressIpLookupClient
    {
        /// <inheritdoc />
        public Task<EgressNetworkInfo?> LookupAsync(string lookupUrl, int? localSocks5Port, CancellationToken cancellationToken = default) =>
            Task.FromResult<EgressNetworkInfo?>(null);
    }

    /// <summary>
    /// 可控存活态的内核进程句柄测试桩。
    /// </summary>
    private sealed class HoldKernelProcess(int pid) : IKernelProcess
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

        /// <summary>获取或设置是否在启动瞬间模拟退出。</summary>
        public bool ExitImmediately { get; set; }

        /// <inheritdoc />
        public bool CloseMainWindow()
        {
            SimulateExit();
            return true;
        }

        /// <inheritdoc />
        public Task WaitForExitAsync(CancellationToken cancellationToken = default) =>
            _hasExited ? Task.CompletedTask : _exitTcs.Task.WaitAsync(cancellationToken);

        /// <inheritdoc />
        public bool WaitForExit(TimeSpan timeout) => _hasExited || _exitTcs.Task.Wait(timeout);

        /// <inheritdoc />
        public void Kill(bool entireProcessTree) => SimulateExit();

        /// <inheritdoc />
        public void Dispose()
        {
        }

        /// <summary>主动触发模拟退出。</summary>
        public void TriggerExit() => SimulateExit();

        /// <summary>标记进程已退出。</summary>
        private void SimulateExit()
        {
            if (_hasExited)
            {
                return;
            }

            _hasExited = true;
            _exitTcs.TrySetResult();
            Exited?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// 记录传参的内核进程启动器测试桩。
    /// </summary>
    private sealed class HoldKernelProcessLauncher(HoldKernelProcess process) : IKernelProcessLauncher
    {
        /// <summary>获取启动次数。</summary>
        public int StartedCount { get; private set; }

        /// <summary>获取最近一次传入的远程调试端口。</summary>
        public int? LastRemoteDebuggingPort { get; private set; }

        /// <summary>获取或设置启动后的可选回调。</summary>
        public Action? OnStarted { get; set; }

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
            LastRemoteDebuggingPort = remoteDebuggingPort;
            OnStarted?.Invoke();
            return process;
        }
    }

    /// <summary>
    /// 在首次异步刷新时触发回调的测试输出流（用于复现 <c>launch --wait</c> 刷新期进程即退出的竞态）。
    /// </summary>
    private sealed class CallbackFlushingWriter(Action onFirstFlush) : StringWriter
    {
        private int _flushed;

        /// <inheritdoc />
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _flushed, 1) == 0)
            {
                onFirstFlush();
            }

            return base.FlushAsync(cancellationToken);
        }
    }

    /// <summary>
    /// 按当前操作系统解析测试输出目录中的本地 apphost（Windows 为 <c>.exe</c>，Linux/macOS 为无扩展名可执行文件或 <c>dotnet &lt;name&gt;.dll</c>）。
    /// </summary>
    /// <param name="baseName">可执行程序基名。</param>
    /// <param name="args">待传递参数。</param>
    /// <returns>配置完成的进程启动信息。</returns>
    private static ProcessStartInfo CreateCrossPlatformAppStartInfo(string baseName, IReadOnlyList<string> args)
    {
        var appHostPath = Path.Combine(
            AppContext.BaseDirectory,
            OperatingSystem.IsWindows() ? $"{baseName}.exe" : baseName);

        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        if (File.Exists(appHostPath))
        {
            psi.FileName = appHostPath;
        }
        else
        {
            var dllPath = Path.Combine(AppContext.BaseDirectory, $"{baseName}.dll");
            Assert.True(File.Exists(dllPath), $"Expected app host '{appHostPath}' or assembly '{dllPath}'.");
            psi.FileName = "dotnet";
            psi.ArgumentList.Add(dllPath);
        }

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        return psi;
    }

    /// <summary>
    /// 跨平台启动独立 <c>isles</c> CLI 进程并捕获退出码、标准输出与标准错误。
    /// </summary>
    /// <param name="args">命令行参数。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码与输出元组。</returns>
    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunExternalCliProcessAsync(
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        var psi = CreateCrossPlatformAppStartInfo("isles", args);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start '{psi.FileName}'.");
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        return (proc.ExitCode, await outTask, await errTask);
    }

    /// <summary>
    /// 固定返回成功 CDP 端点的发现器测试桩。
    /// </summary>
    private sealed class FixedCdpResolver(CdpEndpointInfo endpoint) : ICdpEndpointResolver
    {
        /// <inheritdoc />
        public void PrepareBeforeLaunch(string userDataDirectory)
        {
        }

        /// <inheritdoc />
        public Task<CdpEndpointInfo?> WaitForEndpointAsync(
            string userDataDirectory,
            int requestedPort,
            IKernelProcess process,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<CdpEndpointInfo?>(endpoint);

        /// <inheritdoc />
        public Task<bool> TryCloseGracefullyAsync(string browserWebSocketUrl, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    /// <summary>
    /// 包装真实外部 OS 子进程 PID 且模拟拒绝关闭与强杀抛 <see cref="Win32Exception"/> 的进程句柄桩。
    /// </summary>
    private sealed class StubbornAttachedPidProcess(int pid) : IKernelProcess
    {
        /// <inheritdoc />
        public event EventHandler? Exited
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public int ProcessId { get; } = pid;

        /// <inheritdoc />
        public bool HasExited => false;

        /// <inheritdoc />
        public int ExitCode => 0;

        /// <inheritdoc />
        public bool CloseMainWindow() => false;

        /// <inheritdoc />
        public Task WaitForExitAsync(CancellationToken cancellationToken = default) =>
            Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

        /// <inheritdoc />
        public bool WaitForExit(TimeSpan timeout) => false;

        /// <inheritdoc />
        public void Kill(bool entireProcessTree) =>
            throw new Win32Exception(5, "Access is denied.");

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }

    /// <summary>
    /// 返回绑定真实子进程 PID 的假进程启动器桩。
    /// </summary>
    private sealed class SingleAttachedPidLauncher(StubbornAttachedPidProcess process) : IKernelProcessLauncher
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
            bool headless = false) =>
            process;
    }

    /// <summary>
    /// 启动受信号控制的短时测试子进程并将 PID 写入文件，随后立即以指定退出码退出当前宿主进程（模拟 <c>BoundaryEarly</c>）。
    /// </summary>
    private sealed class SpawningThenExitingLauncher(string signalPath, string pidFile, int exitCode) : IKernelProcessLauncher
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
            bool headless = false)
        {
            var child = SpawnSignaledNodeChild(signalPath, userDataDirectory);
            File.WriteAllText(pidFile, child.Id.ToString(CultureInfo.InvariantCulture));
            Environment.Exit(exitCode);
            return new StubbornAttachedPidProcess(child.Id);
        }
    }

    /// <summary>
    /// 启动受信号控制的短时测试子进程并包装为拒绝关闭/强杀抛 <see cref="Win32Exception"/> 的句柄（用于 <c>BoundaryIO</c>）。
    /// </summary>
    private sealed class SpawningStubbornLauncher(string signalPath, string pidFile) : IKernelProcessLauncher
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
            bool headless = false)
        {
            var child = SpawnSignaledNodeChild(signalPath, userDataDirectory);
            File.WriteAllText(pidFile, child.Id.ToString(CultureInfo.InvariantCulture));
            return new StubbornAttachedPidProcess(child.Id);
        }
    }

    /// <summary>
    /// 包装真实租约管理器并在 <see cref="IProfileLease.AttachProcess"/> 注入 <see cref="IOException"/> 的故障适配器。
    /// </summary>
    private sealed class FailingAttachLeaseManagerAdapter(IProfileLeaseManager inner) : IProfileLeaseManager
    {
        /// <inheritdoc />
        public IProfileLease? TryAcquire(Guid profileId)
        {
            var innerLease = inner.TryAcquire(profileId);
            return innerLease is null ? null : new FailingAttachLease(innerLease);
        }

        /// <summary>
        /// 在登记子进程时抛出 <see cref="IOException"/> 的租约包装器。
        /// </summary>
        private sealed class FailingAttachLease(IProfileLease innerLease) : IProfileLease
        {
            /// <inheritdoc />
            public Guid ProfileId => innerLease.ProfileId;

            /// <inheritdoc />
            public void MarkLaunching() => innerLease.MarkLaunching();

            /// <inheritdoc />
            public void AttachProcess(int processId) =>
                throw new IOException("Simulated I/O failure while persisting child PID to lease lock.");

            /// <inheritdoc />
            public void Dispose() => innerLease.Dispose();
        }
    }

    /// <summary>
    /// 启动一个检测到信号文件即自动退出的真实短时 Node.js 子进程（附带 25 秒上限防泄漏与模拟 <c>--user-data-dir</c> 命令行参数）。
    /// </summary>
    /// <param name="signalPath">退出信号文件路径。</param>
    /// <param name="userDataDirectory">可选隔离资料目录路径（用于 POSIX 进程树孤儿探测匹配）。</param>
    /// <returns>已启动的子进程对象。</returns>
    private static Process SpawnSignaledNodeChild(string signalPath, string? userDataDirectory = null)
    {
        var childPsi = new ProcessStartInfo
        {
            FileName = "node",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        childPsi.ArgumentList.Add("-e");
        childPsi.ArgumentList.Add(
            "const fs = require('node:fs');" +
            "const sig = process.argv[1];" +
            "const max = setTimeout(() => process.exit(0), 25000);" +
            "const poll = setInterval(() => { if (fs.existsSync(sig)) { clearInterval(poll); clearTimeout(max); process.exit(0); } }, 30);");
        childPsi.ArgumentList.Add(signalPath);
        if (!string.IsNullOrWhiteSpace(userDataDirectory))
        {
            childPsi.ArgumentList.Add($"--user-data-dir={userDataDirectory}");
        }

        return Process.Start(childPsi) ?? throw new InvalidOperationException("Failed to start signaled child process.");
    }

    /// <summary>
    /// 确认环境租约已正常释放：Windows 上锁文件已删除，其他系统上保留清空后的文件。
    /// </summary>
    /// <param name="lockPath">环境锁文件路径。</param>
    private static void AssertLeaseReleased(string lockPath)
    {
        var lockFile = new FileInfo(lockPath);
        Assert.Equal(!OperatingSystem.IsWindows(), lockFile.Exists);
        Assert.True(OperatingSystem.IsWindows() || lockFile.Length == 0);
    }

    /// <summary>
    /// 兜底向短时测试子进程发送退出信号并在未退出时清理。
    /// </summary>
    /// <param name="signalPath">退出信号路径。</param>
    /// <param name="childPid">可选已启动子进程 PID。</param>
    private static void TrySignalAndKillChild(string signalPath, int? childPid)
    {
        try
        {
            File.WriteAllText(signalPath, "exit");
        }
        catch (IOException)
        {
        }

        if (!childPid.HasValue)
        {
            return;
        }

        try
        {
            using var proc = Process.GetProcessById(childPid.Value);
            if (!proc.WaitForExit(1500) && !proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(3000);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
        }
    }
}
