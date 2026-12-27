using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Storage;
using IslesBrowser.Desktop;
using IslesBrowser.Desktop.Services;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Tests.Agent;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IslesBrowser.Tests.Desktop;

/// <summary>
/// 验证桌面 Agent 控制器的默认模型选择、密钥清理顺序、历史保留期，以及取消任务时最终状态仍会送达。
/// </summary>
public sealed class AgentWorkspaceControllerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-agent-ctrl-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证未指定模型时使用默认模型，按名称指定而有歧义时不猜测，而是报错并列出候选。
    /// </summary>
    [Fact]
    public void ResolveModel_PrefersDefault_AndRefusesAmbiguousNames()
    {
        var newest = CreateModel("Vendor", "model-b");
        var oldest = CreateModel("Vendor", "model-a");
        var other = CreateModel("Local", "llama");
        IReadOnlyList<AgentProviderConfig> all = [newest, oldest, other];

        Assert.Same(oldest, AgentWorkspaceController.ResolveModel(all, oldest.Id, null));
        Assert.Same(newest, AgentWorkspaceController.ResolveModel(all, Guid.NewGuid(), " "));
        Assert.Same(other, AgentWorkspaceController.ResolveModel(all, oldest.Id, "local"));
        Assert.Same(oldest, AgentWorkspaceController.ResolveModel(all, oldest.Id, "vendor"));
        Assert.Same(newest, AgentWorkspaceController.ResolveModel(all, oldest.Id, "model-b"));
        Assert.Same(other, AgentWorkspaceController.ResolveModel(all, oldest.Id, other.Id.ToString("D")));

        var ambiguous = Assert.Throws<InvalidOperationException>(() => AgentWorkspaceController.ResolveModel(all, other.Id, "Vendor"));
        Assert.Contains("model-a", ambiguous.Message, StringComparison.Ordinal);
        Assert.Contains("model-b", ambiguous.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("llama", ambiguous.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => AgentWorkspaceController.ResolveModel(all, null, "missing"));
        Assert.Throws<InvalidOperationException>(() => AgentWorkspaceController.ResolveModel(all, null, Guid.NewGuid().ToString("D")));
        Assert.Throws<InvalidOperationException>(() => AgentWorkspaceController.ResolveModel([], null, null));
    }

    /// <summary>
    /// 验证供应商记录删除失败时密钥仍在，删除成功后密钥才被吊销。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task DeleteOperator_KeepsKeyUntilTheRecordIsGone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        var controller = services.GetRequiredService<AgentWorkspaceController>();
        var secrets = services.GetRequiredService<IAgentSecretStore>();
        var (vendor, _) = await controller.SaveOperatorAsync(null, "Vendor", "https://api.example.test/v1", "sk-synthetic-delete-order-key", ct);

        await ExecuteSqlAsync(services, "CREATE TRIGGER block_delete BEFORE DELETE ON agent_operators BEGIN SELECT RAISE(ABORT, 'blocked'); END;", ct);
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => controller.DeleteOperatorAsync(vendor.Id, ct));
        Assert.Equal("sk-synthetic-delete-order-key", await secrets.ReadAsync(vendor.SecretRef!, ct));

        await ExecuteSqlAsync(services, "DROP TRIGGER block_delete;", ct);
        Assert.Empty((await controller.DeleteOperatorAsync(vendor.Id, ct)).Operators);
        Assert.Null(await secrets.ReadAsync(vendor.SecretRef!, ct));
    }

    /// <summary>
    /// 验证用户设置的默认模型在重启后仍然有效。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task DefaultModel_SurvivesRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        var modelId = Guid.NewGuid();
        await using (var services = AppServices.Build(_tempDir))
        {
            await services.GetRequiredService<WorkspaceController>().SetDefaultAgentModelIdAsync(modelId, ct);
        }

        await using var restarted = AppServices.Build(_tempDir);
        Assert.Equal(modelId, await restarted.GetRequiredService<WorkspaceController>().GetDefaultAgentModelIdAsync(ct));
    }

    /// <summary>
    /// 验证启动整理会把上次没结束的任务标为失败、清理过期任务及其截图，并保留近期任务。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task StartupMaintenance_ClosesInterruptedRuns_AndPurgesExpiredHistory()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        var repository = services.GetRequiredService<IAgentRepository>();
        var artifacts = services.GetRequiredService<IAgentArtifactStore>();
        var expired = CreateRun(AgentRunStatus.Completed, DateTimeOffset.UtcNow.AddDays(-40));
        var recent = CreateRun(AgentRunStatus.Completed, DateTimeOffset.UtcNow.AddDays(-2));
        var interrupted = CreateRun(AgentRunStatus.Running, DateTimeOffset.UtcNow.AddHours(-1));
        foreach (var run in new[] { expired, recent, interrupted })
        {
            await repository.CreateRunAsync(run, ct);
        }

        var screenshot = await artifacts.SaveArtifactAsync(expired.Id, "screenshots", ".png", new byte[] { 1, 2, 3 }, ct);

        await services.GetRequiredService<AgentWorkspaceController>().RunStartupMaintenanceAsync(ct);

        Assert.Null(await repository.GetRunAsync(expired.Id, ct));
        Assert.Null(await artifacts.ReadArtifactAsync(screenshot, ct));
        Assert.Equal(AgentRunStatus.Completed, (await repository.GetRunAsync(recent.Id, ct))!.Status);
        Assert.Equal(AgentRunStatus.Failed, (await repository.GetRunAsync(interrupted.Id, ct))!.Status);
    }

    /// <summary>
    /// 验证清除历史任务只删除已结束的任务，正在进行的任务保留。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ClearFinishedRuns_KeepsRunsInProgress()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        var repository = services.GetRequiredService<IAgentRepository>();
        var finished = CreateRun(AgentRunStatus.Failed, DateTimeOffset.UtcNow.AddMinutes(-1));
        var waiting = CreateRun(AgentRunStatus.WaitingApproval, DateTimeOffset.UtcNow.AddDays(-1));
        await repository.CreateRunAsync(finished, ct);
        await repository.CreateRunAsync(waiting, ct);

        Assert.Equal(1, await services.GetRequiredService<AgentWorkspaceController>().ClearFinishedRunsAsync(ct));

        Assert.Null(await repository.GetRunAsync(finished.Id, ct));
        Assert.NotNull(await repository.GetRunAsync(waiting.Id, ct));
    }

    /// <summary>
    /// 验证退出时会取消正在进行的任务并等它结束，且“已取消”这一最终事件仍会送达界面。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task CancelAllRuns_WaitsForTheRun_AndDeliversItsFinalEvent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        var killSwitches = services.GetRequiredService<AgentRelayKillSwitchRegistry>();
        var orchestrator = new CancelAwareOrchestrator();
        using var controller = new AgentWorkspaceController(
            services.GetRequiredService<WorkspaceController>(),
            services.GetRequiredService<IAgentRepository>(),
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
        var received = new List<AgentUiEvent>();
        controller.GlobalAgentEventsPublished += batch =>
        {
            lock (received)
            {
                received.AddRange(batch);
            }
        };

        var profileId = (await services.GetRequiredService<IProfileRepository>().CreateAsync(new ProfileDraft("Cancel-On-Exit"), ct)).Id;
        await services.GetRequiredService<IAgentRepository>().CreateProviderAsync(
            new AgentProviderDraft("Mock", "openai-compatible", "http://127.0.0.1:11434/v1", "mock-1"), ct);
        using var killSwitch = new AgentRelayKillSwitch("relay-cancel-on-exit", profileId);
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
            "Check the dashboard",
            cancellationToken: ct);
        await orchestrator.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);

        await controller.CancelAllRunsAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(AgentRunStatus.Cancelled, (await runTask.WaitAsync(TimeSpan.FromSeconds(5), ct)).Status);
        lock (received)
        {
            Assert.Equal(AgentRunStatus.Cancelled, received[^1].Status);
        }
    }

    /// <summary>
    /// 清理测试临时目录与 SQLite 连接池。
    /// </summary>
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>在测试数据库上执行一条 SQL。</summary>
    /// <param name="services">桌面端服务容器。</param>
    /// <param name="sql">固定的测试 SQL 文本。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>执行完成后的异步任务。</returns>
    private static async Task ExecuteSqlAsync(IServiceProvider services, string sql, CancellationToken ct)
    {
        await using var connection = await services.GetRequiredService<SqliteDatabase>().OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>构造一条模型配置。</summary>
    /// <param name="name">供应商名称。</param>
    /// <param name="model">模型标识。</param>
    /// <returns>模型配置。</returns>
    private static AgentProviderConfig CreateModel(string name, string model) =>
        new(
            Guid.NewGuid(),
            name,
            "openai-compatible",
            "https://api.example.test/v1",
            model,
            SecretRef: null,
            DefaultMaxSteps: 25,
            TimeoutSeconds: 60,
            LlmProxyUrl: null,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);

    /// <summary>构造一条任务记录。</summary>
    /// <param name="status">任务状态。</param>
    /// <param name="startedAt">启动时间。</param>
    /// <returns>任务记录。</returns>
    private static AgentRun CreateRun(AgentRunStatus status, DateTimeOffset startedAt) =>
        new(
            Guid.NewGuid(),
            ParentRunId: null,
            ProfileId: null,
            ProviderId: null,
            SkillId: null,
            "Test goal",
            status,
            "test-owner",
            CurrentStep: 1,
            MaxSteps: 10,
            InputTokens: 0,
            OutputTokens: 0,
            FinalSummary: null,
            LastError: null,
            startedAt,
            FinishedAtUtc: status == AgentRunStatus.Completed ? startedAt.AddMinutes(1) : null);

    /// <summary>一直运行到被取消，并在取消时发出最终事件的编排器测试桩。</summary>
    private sealed class CancelAwareOrchestrator : IAgentOrchestrator
    {
        /// <summary>获取任务已启动的信号。</summary>
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public async Task<AgentRun> RunAsync(
            AgentRunRequest request,
            ICdpSessionHub hub,
            Action<AgentUiEvent>? onEvent = null,
            CancellationToken cancellationToken = default)
        {
            var run = CreateRun(AgentRunStatus.Running, DateTimeOffset.UtcNow);
            onEvent!(new AgentUiEvent(run.Id, request.ProfileId, "status", AgentRunStatus.Running, 1));
            Started.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }

            onEvent(new AgentUiEvent(run.Id, request.ProfileId, "status", AgentRunStatus.Cancelled, 1));
            return run with { Status = AgentRunStatus.Cancelled };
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
        public AgentPendingApproval? GetPendingApproval(Guid runId) => null;
    }
}
