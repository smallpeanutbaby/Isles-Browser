using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using IslesBrowser.Cli;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Desktop;
using IslesBrowser.Desktop.Services;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IslesBrowser.Tests.Agent;

/// <summary>
/// Phase 3B 形态 2 浏览器内置零侵入 MV3 Side Panel 扩展安全与双 Profile 隔离回归测试：
/// 验证清单零页面注入约束、每会话隔离物化与退出清理、OS ACL 命名管道 + 父进程谱系防跨 Profile 伪造、
/// 以及宿主离线时 Native Messaging 宿主严格 Fail-Closed 行为。
/// </summary>
public sealed class Phase3BSidePanelTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-p3b-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证仓库内置 <c>extensions/isles-agent-sidepanel/manifest.json</c> 通过零指纹表面校验且派生出固定扩展 ID，
    /// 同时验证任何注入 <c>content_scripts</c>、<c>web_accessible_resources</c>、<c>tabs</c> 或 <c>&lt;all_urls&gt;</c> 的篡改清单均被 Fail-Closed 拒绝。
    /// </summary>
    [Fact]
    public void ManifestValidator_AcceptsBundledZeroFootprintManifest_AndRejectsForbiddenKeysOrPermissions()
    {
        var extDir = LocateRepoSidePanelDirectory();
        var manifestJson = File.ReadAllText(Path.Combine(extDir, "manifest.json"), Encoding.UTF8);

        Assert.True(SidePanelExtensionConstants.ValidateZeroFootprintManifest(manifestJson, out var error), error);

        using var doc = JsonDocument.Parse(manifestJson);
        var key = doc.RootElement.GetProperty("key").GetString()!;
        Assert.Equal(SidePanelExtensionConstants.FixedExtensionId, SidePanelExtensionConstants.ComputeExtensionIdFromBase64Spki(key));

        var withContentScripts = manifestJson.Replace("\"action\":", "\"content_scripts\": [{\"matches\": [\"<all_urls>\"], \"js\": [\"x.js\"]}], \"action\":", StringComparison.Ordinal);
        Assert.False(SidePanelExtensionConstants.ValidateZeroFootprintManifest(withContentScripts, out var csErr));
        Assert.Contains("content_scripts", csErr, StringComparison.OrdinalIgnoreCase);

        var withTabsPerm = manifestJson.Replace("\"nativeMessaging\"", "\"nativeMessaging\", \"tabs\"", StringComparison.Ordinal);
        Assert.False(SidePanelExtensionConstants.ValidateZeroFootprintManifest(withTabsPerm, out var tabsErr));
        Assert.Contains("tabs", tabsErr, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 双 Profile 强隔离与跨环境伪造阻断测试（关闭形态 2 P0 身份绑定风险）：
    /// <list type="bullet">
    /// <item><description>Profile A 与 Profile B 同时运行，各自物化独立 <c>runtime-sidepanel/&lt;sessionId&gt;/session-config.json</c>；</description></item>
    /// <item><description>Profile A 合法后代进程握手通过并仅能控制 Profile A，尝试下发指向 Profile B 的指令被 <c>cross_profile_denied</c> 拦截；</description></item>
    /// <item><description>Profile B 的子进程即使盗取 Profile A 的完整 <c>session-config.json</c>（含有效 HMAC 令牌与 Nonce），仍因父进程谱系不匹配被 <c>binding_rejected</c> 拒绝并记审计；</description></item>
    /// <item><description>释放会话后隔离目录被清理且旧令牌重放被立即拒绝。</description></item>
    /// </list>
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task DualProfilePipeBridge_EnforcesProcessAncestryIsolation_AndCleansUpOnRelease()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var extDir = LocateRepoSidePanelDirectory();
        using var hostCtx = new AgentHostSecurityContext("test-desktop");
        var audit = new InMemoryAgentAuditSink();

        const int browserPidA = 11001;
        const int browserPidB = 22002;
        const int hostShimPidA = 11099;
        const int hostShimPidB = 22099;
        const long startTicksA = 133800000000000001L;
        const long startTicksB = 133800000000000002L;

        var materializer = new SidePanelExtensionMaterializer(
            paths,
            hostCtx.CapabilityAuthority,
            hostCtx.HostNonce,
            hostCtx.OwnerId,
            hostCtx.SidePanelPipeName,
            sourceExtensionDirectoryOverride: extDir,
            processStartTicksReader: pid => pid == browserPidA ? startTicksA : pid == browserPidB ? startTicksB : 0,
            ancestryVerifier: (clientPid, expectedBrowserPid, expectedTicks) =>
                (clientPid == hostShimPidA && expectedBrowserPid == browserPidA && expectedTicks == startTicksA) ||
                (clientPid == hostShimPidB && expectedBrowserPid == browserPidB && expectedTicks == startTicksB));

        var profileA = Guid.NewGuid();
        var sessionA = Guid.NewGuid();
        var profileB = Guid.NewGuid();
        var sessionB = Guid.NewGuid();

        var dirA = materializer.ProvisionSessionExtension(profileA, sessionA, "relay-a");
        var dirB = materializer.ProvisionSessionExtension(profileB, sessionB, "relay-b");
        Assert.NotNull(dirA);
        Assert.NotNull(dirB);
        Assert.NotEqual(dirA, dirB);
        Assert.True(File.Exists(Path.Combine(dirA!, "session-config.json")));
        Assert.True(File.Exists(Path.Combine(dirB!, "session-config.json")));

        materializer.BindSessionProcess(profileA, sessionA, browserPidA, "ws://127.0.0.1:9201/devtools/browser/a");
        materializer.BindSessionProcess(profileB, sessionB, browserPidB, "ws://127.0.0.1:9202/devtools/browser/b");

        var cfgA = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dirA!, "session-config.json"), ct)).RootElement.Clone();
        var routedCommands = new List<(Guid ProfileId, string Command)>();
        var simulatedPipeClientPid = hostShimPidA;

        await using var bridge = new SidePanelPipeBridge(
            materializer,
            (session, cmdType, _, _) =>
            {
                routedCommands.Add((session.ProfileId, cmdType));
                return Task.FromResult<string?>($"{{\"type\":\"status\",\"status\":\"Running\",\"profileId\":\"{session.ProfileId:D}\"}}");
            },
            audit,
            clientPidResolver: _ => Volatile.Read(ref simulatedPipeClientPid));
        bridge.Start();

        // 1. Profile A 合法后代进程握手通过并可执行本环境指令，同时跨 Profile 指令被拒绝。
        using (var clientA = new NamedPipeClientStream(".", bridge.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await clientA.ConnectAsync(3000, ct);
            await SidePanelPipeBridge.WriteFramedJsonAsync(
                clientA,
                BuildHelloJson(cfgA),
                ct);

            var readyJson = await SidePanelPipeBridge.ReadFramedJsonAsync(clientA, ct);
            Assert.NotNull(readyJson);
            using (var readyDoc = JsonDocument.Parse(readyJson!))
            {
                Assert.Equal("ready", readyDoc.RootElement.GetProperty("type").GetString());
                Assert.Equal(profileA.ToString("D"), readyDoc.RootElement.GetProperty("profileId").GetString());
            }

            // 合法指令 -> 路由到 Profile A。
            await SidePanelPipeBridge.WriteFramedJsonAsync(
                clientA,
                $"{{\"type\":\"start_run\",\"profileId\":\"{profileA:D}\",\"goal\":\"Check orders\"}}",
                ct);
            var okReply = await SidePanelPipeBridge.ReadFramedJsonAsync(clientA, ct);
            Assert.Contains("Running", okReply, StringComparison.Ordinal);

            // 越权跨 Profile 指令（已认证 A 却声明 profileId = B）-> 拒绝！
            await SidePanelPipeBridge.WriteFramedJsonAsync(
                clientA,
                $"{{\"type\":\"start_run\",\"profileId\":\"{profileB:D}\",\"goal\":\"Hijack B\"}}",
                ct);
            var crossReply = await SidePanelPipeBridge.ReadFramedJsonAsync(clientA, ct);
            Assert.Contains("cross_profile_denied", crossReply, StringComparison.Ordinal);
        }

        Assert.Single(routedCommands);
        Assert.Equal(profileA, routedCommands[0].ProfileId);

        // 2. 跨 Profile 令牌盗用攻击：Profile B 后代进程（hostShimPidB）盗取 Profile A 的完整 session-config.json 发起握手 -> 必须被父进程谱系核验拦截！
        Volatile.Write(ref simulatedPipeClientPid, hostShimPidB);
        using (var attackerFromB = new NamedPipeClientStream(".", bridge.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await attackerFromB.ConnectAsync(3000, ct);
            await SidePanelPipeBridge.WriteFramedJsonAsync(attackerFromB, BuildHelloJson(cfgA), ct);
            var denyReply = await SidePanelPipeBridge.ReadFramedJsonAsync(attackerFromB, ct);
            Assert.NotNull(denyReply);
            Assert.Contains("binding_rejected", denyReply, StringComparison.Ordinal);
            Assert.Contains("ancestry", denyReply, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Single(routedCommands);
        Assert.Contains(audit.GetRecent(), a => a.ToolName == "sidepanel_hello" && a.Outcome == "denied");

        // 3. 会话退出清理：释放 Profile A 后物化目录立即删除，原令牌重放即使来自正确 PID 也被拒绝。
        materializer.ReleaseSession(profileA, sessionA);
        Assert.False(Directory.Exists(dirA));

        Volatile.Write(ref simulatedPipeClientPid, hostShimPidA);
        using (var replayA = new NamedPipeClientStream(".", bridge.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await replayA.ConnectAsync(3000, ct);
            await SidePanelPipeBridge.WriteFramedJsonAsync(replayA, BuildHelloJson(cfgA), ct);
            var releasedReply = await SidePanelPipeBridge.ReadFramedJsonAsync(replayA, ct);
            Assert.Contains("binding_rejected", releasedReply, StringComparison.Ordinal);
        }

        materializer.ReleaseSession(profileB, sessionB);
        Assert.False(Directory.Exists(dirB));
    }

    /// <summary>
    /// 回归测试：浏览器开着多久，侧边栏凭证就有效多久，断开后总能重连；浏览器一关闭，同一份凭证立即作废。
    /// </summary>
    [Fact]
    public void SidePanelToken_StaysValidUntilTheBrowserCloses()
    {
        const int browserPid = 41001;
        const int hostShimPid = 41099;
        using var hostCtx = new AgentHostSecurityContext("test-long-session");
        var materializer = new SidePanelExtensionMaterializer(
            new AppPaths(_tempDir),
            hostCtx.CapabilityAuthority,
            hostCtx.HostNonce,
            hostCtx.OwnerId,
            hostCtx.SidePanelPipeName,
            sourceExtensionDirectoryOverride: LocateRepoSidePanelDirectory(),
            processStartTicksReader: _ => 133800000000000001L,
            ancestryVerifier: (clientPid, expectedPid, _) => clientPid == hostShimPid && expectedPid == browserPid);

        var profileId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var dir = materializer.ProvisionSessionExtension(profileId, sessionId, "relay-long-session")!;
        materializer.BindSessionProcess(profileId, sessionId, browserPid, "ws://127.0.0.1:9401/devtools/browser/long");

        using var cfg = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "session-config.json"), Encoding.UTF8));
        var nonce = cfg.RootElement.GetProperty("connectionNonce").GetString()!;
        var token = cfg.RootElement.GetProperty("capabilityToken").GetString()!;

        foreach (var elapsed in new[] { TimeSpan.Zero, TimeSpan.FromHours(9), TimeSpan.FromDays(60) })
        {
            var check = hostCtx.CapabilityAuthority.Verify(
                token,
                new AgentCapabilityVerificationRequest(
                    AgentCapabilityAudience.SidePanel,
                    hostCtx.HostNonce,
                    hostCtx.OwnerId,
                    nonce,
                    AgentToolTier.Tier2ApprovalRequired,
                    ExpectedProfileId: profileId,
                    ExpectedSessionGeneration: 1,
                    ExpectedRelayIdentity: "relay-long-session",
                    NowUtc: DateTimeOffset.UtcNow + elapsed));
            Assert.True(check.IsValid, $"{elapsed}: {check.ErrorMessage}");
        }

        Assert.True(materializer.TryVerifyClientBinding(hostShimPid, profileId, sessionId, nonce, token, out _, out var reason), reason);

        materializer.ReleaseSession(profileId, sessionId);
        Assert.False(materializer.TryVerifyClientBinding(hostShimPid, profileId, sessionId, nonce, token, out var released, out _));
        Assert.Null(released);
    }

    /// <summary>
    /// 回归测试：握手帧不是 JSON 对象或字段类型不对时返回错误帧，而不是让进程异常退出。
    /// </summary>
    /// <param name="handshake">握手帧内容。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("[]")]
    [InlineData("{\"pipeName\":5}")]
    public async Task NativeHostShim_MalformedHandshake_ReturnsErrorFrame(string handshake)
    {
        var ct = TestContext.Current.CancellationToken;
        using var input = new MemoryStream();
        await SidePanelPipeBridge.WriteFramedJsonAsync(input, handshake, ct);
        input.Position = 0;

        using var output = new MemoryStream();
        Assert.Equal(1, await CliSidePanelNativeHost.RunAsync(new AppPaths(_tempDir), input, output, ct));

        output.Position = 0;
        Assert.Contains("invalid_json", await SidePanelPipeBridge.ReadFramedJsonAsync(output, ct), StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证当活动宿主离线时，<c>isles --sidepanel-native-host</c> 严格 Fail-Closed 返回 <c>host_offline</c> 错误帧并退出码 1，
    /// 同时验证 <see cref="NativeMessagingHostRegistrar"/> 正确生成锁定固定扩展 ID 的清单并拒绝 Shell 注入路径。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task NativeHostShim_FailsClosedWhenHostOffline_AndRegistrarRejectsShellInjection()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);

        using var input = new MemoryStream();
        await SidePanelPipeBridge.WriteFramedJsonAsync(
            input,
            "{\"type\":\"hello\",\"pipeName\":\"isles-sidepanel-nonexistent-deadbeef\",\"profileId\":\"00000000-0000-0000-0000-000000000001\"}",
            ct);
        input.Position = 0;

        using var output = new MemoryStream();
        var exitCode = await CliSidePanelNativeHost.RunAsync(paths, input, output, ct);
        Assert.Equal(1, exitCode);

        output.Position = 0;
        var reply = await SidePanelPipeBridge.ReadFramedJsonAsync(output, ct);
        Assert.NotNull(reply);
        Assert.Contains("host_offline", reply, StringComparison.Ordinal);

        // Native Messaging 宿主清单生成：Windows 下必须直指真实 .exe（禁止 .cmd 包装脚本）且拒绝 Shell 注入路径。
        var fakeCli = Path.Combine(_tempDir, "isles.exe");
        var manifestPath = NativeMessagingHostRegistrar.WriteHostManifestFiles(paths, fakeCli);
        Assert.True(File.Exists(manifestPath));
        var manifestText = await File.ReadAllTextAsync(manifestPath, ct);
        using (var manifestDoc = JsonDocument.Parse(manifestText))
        {
            var hostPath = manifestDoc.RootElement.GetProperty("path").GetString();
            Assert.Equal(Path.GetFullPath(fakeCli), hostPath);
            Assert.EndsWith(".exe", hostPath!, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains($"chrome-extension://{SidePanelExtensionConstants.FixedExtensionId}/", manifestText, StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() =>
            NativeMessagingHostRegistrar.WriteHostManifestFiles(paths, @"C:\evil&calc.exe"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Throws<ArgumentException>(() =>
                NativeMessagingHostRegistrar.WriteHostManifestFiles(paths, Path.Combine(_tempDir, "wrapper.cmd")));
        }

        // P1-2 Opt-In 注册与卸载验证：缺失 isles.exe 时 Fail-Closed，就绪时注册成功并在关闭 Opt-In 时清理。
        var registeredPath = string.Empty;
        var unregistered = false;
        var missingRegistrar = new WindowsSidePanelHostRegistrar(
            paths,
            cliExeOverride: Path.Combine(_tempDir, "missing-isles.exe"),
            registerAction: p => registeredPath = p,
            unregisterAction: () => unregistered = true);
        Assert.False(missingRegistrar.TryEnsureRegistered(out var missingErr));
        Assert.False(string.IsNullOrWhiteSpace(missingErr));

        await File.WriteAllBytesAsync(fakeCli, [0x4D, 0x5A], ct);
        var okRegistrar = new WindowsSidePanelHostRegistrar(
            paths,
            cliExeOverride: fakeCli,
            registerAction: p => registeredPath = p,
            unregisterAction: () => unregistered = true,
            isRegisteredCheck: p => p == registeredPath && !unregistered);
        Assert.False(okRegistrar.IsRegistered());
        Assert.True(okRegistrar.TryEnsureRegistered(out var okErr), okErr);
        Assert.Equal(manifestPath, registeredPath);
        Assert.True(okRegistrar.IsRegistered());
        okRegistrar.Unregister();
        Assert.True(unregistered);
        Assert.False(okRegistrar.IsRegistered());
    }

    /// <summary>
    /// P1-3 回归测试：验证 Side Panel 管道真实支持 <c>start_run</c> 指令与双向实时事件同步，
    /// 并且桌面端/侧边栏向 Profile A 广播的实时事件严格按 <c>ProfileId</c> 隔离，绝不泄露给同时在线的 Profile B 侧边栏。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SidePanelBridge_SupportsStartRun_AndIsolatesBidirectionalEventBroadcastByProfile()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var extDir = LocateRepoSidePanelDirectory();
        using var hostCtx = new AgentHostSecurityContext("test-bidir");

        var materializer = new SidePanelExtensionMaterializer(
            paths,
            hostCtx.CapabilityAuthority,
            hostCtx.HostNonce,
            hostCtx.OwnerId,
            hostCtx.SidePanelPipeName,
            sourceExtensionDirectoryOverride: extDir,
            processStartTicksReader: pid => 133800000000000000L + pid,
            ancestryVerifier: (clientPid, expectedPid, _) => clientPid == expectedPid);

        var profileA = Guid.NewGuid();
        var sessionA = Guid.NewGuid();
        var profileB = Guid.NewGuid();
        var sessionB = Guid.NewGuid();

        var dirA = materializer.ProvisionSessionExtension(profileA, sessionA, "relay-bidir-a")!;
        var dirB = materializer.ProvisionSessionExtension(profileB, sessionB, "relay-bidir-b")!;
        materializer.BindSessionProcess(profileA, sessionA, 31001, "ws://127.0.0.1:9301/devtools/browser/a");
        materializer.BindSessionProcess(profileB, sessionB, 32002, "ws://127.0.0.1:9302/devtools/browser/b");

        var cfgA = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dirA, "session-config.json"), ct)).RootElement.Clone();
        var cfgB = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dirB, "session-config.json"), ct)).RootElement.Clone();

        var currentPid = 31001;
        SidePanelPipeBridge? bridge = null;
        var startedGoalForA = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        bridge = new SidePanelPipeBridge(
            materializer,
            (session, cmdType, payload, _) =>
            {
                if (cmdType == "start_run")
                {
                    var goal = payload.GetProperty("goal").GetString()!;
                    startedGoalForA.TrySetResult(goal);
                    return Task.FromResult<string?>($"{{\"type\":\"status\",\"profileId\":\"{session.ProfileId:D}\",\"status\":\"Running\"}}");
                }

                return Task.FromResult<string?>(SidePanelPipeBridge.BuildErrorJson("unknown_command", cmdType));
            },
            clientPidResolver: _ => Volatile.Read(ref currentPid));
        bridge.Start();

        await using (bridge)
        {
            using var clientA = new NamedPipeClientStream(".", bridge.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await clientA.ConnectAsync(3000, ct);
            await SidePanelPipeBridge.WriteFramedJsonAsync(clientA, BuildHelloJson(cfgA), ct);
            Assert.Contains("\"ready\"", await SidePanelPipeBridge.ReadFramedJsonAsync(clientA, ct), StringComparison.Ordinal);

            Volatile.Write(ref currentPid, 32002);
            using var clientB = new NamedPipeClientStream(".", bridge.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await clientB.ConnectAsync(3000, ct);
            await SidePanelPipeBridge.WriteFramedJsonAsync(clientB, BuildHelloJson(cfgB), ct);
            Assert.Contains("\"ready\"", await SidePanelPipeBridge.ReadFramedJsonAsync(clientB, ct), StringComparison.Ordinal);

            // Profile A 侧边栏发送 start_run -> 返回 Running。
            await SidePanelPipeBridge.WriteFramedJsonAsync(
                clientA,
                $"{{\"type\":\"start_run\",\"profileId\":\"{profileA:D}\",\"goal\":\"Inspect daily orders\"}}",
                ct);
            var startReply = await SidePanelPipeBridge.ReadFramedJsonAsync(clientA, ct);
            Assert.Contains("Running", startReply, StringComparison.Ordinal);
            Assert.Equal("Inspect daily orders", await startedGoalForA.Task.WaitAsync(TimeSpan.FromSeconds(3), ct));

            // 桌面端向 Profile A 广播实时审批事件 -> Profile A 立即收到，Profile B 绝不收到！
            var runIdA = Guid.NewGuid();
            bridge.BroadcastProfileEvent(
                profileA,
                new AgentUiEvent(
                    runIdA,
                    profileA,
                    "approval",
                    AgentRunStatus.WaitingApproval,
                    2,
                    PendingApproval: new AgentPendingApproval(
                        runIdA,
                        profileA,
                        2,
                        ApprovalGeneration: 9,
                        IsPostNavigationHold: false,
                        ToolName: "click",
                        ActionHash: "h",
                        InitialOrigin: "https://shop.example",
                        InitialUrl: "https://shop.example/pay",
                        RefId: "g2:e1",
                        DocumentEpoch: 2,
                        TargetDescription: "Pay",
                        DestinationUrl: null,
                        HttpMethod: null,
                        AgentToolTier.Tier2ApprovalRequired,
                        ["payment"],
                        "Confirm payment",
                        DateTimeOffset.UtcNow,
                        ActionDetail: "Press Enter")));

            var pushedToA = await SidePanelPipeBridge.ReadFramedJsonAsync(clientA, ct);
            Assert.NotNull(pushedToA);
            Assert.Contains("\"approval\"", pushedToA, StringComparison.Ordinal);
            Assert.Contains("\"approvalGeneration\":9", pushedToA, StringComparison.Ordinal);
            Assert.Contains("\"actionDetail\":\"Press Enter\"", pushedToA, StringComparison.Ordinal);
            Assert.Contains("\"initialUrl\":\"https://shop.example/pay\"", pushedToA, StringComparison.Ordinal);

            // Profile B 发送一次 ping 或等待短暂窗口，验证不会收到 Profile A 的审批帧。
            bridge.BroadcastProfileEvent(
                profileB,
                new AgentUiEvent(Guid.NewGuid(), profileB, "status", AgentRunStatus.Completed, 1, Summary: "B-only"));
            var pushedToB = await SidePanelPipeBridge.ReadFramedJsonAsync(clientB, ct);
            Assert.NotNull(pushedToB);
            Assert.Contains("B-only", pushedToB, StringComparison.Ordinal);
            Assert.DoesNotContain("Confirm payment", pushedToB, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// 回归测试：连续发出的事件按原顺序到达且不含逐字输出；一条命令出错只回报这条命令，连接照常可用。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SidePanelBridge_KeepsEventOrder_AndSurvivesFailingCommand()
    {
        const int browserPid = 41001;
        var ct = TestContext.Current.CancellationToken;
        using var hostCtx = new AgentHostSecurityContext("test-order");
        var materializer = CreateMaterializer(hostCtx, browserPid);
        var profileId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var dir = materializer.ProvisionSessionExtension(profileId, sessionId, "relay-order")!;
        materializer.BindSessionProcess(profileId, sessionId, browserPid, "ws://127.0.0.1:9501/devtools/browser/order");
        using var cfg = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "session-config.json"), ct));

        await using var bridge = new SidePanelPipeBridge(
            materializer,
            static (_, cmdType, _, _) => cmdType == "sync_run"
                ? throw new IOException("database is locked")
                : Task.FromResult<string?>("{\"type\":\"pong\"}"),
            clientPidResolver: static _ => browserPid);
        bridge.Start();
        using var client = new NamedPipeClientStream(".", bridge.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(3000, ct);
        await SidePanelPipeBridge.WriteFramedJsonAsync(client, BuildHelloJson(cfg.RootElement), ct);
        Assert.Contains("\"ready\"", await SidePanelPipeBridge.ReadFramedJsonAsync(client, ct), StringComparison.Ordinal);

        var runId = Guid.NewGuid();
        for (var step = 1; step <= 100; step++)
        {
            bridge.BroadcastProfileEvent(profileId, new AgentUiEvent(runId, profileId, "delta", AgentRunStatus.Running, step, TextDelta: "word"));
            bridge.BroadcastProfileEvent(profileId, new AgentUiEvent(runId, profileId, "status", AgentRunStatus.Running, step));
        }

        for (var step = 1; step <= 100; step++)
        {
            using var frame = JsonDocument.Parse((await SidePanelPipeBridge.ReadFramedJsonAsync(client, ct))!);
            Assert.Equal("status", frame.RootElement.GetProperty("type").GetString());
            Assert.Equal(step, frame.RootElement.GetProperty("stepIndex").GetInt32());
        }

        await SidePanelPipeBridge.WriteFramedJsonAsync(client, "{\"type\":\"sync_run\"}", ct);
        var failure = await SidePanelPipeBridge.ReadFramedJsonAsync(client, ct);
        Assert.Contains("command_failed", failure, StringComparison.Ordinal);
        Assert.Contains("\"command\":\"sync_run\"", failure, StringComparison.Ordinal);

        await SidePanelPipeBridge.WriteFramedJsonAsync(client, "{\"type\":\"ping\"}", ct);
        Assert.Contains("pong", await SidePanelPipeBridge.ReadFramedJsonAsync(client, ct), StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：索取现状的答复带有标记，侧边栏才能把它与实时事件分开；普通事件不带。
    /// </summary>
    [Fact]
    public void SidePanelBridge_MarksRunStateReplies()
    {
        var evt = new AgentUiEvent(Guid.NewGuid(), Guid.NewGuid(), "status", AgentRunStatus.Paused, 2);

        Assert.Contains("\"runState\":true", SidePanelPipeBridge.SerializeAgentEventJson(evt, isRunState: true), StringComparison.Ordinal);
        Assert.DoesNotContain("runState", SidePanelPipeBridge.SerializeAgentEventJson(evt), StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：程序异常退出留下的会话目录在下次启动时清理，正在使用的不受影响；会话配置写明界面语言。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Materializer_DeletesLeftoverSessions_AndWritesLanguage()
    {
        var ct = TestContext.Current.CancellationToken;
        using var hostCtx = new AgentHostSecurityContext("test-leftover");
        var profileId = Guid.NewGuid();
        var leftover = Directory.CreateDirectory(Path.Combine(new AppPaths(_tempDir).ProfilesDirectory, profileId.ToString("D"), "runtime-sidepanel", Guid.NewGuid().ToString("D"))).FullName;
        await File.WriteAllTextAsync(Path.Combine(leftover, "session-config.json"), "{}", ct);

        // 部分文件系统的时间精度较粗，隔开一点才能分清先后。
        await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
        var materializer = CreateMaterializer(hostCtx, browserPid: 1);
        await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
        var current = materializer.ProvisionSessionExtension(profileId, Guid.NewGuid(), "relay-current")!;

        materializer.DeleteLeftoverSessions();

        Assert.False(Directory.Exists(leftover));
        using var cfg = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(current, "session-config.json"), ct));
        Assert.Equal("en-US", cfg.RootElement.GetProperty("language").GetString());
    }

    /// <summary>
    /// P2-5 / P1-3 回归测试：通过真实 <see cref="AppServices.Build"/> 构造的桌面端 <see cref="SidePanelPipeBridge"/>
    /// 与 OS ACL 命名管道端到端验证 <c>start_run</c> 命令处理器：空目标返回 <c>invalid_goal</c>，
    /// 合法目标返回 <c>Running</c> 并触发真实 <see cref="IslesBrowser.Desktop.Services.AgentWorkspaceController"/> 通过共享事件总线推送回执帧。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task DesktopAppServices_SidePanelPipeBridge_HandlesRealStartRunCommandEndToEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows named pipe client PID ancestry verification requires Windows.");
        }

        await using var sp = AppServices.Build(_tempDir);
        await sp.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        var profile = await sp.GetRequiredService<IProfileRepository>().CreateAsync(new ProfileDraft("AppServices-SidePanel-Profile"), ct);
        var materializer = sp.GetRequiredService<SidePanelExtensionMaterializer>();
        var bridge = sp.GetRequiredService<SidePanelPipeBridge>();
        bridge.Start();

        var sessionId = Guid.NewGuid();
        var materializedDir = materializer.ProvisionSessionExtension(profile.Id, sessionId, "relay-app-svc");
        Assert.NotNull(materializedDir);
        materializer.BindSessionProcess(profile.Id, sessionId, Environment.ProcessId, "ws://127.0.0.1:49991/devtools/browser/test");

        try
        {
            var cfg = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(materializedDir!, "session-config.json"), ct)).RootElement.Clone();
            using var client = new NamedPipeClientStream(".", bridge.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(3000, ct);

            await SidePanelPipeBridge.WriteFramedJsonAsync(client, BuildHelloJson(cfg), ct);
            var ready = await SidePanelPipeBridge.ReadFramedJsonAsync(client, ct);
            Assert.NotNull(ready);
            Assert.Contains("\"ready\"", ready, StringComparison.Ordinal);

            // 0. 连上后索取任务现状：没有任务时为 Idle，断开期间已结束的任务返回结果，别的环境的任务不外泄。
            var otherProfile = await sp.GetRequiredService<IProfileRepository>().CreateAsync(new ProfileDraft("AppServices-Other-Profile"), ct);
            var finishedRun = CreateFinishedRun(profile.Id, "Inbox summarized");
            var foreignRun = CreateFinishedRun(otherProfile.Id, "Foreign result");
            await sp.GetRequiredService<IAgentRepository>().CreateRunAsync(finishedRun, ct);
            await sp.GetRequiredService<IAgentRepository>().CreateRunAsync(foreignRun, ct);
            foreach (var (runIdJson, expected) in new[]
            {
                ("null", "\"Idle\""),
                ($"\"{finishedRun.Id:D}\"", "Inbox summarized"),
                ($"\"{foreignRun.Id:D}\"", "\"Idle\""),
            })
            {
                await SidePanelPipeBridge.WriteFramedJsonAsync(client, $"{{\"type\":\"sync_run\",\"runId\":{runIdJson}}}", ct);
                Assert.Contains(expected, await SidePanelPipeBridge.ReadFramedJsonAsync(client, ct), StringComparison.Ordinal);
            }

            // 1. 空 goal 必须返回 invalid_goal 错误。
            await SidePanelPipeBridge.WriteFramedJsonAsync(
                client,
                $"{{\"type\":\"start_run\",\"profileId\":\"{profile.Id:D}\",\"goal\":\"   \"}}",
                ct);
            var badGoalReply = await SidePanelPipeBridge.ReadFramedJsonAsync(client, ct);
            Assert.Contains("invalid_goal", badGoalReply, StringComparison.Ordinal);

            // 1b. 向不属于当前认证 Profile 的陌生 runId 发送 pause/resume/cancel/approval 必须一律返回 cross_profile_denied！
            var foreignRunId = Guid.NewGuid();
            foreach (var cmd in new[]
            {
                $"{{\"type\":\"pause_run\",\"runId\":\"{foreignRunId:D}\"}}",
                $"{{\"type\":\"resume_run\",\"runId\":\"{foreignRunId:D}\"}}",
                $"{{\"type\":\"cancel_run\",\"runId\":\"{foreignRunId:D}\"}}",
                $"{{\"type\":\"approval_decision\",\"runId\":\"{foreignRunId:D}\",\"approvalGeneration\":1,\"approved\":true}}",
            })
            {
                await SidePanelPipeBridge.WriteFramedJsonAsync(client, cmd, ct);
                var crossErr = await SidePanelPipeBridge.ReadFramedJsonAsync(client, ct);
                Assert.Contains("cross_profile_denied", crossErr, StringComparison.Ordinal);
            }

            // 2. 合法 goal 经真实 AppServices start_run 处理器返回 Running，且后台无 Provider 时经双向通道推送脱敏错误事件。
            await SidePanelPipeBridge.WriteFramedJsonAsync(
                client,
                $"{{\"type\":\"start_run\",\"profileId\":\"{profile.Id:D}\",\"goal\":\"Summarize inbox\"}}",
                ct);
            var startReply = await SidePanelPipeBridge.ReadFramedJsonAsync(client, ct);
            Assert.Contains("\"Running\"", startReply, StringComparison.Ordinal);

            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readCts.CancelAfter(TimeSpan.FromSeconds(5));
            var asyncEvent = await SidePanelPipeBridge.ReadFramedJsonAsync(client, readCts.Token);
            Assert.NotNull(asyncEvent);
            Assert.Contains("No AI model provider is configured", asyncEvent, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            materializer.ReleaseSession(profile.Id, sessionId);
        }
    }

    /// <summary>
    /// 回归测试：侧边栏任务没有自带域名时，沿用这个浏览器当前的允许域名，不会放宽；一个网站都不允许时直接说明原因，不启动注定失败的任务。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SidePanelTask_WithoutDomains_KeepsTheBrowsersCurrentDomains()
    {
        await using var services = AppServices.Build(_tempDir);
        var controller = services.GetRequiredService<AgentWorkspaceController>();
        using var killSwitch = new AgentRelayKillSwitch("relay-side-panel-domains", Guid.NewGuid());
        services.GetRequiredService<AgentRelayKillSwitchRegistry>().Register(killSwitch);

        Assert.Throws<InvalidOperationException>(() => controller.ResolveSidePanelDomains(killSwitch.RelayIdentity, null, allowAnyPublic: false));
        Assert.Throws<InvalidOperationException>(() => controller.ResolveSidePanelDomains("relay-already-gone", null, allowAnyPublic: false));

        killSwitch.BeginTask(AllowedDomainSet.ParseStrict(["shop.example"]));
        Assert.Same(killSwitch.AllowedDomains, controller.ResolveSidePanelDomains(killSwitch.RelayIdentity, null, allowAnyPublic: false));
        Assert.Same(killSwitch.AllowedDomains, controller.ResolveSidePanelDomains(killSwitch.RelayIdentity, [], allowAnyPublic: false));

        killSwitch.BeginTask(AllowedDomainSet.AllowAnyPublicDomain);
        Assert.True(controller.ResolveSidePanelDomains(killSwitch.RelayIdentity, null, allowAnyPublic: false).IsAllowAnyPublicDomain);

        // 任务自带域名时以自带的为准。
        var requested = controller.ResolveSidePanelDomains(killSwitch.RelayIdentity, ["docs.example"], allowAnyPublic: false);
        Assert.True(requested.IsAllowed("docs.example", 443));
        Assert.False(requested.IsAllowed("shop.example", 443));
    }

    /// <summary>
    /// 回归测试：侧边栏断开重连后能取回错过的任务现状。进行中返回最新状态，等审批时带回待审批项，已处理过的审批不再交给用户，
    /// 结束后返回结果；其他环境一律取不到，任务结束后才到的事件也不会让它重新显示为进行中。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SidePanelReconnect_GetsTheCurrentStateOfItsOwnTask()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        var repository = services.GetRequiredService<IAgentRepository>();
        var killSwitches = services.GetRequiredService<AgentRelayKillSwitchRegistry>();
        var orchestrator = new ManualOrchestrator();
        using var controller = new AgentWorkspaceController(
            services.GetRequiredService<WorkspaceController>(),
            repository,
            services.GetRequiredService<IAgentSecretStore>(),
            services.GetRequiredService<ILlmProvider>(),
            services.GetRequiredService<IProfileActionLeaseCoordinator>(),
            services.GetRequiredService<IApprovalGrantStore>(),
            services.GetRequiredService<RiskPolicyTable>(),
            services.GetRequiredService<IAgentAuditSink>(),
            services.GetRequiredService<IAgentArtifactStore>(),
            killSwitches,
            hubFactory: _ => new Phase4CoordinatorAndScheduleTests.DummyHub(),
            orchestratorOverride: orchestrator);

        var profileId = (await services.GetRequiredService<IProfileRepository>().CreateAsync(new ProfileDraft("SidePanel-Reconnect"), ct)).Id;
        await repository.CreateProviderAsync(new AgentProviderDraft("Mock", "openai-compatible", "http://127.0.0.1:11434/v1", "mock-1"), ct);
        using var killSwitch = new AgentRelayKillSwitch("relay-side-panel-reconnect", profileId);
        killSwitch.BeginTask(AllowedDomainSet.ParseStrict(["shop.example"]));
        killSwitches.Register(killSwitch);

        var runTask = controller.StartAgentRunFromSidePanelAsync(
            new SidePanelSessionRecord(
                profileId,
                Guid.NewGuid(),
                killSwitch.RelayIdentity,
                "unused-pipe",
                "unused-nonce",
                _tempDir,
                BrowserProcessId: 1,
                BrowserStartTicks: 1,
                CdpWebSocketUrl: "ws://127.0.0.1:1/devtools/browser/unused"),
            "Pay the invoice",
            cancellationToken: ct);
        var emit = await orchestrator.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);

        var finished = CreateFinishedRun(profileId, "Invoice paid");
        var runId = finished.Id;
        Assert.Null(await controller.GetRunStateAsync(profileId, null, ct));

        emit(new AgentUiEvent(runId, profileId, "status", AgentRunStatus.Running, 1));
        Assert.Equal(AgentRunStatus.Running, (await controller.GetRunStateAsync(profileId, null, ct))!.Status);
        Assert.Null(await controller.GetRunStateAsync(Guid.NewGuid(), runId, ct));

        // 等审批期间，流式文本不能盖掉待审批项。
        var approval = new AgentPendingApproval(
            runId,
            profileId,
            2,
            ApprovalGeneration: 9,
            IsPostNavigationHold: false,
            ToolName: "click",
            ActionHash: "h",
            InitialOrigin: "https://shop.example",
            InitialUrl: "https://shop.example/pay",
            RefId: "g2:e1",
            DocumentEpoch: 2,
            TargetDescription: "Pay",
            DestinationUrl: null,
            HttpMethod: null,
            AgentToolTier.Tier2ApprovalRequired,
            ["payment"],
            "Confirm payment",
            DateTimeOffset.UtcNow);
        orchestrator.PendingApproval = approval;
        emit(new AgentUiEvent(runId, profileId, "approval", AgentRunStatus.WaitingApproval, 2, PendingApproval: approval));
        emit(new AgentUiEvent(runId, profileId, "delta", AgentRunStatus.Running, 2, TextDelta: "late text"));
        var waiting = await controller.GetRunStateAsync(profileId, runId, ct);
        Assert.Equal("approval", waiting!.Kind);
        Assert.Equal(9, waiting.PendingApproval!.ApprovalGeneration);

        // 审批已有结果，但新状态事件还没发出。
        orchestrator.PendingApproval = null;
        var decided = await controller.GetRunStateAsync(profileId, runId, ct);
        Assert.Null(decided!.PendingApproval);
        Assert.Equal(AgentRunStatus.Running, decided.Status);

        await repository.CreateRunAsync(finished, ct);
        orchestrator.Result.SetResult(finished);
        await runTask.WaitAsync(TimeSpan.FromSeconds(10), ct);
        emit(new AgentUiEvent(runId, profileId, "status", AgentRunStatus.Running, 3));

        Assert.Null(await controller.GetRunStateAsync(profileId, null, ct));
        Assert.Null(await controller.GetRunStateAsync(Guid.NewGuid(), runId, ct));
        var result = await controller.GetRunStateAsync(profileId, runId, ct);
        Assert.Equal("completed", result!.Kind);
        Assert.Equal("Invoice paid", result.Summary);
    }

    /// <summary>
    /// 真实 Isles Chromium 159 内核实测：
    /// 1) 先以普通人工模式启动环境后，尝试以 <c>AgentControlled=true</c> 劫持同一运行会话必须被 Fail-Closed 拒绝；
    /// 2) 停机后以 <c>AgentControlled=true</c> + <c>EnableAgentSidePanel=true</c> 启动真实沙箱化 Chromium 159，
    /// 验证严格出网中继 Kill Switch 默认闭合、隔离 <c>runtime-sidepanel</c> 扩展与真实 OS 进程 PID/StartTicks 绑定就绪，
    /// 以及停机后自动清理临时扩展目录并撤销 Kill Switch。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task RealChromium159_AgentControlledAndSidePanel_BlocksNonAgentHijack_AndCleansUpOnStop()
    {
        var ct = TestContext.Current.CancellationToken;
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Real Chromium 159 launch requires Windows x64.");
        }

        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        var kernel = services.GetRequiredService<IKernelLocator>().Locate(null);
        if (kernel is null)
        {
            Assert.Skip("No local compiled Isles Chromium kernel found under kernel/current/; skipping real-kernel Side Panel test.");
        }

        var settingsStore = services.GetRequiredService<ISettingsStore>();
        var settings = await settingsStore.UpdateAsync(s => s with { IpLookupUrl = string.Empty, EnableRemoteDebugging = true }, ct);

        var profiles = services.GetRequiredService<IProfileRepository>();
        var profile = await profiles.CreateAsync(new ProfileDraft("RealKernel-SidePanel-01"), ct);
        var launcher = services.GetRequiredService<IProfileLauncher>();
        var killSwitches = services.GetRequiredService<AgentRelayKillSwitchRegistry>();
        var materializer = services.GetRequiredService<SidePanelExtensionMaterializer>();

        try
        {
            // 1. 先启动普通非 Agent 会话 -> 尝试以 AgentControlled=true 接管必须被拒绝！
            var normalLaunch = await launcher.LaunchAsync(profile, kernel, settings, new ProfileLaunchOptions(EnableRemoteDebugging: true, Headless: true), ct);
            Assert.True(normalLaunch.Succeeded, normalLaunch.ErrorMessage);
            Assert.False(normalLaunch.Session!.IsAgentControlled);

            var hijackAttempt = await launcher.LaunchAsync(profile, kernel, settings, new ProfileLaunchOptions(AgentControlled: true, Headless: true), ct);
            Assert.False(hijackAttempt.Succeeded);
            Assert.Contains("standard non-Agent session", hijackAttempt.ErrorMessage, StringComparison.OrdinalIgnoreCase);

            Assert.True(await launcher.StopAsync(profile.Id, ct));

            // 2. 以 AgentControlled=true + EnableAgentSidePanel=true 启动真实 Chromium 159。
            var agentLaunch = await launcher.LaunchAsync(
                profile,
                kernel,
                settings,
                new ProfileLaunchOptions(
                    EnableRemoteDebugging: true,
                    Headless: true,
                    AgentControlled: true,
                    AgentAllowedDomains: AllowedDomainSet.ParseStrict(["example.com"]),
                    EnableAgentSidePanel: true),
                ct);
            Assert.True(agentLaunch.Succeeded, agentLaunch.ErrorMessage);
            var session = agentLaunch.Session!;
            Assert.True(session.IsAgentControlled);
            Assert.True(session.SidePanelEnabled);
            Assert.False(string.IsNullOrWhiteSpace(session.RelayIdentity));
            Assert.False(string.IsNullOrWhiteSpace(session.CdpWebSocketUrl));

            var ks = killSwitches.TryGetByRelayIdentity(session.RelayIdentity);
            Assert.NotNull(ks);
            Assert.False(ks!.IsAllowedNow());

            var spRec = materializer.TryGetSession(session.SessionId);
            Assert.NotNull(spRec);
            Assert.Equal(session.ProcessId, spRec!.BrowserProcessId);
            Assert.True(spRec.BrowserStartTicks > 0);
            Assert.True(Directory.Exists(spRec.MaterializedDirectory));

            // 3. 停机后确认：Kill Switch 自动撤销、runtime-sidepanel 临时目录彻底清理。
            Assert.True(await launcher.StopAsync(profile.Id, ct));
            Assert.Null(killSwitches.TryGetByRelayIdentity(session.RelayIdentity));
            Assert.Null(materializer.TryGetSession(session.SessionId));
            Assert.False(Directory.Exists(spRec.MaterializedDirectory));
        }
        finally
        {
            await launcher.StopAllAsync(CancellationToken.None);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (!Directory.Exists(_tempDir))
        {
            return;
        }

        for (var i = 0; i < 10; i++)
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
                return;
            }
            catch (IOException) when (i < 9)
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException) when (i < 9)
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>构造一条已完成的任务记录。</summary>
    /// <param name="profileId">任务所属环境 ID。</param>
    /// <param name="summary">任务结果说明。</param>
    /// <returns>任务记录。</returns>
    private static AgentRun CreateFinishedRun(Guid profileId, string summary) =>
        new(
            Guid.NewGuid(),
            ParentRunId: null,
            profileId,
            ProviderId: null,
            SkillId: null,
            "Side panel goal",
            AgentRunStatus.Completed,
            "test-owner",
            CurrentStep: 3,
            MaxSteps: 10,
            InputTokens: 0,
            OutputTokens: 0,
            summary,
            LastError: null,
            DateTimeOffset.UtcNow.AddMinutes(-1),
            DateTimeOffset.UtcNow);

    /// <summary>定位仓库内静态 Side Panel 扩展目录。</summary>
    /// <returns>扩展目录绝对路径。</returns>
    private static string LocateRepoSidePanelDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++)
        {
            var probe = Path.Combine(dir.FullName, "extensions", "isles-agent-sidepanel");
            if (File.Exists(Path.Combine(probe, "manifest.json")))
            {
                return probe;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate extensions/isles-agent-sidepanel in repository.");
    }

    /// <summary>构造只认指定浏览器进程的物化器，界面语言为英文。</summary>
    /// <param name="hostCtx">宿主安全上下文。</param>
    /// <param name="browserPid">浏览器进程 ID。</param>
    /// <returns>物化器。</returns>
    private SidePanelExtensionMaterializer CreateMaterializer(AgentHostSecurityContext hostCtx, int browserPid) =>
        new(
            new AppPaths(_tempDir),
            hostCtx.CapabilityAuthority,
            hostCtx.HostNonce,
            hostCtx.OwnerId,
            hostCtx.SidePanelPipeName,
            sourceExtensionDirectoryOverride: LocateRepoSidePanelDirectory(),
            processStartTicksReader: static _ => 133800000000000001L,
            ancestryVerifier: (clientPid, expectedPid, _) => clientPid == browserPid && expectedPid == browserPid,
            language: static () => "en-US");

    /// <summary>从 <c>session-config.json</c> 构造客户端 <c>hello</c> 握手帧。</summary>
    /// <param name="cfg">会话配置 JSON 元素。</param>
    /// <returns>握手 JSON 文本。</returns>
    private static string BuildHelloJson(JsonElement cfg)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "hello");
            w.WriteString("profileId", cfg.GetProperty("profileId").GetString());
            w.WriteString("sessionId", cfg.GetProperty("sessionId").GetString());
            w.WriteString("pipeName", cfg.GetProperty("pipeName").GetString());
            w.WriteString("connectionNonce", cfg.GetProperty("connectionNonce").GetString());
            w.WriteString("capabilityToken", cfg.GetProperty("capabilityToken").GetString());
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>由测试逐个发出事件、并决定何时结束的编排器测试桩。</summary>
    private sealed class ManualOrchestrator : IAgentOrchestrator
    {
        /// <summary>获取任务启动信号，结果为发出任务事件的回调。</summary>
        public TaskCompletionSource<Action<AgentUiEvent>> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>获取任务结束信号，结果为最终运行记录。</summary>
        public TaskCompletionSource<AgentRun> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>获取或设置当前仍在等待用户决定的审批。</summary>
        public AgentPendingApproval? PendingApproval { get; set; }

        /// <inheritdoc />
        public Task<AgentRun> RunAsync(
            AgentRunRequest request,
            ICdpSessionHub hub,
            Action<AgentUiEvent>? onEvent = null,
            CancellationToken cancellationToken = default)
        {
            Started.SetResult(onEvent!);
            return Result.Task.WaitAsync(cancellationToken);
        }

        /// <inheritdoc />
        public bool TryApprove(Guid runId, long approvalGeneration) => false;

        /// <inheritdoc />
        public bool TryRejectAndPause(Guid runId, long approvalGeneration, string? guidance = null) => false;

        /// <inheritdoc />
        public bool TryPause(Guid runId) => false;

        /// <inheritdoc />
        public bool TryResume(Guid runId, string? userGuidance = null) => false;

        /// <inheritdoc />
        public bool TryCancel(Guid runId) => false;

        /// <inheritdoc />
        public AgentPendingApproval? GetPendingApproval(Guid runId) => PendingApproval;
    }
}
