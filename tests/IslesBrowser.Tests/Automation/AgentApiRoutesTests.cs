using System.Text;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Settings;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Infrastructure.Transfer;
using Xunit;

namespace IslesBrowser.Tests.Automation;

/// <summary>
/// 验证本地 API 的 <c>/api/v1/agent/*</c> 路由如何取得受控会话：何时自动启动、何时拒绝以及返回什么原因。
/// </summary>
public sealed class AgentApiRoutesTests : IDisposable
{
    private const string BrowserUnavailable = "browser connection unavailable in test";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-agent-api-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证批量任务只在请求要求时才启动未运行的环境，并按请求使用受控无头模式。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentBatch_StoppedProfile_IsLaunchedOnlyWhenRequested()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, launcher, request) = await CreateServerAsync(ct);
        using var ownedServer = server;
        using var ownedLauncher = launcher;
        using var client = new AutomationApiClient(await server.StartAsync(0, mode: "daemon", writeDiscoveryFile: false, ct));

        var withoutLaunch = await client.RunAgentBatchAsync(request, ct);
        var rejected = Assert.Single(withoutLaunch.Workers);
        Assert.Equal(AgentRunStatus.Failed, rejected.Status);
        Assert.Contains("not running", rejected.ErrorMessage, StringComparison.Ordinal);
        Assert.Null(launcher.LastOptions);

        var withLaunch = await client.RunAgentBatchAsync(request with { AutoLaunchIfStopped = true, Headless = true }, ct);
        Assert.NotNull(launcher.LastOptions);
        Assert.True(launcher.LastOptions.AgentControlled);
        Assert.True(launcher.LastOptions.Headless);

        // 测试宿主连不上浏览器，出现这条原因说明会话已通过全部检查。
        Assert.Contains(BrowserUnavailable, Assert.Single(withLaunch.Workers).ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证环境以普通模式运行时，批量任务拒绝接管并说明原因。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentBatch_OrdinarySession_IsRefusedWithClearReason()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, launcher, request) = await CreateServerAsync(ct);
        using var ownedServer = server;
        using var ownedLauncher = launcher;
        launcher.AddOrdinarySession(request.ProfileIds[0]);
        using var client = new AutomationApiClient(await server.StartAsync(0, mode: "daemon", writeDiscoveryFile: false, ct));

        var report = await client.RunAgentBatchAsync(request with { AutoLaunchIfStopped = true }, ct);

        var outcome = Assert.Single(report.Workers);
        Assert.Equal(AgentRunStatus.Failed, outcome.Status);
        Assert.Contains("not running in Agent-controlled mode", outcome.ErrorMessage, StringComparison.Ordinal);
        Assert.Null(launcher.LastOptions);
    }

    /// <summary>
    /// 验证宿主无法提供侧边栏时，带侧边栏的请求直接得到错误，不会先启动浏览器。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SidePanelRequest_OnHostWithoutSidePanel_FailsWithoutStartingTheBrowser()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, launcher, request) = await CreateServerAsync(ct);
        using var ownedServer = server;
        using var ownedLauncher = launcher;
        using var client = new AutomationApiClient(await server.StartAsync(0, mode: "daemon", writeDiscoveryFile: false, ct));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.RunAgentAsync(
            new AutomationApiModels.AgentRunApiRequest
            {
                ProfileId = request.ProfileIds[0],
                ProviderId = request.ProviderId,
                Goal = request.Goal,
                AllowAnyPublic = true,
                AutoLaunchIfStopped = true,
                EnableSidePanel = true,
            },
            ct));

        Assert.Contains("side panel", error.Message, StringComparison.Ordinal);
        Assert.Null(launcher.LastOptions);
    }

    /// <summary>
    /// 验证无界面宿主启动时先收尾上次异常退出留下的任务、清理过期记录与截图，然后才开始处理请求。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task HeadlessHost_OnStart_CleansUpEarlierRunsBeforeServing()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, launcher, _) = await CreateServerAsync(ct);
        using var ownedServer = server;
        using var ownedLauncher = launcher;
        var paths = new AppPaths(_tempDir);
        var repository = new SqliteAgentRepository(new SqliteDatabase(paths));
        var artifacts = new FileAgentArtifactStore(paths);
        var interrupted = CreateRun(AgentRunStatus.Running, DateTimeOffset.UtcNow.AddHours(-1));
        var expired = CreateRun(AgentRunStatus.Completed, DateTimeOffset.UtcNow.AddDays(-40));
        await repository.CreateRunAsync(interrupted, ct);
        await repository.CreateRunAsync(expired, ct);
        var screenshot = await artifacts.SaveArtifactAsync(expired.Id, "screenshots", ".png", new byte[] { 1, 2, 3 }, ct);

        using var client = new AutomationApiClient(await server.StartAsync(0, mode: "daemon", writeDiscoveryFile: false, ct));
        await client.GetHealthAsync(ct);

        Assert.Equal(AgentRunStatus.Failed, (await repository.GetRunAsync(interrupted.Id, ct))!.Status);
        Assert.Null(await repository.GetRunAsync(expired.Id, ct));
        Assert.Null(await artifacts.ReadArtifactAsync(screenshot, ct));
    }

    /// <summary>
    /// 清理测试临时目录。
    /// </summary>
    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
            // 数据库文件可能稍晚才释放，残留的临时目录不影响测试结论。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }

    /// <summary>
    /// 构造一条任务记录。
    /// </summary>
    /// <param name="status">任务状态。</param>
    /// <param name="startedAt">开始时间。</param>
    /// <returns>任务记录。</returns>
    private static AgentRun CreateRun(AgentRunStatus status, DateTimeOffset startedAt) =>
        new(Guid.NewGuid(), null, null, null, null, "Open the page", status, "daemon", 1, 5, 0, 0, null, null, startedAt, null);

    /// <summary>
    /// 建立带一个环境和一个模型的服务端；连接浏览器时固定报 <see cref="BrowserUnavailable"/>。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>未启动的服务端、启动器替身与指向该环境的批量请求。</returns>
    private async Task<(LocalAutomationApiServer Server, AgentLauncher Launcher, AutomationApiModels.AgentBatchApiRequest Request)> CreateServerAsync(CancellationToken ct)
    {
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);
        var protector = new PlainProtector();
        var profiles = new SqliteProfileRepository(db);
        var proxies = new SqliteProxyRepository(db, protector);
        var agentRepository = new SqliteAgentRepository(db);
        var profile = await profiles.CreateAsync(new ProfileDraft("Agent-Route-Profile"), ct);
        var provider = await agentRepository.CreateProviderAsync(
            new AgentProviderDraft("Test model", "openai-compatible", "http://127.0.0.1:11434/v1", "test-model", null, 5, 30),
            ct);

        var killSwitches = new AgentRelayKillSwitchRegistry();
        var launcher = new AgentLauncher(killSwitches);
        var server = new LocalAutomationApiServer(
            profiles,
            proxies,
            new JsonSettingsStore(paths),
            new FixedKernel(),
            launcher,
            new ProfileKeyStore(paths, protector),
            new WorkspaceTransferService(db, protector, profiles, proxies),
            paths,
            killSwitchRegistry: killSwitches,
            agentRepository: agentRepository,
            agentArtifactStore: new FileAgentArtifactStore(paths),
            llmProvider: new UnusedLlmProvider(),
            hubFactory: _ => throw new InvalidOperationException(BrowserUnavailable));
        var request = new AutomationApiModels.AgentBatchApiRequest
        {
            ProfileIds = [profile.Id],
            ProviderId = provider.Id,
            Goal = "Open the page",
            AllowAnyPublic = true,
        };
        return (server, launcher, request);
    }

    /// <summary>不加密的密钥保护器替身。</summary>
    private sealed class PlainProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => Encoding.UTF8.GetBytes(plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] ciphertext) => Encoding.UTF8.GetString(ciphertext);
    }

    /// <summary>固定返回同一内核的定位器替身。</summary>
    private sealed class FixedKernel : IKernelLocator
    {
        /// <inheritdoc />
        public KernelInfo? Locate(string? configuredPath = null) =>
            new("chrome", "159.0.0.0", KernelCodecProfile.Oss, KernelSourceKind.Settings);
    }

    /// <summary>不应被调用的模型客户端替身：这些测试都在模型请求之前结束。</summary>
    private sealed class UnusedLlmProvider : ILlmProvider
    {
        /// <inheritdoc />
        public Task<AgentLlmResponse> CompleteStreamAsync(
            AgentProviderConfig provider,
            IReadOnlyList<AgentChatMessage> messages,
            IReadOnlyList<AgentToolDefinition> exposedTools,
            Action<string>? onTextDelta = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<(bool Ok, string Message)> TestConnectionAsync(AgentProviderConfig provider, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>记录启动选项的启动器替身；与没有侧边栏组件的宿主一样，忽略侧边栏请求。</summary>
    private sealed class AgentLauncher(AgentRelayKillSwitchRegistry killSwitches) : IProfileLauncher
    {
        private readonly Dictionary<Guid, ProfileSessionInfo> _running = [];
        private readonly List<AgentRelayKillSwitch> _created = [];

        /// <inheritdoc />
        public event EventHandler? SessionsChanged
        {
            add { }
            remove { }
        }

        /// <summary>获取最近一次启动使用的选项；从未启动时为空。</summary>
        public ProfileLaunchOptions? LastOptions { get; private set; }

        /// <summary>登记一个以普通模式运行的会话。</summary>
        /// <param name="profileId">环境标识。</param>
        public void AddOrdinarySession(Guid profileId) => _running[profileId] = CreateSession(profileId, relayIdentity: null);

        /// <inheritdoc />
        public IReadOnlyDictionary<Guid, ProfileSessionInfo> GetRunningSessions() => _running;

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
        public Task<ProfileLaunchResult> LaunchAsync(
            BrowserProfile profile,
            KernelInfo kernel,
            AppSettings settings,
            ProfileLaunchOptions? options,
            CancellationToken cancellationToken = default)
        {
            LastOptions = options;
            var killSwitch = new AgentRelayKillSwitch($"relay-{Guid.NewGuid():N}", profile.Id);
            _created.Add(killSwitch);
            killSwitches.Register(killSwitch);
            var session = CreateSession(profile.Id, killSwitch.RelayIdentity);
            _running[profile.Id] = session;
            return Task.FromResult(new ProfileLaunchResult(true, session));
        }

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_running.Remove(profileId));

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, Guid? expectedSessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_running.Remove(profileId));

        /// <inheritdoc />
        public Task<bool> StopAllAsync(CancellationToken cancellationToken = default)
        {
            _running.Clear();
            return Task.FromResult(true);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            foreach (var killSwitch in _created)
            {
                killSwitch.Dispose();
            }
        }

        /// <summary>构造一个带调试地址的会话。</summary>
        /// <param name="profileId">环境标识。</param>
        /// <param name="relayIdentity">受控会话的中继标识；普通会话为空。</param>
        /// <returns>会话信息。</returns>
        private static ProfileSessionInfo CreateSession(Guid profileId, string? relayIdentity) =>
            new(
                profileId,
                4321,
                "159.0.0.0",
                null,
                "198.51.100.10",
                "America/New_York",
                "en-US",
                DateTimeOffset.UtcNow,
                49222,
                "http://127.0.0.1:49222",
                "ws://127.0.0.1:49222/devtools/browser/test",
                SessionId: Guid.NewGuid(),
                IsAgentControlled: relayIdentity is not null,
                RelayIdentity: relayIdentity);
    }
}
