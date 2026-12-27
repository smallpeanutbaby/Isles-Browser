using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Storage;
using Xunit;

namespace IslesBrowser.Tests.Agent;

/// <summary>
/// Phase 4 受限 Subagent 多环境并行协调器（<c>depth = 1</c>、独立预算/失败隔离、动态降级、统一审批队列与 JSON/CSV/MD 导出）
/// 以及 <c>automation_schedules</c> 跨进程 SQLite <c>BEGIN IMMEDIATE</c> 原子 <c>claim</c>、心跳续租与崩溃超时恢复测试。
/// </summary>
public sealed class Phase4CoordinatorAndScheduleTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-p4-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证 <see cref="MultiProfileCoordinator"/>：
    /// 1) 严格 <c>depth = 1</c> 且重复传入的 ProfileId 自动去重（单环境并发度恒为 1）；
    /// 2) 3 个隔离环境并行执行：环境 1 正常完成、环境 2 经统一审批队列放行后完成、环境 3 触发 HTTP 429 背压失败导致动态并发降级至 1 且不连累兄弟环境；
    /// 3) 导出 JSON（NativeAOT 源生成）、CSV（中和 <c>=</c> 公式注入）与 Markdown 表格均准确无敏感泄露。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task MultiProfileCoordinator_IsolatesWorkers_AggregatesApprovals_DegradesOn429_AndExportsSafely()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var profileRepo = new SqliteProfileRepository(db);
        var p1 = await profileRepo.CreateAsync(new ProfileDraft("Store-US-01"), ct);
        var p2 = await profileRepo.CreateAsync(new ProfileDraft("Store-EU-02"), ct);
        var p3 = await profileRepo.CreateAsync(new ProfileDraft("Store-JP-03"), ct);

        var agentRepo = new SqliteAgentRepository(db);
        var provider = await agentRepo.CreateProviderAsync(
            new AgentProviderDraft("BatchModel", "openai-compatible", "https://api.example.test/v1", "gpt-batch", null, 10, 30),
            ct);

        var approvalSeen = new TaskCompletionSource<AgentPendingApproval>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeOrchestrator = new FakeWorkerOrchestrator(p1.Id, p2.Id, p3.Id, approvalSeen);
        var coordinator = new MultiProfileCoordinator(fakeOrchestrator, agentRepo);

        var batchTask = coordinator.RunBatchAsync(
            new MultiProfileBatchRequest(
                [p1.Id, p2.Id, p1.Id, p3.Id], // 刻意重复 p1.Id 以验证严格去重
                provider,
                "Audit storefront stock",
                AllowedDomainSet.ParseStrict(["shop.example"]),
                MaxConcurrency: 3,
                MaxStepsPerProfile: 8,
                MaxTokensPerProfile: 10_000,
                OwnerId: "test-coord"),
            (parentRunId, profileId, _) =>
            {
                var req = new AgentRunRequest(
                    profileId,
                    Guid.NewGuid().ToString("D"),
                    1,
                    $"relay-{profileId:N}",
                    IsAgentControlledSession: true,
                    provider,
                    "Audit storefront stock",
                    AllowedDomainSet.ParseStrict(["shop.example"]),
                    "tok-placeholder",
                    AgentCapabilityAudience.AgentRuntime,
                    "nonce-1",
                    ParentRunId: parentRunId);
                return Task.FromResult<(AgentRunRequest, ICdpSessionHub, IAsyncDisposable?)>((req, new DummyHub(), null));
            },
            cancellationToken: ct);

        // 等待环境 2 挂入统一审批队列，通过 Coordinator 统一审批接口批准后继续。
        var pending = await approvalSeen.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(p2.Id, pending.ProfileId);
        Assert.Single(coordinator.GetUnifiedPendingApprovals());

        // 错代次必须拒绝。
        Assert.False(coordinator.TryApproveWorker(pending.RunId, pending.ApprovalGeneration + 99));
        // 正确代次批准放行。
        Assert.True(coordinator.TryApproveWorker(pending.RunId, pending.ApprovalGeneration));

        var report = await batchTask.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal(1, report.Depth);
        Assert.Equal(3, report.Workers.Count); // 去重后恰好 3 个独立环境
        Assert.Equal(2, report.SucceededCount);
        Assert.Equal(1, report.FailedCount);
        Assert.True(report.DegradedDueToBackpressure);
        Assert.Equal(1, report.FinalEffectiveConcurrency);

        // 验证数据库中的父运行与子运行关系（depth=1）。
        var parentInDb = await agentRepo.GetRunAsync(report.CoordinatorRunId, ct);
        Assert.NotNull(parentInDb);
        Assert.Equal(AgentRunStatus.Failed, parentInDb!.Status); // 有环境没跑完，整批就不能算成功
        Assert.Contains("1 of 3", parentInDb.LastError, StringComparison.Ordinal);
        Assert.Equal(310, parentInDb.InputTokens);
        Assert.Equal(170, parentInDb.OutputTokens);

        // 验证 JSON / CSV（含公式注入中和）/ Markdown 导出。
        var json = report.ToJson();
        Assert.Contains(report.CoordinatorRunId.ToString("D"), json, StringComparison.Ordinal);

        var csv = report.ToCsv();
        Assert.Contains("\"'=HYPERLINK(\"\"http://evil\"\")\"", csv, StringComparison.Ordinal);

        var md = report.ToMarkdown();
        Assert.Contains("| Profile | Status |", md, StringComparison.Ordinal);
        Assert.Contains(p1.Id.ToString("D"), md, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：取消批量任务时照样返回报告，已完成的环境保留结果，其余记为已取消，父任务写回“已取消”而不是一直显示运行中。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task MultiProfileCoordinator_Cancelled_KeepsFinishedResults()
    {
        var ct = TestContext.Current.CancellationToken;
        var db = new SqliteDatabase(new AppPaths(_tempDir));
        await db.InitializeAsync(ct);
        var agentRepo = new SqliteAgentRepository(db);
        var provider = await agentRepo.CreateProviderAsync(new AgentProviderDraft("BatchModel", "openai-compatible", "https://api.example.test/v1", "gpt-batch", null, 10, 30), ct);
        var (done, waiting, queued) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var approvalSeen = new TaskCompletionSource<AgentPendingApproval>(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new MultiProfileCoordinator(new FakeWorkerOrchestrator(done, waiting, queued, approvalSeen), agentRepo);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var batchTask = coordinator.RunBatchAsync(
            new MultiProfileBatchRequest([done, waiting, queued], provider, "Audit stock", AllowedDomainSet.ParseStrict(["shop.example"]), MaxConcurrency: 1),
            (parentRunId, profileId, _) => Task.FromResult<(AgentRunRequest, ICdpSessionHub, IAsyncDisposable?)>((
                new AgentRunRequest(
                    profileId,
                    "session",
                    1,
                    "relay",
                    IsAgentControlledSession: true,
                    provider,
                    "Audit stock",
                    AllowedDomainSet.ParseStrict(["shop.example"]),
                    "tok-placeholder",
                    AgentCapabilityAudience.AgentRuntime,
                    "nonce",
                    ParentRunId: parentRunId),
                new DummyHub(),
                null)),
            cancellationToken: cts.Token);
        await approvalSeen.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await cts.CancelAsync();
        var report = await batchTask.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal([AgentRunStatus.Completed, AgentRunStatus.Cancelled, AgentRunStatus.Cancelled], report.Workers.Select(static w => w.Status));
        Assert.Empty(coordinator.GetUnifiedPendingApprovals());
        Assert.Equal(AgentRunStatus.Cancelled, (await agentRepo.GetRunAsync(report.CoordinatorRunId, ct))!.Status);
    }

    /// <summary>
    /// 验证 <see cref="SqliteAutomationScheduleRepository"/> 与 <see cref="AutomationScheduleBackgroundRunner"/> 的跨进程 SQLite
    /// <c>BEGIN IMMEDIATE</c> 原子 <c>claim</c>、心跳续租与崩溃超时接管：
    /// 1) 两个独立调度器实例并发争抢同一到期定时任务 -> 全程仅执行 1 次；
    /// 2) 进程 A 抢占租约后模拟崩溃不释放：租约未过期前进程 B 无法抢占；租约过期后进程 B 原子接管并分配新令牌，
    /// 进程 A 迟到的旧令牌释放请求绝不能破坏进程 B 的有效租约。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SqliteScheduleClaim_PreventsDualInstanceDuplicateRun_AndRecoversAfterCrashTtl()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var dbA = new SqliteDatabase(paths);
        await dbA.InitializeAsync(ct);

        var repoA = new SqliteAutomationScheduleRepository(dbA);
        var repoB = new SqliteAutomationScheduleRepository(new SqliteDatabase(paths));

        var created = await repoA.CreateAsync(
            new AutomationScheduleDraft("Hourly-Sync", Path.Combine(_tempDir, "sync.mjs"), null, null, 1, true, true),
            ct);

        // 1. 两个独立调度器同时触发到期扫描 -> 仅允许一个胜出执行！
        var execCount = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeTaskRunner = new CountingScheduleTaskRunner(
            async () =>
            {
                Interlocked.Increment(ref execCount);
                entered.TrySetResult();
                await release.Task.ConfigureAwait(false);
                return (true, 0, "ok");
            });

        using var runnerA = new AutomationScheduleBackgroundRunner(repoA, fakeTaskRunner, ownerId: "proc-A", claimLeaseDuration: TimeSpan.FromSeconds(10));
        using var runnerB = new AutomationScheduleBackgroundRunner(repoB, fakeTaskRunner, ownerId: "proc-B", claimLeaseDuration: TimeSpan.FromSeconds(10));

        var dueTime = created.CreatedAt.AddMinutes(5);
        var tA = runnerA.ExecuteDueSchedulesOnceAsync(dueTime, ct);
        var tB = runnerB.ExecuteDueSchedulesOnceAsync(dueTime, ct);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await Task.Delay(80, ct);
        release.SetResult();

        var counts = await Task.WhenAll(tA, tB);
        Assert.Equal(1, counts[0] + counts[1]);
        Assert.Equal(1, Volatile.Read(ref execCount));

        // 2. 模拟崩溃与 TTL 过期原子接管 + 旧令牌防误释放。
        var t0 = DateTimeOffset.UtcNow;
        var claimA = await repoA.TryClaimScheduleAsync(created.Id, "crashed-proc-A", TimeSpan.FromMilliseconds(150), t0, requireEnabled: true, ct);
        Assert.NotNull(claimA);

        // 未过期前 proc-B 必须抢占失败。
        var blockedB = await repoB.TryClaimScheduleAsync(created.Id, "proc-B", TimeSpan.FromSeconds(30), t0.AddMilliseconds(50), requireEnabled: true, ct);
        Assert.Null(blockedB);

        // TTL 过期后 proc-B 原子接管并拿到全新令牌。
        var takeoverB = await repoB.TryClaimScheduleAsync(created.Id, "proc-B", TimeSpan.FromSeconds(30), t0.AddMilliseconds(300), requireEnabled: true, ct);
        Assert.NotNull(takeoverB);
        Assert.NotEqual(claimA!.ClaimToken, takeoverB!.ClaimToken);

        // 崩溃恢复后迟到的 proc-A 尝试续租或释放旧令牌 -> 必须失败且不影响 proc-B 租约！
        Assert.False(await repoA.RenewClaimHeartbeatAsync(created.Id, claimA.ClaimToken, TimeSpan.FromSeconds(30), t0.AddMilliseconds(350), ct));
        Assert.False(await repoA.ReleaseClaimAsync(created.Id, claimA.ClaimToken, ct));

        // proc-B 持有有效令牌可正常续租与释放，且 claim_heartbeat_at 已写入。
        Assert.True(await repoB.RenewClaimHeartbeatAsync(created.Id, takeoverB.ClaimToken, TimeSpan.FromSeconds(60), t0.AddMilliseconds(400), ct));
        await using (var verifyConn = await dbA.OpenConnectionAsync(ct))
        await using (var verifyCmd = verifyConn.CreateCommand())
        {
            verifyCmd.CommandText = "SELECT claim_heartbeat_at FROM automation_schedules WHERE id = $id;";
            verifyCmd.Parameters.AddWithValue("$id", created.Id.ToString("D"));
            var hb = verifyCmd.ExecuteScalar() as string;
            Assert.False(string.IsNullOrWhiteSpace(hb));
        }

        Assert.True(await repoB.ReleaseClaimAsync(created.Id, takeoverB.ClaimToken, ct));
    }

    /// <summary>
    /// P1-4 回归测试：任务执行期间一旦心跳续租返回 <see langword="false"/>（如租约被另一进程接管），
    /// 调度器必须立即取消执行令牌终止运行中任务，不得报告成功，也不得释放新持有者的租约。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AutomationScheduleBackgroundRunner_AbortsExecutionImmediatelyWhenHeartbeatRenewalFails()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var realRepo = new SqliteAutomationScheduleRepository(db);
        var created = await realRepo.CreateAsync(
            new AutomationScheduleDraft("Lease-Loss-Guard", Path.Combine(_tempDir, "long.mjs"), null, null, 1, true, true),
            ct);

        var releaseCalled = 0;
        var repoWithFailingHeartbeat = new HeartbeatLosingScheduleRepository(realRepo, () => Interlocked.Increment(ref releaseCalled));

        var cancellationObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var longRunner = new CancellableScheduleTaskRunner(async runCt =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), runCt).ConfigureAwait(false);
                cancellationObserved.TrySetResult(false);
                return (true, 0, "should-not-finish");
            }
            catch (OperationCanceledException)
            {
                cancellationObserved.TrySetResult(true);
                throw;
            }
        });

        using var bg = new AutomationScheduleBackgroundRunner(
            repoWithFailingHeartbeat,
            longRunner,
            ownerId: "proc-old",
            claimLeaseDuration: TimeSpan.FromMilliseconds(150));

        var (ok, exitCode, summary) = await bg.RunScheduleNowAsync(created, ct);
        Assert.True(await cancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(5), ct));
        Assert.False(ok);
        Assert.NotEqual(0, exitCode);
        Assert.Contains("lost", summary, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, Volatile.Read(ref releaseCalled));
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
        }
    }

    /// <summary>可编程单环境 Worker 编排器测试桩（模拟成功、高危审批挂起与 429 背压失败）。</summary>
    private sealed class FakeWorkerOrchestrator(
        Guid p1Id,
        Guid p2Id,
        Guid p3Id,
        TaskCompletionSource<AgentPendingApproval> approvalSeen) : IAgentOrchestrator
    {
        private readonly TaskCompletionSource<bool> _p2ApprovalGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Guid _p2RunId;

        /// <inheritdoc />
        public async Task<AgentRun> RunAsync(
            AgentRunRequest request,
            ICdpSessionHub hub,
            Action<AgentUiEvent>? onEvent = null,
            CancellationToken cancellationToken = default)
        {
            _ = hub;
            var runId = Guid.NewGuid();
            var started = DateTimeOffset.UtcNow;

            if (request.ProfileId == p1Id)
            {
                return new AgentRun(
                    runId,
                    request.ParentRunId,
                    request.ProfileId,
                    request.Provider.Id,
                    request.SkillId,
                    request.Goal,
                    AgentRunStatus.Completed,
                    request.OwnerId,
                    2,
                    request.MaxSteps ?? 10,
                    120,
                    80,
                    "=HYPERLINK(\"http://evil\")", // 测试 CSV 公式注入中和
                    null,
                    started,
                    DateTimeOffset.UtcNow);
            }

            if (request.ProfileId == p2Id)
            {
                _p2RunId = runId;
                var pending = new AgentPendingApproval(
                    runId,
                    request.ProfileId,
                    1,
                    ApprovalGeneration: 7,
                    IsPostNavigationHold: false,
                    ToolName: "click_ref",
                    ActionHash: "hash-p2",
                    InitialOrigin: "https://shop.example",
                    InitialUrl: "https://shop.example/orders",
                    RefId: "g1:e2",
                    DocumentEpoch: 1,
                    TargetDescription: "Export report",
                    DestinationUrl: null,
                    HttpMethod: null,
                    AgentToolTier.Tier2ApprovalRequired,
                    ["confirm_export"],
                    "Requires unified approval.",
                    DateTimeOffset.UtcNow);
                onEvent?.Invoke(new AgentUiEvent(runId, request.ProfileId, "approval", AgentRunStatus.WaitingApproval, 1, PendingApproval: pending));
                approvalSeen.TrySetResult(pending);

                var approved = await _p2ApprovalGate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                return new AgentRun(
                    runId,
                    request.ParentRunId,
                    request.ProfileId,
                    request.Provider.Id,
                    request.SkillId,
                    request.Goal,
                    approved ? AgentRunStatus.Completed : AgentRunStatus.Paused,
                    request.OwnerId,
                    3,
                    request.MaxSteps ?? 10,
                    150,
                    90,
                    approved ? "Approved and exported" : "Rejected",
                    null,
                    started,
                    DateTimeOffset.UtcNow);
            }

            if (request.ProfileId == p3Id)
            {
                return new AgentRun(
                    runId,
                    request.ParentRunId,
                    request.ProfileId,
                    request.Provider.Id,
                    request.SkillId,
                    request.Goal,
                    AgentRunStatus.Failed,
                    request.OwnerId,
                    1,
                    request.MaxSteps ?? 10,
                    40,
                    0,
                    null,
                    "HTTP 429 rate limit exceeded from upstream provider",
                    started,
                    DateTimeOffset.UtcNow);
            }

            throw new InvalidOperationException("Unexpected profile.");
        }

        /// <inheritdoc />
        public bool TryApprove(Guid runId, long approvalGeneration)
        {
            if (runId == _p2RunId && approvalGeneration == 7)
            {
                _p2ApprovalGate.TrySetResult(true);
                return true;
            }

            return false;
        }

        /// <inheritdoc />
        public bool TryRejectAndPause(Guid runId, long approvalGeneration, string? guidance = null)
        {
            _ = guidance;
            if (runId == _p2RunId && approvalGeneration == 7)
            {
                _p2ApprovalGate.TrySetResult(false);
                return true;
            }

            return false;
        }

        /// <inheritdoc />
        public bool TryPause(Guid runId) => false;

        /// <inheritdoc />
        public bool TryResume(Guid runId, string? userGuidance = null) => false;

        /// <inheritdoc />
        public bool TryCancel(Guid runId) => false;

        /// <inheritdoc />
        public AgentPendingApproval? GetPendingApproval(Guid runId) => null;
    }

    /// <summary>最小空操作 CDP Hub 桩（供 Coordinator 编排与侧边栏任务状态单测）。</summary>
    internal sealed class DummyHub : ICdpSessionHub
    {
        /// <inheritdoc />
        public CdpHubConnectionState State => CdpHubConnectionState.Connected;

        /// <inheritdoc />
        public long DocumentEpoch => 1;

        /// <inheritdoc />
        public CdpCapabilitiesSnapshot? Capabilities => new("159.0", true, true, true, []);

        /// <inheritdoc />
        public PendingJsDialog? PendingDialog => null;

        /// <inheritdoc />
        public Task ConnectAsync(string browserWebSocketUrl, CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public Task<bool> ReconnectAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        /// <inheritdoc />
        public Task<JsonElement> SendCommandAsync(string? targetSessionId, string method, JsonElement? parameters = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(JsonDocument.Parse("{}").RootElement.Clone());

        /// <inheritdoc />
        public Task<SemanticPageSnapshot> CaptureSemanticSnapshotAsync(string? targetId = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<SemanticSnapshotElement> ClickRefAsync(string refId, bool doubleClick = false, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<SemanticSnapshotElement> HoverRefAsync(string refId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<SemanticSnapshotElement> TypeRefAsync(string refId, string text, bool clearFirst = false, bool pressEnter = false, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<SemanticSnapshotElement> SelectOptionRefAsync(string refId, string value, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task PressKeyAsync(string key, string? targetId = null, CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public Task ScrollAsync(double deltaX, double deltaY, string? targetId = null, CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public Task<string> NavigateAsync(string url, string? targetId = null, CancellationToken cancellationToken = default) => Task.FromResult("f1");

        /// <inheritdoc />
        public Task NavigateHistoryAsync(bool reload, string? targetId = null, CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public Task<IReadOnlyList<CdpTargetInfo>> ListTabsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<CdpTargetInfo>>([]);

        /// <inheritdoc />
        public Task<string> NewTabAsync(string url = "about:blank", CancellationToken cancellationToken = default) => Task.FromResult("t2");

        /// <inheritdoc />
        public Task SwitchTabAsync(string targetId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public Task<bool> CloseTabAsync(string targetId, CancellationToken cancellationToken = default) => Task.FromResult(true);

        /// <inheritdoc />
        public Task HandleDialogAsync(bool accept, string? promptText = null, CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public Task<byte[]> CaptureScreenshotBytesAsync(bool fullPage = false, string? targetId = null, CancellationToken cancellationToken = default) => Task.FromResult<byte[]>([]);

        /// <inheritdoc />
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>可计数异步定时任务执行器桩。</summary>
    private sealed class CountingScheduleTaskRunner(Func<Task<(bool Succeeded, int ExitCode, string Summary)>> onRun) : IAutomationTaskRunner
    {
        /// <inheritdoc />
        public Task<(bool Succeeded, int ExitCode, string Summary)> RunScheduleAsync(AutomationSchedule schedule, CancellationToken cancellationToken = default)
        {
            _ = schedule;
            _ = cancellationToken;
            return onRun();
        }

        /// <inheritdoc />
        public Task<(bool Succeeded, int ExitCode, string Summary)> RunScriptForProfileAsync(string scriptPath, Guid profileId, bool headless = true, CancellationToken cancellationToken = default) =>
            Task.FromResult((true, 0, "ok"));
    }

    /// <summary>可观察取消令牌的任务执行器桩。</summary>
    private sealed class CancellableScheduleTaskRunner(Func<CancellationToken, Task<(bool Succeeded, int ExitCode, string Summary)>> onRun) : IAutomationTaskRunner
    {
        /// <inheritdoc />
        public Task<(bool Succeeded, int ExitCode, string Summary)> RunScheduleAsync(AutomationSchedule schedule, CancellationToken cancellationToken = default)
        {
            _ = schedule;
            return onRun(cancellationToken);
        }

        /// <inheritdoc />
        public Task<(bool Succeeded, int ExitCode, string Summary)> RunScriptForProfileAsync(string scriptPath, Guid profileId, bool headless = true, CancellationToken cancellationToken = default) =>
            Task.FromResult((true, 0, "ok"));
    }

    /// <summary>模拟心跳续租返回 <see langword="false"/>（租约丢失）的定时任务仓储包装器。</summary>
    private sealed class HeartbeatLosingScheduleRepository(IAutomationScheduleRepository inner, Action onRelease) : IAutomationScheduleRepository
    {
        /// <inheritdoc />
        public Task<IReadOnlyList<AutomationSchedule>> ListAsync(CancellationToken cancellationToken = default) => inner.ListAsync(cancellationToken);

        /// <inheritdoc />
        public Task<AutomationSchedule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => inner.GetByIdAsync(id, cancellationToken);

        /// <inheritdoc />
        public Task<AutomationSchedule> CreateAsync(AutomationScheduleDraft draft, CancellationToken cancellationToken = default) => inner.CreateAsync(draft, cancellationToken);

        /// <inheritdoc />
        public Task<AutomationSchedule> UpdateAsync(Guid id, AutomationScheduleDraft draft, CancellationToken cancellationToken = default) => inner.UpdateAsync(id, draft, cancellationToken);

        /// <inheritdoc />
        public Task RecordRunResultAsync(Guid id, DateTimeOffset ranAtUtc, bool succeeded, string? errorMessage, CancellationToken cancellationToken = default) =>
            inner.RecordRunResultAsync(id, ranAtUtc, succeeded, errorMessage, cancellationToken);

        /// <inheritdoc />
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) => inner.DeleteAsync(id, cancellationToken);

        /// <inheritdoc />
        public Task<AutomationScheduleClaim?> TryClaimScheduleAsync(Guid id, string ownerId, TimeSpan leaseDuration, DateTimeOffset utcNow, bool requireEnabled = true, CancellationToken cancellationToken = default) =>
            inner.TryClaimScheduleAsync(id, ownerId, leaseDuration, utcNow, requireEnabled, cancellationToken);

        /// <inheritdoc />
        public Task<bool> RenewClaimHeartbeatAsync(Guid id, string claimToken, TimeSpan leaseDuration, DateTimeOffset utcNow, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        /// <inheritdoc />
        public Task<bool> ReleaseClaimAsync(Guid id, string claimToken, CancellationToken cancellationToken = default)
        {
            onRelease();
            return inner.ReleaseClaimAsync(id, claimToken, cancellationToken);
        }
    }
}
