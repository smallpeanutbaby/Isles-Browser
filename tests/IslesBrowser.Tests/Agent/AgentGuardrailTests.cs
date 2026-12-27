using System.Collections.Concurrent;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Environments;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace IslesBrowser.Tests.Agent;

/// <summary>
/// Agent 安全与留痕部件的回归测试：风险规则、工具总闸、审计文件、网络闸门登记、密钥文件与中断任务。
/// </summary>
public sealed class AgentGuardrailTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-guard-{Guid.NewGuid():N}");

    /// <inheritdoc />
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// 回归测试：敏感地址按整个单词判断；商品名里碰巧含有 pay 的页面、登录后跳回结账页的链接都不需要审批。
    /// </summary>
    /// <param name="url">目标地址。</param>
    /// <param name="method">请求方法。</param>
    /// <param name="held">是否应要求审批。</param>
    [Theory]
    [InlineData("https://shop.example/pay", "GET", true)]
    [InlineData("https://shop.example/payments/new", "GET", true)]
    [InlineData("https://shop.example/payload-viewer", "GET", false)]
    [InlineData("https://shop.example/submitted-photos", "GET", false)]
    [InlineData("https://shop.example/login?next=/checkout", "GET", false)]
    [InlineData("https://shop.example/api?action=/checkout", "POST", true)]
    public void RiskPolicyTable_MatchesWholePathWords(string url, string method, bool held)
    {
        var result = RiskPolicyTable.CreateDefault().EvaluatePostNavigation(CreateRequest(url, method));

        Assert.Equal(held, result.RequiresHoldAndApproval);
    }

    /// <summary>
    /// 回归测试：已批准的结账页面加载自己的脚本和图片时不再逐个审批，但地址仍受允许域名约束。
    /// </summary>
    /// <param name="url">资源地址。</param>
    /// <param name="blocked">是否应被挡住。</param>
    [Theory]
    [InlineData("https://shop.example/checkout/app.js", false)]
    [InlineData("https://ads.example/checkout/app.js", true)]
    public void RiskPolicyTable_PageAssets_OnlyCheckDestination(string url, bool blocked)
    {
        var result = RiskPolicyTable.CreateDefault().EvaluatePostNavigation(CreateRequest(url, "GET") with { IsPageAsset = true });

        Assert.False(result.RequiresHoldAndApproval);
        Assert.Equal(blocked, result.HardBlocked);
    }

    /// <summary>
    /// 回归测试：网页附带的资源不写进审计，页面跳转与提交才写，否则真正要查的记录会被淹没。
    /// </summary>
    /// <param name="method">请求方法。</param>
    /// <param name="mainFrame">是否为页面跳转。</param>
    /// <param name="expectedRecords">期望的审计条数。</param>
    [Theory]
    [InlineData("GET", false, 0)]
    [InlineData("GET", true, 1)]
    [InlineData("POST", false, 1)]
    public void BrowserToolRuntime_AuditsOnlyMeaningfulRequests(string method, bool mainFrame, int expectedRecords)
    {
        var audit = new InMemoryAgentAuditSink();
        using var authority = new HmacAgentCapabilityAuthority("host", "owner");
        var runtime = CreateRuntime(authority, new InMemoryProfileActionLeaseCoordinator(), audit);
        var request = CreateToolRequest("network_fetch_recheck", null, null, Guid.NewGuid(), agentMode: true, url: null);

        var result = runtime.EvaluatePostNavigationRecheck(request, CreateRequest("https://shop.example/data", method) with { IsMainFrameNavigation = mainFrame });

        Assert.True(result.Succeeded);
        Assert.Equal(expectedRecords, audit.GetRecent().Count);
    }

    /// <summary>
    /// 回归测试：用户自己启动的普通环境可以打开本机与局域网页面；Agent 使用的环境仍然不行。
    /// </summary>
    /// <param name="agentControlled">是否为 Agent 使用的环境。</param>
    /// <param name="url">目标地址。</param>
    /// <param name="allowed">是否应放行。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData(false, "http://localhost:3000/", true)]
    [InlineData(false, "http://192.168.1.1/", true)]
    [InlineData(false, "file:///etc/hosts", false)]
    [InlineData(true, "http://localhost:3000/", false)]
    public async Task BrowserToolRuntime_OrdinarySessions_MayOpenLocalPages(bool agentControlled, string url, bool allowed)
    {
        var ct = TestContext.Current.CancellationToken;
        using var authority = new HmacAgentCapabilityAuthority("host", "owner");
        var leases = new InMemoryProfileActionLeaseCoordinator();
        var runtime = CreateRuntime(authority, leases, new InMemoryAgentAuditSink());
        var profileId = Guid.NewGuid();
        using var killSwitch = new AgentRelayKillSwitch("relay", profileId);
        killSwitch.RenewHeartbeat(TimeSpan.FromSeconds(20));
        runtime.RegisterKillSwitch(killSwitch);
        var lease = (await leases.TryAcquireAsync(profileId, "session", "test", TimeSpan.FromSeconds(1), ct)).Lease;
        var request = CreateToolRequest("navigate", authority, lease, profileId, agentMode: false, url) with { IsAgentControlledSession = agentControlled };

        var result = await runtime.ExecuteAsync(request, static _ => Task.FromResult("opened"), ct);

        Assert.True(allowed == result.Succeeded, result.ErrorCode);
    }

    /// <summary>
    /// 回归测试：只读工具不带租约也能直接调用，不必等正在进行的操作；会改动页面的工具仍然必须持有租约。
    /// </summary>
    /// <param name="toolName">工具名。</param>
    /// <param name="allowed">是否应放行。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("list_tabs", true)]
    [InlineData("scroll", false)]
    public async Task BrowserToolRuntime_ReadOnlyTools_DoNotNeedLease(string toolName, bool allowed)
    {
        var ct = TestContext.Current.CancellationToken;
        using var authority = new HmacAgentCapabilityAuthority("host", "owner");
        var runtime = CreateRuntime(authority, new InMemoryProfileActionLeaseCoordinator(), new InMemoryAgentAuditSink());
        var request = CreateToolRequest(toolName, authority, null, Guid.NewGuid(), agentMode: false, url: null) with { IsAgentControlledSession = false };

        var result = await runtime.ExecuteAsync(request, static _ => Task.FromResult("done"), ct);

        Assert.True(allowed == result.Succeeded, result.ErrorCode);
    }

    /// <summary>
    /// 回归测试：审计写入磁盘，重启后仍可查阅；明细先脱敏，损坏的行跳过，只返回要求的最近几条。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task FileAgentAuditSink_SurvivesRestart_AndRedacts()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        Assert.Empty(FileAgentAuditSink.ReadRecent(paths, 10));

        var sink = new FileAgentAuditSink(paths);
        sink.Record(CreateAuditRecord(1, "first"));
        sink.Record(CreateAuditRecord(2, "Authorization: Bearer sk-live-abcdefghijklmnop1234"));
        await File.AppendAllTextAsync(Assert.Single(Directory.GetFiles(paths.LogsDirectory, "agent-audit*")), "{\"broken\n", ct);
        new FileAgentAuditSink(paths).Record(CreateAuditRecord(3, "after restart"));

        var recent = FileAgentAuditSink.ReadRecent(paths, 2);

        Assert.Equal([2, 3], recent.Select(static r => r.StepIndex));
        Assert.DoesNotContain("abcdefghijklmnop", recent[0].RedactedDetail, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：环境每次启动都会换新的中继标识，登记新的闸门时移除旧的，其他环境不受影响。
    /// </summary>
    [Fact]
    public void KillSwitches_OfPreviousSessions_AreReplaced()
    {
        var profileId = Guid.NewGuid();
        using var old = new AgentRelayKillSwitch("relay-1", profileId);
        using var current = new AgentRelayKillSwitch("relay-2", profileId);
        using var other = new AgentRelayKillSwitch("relay-3", Guid.NewGuid());
        var switches = new ConcurrentDictionary<string, AgentRelayKillSwitch>(StringComparer.Ordinal);

        AgentRelayKillSwitchRegistry.ReplaceForProfile(switches, old);
        AgentRelayKillSwitchRegistry.ReplaceForProfile(switches, other);
        AgentRelayKillSwitchRegistry.ReplaceForProfile(switches, current);

        Assert.Equal(["relay-2", "relay-3"], switches.Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// 回归测试：密钥文件损坏时，读取会说明原因；重新保存密钥即可恢复，损坏的文件改名保留。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task FileAgentSecretStore_DamagedFile_CanBeReplaced()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var store = new FileAgentSecretStore(paths, PlatformSecretProtectorFactory.Create(paths));
        var lost = await store.StoreAsync("sk-old-key-0123456789", ct);
        await File.WriteAllBytesAsync(store.StoreFilePath, new byte[64], ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(lost, ct));
        Assert.Contains("Enter the API key again", error.Message, StringComparison.Ordinal);

        var saved = await store.StoreAsync("sk-new-key-0123456789", ct);
        Assert.Equal("sk-new-key-0123456789", await store.ReadAsync(saved, ct));
        Assert.Null(await store.ReadAsync(lost, ct));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(store.StoreFilePath)!, "*.unreadable-*"));
    }

    /// <summary>
    /// 回归测试：另一个进程正在保存密钥时启动，不会删掉它的临时文件；没有人占用时才清理残留。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task FileAgentSecretStore_StartingWhileAnotherProcessSaves_KeepsItsTempFile()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var directory = Directory.CreateDirectory(Path.Combine(paths.DataDirectory, "secrets")).FullName;
        var tempFile = Path.Combine(directory, "agent-secrets.bin.inflight.tmp");
        await File.WriteAllTextAsync(tempFile, "in flight", ct);

        await using (new FileStream(Path.Combine(directory, "agent-secrets.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            _ = new FileAgentSecretStore(paths, PlatformSecretProtectorFactory.Create(paths));
            Assert.True(File.Exists(tempFile));
        }

        _ = new FileAgentSecretStore(paths, PlatformSecretProtectorFactory.Create(paths));
        Assert.False(File.Exists(tempFile));
    }

    /// <summary>
    /// 回归测试：上次程序退出时没跑完的任务标记为失败，不会永远显示“运行中”；已结束的任务不变。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task MarkInterruptedRuns_FailsUnfinishedRunsOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        var db = new SqliteDatabase(new AppPaths(_tempDir));
        await db.InitializeAsync(ct);
        var profile = await new SqliteProfileRepository(db).CreateAsync(new ProfileDraft("Interrupted"), ct);
        var repo = new SqliteAgentRepository(db);
        var ids = new Dictionary<AgentRunStatus, Guid>();
        foreach (var status in Enum.GetValues<AgentRunStatus>())
        {
            ids[status] = Guid.NewGuid();
            await repo.CreateRunAsync(new AgentRun(ids[status], null, profile.Id, null, null, "Goal", status, "desktop", 1, 10, 0, 0, null, null, DateTimeOffset.UtcNow, null), ct);
        }

        AgentRunStatus[] unfinished = [AgentRunStatus.Queued, AgentRunStatus.Running, AgentRunStatus.WaitingApproval, AgentRunStatus.Paused];
        Assert.Equal(unfinished.Length, await repo.MarkInterruptedRunsAsync(ct));

        foreach (var (status, id) in ids)
        {
            var stored = await repo.GetRunAsync(id, ct);
            Assert.Equal(unfinished.Contains(status) ? AgentRunStatus.Failed : status, stored!.Status);
        }
    }

    /// <summary>构造网页发出的请求。</summary>
    /// <param name="url">目标地址。</param>
    /// <param name="method">请求方法。</param>
    /// <returns>网络复核请求。</returns>
    private static PostNavigationCheckRequest CreateRequest(string url, string method) => new(
        "https://shop.example",
        url,
        method,
        IsMainFrameNavigation: true,
        IsDownload: false,
        AllowedDomainSet.ParseStrict(["shop.example"]));

    /// <summary>构造工具总闸。</summary>
    /// <param name="authority">能力令牌权威。</param>
    /// <param name="leases">租约协调器。</param>
    /// <param name="audit">审计接收器。</param>
    /// <returns>工具总闸。</returns>
    private static BrowserToolRuntime CreateRuntime(HmacAgentCapabilityAuthority authority, InMemoryProfileActionLeaseCoordinator leases, InMemoryAgentAuditSink audit) =>
        new(authority, leases, new InMemoryApprovalGrantStore(), RiskPolicyTable.CreateDefault(), audit);

    /// <summary>构造一次工具调用请求。</summary>
    /// <param name="toolName">工具名。</param>
    /// <param name="authority">用来签发令牌的权威；为空时不带令牌。</param>
    /// <param name="lease">动作租约。</param>
    /// <param name="profileId">环境 ID。</param>
    /// <param name="agentMode">是否由 Agent 任务调用。</param>
    /// <param name="url">导航地址。</param>
    /// <returns>工具调用请求。</returns>
    private static AgentToolExecutionRequest CreateToolRequest(
        string toolName,
        HmacAgentCapabilityAuthority? authority,
        ProfileActionLease? lease,
        Guid profileId,
        bool agentMode,
        string? url)
    {
        var token = authority?.Issue(new AgentCapabilityClaims(
            "tok",
            AgentToolManifest.CurrentVersion,
            AgentToolTier.Tier2ApprovalRequired,
            profileId,
            1,
            "relay",
            "host",
            "owner",
            AgentCapabilityAudience.AgentRuntime,
            "conn",
            InteractiveAuthorized: false,
            DateTimeOffset.UtcNow.AddSeconds(-5),
            DateTimeOffset.UtcNow.AddMinutes(5)));
        return new AgentToolExecutionRequest(
            Guid.NewGuid(),
            1,
            toolName,
            "{}",
            token,
            AgentCapabilityAudience.AgentRuntime,
            "conn",
            agentMode,
            profileId,
            "session",
            IsAgentControlledSession: true,
            SessionGeneration: 1,
            RelayIdentity: "relay",
            TargetId: "t1",
            InitialUrl: "https://shop.example/",
            RefId: null,
            DocumentEpoch: 1,
            TargetAccessibleName: null,
            TargetRole: null,
            FormActionUrl: null,
            NavigationUrl: url,
            AllowedDomainSet.ParseStrict(["shop.example"]),
            lease);
    }

    /// <summary>构造一条审计记录。</summary>
    /// <param name="step">步号。</param>
    /// <param name="detail">明细。</param>
    /// <returns>审计记录。</returns>
    private static AgentAuditRecord CreateAuditRecord(int step, string detail) => new(
        DateTimeOffset.UtcNow,
        Guid.NewGuid(),
        step,
        Guid.NewGuid(),
        AgentCapabilityAudience.AgentRuntime,
        "owner",
        "click",
        AgentToolTier.Tier1Interaction,
        "allowed",
        null,
        [],
        detail);
}
