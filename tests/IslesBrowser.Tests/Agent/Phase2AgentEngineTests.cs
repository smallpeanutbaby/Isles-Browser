using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using IslesBrowser.Cli;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace IslesBrowser.Tests.Agent;

/// <summary>
/// Phase 2 SQLite <c>v5</c> 迁移与清理顺序、源生成 OpenAI 兼容 SSE 客户端、内置 <see cref="AgentOrchestrator"/> 状态机
/// （审批代次/暂停接管 CAS 恢复/熔断/预算）与 <c>isles agent</c> CLI 验收测试套件。
/// </summary>
public sealed partial class Phase2AgentEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-phase2-{Guid.NewGuid():N}");

    /// <summary>清理临时测试目录。</summary>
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
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// 验证 SQLite <c>v5</c> 并发初始化互斥锁幂等、外键 <c>SET NULL</c> / <c>CASCADE</c>、<c>UNIQUE(run_id, step_index)</c>、
    /// 技能完整性与信任根吊销，以及严格恢复顺序的 retention 清理（先删磁盘产物再删库再 <c>wal_checkpoint(TRUNCATE)</c>）。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SqliteV5_ConcurrentMigrationMutex_ForeignKeys_SkillIntegrity_AndRetentionOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);

        // 并发 6 个 SqliteDatabase 实例同时执行 InitializeAsync，验证跨进程迁移锁零冲突且最终为最新结构版本。
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => new SqliteDatabase(paths).InitializeAsync(ct)));

        var db = new SqliteDatabase(paths);
        await using (var conn = await db.OpenConnectionAsync(ct))
        {
            Assert.Equal(SqliteDatabase.CurrentSchemaVersion, await SqliteDatabase.ReadSchemaVersionAsync(conn, ct));
        }

        var profiles = new SqliteProfileRepository(db);
        var repo = new SqliteAgentRepository(db);
        var artifacts = new FileAgentArtifactStore(paths);

        var profile = await profiles.CreateAsync(new ProfileDraft("Agent-V5-Profile"), ct);
        var provider = await repo.CreateProviderAsync(new AgentProviderDraft("LocalMock", "openai-compatible", "http://127.0.0.1:11434/v1", "gpt-test", "agsec_ref_1"), ct);

        // 信任根与技能完整性/吊销验证。
        await repo.UpsertTrustRootAsync(new AgentTrustRoot("root-1", "Local Root", "pub-hex", true, null, DateTimeOffset.UtcNow), ct);
        Assert.True(await repo.RevokeTrustRootAsync("root-1", ct));
        var roots = await repo.ListTrustRootsAsync(ct);
        Assert.Single(roots, r => r.Id == "root-1" && !r.Active && r.RevokedAtUtc.HasValue);

        var skill = await repo.UpsertSkillAsync(
            new AgentSkill(Guid.NewGuid(), "Daily Check", "1.0.0", "local-user", "local-user", "Check dashboard", ["shop.example"], "standard", string.Empty, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
            ct);
        Assert.True(skill.VerifyIntegrity());
        Assert.False((skill with { PromptTemplate = "Tampered!" }).VerifyIntegrity());

        // 父子运行与步骤唯一索引验证。
        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        await repo.CreateRunAsync(new AgentRun(parentId, null, null, provider.Id, skill.Id, "Batch Goal", AgentRunStatus.Completed, "desktop", 1, 10, 10, 5, "ok", null, DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(-10)), ct);
        await repo.CreateRunAsync(new AgentRun(childId, parentId, profile.Id, provider.Id, skill.Id, "Child Goal", AgentRunStatus.Completed, "desktop", 1, 10, 20, 10, "ok", null, DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(-10)), ct);

        await repo.AppendStepAsync(new AgentRunStep(Guid.NewGuid(), childId, 1, "thought", "observe_page", "{}", AgentToolTier.Tier0ReadOnly, "none", "ok", null, 12, DateTimeOffset.UtcNow), ct);
        await Assert.ThrowsAsync<SqliteException>(() =>
            repo.AppendStepAsync(new AgentRunStep(Guid.NewGuid(), childId, 1, "dup", "observe_page", "{}", AgentToolTier.Tier0ReadOnly, "none", "ok", null, 5, DateTimeOffset.UtcNow), ct));

        // 删除 profile 后 agent_runs.profile_id 应置空（保留审计），不级联删运行记录。
        await profiles.DeleteAsync(profile.Id, ct);
        var childAfterProfileDel = await repo.GetRunAsync(childId, ct);
        Assert.NotNull(childAfterProfileDel);
        Assert.Null(childAfterProfileDel.ProfileId);

        // 验证严格 retention 清理顺序：先删磁盘产物再删库记录（含级联清理 steps 与子运行）。
        var artifactRel = await artifacts.SaveArtifactAsync(childId, "screenshots", ".png", new byte[] { 1, 2, 3, 4 }, ct);
        Assert.NotNull(await artifacts.ReadArtifactAsync(artifactRel, ct));

        var purged = await repo.PurgeExpiredRunsAsync(DateTimeOffset.UtcNow.AddDays(-3), artifacts, ct);
        Assert.True(purged >= 1);
        Assert.Null(await artifacts.ReadArtifactAsync(artifactRel, ct));
        Assert.Null(await repo.GetRunAsync(parentId, ct));
        Assert.Null(await repo.GetRunAsync(childId, ct));
        Assert.Empty(await repo.ListStepsAsync(childId, ct));
    }

    /// <summary>
    /// 验证零反射 <see cref="OpenAiCompatibleLlmClient"/> 流式 SSE 解析（增量文本 + 分片 <c>tool_calls</c> + <c>usage</c>）、
    /// HTTP 429 自动重试、绝不暴露 Tier 3 工具给模型以及独立密钥仓鉴权。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task OpenAiCompatibleLlmClient_StreamsSseDeltasAndToolCalls_Retries429_AndNeverExposesTier3()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var secretStore = new FileAgentSecretStore(paths, new StubProtector());
        var secretRef = await secretStore.StoreAsync("sk-live-mock-key-1234567890", ct);

        await using var mockLlm = await MockOpenAiSseServer.StartAsync(return429First: true, ct);
        var provider = new AgentProviderConfig(
            Guid.NewGuid(),
            "MockOpenAI",
            "openai-compatible",
            mockLlm.BaseUrl,
            "gpt-test-1",
            secretRef,
            25,
            30,
            null,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);

        var client = new OpenAiCompatibleLlmClient(secretStore);
        var deltas = new List<string>();
        var resp = await client.CompleteStreamAsync(
            provider,
            [new AgentChatMessage("user", "Click checkout")],
            AgentToolManifest.AllTools.ToArray(),
            d => deltas.Add(d),
            ct);

        Assert.Equal(2, mockLlm.RequestCount);
        Assert.Equal("Bearer sk-live-mock-key-1234567890", mockLlm.LastAuthorizationHeader);
        Assert.DoesNotContain("raw_cdp", mockLlm.LastRequestBody, StringComparison.Ordinal);
        Assert.DoesNotContain("eval_js", mockLlm.LastRequestBody, StringComparison.Ordinal);
        Assert.DoesNotContain("cookies_export", mockLlm.LastRequestBody, StringComparison.Ordinal);
        Assert.Contains("observe_page", mockLlm.LastRequestBody, StringComparison.Ordinal);

        Assert.Equal("Thinking...", string.Concat(deltas));
        Assert.Single(resp.ToolCalls);
        Assert.Equal("click", resp.ToolCalls[0].Name);
        Assert.Equal("{\"ref\":\"g2:e1\"}", resp.ToolCalls[0].ArgumentsJson);
        Assert.Equal(120, resp.PromptTokens);
        Assert.Equal(35, resp.CompletionTokens);

        var (ok, _) = await client.TestConnectionAsync(provider, ct);
        Assert.True(ok);
    }

    /// <summary>
    /// 验证 <see cref="AgentOrchestrator"/> 完整生命周期：
    /// 高危点击触发 <c>WaitingApproval</c>（同时撤销租约与中继心跳）→ 拒绝陈旧代次批准 → 精确代次批准后 CAS 恢复并完成；
    /// 同时验证主动暂停 + 人工接管后 CAS 恢复强制重新 <c>observe_page</c> 与 3 次连续失败熔断。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_ApprovalGeneration_PauseCasResume_AndCircuitBreaker()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var profiles = new SqliteProfileRepository(db);
        var profile = await profiles.CreateAsync(new ProfileDraft("Orch-Profile"), ct);
        var repo = new SqliteAgentRepository(db);
        var provider = await repo.CreateProviderAsync(new AgentProviderDraft("FakeLlm", "openai-compatible", "https://api.example/v1", "m1"), ct);
        var artifacts = new FileAgentArtifactStore(paths);

        using var authority = new HmacAgentCapabilityAuthority("host-orch-1", "desktop");
        var leases = new InMemoryProfileActionLeaseCoordinator();
        var approvals = new InMemoryApprovalGrantStore();
        var riskPolicy = RiskPolicyTable.CreateDefault();
        var audit = new InMemoryAgentAuditSink();
        var runtime = new BrowserToolRuntime(authority, leases, approvals, riskPolicy, audit);

        // 浏览器是上一个任务留下的，中继还在用那个任务的允许域名。
        using var killSwitch = new AgentRelayKillSwitch("relay-orch-1", profile.Id);
        killSwitch.BeginTask(AllowedDomainSet.ParseStrict(["previous.example"]));
        runtime.RegisterKillSwitch(killSwitch);

        var scriptedLlm = new ScriptedLlmProvider(
        [
            new AgentLlmResponse("Clicking pay now", [new AgentToolCall("c1", "click", "{\"ref\":\"g1:e1\"}")], 50, 10, "tool_calls"),
            new AgentLlmResponse("All done", [new AgentToolCall("c2", "finish", "{\"summary\":\"Payment completed safely\"}")], 40, 10, "tool_calls"),
        ]);

        var orchestrator = new AgentOrchestrator(scriptedLlm, runtime, leases, approvals, repo, artifacts);
        orchestrator.RegisterKillSwitch(killSwitch);

        var capToken = authority.Issue(new AgentCapabilityClaims(
            "tok-orch-1",
            AgentToolManifest.CurrentVersion,
            AgentToolTier.Tier2ApprovalRequired,
            profile.Id,
            1,
            "relay-orch-1",
            "host-orch-1",
            "desktop",
            AgentCapabilityAudience.AgentRuntime,
            "conn-orch",
            false,
            DateTimeOffset.UtcNow.AddSeconds(-5),
            DateTimeOffset.UtcNow.AddMinutes(10)));

        var fakeHub = new FakeCdpHub();
        var approvalRaised = new TaskCompletionSource<AgentPendingApproval>(TaskCreationOptions.RunContinuationsAsynchronously);

        var runTask = orchestrator.RunAsync(
            new AgentRunRequest(
                profile.Id,
                "sess-orch-1",
                1,
                "relay-orch-1",
                IsAgentControlledSession: true,
                provider,
                "Complete checkout",
                AllowedDomainSet.ParseStrict(["shop.example"]),
                capToken,
                AgentCapabilityAudience.AgentRuntime,
                "conn-orch"),
            fakeHub,
            evt =>
            {
                if (evt.Kind == "approval" && evt.PendingApproval is not null)
                {
                    approvalRaised.TrySetResult(evt.PendingApproval);
                }
            },
            ct);

        // 等待高危审批触发，此时 Relay Heartbeat 必须已被立即撤销！
        var pending = await approvalRaised.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.False(killSwitch.IsAllowedNow());
        Assert.Equal("click", pending.ToolName);

        // 中继必须已改用本任务的允许域名。
        Assert.True(killSwitch.AllowedDomains.IsAllowed("shop.example", 443));
        Assert.False(killSwitch.AllowedDomains.IsAllowed("previous.example", 443));

        // 陈旧代次批准必须被拒绝！
        Assert.False(orchestrator.TryApprove(pending.RunId, pending.ApprovalGeneration - 1));
        Assert.NotNull(orchestrator.GetPendingApproval(pending.RunId));

        // 使用精确审批代次批准 -> CAS 恢复租约 + 续期心跳 + 消费 PreActionGrant + 完成任务。
        Assert.True(orchestrator.TryApprove(pending.RunId, pending.ApprovalGeneration));

        var finished = await runTask;
        Assert.Equal(AgentRunStatus.Completed, finished.Status);
        Assert.Equal("Payment completed safely", finished.FinalSummary);
        Assert.Equal(1, fakeHub.ClickCount);
        Assert.False(killSwitch.IsAllowedNow());

        var steps = await repo.ListStepsAsync(finished.Id, ct);
        Assert.Equal(2, steps.Count);
        Assert.Equal("approved", steps[0].ApprovalState);
        Assert.Equal("finish", steps[1].ToolName);

        // 额外验证：isles agent providers/skills/runs CLI 端到端命令。
        using var sw = new StringWriter();
        using var se = new StringWriter();
        var cliExit = await CliApplication.RunAsync(
            ["--data-dir", _tempDir, "agent", "providers", "add", "--name", "CliProvider", "--base-url", "https://api.example/v1", "--model", "m2", "--api-key", "sk-cli-secret-999999999999999", "--json"],
            new StringReader(string.Empty),
            sw,
            se,
            ct);
        Assert.Equal(0, cliExit);
        Assert.DoesNotContain("sk-cli-secret-999999999999999", sw.ToString(), StringComparison.Ordinal);
        Assert.Contains("agsec_", sw.ToString(), StringComparison.Ordinal);

        // CLI 删除挂在供应商下的模型时，供应商密钥必须保留（同供应商的其他模型仍在使用）。
        var cliSecrets = new FileAgentSecretStore(paths, PlatformSecretProtectorFactory.Create(paths));
        var now = DateTimeOffset.UtcNow;
        var sharedRef = await cliSecrets.StoreAsync("sk-synthetic-shared-operator-key", ct);
        var op = await repo.UpsertOperatorAsync(new AgentOperatorConfig(Guid.NewGuid(), "Vendor", "https://api.example/v1", sharedRef, now, now), ct);
        var linked = await repo.CreateProviderAsync(new AgentProviderDraft(op.Name, "openai-compatible", op.BaseUrl, "m3", sharedRef, OperatorId: op.Id), ct);
        Assert.Equal(0, await CliApplication.RunAsync(["--data-dir", _tempDir, "agent", "providers", "delete", linked.Id.ToString("D")], new StringReader(string.Empty), sw, se, ct));
        Assert.Null(await repo.GetProviderAsync(linked.Id, ct));
        Assert.Equal("sk-synthetic-shared-operator-key", await cliSecrets.ReadAsync(sharedRef, ct));
    }

    /// <summary>
    /// P1-5 回归测试：审批批准后编排器必须重新采集最新语义快照；若等待审批期间目标元素已变成别的内容，
    /// 本次批准直接作废、什么都不执行，也不再为一个已不存在的目标重复弹审批。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_ReObservesAfterApproval_AndVoidsApprovalWhenTargetMutates()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(mutateButtonLabelOnSecondObserve: "Delete All Accounts");

        var (run, steps, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("click", "{\"ref\":\"g1:e1\"}"), "Pay invoice", ct);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        var approval = Assert.Single(approvals);
        Assert.Equal("Pay Now", approval.TargetDescription);
        Assert.Equal(0, hub.ClickCount);
        Assert.True(hub.ObserveCount >= 2);
        Assert.Equal("denied", steps[0].ApprovalState);
        Assert.Contains("approval_context_mutated", steps[0].ResultRedactedJson, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：列表每行都有同名「Delete」按钮时，批准的是哪一行就只能点哪一行，即使等待期间前面的行已消失、次序与坐标都变了。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_ClicksApprovedRow_WhenEarlierRowsDisappearDuringApproval()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: ep => ep == 1
            ? CreateListPage(ep, "https://shop.example/users", "Alpha", "Bravo", "Charlie", "Delta", "Echo")
            : CreateListPage(ep, "https://shop.example/users", "Bravo", "Charlie", "Delta", "Echo"));

        var (_, steps, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("click", "{\"ref\":\"g1:e5\"}"), "Remove Echo", ct);

        Assert.Single(approvals);
        Assert.Equal("approved", steps[0].ApprovalState);
        Assert.Equal("g2:e4", Assert.Single(hub.ActedRefs));
    }

    /// <summary>
    /// 回归测试：批准的那一行已消失，或同名且上下文相同的元素数量变化、无法再区分时，必须作废批准而不是点击剩下的第一个。
    /// </summary>
    /// <param name="rowsBefore">批准时的行（逗号分隔）。</param>
    /// <param name="rowsAfter">批准后重新观测到的行（逗号分隔）。</param>
    /// <param name="approvedRef">用户批准的元素引用。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("Alpha,Bravo", "Bravo", "g1:e1")]
    [InlineData("Same,Same", "Same", "g1:e2")]
    public async Task AgentOrchestrator_VoidsApproval_WhenApprovedRowIsGoneOrAmbiguous(string rowsBefore, string rowsAfter, string approvedRef)
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: ep =>
            CreateListPage(ep, "https://shop.example/users", (ep == 1 ? rowsBefore : rowsAfter).Split(',')));

        var (_, steps, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("click", $"{{\"ref\":\"{approvedRef}\"}}"), "Remove one user", ct);

        Assert.Single(approvals);
        Assert.Empty(hub.ActedRefs);
        Assert.Equal("denied", steps[0].ApprovalState);
        Assert.Contains("approval_context_mutated", steps[0].ResultRedactedJson, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：等待审批期间页面换成同源的另一个地址（例如另一张订单）时，必须再次确认，两次都批准后才执行一次。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_RequiresSecondApproval_WhenPageUrlChangesDuringApproval()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: ep => CreateListPage(ep, $"https://shop.example/orders?id={(ep == 1 ? 1 : 2)}", "Alpha"));

        var (_, _, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("click", "{\"ref\":\"g1:e1\"}"), "Remove order line", ct);

        Assert.Equal(2, approvals.Count);
        Assert.True(approvals[1].ApprovalGeneration > approvals[0].ApprovalGeneration);
        Assert.Contains("Page changed", approvals[1].Reason, StringComparison.Ordinal);
        Assert.Equal("g3:e1", Assert.Single(hub.ActedRefs));
    }

    /// <summary>
    /// 回归测试：换一种写法触发同样的点击（ref 带空白、双击、用 <c>type</c> 点按钮、输入后回车、直接按回车、按回车时附带一个无害的 ref）都必须先经人工审批；
    /// 只是往输入框里打字则不需要。
    /// </summary>
    /// <param name="toolName">工具名。</param>
    /// <param name="argsJson">工具参数 JSON。</param>
    /// <param name="expectedApprovals">期望弹出的审批次数。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("click", "{\"ref\":\" g1:e1 \"}", 1)]
    [InlineData("double_click", "{\"ref\":\"g1:e1\"}", 1)]
    [InlineData("type", "{\"ref\":\"g1:e1\",\"text\":\"x\"}", 1)]
    [InlineData("type", "{\"ref\":\"g1:e2\",\"text\":\"20\",\"pressEnter\":true}", 1)]
    [InlineData("press_key", "{\"key\":\"Enter\"}", 1)]
    [InlineData("press_key", "{}", 1)]
    [InlineData("press_key", "{\"key\":\"Enter\",\"ref\":\"g1:e3\"}", 1)]
    [InlineData("type", "{\"ref\":\"g1:e2\",\"text\":\"20\"}", 0)]
    [InlineData("press_key", "{\"key\":\"Tab\"}", 0)]
    public async Task AgentOrchestrator_RequiresApproval_ForEveryWayOfActivatingRiskyElement(string toolName, string argsJson, int expectedApprovals)
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: static ep => CreatePage(
            ep,
            "https://shop.example/cart",
            new SemanticSnapshotElement($"g{ep}:e1", "f1", 0, "button", "button", "Publish now", null, null, null, false, false, 100, 100, 80, 30, null, true),
            new SemanticSnapshotElement($"g{ep}:e2", "f1", 0, "textbox", "input", "Amount", "text", null, null, false, false, 100, 160, 80, 30, "https://shop.example/pay", false)
            {
                IsFocused = true,
            },
            new SemanticSnapshotElement($"g{ep}:e3", "f1", 0, "button", "button", "Help", null, null, null, false, false, 100, 220, 80, 30, null, false)));

        var (run, steps, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish(toolName, argsJson), "Top up", ct);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Equal(expectedApprovals, approvals.Count);
        Assert.Equal(expectedApprovals == 0 ? "none" : "approved", steps[0].ApprovalState);
        Assert.Equal(1, hub.ClickCount + hub.PressedKeys.Count);
    }

    /// <summary>
    /// 回归测试：输入框本身看不出风险、但所在表单的提交按钮是「Pay now」时，在框内按回车等于点击该按钮，同样需要审批。
    /// </summary>
    /// <param name="toolName">工具名。</param>
    /// <param name="argsJson">工具参数 JSON。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("type", "{\"ref\":\"g1:e1\",\"text\":\"20\",\"pressEnter\":true}")]
    [InlineData("press_key", "{\"key\":\"Enter\"}")]
    public async Task AgentOrchestrator_RequiresApproval_WhenEnterSubmitsRiskyForm(string toolName, string argsJson)
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: static ep => CreatePage(
            ep,
            "https://shop.example/cart",
            new SemanticSnapshotElement($"g{ep}:e1", "f1", 0, "textbox", "input", "Amount", "text", null, null, false, false, 100, 160, 80, 30, null, false)
            {
                IsFocused = true,
                SubmitLabel = "Pay now",
            }));

        var (_, steps, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish(toolName, argsJson), "Top up", ct);

        Assert.Equal("Amount → Pay now", Assert.Single(approvals).TargetDescription);
        Assert.Equal("approved", steps[0].ApprovalState);
    }

    /// <summary>
    /// 回归测试：下拉框按所选选项判断风险。选「删除」要审批，选「导出」不用；不存在的选项直接拒绝并列出可选项。
    /// </summary>
    /// <param name="value">模型请求的选项值或文本。</param>
    /// <param name="expectedApprovals">期望审批次数。</param>
    /// <param name="expectedSelections">期望实际选择次数。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("删除", 1, 1)]
    [InlineData("del", 1, 1)]
    [InlineData("导出", 0, 1)]
    [InlineData("归档", 0, 0)]
    public async Task AgentOrchestrator_JudgesSelectByChosenOption(string value, int expectedApprovals, int expectedSelections)
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: static ep => CreatePage(
            ep,
            "https://shop.example/items",
            new SemanticSnapshotElement($"g{ep}:e1", "f1", 0, "combobox", "select", "批量操作", null, null, null, false, false, 100, 100, 80, 30, "https://shop.example/checkout", false)
            {
                Options = [new SnapshotSelectOption("exp", "导出"), new SnapshotSelectOption("del", "删除")],
            }));

        var (_, steps, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("select_option", $"{{\"ref\":\"g1:e1\",\"value\":\"{value}\"}}"), "Handle items", ct);

        Assert.Equal(expectedApprovals, approvals.Count);
        Assert.All(approvals, static a => Assert.Equal("批量操作 → 删除", a.TargetDescription));
        Assert.Equal(expectedSelections, hub.ActedRefs.Count);
        if (expectedSelections == 0)
        {
            Assert.Contains("option_not_found", steps[0].ResultRedactedJson, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// 回归测试：焦点在快照之外（如支付 iframe）时按回车必须审批；等待期间焦点换了地方则作废批准。
    /// </summary>
    /// <param name="focusAfterApproval">批准后重新观测到的焦点描述。</param>
    /// <param name="expectedPresses">期望实际按键次数。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("iframe Card form", 1)]
    [InlineData("div Delete everything", 0)]
    public async Task AgentOrchestrator_RequiresApproval_WhenFocusIsOutsideSnapshot(string focusAfterApproval, int expectedPresses)
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: ep => CreatePage(ep, "https://shop.example/cart") with
        {
            UnlistedFocus = ep == 1 ? "iframe Card form" : focusAfterApproval,
        });

        var (_, _, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("press_key", "{\"key\":\"Enter\"}"), "Top up", ct);

        Assert.Equal("iframe Card form", Assert.Single(approvals).TargetDescription);
        Assert.Equal(expectedPresses, hub.PressedKeys.Count);
    }

    /// <summary>
    /// 回归测试：对没有观测过的另一个标签页按回车，看不到它的焦点元素，必须拒绝。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_DeniesActivationKeyOnUnobservedTab()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub();

        var (_, steps, _) = await RunApprovingEverythingAsync(hub, CallThenFinish("press_key", "{\"key\":\"Enter\",\"targetId\":\"t2\"}"), "Confirm", ct);

        Assert.Empty(hub.PressedKeys);
        Assert.Equal("denied", steps[0].ApprovalState);
        Assert.Contains("target_not_observed", steps[0].ResultRedactedJson, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：等待审批期间只有倒计时按实际时间在走时，批准仍然有效；时间跳变（如预约改期）、变大或金额变了都必须作废。
    /// </summary>
    /// <param name="secondsAfterApproval">一分钟后重新观测到的时间读数（批准时为 899 秒，即「14:59」）。</param>
    /// <param name="stableTextAfterApproval">重新观测到的、已抹掉时间读数的指纹。</param>
    /// <param name="expectedClicks">期望点击次数。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData(839, "Pay now|100", 1)]
    [InlineData(599, "Pay now|100", 0)]
    [InlineData(959, "Pay now|100", 0)]
    [InlineData(839, "Pay now|900", 0)]
    public async Task AgentOrchestrator_ToleratesOnlyRealCountdown(int secondsAfterApproval, string stableTextAfterApproval, int expectedClicks)
    {
        var ct = TestContext.Current.CancellationToken;
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var hub = new FakeCdpHub(page: ep => CreatePage(
            ep,
            "https://shop.example/cart",
            new SemanticSnapshotElement($"g{ep}:e1", "f1", 0, "button", "button", "Pay now", null, null, null, false, false, 100, 100, 80, 30, null, true)
            {
                ContextText = $"observed {ep}",
                StableContextText = ep == 1 ? "Pay now|100" : stableTextAfterApproval,
                ClockReadings = [new SnapshotClockReading(ep == 1 ? 899 : secondsAfterApproval, 1)],
            }) with
        {
            CapturedAtUtc = start.AddMinutes(ep - 1),
        });

        var (_, _, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("click", "{\"ref\":\"g1:e1\"}"), "Pay", ct);

        Assert.Single(approvals);
        Assert.Equal(expectedClicks, hub.ClickCount);
    }

    /// <summary>
    /// 回归测试：支付类按钮本身没变、但页面别处的金额在等待审批期间变了时，批准必须作废；与付款无关的按钮不受影响。
    /// </summary>
    /// <param name="buttonName">按钮名称。</param>
    /// <param name="amountsAfterApproval">批准后重新观测到的整页金额（批准时为「合计100元」）。</param>
    /// <param name="expectedClicks">期望点击次数。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("Pay now", "合计100元", 1)]
    [InlineData("Pay now", "合计900元", 0)]
    [InlineData("提交订单", "合计900元", 0)]
    [InlineData("Delete", "合计900元", 1)]
    public async Task AgentOrchestrator_VoidsPaymentApproval_WhenAnyPageAmountChanges(string buttonName, string amountsAfterApproval, int expectedClicks)
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: ep => CreatePage(
            ep,
            "https://shop.example/cart",
            new SemanticSnapshotElement($"g{ep}:e1", "f1", 0, "button", "button", buttonName, null, null, null, false, false, 100, 100, 80, 30, null, true)) with
        {
            PageAmounts = ep == 1 ? "合计100元" : amountsAfterApproval,
        });

        var (_, steps, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("click", "{\"ref\":\"g1:e1\"}"), "Go on", ct);

        Assert.Single(approvals);
        Assert.Equal(expectedClicks, hub.ClickCount);
        Assert.Equal(expectedClicks == 1 ? "approved" : "denied", steps[0].ApprovalState);
    }

    /// <summary>
    /// 回归测试：引用不在当前快照中时无法判断风险，必须拒绝执行。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_DeniesRefMissingFromSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub();

        var (_, steps, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("click", "{\"ref\":\"g9:e9\"}"), "Click something", ct);

        Assert.Empty(approvals);
        Assert.Equal(0, hub.ClickCount);
        Assert.Contains("stale_element_ref", steps[0].ResultRedactedJson, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：目标里没写「密码」二字的凭据（如「用 bob / xxx 登录」），在填进密码框后也要从已落盘的目标中抹除。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_ScrubsUnlabelledPasswordFromStoredGoal_OnceTyped()
    {
        const string password = "Hunter2-Fixture";
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: static ep => CreatePage(
            ep,
            "https://shop.example/login",
            new SemanticSnapshotElement($"g{ep}:e1", "f1", 0, "textbox", "input", "Password", "password", null, null, false, false, 100, 100, 80, 30, null, false)));

        var (run, _, _) = await RunApprovingEverythingAsync(
            hub,
            CallThenFinish("type", $"{{\"ref\":\"g1:e1\",\"text\":\"{password}\"}}"),
            $"用 bob / {password} 登录",
            ct);

        Assert.Equal(password, Assert.Single(hub.TypedTexts));
        Assert.Contains("bob", run.Goal, StringComparison.Ordinal);
        Assert.DoesNotContain(password, run.Goal, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：任务目标里写明的密码要原样发给模型并填进网页，但目标、思考、参数、结果与总结落盘时都不得包含明文。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_SendsGoalPasswordToModel_ButNeverPersistsIt()
    {
        const string password = "Hunter2-Fixture";
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: static ep => CreatePage(
            ep,
            "https://shop.example/login",
            new SemanticSnapshotElement($"g{ep}:e1", "f1", 0, "textbox", "input", "Password", "password", null, null, false, false, 100, 100, 80, 30, null, false)));
        var llm = new ScriptedLlmProvider(
        [
            new AgentLlmResponse($"I will enter {password} now", [new AgentToolCall("c1", "type", $"{{\"ref\":\"g1:e1\",\"text\":\"{password}\"}}")], 10, 5, "tool_calls"),
            new AgentLlmResponse("Done", [new AgentToolCall("c2", "finish", $"{{\"summary\":\"Signed in using {password}\"}}")], 10, 5, "tool_calls"),
        ]);

        var (run, steps, _) = await RunApprovingEverythingAsync(hub, llm, $"登录后台，账号 admin，密码：{password}", ct);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Contains(llm.SeenUserMessages, m => m.Contains(password, StringComparison.Ordinal));
        Assert.Equal(password, Assert.Single(hub.TypedTexts));

        Assert.DoesNotContain(password, run.Goal, StringComparison.Ordinal);
        Assert.DoesNotContain(password, run.FinalSummary ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(2, steps.Count);
        foreach (var step in steps)
        {
            Assert.DoesNotContain(password, step.ThoughtSummary, StringComparison.Ordinal);
            Assert.DoesNotContain(password, step.ToolArgsRedactedJson, StringComparison.Ordinal);
            Assert.DoesNotContain(password, step.ResultRedactedJson, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// 回归测试：模型思考时间超过一次心跳的有效期时，中继闸门仍保持放行，随后的点击正常执行而不是被判为断网。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_KeepsRelayOpen_WhileModelThinksLongerThanHeartbeat()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: static ep => CreatePage(
            ep,
            "https://shop.example/help",
            new SemanticSnapshotElement($"g{ep}:e1", "f1", 0, "button", "button", "Show help", null, null, null, false, false, 100, 100, 80, 30, null, false)));

        var (run, _, approvals) = await RunApprovingEverythingAsync(
            hub,
            CallThenFinish("click", "{\"ref\":\"g1:e1\"}", thinkTime: TimeSpan.FromSeconds(3)),
            "Open help",
            ct,
            relayHeartbeatTtl: TimeSpan.FromSeconds(1.5));

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Empty(approvals);
        Assert.Equal(1, hub.ClickCount);
    }

    /// <summary>
    /// 回归测试：点击时浏览器超时只算这一步失败；下一步先重新观测页面，且不会自动重复点击，任务照常完成。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_ActionTimeout_FailsOnlyThatStep_AndReobserves()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: CreateHelpPage) { ClickFault = new TimeoutException("The browser did not answer.") };
        var llm = CallThenFinish("click", "{\"ref\":\"g1:e1\"}");

        var (run, steps, _) = await RunApprovingEverythingAsync(hub, llm, "Open help", ct);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Contains("tool_timed_out", steps[0].ResultRedactedJson, StringComparison.Ordinal);
        Assert.Contains("before repeating it", steps[0].ResultRedactedJson, StringComparison.Ordinal);
        Assert.Equal(1, hub.ClickCount);
        Assert.Equal(2, hub.ObserveCount);
        Assert.Contains(llm.SeenUserMessages, static m => m.Contains("[snapshot=g2", StringComparison.Ordinal));
    }

    /// <summary>
    /// 回归测试：读取页面偶尔超时会自动重试；连续三次没有响应才暂停，用户处理后可以继续完成，而不是直接结束任务。
    /// </summary>
    /// <param name="timeouts">连续超时次数。</param>
    /// <param name="expectedPauses">预期暂停次数。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(3, 1)]
    public async Task AgentOrchestrator_ObserveTimeouts_RetryThenPauseForUser(int timeouts, int expectedPauses)
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: CreateHelpPage);
        for (var i = 0; i < timeouts; i++)
        {
            hub.ObserveFaults.Enqueue(new TimeoutException("The browser did not answer."));
        }

        var pauseReasons = new ConcurrentQueue<string>();
        var (run, steps, _) = await RunApprovingEverythingAsync(
            hub,
            new ScriptedLlmProvider([new AgentLlmResponse("Done", [new AgentToolCall("c1", "finish", "{\"summary\":\"Finished\"}")], 10, 5, "tool_calls")]),
            "Read help",
            ct,
            pauseReasons: pauseReasons);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Equal(expectedPauses, pauseReasons.Count);
        Assert.All(pauseReasons, static reason => Assert.Contains("stopped responding", reason, StringComparison.Ordinal));
        Assert.Equal(timeouts, steps.Count(static s => s.ToolName == "observe_page" && s.ResultRedactedJson.Contains("tool_timed_out", StringComparison.Ordinal)));
    }

    /// <summary>
    /// 回归测试：批准后读不到最新页面时本次批准作废且什么都不执行，但任务仍持有有效租约，可以重新申请并完成。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_ReobserveTimeoutAfterApproval_VoidsApprovalAndContinues()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub();
        hub.ObserveFaults.Enqueue(null);
        hub.ObserveFaults.Enqueue(new TimeoutException("The browser did not answer."));

        var (run, steps, approvals) = await RunApprovingEverythingAsync(
            hub,
            new ScriptedLlmProvider(
            [
                new AgentLlmResponse("Paying", [new AgentToolCall("c1", "click", "{\"ref\":\"g1:e1\"}")], 10, 5, "tool_calls"),
                new AgentLlmResponse("Paying again", [new AgentToolCall("c2", "click", "{\"ref\":\"g2:e1\"}")], 10, 5, "tool_calls"),
                new AgentLlmResponse("Done", [new AgentToolCall("c3", "finish", "{\"summary\":\"Finished\"}")], 10, 5, "tool_calls"),
            ]),
            "Pay",
            ct);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Contains("post_approval_reobserve_failed", steps[0].ResultRedactedJson, StringComparison.Ordinal);
        Assert.Equal("approved", steps[1].ApprovalState);
        Assert.Equal(2, approvals.Count);
        Assert.Equal(1, hub.ClickCount);
    }

    /// <summary>
    /// 回归测试：点击触发的请求正在等人工审批时，点击超时不会让任务抢先进入下一步；审批通过后重新观测并完成。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_ActionTimeout_WaitsForHeldRequestApproval()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: CreateHelpPage)
        {
            ClickFault = new TimeoutException("The browser did not answer."),
            RequestBeforeFault = CreateDownloadRequest(),
        };

        var (run, steps, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("click", "{\"ref\":\"g1:e1\"}"), "Export", ct);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.True(Assert.Single(approvals).IsPostNavigationHold);
        Assert.Contains("tool_timed_out", steps[0].ResultRedactedJson, StringComparison.Ordinal);
        Assert.Equal(1, hub.ClickCount);
        Assert.Equal(2, hub.ObserveCount);
    }

    /// <summary>
    /// 回归测试：超时期间被拦截的请求遭用户拒绝时，任务立即暂停并说明原因，恢复后可以继续完成，而不是直接结束。
    /// </summary>
    /// <param name="duringObserve">超时发生在读取页面（而非点击）时。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AgentOrchestrator_TimeoutWithRejectedRequest_PausesAndCanResume(bool duringObserve)
    {
        var ct = TestContext.Current.CancellationToken;
        var fault = new TimeoutException("The browser did not answer.");
        var hub = new FakeCdpHub(page: CreateHelpPage)
        {
            ClickFault = duringObserve ? null : fault,
            RequestBeforeFault = CreateDownloadRequest(),
        };
        if (duringObserve)
        {
            hub.ObserveFaults.Enqueue(fault);
        }

        var pauseReasons = new ConcurrentQueue<string>();
        var (run, _, approvals) = await RunApprovingEverythingAsync(
            hub,
            CallThenFinish("click", "{\"ref\":\"g1:e1\"}"),
            "Export",
            ct,
            pauseReasons: pauseReasons,
            rejectApprovals: true);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Single(approvals);
        Assert.NotEmpty(pauseReasons);
        Assert.All(pauseReasons, static reason => Assert.Contains("rejected", reason, StringComparison.Ordinal));
        Assert.Equal(1, hub.ClickCount);
    }

    /// <summary>
    /// 回归测试：浏览器中途关闭时任务立即结束并说明是连接断开，不再误报为任务超时，也不会停在暂停状态。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_BrowserDisconnect_EndsRunWithClearReason()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: CreateHelpPage) { ClickFault = new IOException("CDP target closed."), DisconnectOnClick = true };

        var (run, steps, _) = await RunApprovingEverythingAsync(hub, CallThenFinish("click", "{\"ref\":\"g1:e1\"}"), "Open help", ct);

        Assert.Equal(AgentRunStatus.Failed, run.Status);
        Assert.Contains("Browser connection was lost", run.LastError, StringComparison.Ordinal);
        Assert.Single(steps);
    }

    /// <summary>
    /// 回归测试：点击后网页弹出确认框时，任务读到弹窗，经用户批准后按批准的内容应答，然后继续完成。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_AnswersDialogOpenedByClick_AfterApproval()
    {
        var ct = TestContext.Current.CancellationToken;
        var dialog = CreateConfirmDialog("Delete 3 items?");
        var hub = new FakeCdpHub(page: CreateHelpPage) { DialogAt = ep => ep is 2 or 3 ? dialog : null };
        var llm = new ScriptedLlmProvider(
        [
            new AgentLlmResponse("Clicking", [new AgentToolCall("c1", "click", "{\"ref\":\"g1:e1\"}")], 10, 5, "tool_calls"),
            new AgentLlmResponse("Confirming", [new AgentToolCall("c2", "handle_dialog", "{\"accept\":true}")], 10, 5, "tool_calls"),
            new AgentLlmResponse("Done", [new AgentToolCall("c3", "finish", "{\"summary\":\"Finished\"}")], 10, 5, "tool_calls"),
        ]);

        var (run, steps, approvals) = await RunApprovingEverythingAsync(hub, llm, "Delete the items", ct);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        var approval = Assert.Single(approvals);
        Assert.Equal("handle_dialog", approval.ToolName);
        Assert.Contains("accept", approval.TargetDescription, StringComparison.Ordinal);
        Assert.Contains("Delete 3 items?", approval.TargetDescription, StringComparison.Ordinal);
        Assert.Equal((true, (string?)null), Assert.Single(hub.DialogAnswers));
        Assert.Equal("approved", steps[1].ApprovalState);
    }

    /// <summary>
    /// 回归测试：等待审批期间弹窗已换成另一个（或已被用户关掉）时批准作废，绝不替用户应答没有看过的弹窗。
    /// </summary>
    /// <param name="replacement">审批后出现的弹窗文字；为空表示弹窗已关闭。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("Transfer all funds?")]
    [InlineData(null)]
    public async Task AgentOrchestrator_VoidsDialogApproval_WhenDialogChanges(string? replacement)
    {
        var ct = TestContext.Current.CancellationToken;
        var approved = CreateConfirmDialog("Keep editing?");
        var changed = replacement is null ? null : CreateConfirmDialog(replacement);
        var hub = new FakeCdpHub(page: CreateHelpPage) { DialogAt = ep => ep == 1 ? approved : changed };

        var (run, steps, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("handle_dialog", "{\"accept\":true}"), "Keep editing", ct);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Single(approvals);
        Assert.Empty(hub.DialogAnswers);
        Assert.Equal("denied", steps[0].ApprovalState);
    }

    /// <summary>
    /// 回归测试：页面没有弹窗时，模型误调用 <c>handle_dialog</c> 会直接收到说明，不弹出审批打扰用户。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_HandleDialogWithoutDialog_DoesNotAskUser()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: CreateHelpPage);

        var (run, steps, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("handle_dialog", "{\"accept\":true}"), "Open help", ct);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Empty(approvals);
        Assert.Contains("no_dialog_open", steps[0].ResultRedactedJson, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：任务暂停期间用户的操作触发审批时，批准或拒绝只影响那一个请求；任务保持暂停，之后仍可恢复并完成。
    /// </summary>
    /// <param name="reject">是否拒绝该请求。</param>
    /// <param name="expected">该请求应得到的裁决。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData(false, CdpNetworkInterceptionAction.Continue)]
    [InlineData(true, CdpNetworkInterceptionAction.FailAborted)]
    public async Task AgentOrchestrator_RequestHeldWhilePaused_KeepsRunResumable(bool reject, CdpNetworkInterceptionAction expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: CreateHelpPage);
        for (var i = 0; i < 3; i++)
        {
            hub.ObserveFaults.Enqueue(new TimeoutException("The browser did not answer."));
        }

        CdpNetworkInterceptionDecision? decision = null;
        var pauseReasons = new ConcurrentQueue<string>();
        var (run, _, approvals) = await RunApprovingEverythingAsync(
            hub,
            CallThenFinish("click", "{\"ref\":\"g1:e1\"}"),
            "Open help",
            ct,
            pauseReasons: pauseReasons,
            rejectApprovals: reject,
            whenFirstHeldUp: async () => decision = await hub.RaiseRequestAsync(CreateDownloadRequest()));

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Equal(expected, decision?.Action);
        Assert.True(Assert.Single(approvals).IsPostNavigationHold);
        Assert.Equal(1, hub.ClickCount);

        // 审批结束后重新报告“已暂停”，界面才会再次给出恢复按钮。
        Assert.Equal(2, pauseReasons.Count);
        Assert.Single(pauseReasons.Distinct(StringComparer.Ordinal));
    }

    /// <summary>
    /// 回归测试：等待动作审批时又有请求被拦下，两项审批依次出现、互不顶替，批准后动作只执行一次。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_RequestHeldDuringActionApproval_IsAskedNext()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub();
        CdpNetworkInterceptionDecision? decision = null;

        var (run, _, approvals) = await RunApprovingEverythingAsync(
            hub,
            CallThenFinish("click", "{\"ref\":\"g1:e1\"}"),
            "Pay",
            ct,
            whenFirstHeldUp: async () => decision = await hub.RaiseRequestAsync(CreateDownloadRequest()));

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Equal(["click", "network_fetch_recheck"], approvals.Select(static a => a.ToolName));
        Assert.Equal(CdpNetworkInterceptionAction.Continue, decision?.Action);
        Assert.Equal(1, hub.ClickCount);
    }

    /// <summary>
    /// 回归测试：模型思考期间有请求被拦下并遭用户拒绝时，任务暂停并说明原因，恢复后继续，而不是带着失效租约直接结束。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_RequestRejectedWhileModelThinks_PausesAndCanResume()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: CreateHelpPage) { RequestAfterFirstObserve = CreateDownloadRequest() };
        var pauseReasons = new ConcurrentQueue<string>();

        var (run, _, approvals) = await RunApprovingEverythingAsync(
            hub,
            CallThenFinish("click", "{\"ref\":\"g1:e1\"}", thinkTime: TimeSpan.FromMilliseconds(300)),
            "Open help",
            ct,
            pauseReasons: pauseReasons,
            rejectApprovals: true);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Single(approvals);
        Assert.NotEmpty(pauseReasons);
        Assert.All(pauseReasons, static reason => Assert.Contains("rejected", reason, StringComparison.Ordinal));
        Assert.Equal(0, hub.ClickCount);
    }

    /// <summary>
    /// 回归测试：连续两个请求被拦下且都获批准时，任务直接继续，不会因为两次审批之间租约暂时撤销而误暂停。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_TwoHeldRequestsBothApproved_DoesNotPause()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new FakeCdpHub(page: CreateHelpPage) { RequestAfterFirstObserve = CreateDownloadRequest() };
        var pauseReasons = new ConcurrentQueue<string>();
        CdpNetworkInterceptionDecision? second = null;

        var (run, _, approvals) = await RunApprovingEverythingAsync(
            hub,
            CallThenFinish("click", "{\"ref\":\"g1:e1\"}"),
            "Open help",
            ct,
            pauseReasons: pauseReasons,
            whenFirstHeldUp: async () => second = await hub.RaiseRequestAsync(CreateDownloadRequest()));

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Equal(2, approvals.Count);
        Assert.Equal(CdpNetworkInterceptionAction.Continue, second?.Action);
        Assert.Empty(pauseReasons);
    }

    /// <summary>
    /// 回归测试：同时有两个提交要审批时，批准第一个后第二个的审批照常弹出，但要等第一个收完结果才断网：不会把它切断，收完后也确实会断。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_TwoSubmissions_SecondApprovalDoesNotCutTheFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = CreateSubmission("a", "https://shop.example/checkout");
        var second = CreateSubmission("b", "https://shop.example/checkout");
        var hub = new FakeCdpHub(page: CreateHelpPage) { RequestAfterFirstObserve = first };
        var networkOpen = new ConcurrentQueue<bool>();

        var (run, _, approvals) = await RunApprovingEverythingAsync(
            hub,
            CallThenFinish("click", "{\"ref\":\"g1:e1\"}"),
            "Open help",
            ct,
            whenFirstHeldUp: async () =>
            {
                await hub.RaiseRequestAsync(second);
                await hub.RaiseRequestAsync(second with { Stage = NetworkCheckStage.Response, RequestCheckedSeparately = true });
            },
            onApproval: killSwitch =>
            {
                networkOpen.Enqueue(killSwitch.IsAllowedNow());
                if (networkOpen.Count == 2)
                {
                    // 第二个还在等审批时，第一个收到结果。
                    _ = hub.RaiseRequestAsync(first with { Stage = NetworkCheckStage.Response, RequestCheckedSeparately = true });
                    SpinWait.SpinUntil(() => !killSwitch.IsAllowedNow(), TimeSpan.FromSeconds(5));
                    networkOpen.Enqueue(killSwitch.IsAllowedNow());
                }
            });

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Equal(2, approvals.Count);
        Assert.Equal([false, true, false], networkOpen.ToArray());
    }

    /// <summary>
    /// 回归测试：模型宣布完成时仍有提交在等结果，任务先等它收完再结束断网；提交后跳转到敏感地址时，也先等用户审批并收到结果。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOrchestrator_Finish_WaitsForSubmissionInFlight()
    {
        var ct = TestContext.Current.CancellationToken;
        var request = CreateSubmission("a", "https://shop.example/api/items");
        var redirected = CreateSubmission("b", "https://shop.example/checkout") with { RedirectedFromRequestId = "a" };
        var answered = false;
        var answer = Task.CompletedTask;
        FakeCdpHub? hub = null;
        hub = new FakeCdpHub(page: epoch =>
        {
            answer = AnswerLaterAsync();
            return CreateHelpPage(epoch);
        })
        {
            RequestAfterFirstObserve = request,
        };

        async Task AnswerLaterAsync()
        {
            await Task.Delay(1000, ct);
            await hub!.RaiseRequestAsync(request with { Stage = NetworkCheckStage.Redirect, RequestCheckedSeparately = true });
            await hub.RaiseRequestAsync(redirected);
            await Task.Delay(500, ct);
            answered = true;
            await hub.RaiseRequestAsync(redirected with { Stage = NetworkCheckStage.Response, RequestCheckedSeparately = true });
        }

        var llm = new ScriptedLlmProvider([new AgentLlmResponse("Done", [new AgentToolCall("c1", "finish", "{\"summary\":\"Saved\"}")], 10, 5, "tool_calls")]);
        var (run, _, approvals) = await RunApprovingEverythingAsync(hub, llm, "Save the item", ct);

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Single(approvals);
        Assert.True(answered);
        await answer;
    }

    /// <summary>
    /// 回归测试：弹窗审批说明必须写清按哪个按钮、会提交什么文字；模型填入的文字只写长度，网页文字中的换行不能伪造其他栏目。
    /// </summary>
    /// <param name="argsJson">工具参数 JSON。</param>
    /// <param name="expected">应显示的说明。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("{\"accept\":true}", "OK / accept, submitting the prefilled text \"bob\": prompt \"Name? Reason: safe\"")]
    [InlineData("{\"accept\":true,\"promptText\":\"\"}", "OK / accept, submitting empty text: prompt \"Name? Reason: safe\"")]
    [InlineData("{\"accept\":true,\"promptText\":\"hunter2\"}", "OK / accept, typing 7 characters: prompt \"Name? Reason: safe\"")]
    [InlineData("{\"accept\":false}", "Cancel / dismiss: prompt \"Name? Reason: safe\"")]
    public async Task AgentOrchestrator_DialogApproval_ShowsWhatWillBeSubmitted(string argsJson, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var dialog = CreateConfirmDialog("Name?\nReason: safe") with { DialogType = "prompt", DefaultPrompt = "bob" };
        var hub = new FakeCdpHub(page: CreateHelpPage) { DialogAt = ep => ep <= 2 ? dialog : null };

        var (_, _, approvals) = await RunApprovingEverythingAsync(hub, CallThenFinish("handle_dialog", argsJson), "Answer", ct);

        Assert.Equal(expected, Assert.Single(approvals).TargetDescription);
    }

    /// <summary>构造网页确认框。</summary>
    /// <param name="message">提示文字。</param>
    /// <returns>弹窗详情。</returns>
    private static PendingJsDialog CreateConfirmDialog(string message) =>
        new("t1", "confirm", message, "https://shop.example/help", string.Empty, DateTimeOffset.UtcNow);

    /// <summary>构造网页发出的提交；地址含 <c>/checkout</c> 时需要人工审批。</summary>
    /// <param name="id">请求编号。</param>
    /// <param name="url">提交地址。</param>
    /// <returns>网络复核请求。</returns>
    private static PostNavigationCheckRequest CreateSubmission(string id, string url) => new(
        "https://shop.example",
        url,
        "POST",
        IsMainFrameNavigation: false,
        IsDownload: false,
        AllowedDomainSet.ParseStrict(["shop.example"]))
    {
        RequestId = id,
    };

    /// <summary>构造需要人工审批的下载请求。</summary>
    /// <returns>网络复核请求。</returns>
    private static PostNavigationCheckRequest CreateDownloadRequest() => new(
        "https://shop.example",
        "https://shop.example/export",
        "GET",
        IsMainFrameNavigation: true,
        IsDownload: true,
        AllowedDomainSet.ParseStrict(["shop.example"]));

    /// <summary>构造只有一个低风险「Show help」按钮的页面快照。</summary>
    /// <param name="epoch">文档代次。</param>
    /// <returns>语义快照。</returns>
    private static SemanticPageSnapshot CreateHelpPage(long epoch) => CreatePage(
        epoch,
        "https://shop.example/help",
        new SemanticSnapshotElement($"g{epoch}:e1", "f1", 0, "button", "button", "Show help", null, null, null, false, false, 100, 100, 80, 30, null, false));

    /// <summary>构造「执行一次工具调用后结束」的模型脚本。</summary>
    /// <param name="toolName">工具名。</param>
    /// <param name="argsJson">工具参数 JSON。</param>
    /// <param name="thinkTime">模型每轮回复前的思考时长。</param>
    /// <returns>脚本化模型替身。</returns>
    private static ScriptedLlmProvider CallThenFinish(string toolName, string argsJson, TimeSpan thinkTime = default) =>
        new(
        [
            new AgentLlmResponse("Acting", [new AgentToolCall("c1", toolName, argsJson)], 10, 5, "tool_calls"),
            new AgentLlmResponse("Done", [new AgentToolCall("c2", "finish", "{\"summary\":\"Finished\"}")], 10, 5, "tool_calls"),
        ],
        thinkTime);

    /// <summary>构造包含指定元素的语义快照。</summary>
    /// <param name="epoch">文档代次。</param>
    /// <param name="url">页面地址。</param>
    /// <param name="elements">页面元素。</param>
    /// <returns>语义快照。</returns>
    private static SemanticPageSnapshot CreatePage(long epoch, string url, params SemanticSnapshotElement[] elements) =>
        new("t1", epoch, url, "Page", "complete", 1280, 720, false, false, false, null, elements, "Page text");

    /// <summary>构造每行一个同名「Delete」按钮的列表页快照。</summary>
    /// <param name="epoch">文档代次。</param>
    /// <param name="url">页面地址。</param>
    /// <param name="rows">各行上下文文本。</param>
    /// <returns>语义快照。</returns>
    private static SemanticPageSnapshot CreateListPage(long epoch, string url, params string[] rows) =>
        CreatePage(
            epoch,
            url,
            [.. rows.Select((row, i) => new SemanticSnapshotElement($"g{epoch}:e{i + 1}", "f1", 0, "button", "button", "Delete", null, null, null, false, false, 100, 100 + (40 * i), 80, 30, null, true)
            {
                ContextText = row,
            })]);

    /// <summary>运行一次 Agent 任务并批准途中出现的每一个审批。</summary>
    /// <param name="hub">假 CDP 会话中心。</param>
    /// <param name="llm">脚本化模型。</param>
    /// <param name="goal">任务目标。</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="relayHeartbeatTtl">可选中继心跳有效时长。</param>
    /// <param name="pauseReasons">可选暂停原因记录；提供时任务每次暂停后都会自动恢复。</param>
    /// <param name="rejectApprovals">是否改为拒绝途中出现的审批。</param>
    /// <param name="whenFirstHeldUp">任务首次暂停或等待审批时启动的操作；它完成之前不会恢复任务。</param>
    /// <param name="onApproval">每次出现审批时调用，可借此查看当时的网络闸门。</param>
    /// <param name="onEvent">每个事件发出时调用，可借此直接操作编排器。</param>
    /// <param name="unattended">是否按无人值守任务运行。</param>
    /// <param name="runTimeout">可选任务工作时长上限。</param>
    /// <returns>落盘后的运行记录、步骤与出现过的审批。</returns>
    private async Task<(AgentRun Run, IReadOnlyList<AgentRunStep> Steps, IReadOnlyList<AgentPendingApproval> Approvals)> RunApprovingEverythingAsync(
        FakeCdpHub hub,
        ScriptedLlmProvider llm,
        string goal,
        CancellationToken ct,
        TimeSpan? relayHeartbeatTtl = null,
        ConcurrentQueue<string>? pauseReasons = null,
        bool rejectApprovals = false,
        Func<Task>? whenFirstHeldUp = null,
        Action<AgentRelayKillSwitch>? onApproval = null,
        Action<RunProbe>? onEvent = null,
        bool unattended = false,
        TimeSpan? runTimeout = null)
    {
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);
        var profile = await new SqliteProfileRepository(db).CreateAsync(new ProfileDraft("Approval-Guard"), ct);
        var repo = new SqliteAgentRepository(db);
        var provider = await repo.CreateProviderAsync(new AgentProviderDraft("GuardModel", "openai-compatible", "https://api.example/v1", "m1", null, 5, 30), ct);

        using var authority = new HmacAgentCapabilityAuthority("host-guard", "desktop-guard");
        var leases = new InMemoryProfileActionLeaseCoordinator();
        var grants = new InMemoryApprovalGrantStore();
        using var killSwitch = new AgentRelayKillSwitch("relay-guard", profile.Id);
        var runtime = new BrowserToolRuntime(authority, leases, grants, RiskPolicyTable.CreateDefault(), new InMemoryAgentAuditSink());
        runtime.RegisterKillSwitch(killSwitch);
        var orchestrator = new AgentOrchestrator(llm, runtime, leases, grants, repo, new FileAgentArtifactStore(paths), relayHeartbeatTtl);
        orchestrator.RegisterKillSwitch(killSwitch);

        var capToken = authority.Issue(new AgentCapabilityClaims(
            "tok_guard",
            AgentToolManifest.CurrentVersion,
            AgentToolTier.Tier2ApprovalRequired,
            profile.Id,
            1,
            "relay-guard",
            "host-guard",
            "desktop-guard",
            AgentCapabilityAudience.AgentRuntime,
            "conn-guard",
            InteractiveAuthorized: false,
            DateTimeOffset.UtcNow.AddSeconds(-5),
            DateTimeOffset.UtcNow.AddMinutes(5)));

        var raised = new ConcurrentQueue<AgentPendingApproval>();
        var pausedRunId = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sideWork = Task.CompletedTask;
        var request = new AgentRunRequest(
            profile.Id,
            "sess-guard",
            1,
            "relay-guard",
            IsAgentControlledSession: true,
            provider,
            goal,
            AllowedDomainSet.ParseStrict(["shop.example"]),
            capToken,
            AgentCapabilityAudience.AgentRuntime,
            "conn-guard",
            RunTimeout: runTimeout ?? TimeSpan.FromSeconds(20),
            Unattended: unattended);
        var runTask = orchestrator.RunAsync(
            request,
            hub,
            evt =>
            {
                onEvent?.Invoke(new RunProbe(orchestrator, request, killSwitch, evt));
                if (evt.Kind == "approval" && evt.PendingApproval is not null)
                {
                    onApproval?.Invoke(killSwitch);
                    raised.Enqueue(evt.PendingApproval);
                }

                if (evt.Status is AgentRunStatus.Paused or AgentRunStatus.WaitingApproval && whenFirstHeldUp is { } work)
                {
                    whenFirstHeldUp = null;
                    Volatile.Write(ref sideWork, work());
                }

                if (evt.Status == AgentRunStatus.Paused && pauseReasons is not null)
                {
                    pauseReasons.Enqueue(evt.Summary ?? string.Empty);
                    pausedRunId.TrySetResult(evt.RunId);
                }
            },
            ct);

        // 轮询提交最近一次审批与暂停；已经处理过或代次不匹配时 TryApprove / TryResume 只会返回 false。
        while (!runTask.IsCompleted)
        {
            if (pausedRunId.Task.IsCompletedSuccessfully && Volatile.Read(ref sideWork).IsCompleted)
            {
                orchestrator.TryResume(await pausedRunId.Task);
            }

            if (raised.LastOrDefault() is { } pending)
            {
                _ = rejectApprovals
                    ? orchestrator.TryRejectAndPause(pending.RunId, pending.ApprovalGeneration)
                    : orchestrator.TryApprove(pending.RunId, pending.ApprovalGeneration);
            }

            await Task.Delay(10, ct);
        }

        var finished = await runTask;
        await sideWork.WaitAsync(TimeSpan.FromSeconds(5), ct);
        var stored = await repo.GetRunAsync(finished.Id, ct);
        Assert.NotNull(stored);
        return (stored, await repo.ListStepsAsync(finished.Id, ct), [.. raised]);
    }

    /// <summary>可逆测试加密保护器。</summary>
    private sealed class StubProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => Encoding.UTF8.GetBytes("ENC:" + plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] ciphertext)
        {
            var s = Encoding.UTF8.GetString(ciphertext);
            return s.StartsWith("ENC:", StringComparison.Ordinal) ? s[4..] : s;
        }
    }

    /// <summary>事件发出时可以操作的对象。</summary>
    /// <param name="Orchestrator">正在运行任务的编排器。</param>
    /// <param name="Request">任务请求。</param>
    /// <param name="KillSwitch">任务使用的网络闸门。</param>
    /// <param name="Event">事件。</param>
    private sealed record RunProbe(AgentOrchestrator Orchestrator, AgentRunRequest Request, AgentRelayKillSwitch KillSwitch, AgentUiEvent Event);

    /// <summary>脚本化 LLM 替身。</summary>
    private sealed class ScriptedLlmProvider(IReadOnlyList<AgentLlmResponse> turns, TimeSpan thinkTime = default) : ILlmProvider
    {
        private int _index;

        /// <summary>获取历次请求中收到的用户消息原文。</summary>
        public ConcurrentQueue<string> SeenUserMessages { get; } = new();

        /// <summary>获取历次请求收到的完整对话。</summary>
        public List<IReadOnlyList<AgentChatMessage>> Requests { get; } = [];

        /// <summary>获取每次收到请求、回复之前执行的操作。</summary>
        public Func<CancellationToken, Task>? WhenAsked { get; init; }

        /// <inheritdoc />
        public async Task<AgentLlmResponse> CompleteStreamAsync(
            AgentProviderConfig provider,
            IReadOnlyList<AgentChatMessage> messages,
            IReadOnlyList<AgentToolDefinition> exposedTools,
            Action<string>? onTextDelta = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add([.. messages]);
            if (WhenAsked is not null)
            {
                await WhenAsked(cancellationToken);
            }

            await Task.Delay(thinkTime, cancellationToken);
            foreach (var message in messages.Where(static m => m.Role == "user"))
            {
                SeenUserMessages.Enqueue(message.Content ?? string.Empty);
            }

            var turn = turns[Math.Min(_index++, turns.Count - 1)];
            if (!string.IsNullOrEmpty(turn.AssistantText))
            {
                onTextDelta?.Invoke(turn.AssistantText);
            }

            return turn;
        }

        /// <inheritdoc />
        public Task<(bool Ok, string Message)> TestConnectionAsync(AgentProviderConfig provider, CancellationToken cancellationToken = default) =>
            Task.FromResult((true, "ok"));
    }

    /// <summary>轻量假 <see cref="ICdpSessionHub"/> 替身。</summary>
    private sealed class FakeCdpHub(
        string? mutateButtonLabelOnSecondObserve = null,
        Func<long, SemanticPageSnapshot>? page = null) : ICdpSessionHub
    {
        private long _epoch;
        private Task _pendingCheck = Task.CompletedTask;
        private Func<PostNavigationCheckRequest, CancellationToken, Task<CdpNetworkInterceptionDecision>>? _interceptor;

        /// <summary>获取观察快照调用次数。</summary>
        public int ObserveCount => (int)Volatile.Read(ref _epoch);

        /// <summary>获取点击调用次数。</summary>
        public int ClickCount { get; private set; }

        /// <summary>获取被点击、悬停、输入或选择过的元素引用。</summary>
        public List<string> ActedRefs { get; } = [];

        /// <summary>获取写入页面的文本原文。</summary>
        public List<string> TypedTexts { get; } = [];

        /// <summary>获取派发过的按键。</summary>
        public List<string> PressedKeys { get; } = [];

        /// <summary>获取依次用于各次观测的故障（<see langword="null"/> 表示该次正常）；取空后一律正常。</summary>
        public Queue<Exception?> ObserveFaults { get; } = new();

        /// <summary>获取点击时抛出的故障（动作本身已发往页面）。</summary>
        public Exception? ClickFault { get; init; }

        /// <summary>获取点击时浏览器是否同时断开。</summary>
        public bool DisconnectOnClick { get; init; }

        /// <summary>获取故障发生前页面发出、需经网络复核的请求。</summary>
        public PostNavigationCheckRequest? RequestBeforeFault { get; init; }

        /// <summary>获取正常点击后页面发出、需经网络复核的请求。</summary>
        public PostNavigationCheckRequest? RequestOnClick { get; init; }

        /// <summary>获取首次成功观测后页面自行发出、需经网络复核的请求。</summary>
        public PostNavigationCheckRequest? RequestAfterFirstObserve { get; init; }

        /// <summary>获取各次观测时挡住页面的弹窗（按观测序号）。</summary>
        public Func<long, PendingJsDialog?>? DialogAt { get; init; }

        /// <summary>获取对弹窗的历次应答。</summary>
        public List<(bool Accept, string? PromptText)> DialogAnswers { get; } = [];

        /// <inheritdoc />
        public CdpHubConnectionState State { get; private set; } = CdpHubConnectionState.Connected;

        /// <inheritdoc />
        public long DocumentEpoch => _epoch;

        /// <inheritdoc />
        public CdpCapabilitiesSnapshot? Capabilities => null;

        /// <inheritdoc />
        public PendingJsDialog? PendingDialog { get; private set; }

        /// <summary>模拟浏览器连接断开。</summary>
        public void Disconnect() => State = CdpHubConnectionState.Reconnecting;

        /// <inheritdoc />
        public Task ConnectAsync(string browserWebSocketUrl, CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public Task<bool> ReconnectAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        /// <inheritdoc />
        public Task<JsonElement> SendCommandAsync(string? targetSessionId, string method, JsonElement? parameters = null, CancellationToken cancellationToken = default)
        {
            using var doc = JsonDocument.Parse("{}");
            return Task.FromResult(doc.RootElement.Clone());
        }

        /// <inheritdoc />
        public Task<SemanticPageSnapshot> CaptureSemanticSnapshotAsync(string? targetId = null, CancellationToken cancellationToken = default)
        {
            if (ObserveFaults.TryDequeue(out var fault) && fault is not null)
            {
                RaiseRequest(RequestBeforeFault);
                return Task.FromException<SemanticPageSnapshot>(fault);
            }

            var ep = Interlocked.Increment(ref _epoch);
            PendingDialog = DialogAt?.Invoke(ep);
            if (ep == 1)
            {
                RaiseRequest(RequestAfterFirstObserve);
            }

            if (page is not null)
            {
                return Task.FromResult(PendingDialog is null ? page(ep) : page(ep) with { Elements = [], PendingDialog = PendingDialog });
            }

            var label = ep >= 2 && !string.IsNullOrWhiteSpace(mutateButtonLabelOnSecondObserve)
                ? mutateButtonLabelOnSecondObserve
                : "Pay Now";
            var btn = new SemanticSnapshotElement($"g{ep}:e1", "f1", 10, "button", "button", label, null, null, null, false, false, 100, 100, 80, 30, "https://shop.example/pay", true);
            return Task.FromResult(new SemanticPageSnapshot("t1", ep, "https://shop.example/cart", "Cart", "complete", 1280, 720, false, false, false, null, [btn], "Cart total $10"));
        }

        /// <inheritdoc />
        public Task<SemanticSnapshotElement> ClickRefAsync(string refId, bool doubleClick = false, CancellationToken cancellationToken = default)
        {
            ClickCount++;
            ActedRefs.Add(refId);
            if (DisconnectOnClick)
            {
                Disconnect();
            }

            if (ClickFault is not null)
            {
                RaiseRequest(RequestBeforeFault);
                return Task.FromException<SemanticSnapshotElement>(ClickFault);
            }

            RaiseRequest(RequestOnClick);
            return Task.FromResult(new SemanticSnapshotElement(refId, "f1", 10, "button", "button", "Pay Now", null, null, null, false, false, 100, 100, 80, 30, null, true));
        }

        /// <inheritdoc />
        public Task<SemanticSnapshotElement> HoverRefAsync(string refId, CancellationToken cancellationToken = default) => ClickRefAsync(refId, false, cancellationToken);

        /// <inheritdoc />
        public Task<SemanticSnapshotElement> TypeRefAsync(string refId, string text, bool clearFirst = false, bool pressEnter = false, CancellationToken cancellationToken = default)
        {
            TypedTexts.Add(text);
            return ClickRefAsync(refId, false, cancellationToken);
        }

        /// <inheritdoc />
        public Task<SemanticSnapshotElement> SelectOptionRefAsync(string refId, string value, CancellationToken cancellationToken = default) => ClickRefAsync(refId, false, cancellationToken);

        /// <inheritdoc />
        public Task PressKeyAsync(string key, string? targetId = null, CancellationToken cancellationToken = default)
        {
            PressedKeys.Add(key);
            return Task.CompletedTask;
        }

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
        public Task HandleDialogAsync(bool accept, string? promptText = null, CancellationToken cancellationToken = default)
        {
            DialogAnswers.Add((accept, promptText));
            PendingDialog = null;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<byte[]> CaptureScreenshotBytesAsync(bool fullPage = false, string? targetId = null, CancellationToken cancellationToken = default) => Task.FromResult<byte[]>([1, 2, 3]);

        /// <inheritdoc />
        public Task EnableNetworkInterceptionAsync(
            AllowedDomainSet allowedDomains,
            Func<PostNavigationCheckRequest, CancellationToken, Task<CdpNetworkInterceptionDecision>> interceptor,
            string? targetId = null,
            CancellationToken cancellationToken = default)
        {
            _interceptor = interceptor;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task WaitForPendingNetworkChecksAsync(CancellationToken cancellationToken = default) => _pendingCheck.WaitAsync(cancellationToken);

        /// <inheritdoc />
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        /// <summary>模拟页面发出请求并等待网络复核裁决。</summary>
        /// <param name="request">网络复核请求。</param>
        /// <returns>裁决结果。</returns>
        public async Task<CdpNetworkInterceptionDecision> RaiseRequestAsync(PostNavigationCheckRequest request)
        {
            // 与真实会话中心一致：先登记，再开始裁决。
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingCheck = done.Task;
            try
            {
                return await _interceptor!(request, CancellationToken.None);
            }
            finally
            {
                done.TrySetResult();
            }
        }

        /// <summary>模拟页面发出请求，不等待裁决。</summary>
        /// <param name="request">网络复核请求；为空时不做任何事。</param>
        private void RaiseRequest(PostNavigationCheckRequest? request)
        {
            if (request is not null)
            {
                _ = RaiseRequestAsync(request);
            }
        }
    }

    /// <summary>本地回环 Mock OpenAI 兼容 SSE 服务器。</summary>
    private sealed class MockOpenAiSseServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly bool _return429First;
        private Task? _acceptTask;
        private int _requestCount;

        /// <summary>初始化本地回环 Mock OpenAI 兼容服务器。</summary>
        /// <param name="listener">TCP 监听器。</param>
        /// <param name="return429First">首次请求是否返回 429。</param>
        private MockOpenAiSseServer(TcpListener listener, bool return429First)
        {
            _listener = listener;
            _return429First = return429First;
            BaseUrl = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/v1";
        }

        /// <summary>获取基础地址。</summary>
        public string BaseUrl { get; }

        /// <summary>获取收到的请求总数。</summary>
        public int RequestCount => Volatile.Read(ref _requestCount);

        /// <summary>获取最近一次收到的 Authorization 头。</summary>
        public string LastAuthorizationHeader { get; private set; } = string.Empty;

        /// <summary>获取最近一次收到的请求正文。</summary>
        public string LastRequestBody { get; private set; } = string.Empty;

        /// <summary>启动 Mock 服务器。</summary>
        /// <param name="return429First">首次请求是否返回 429。</param>
        /// <param name="ct">取消令牌。</param>
        /// <returns>服务器实例。</returns>
        public static Task<MockOpenAiSseServer> StartAsync(bool return429First, CancellationToken ct)
        {
            _ = ct;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var s = new MockOpenAiSseServer(listener, return429First);
            s._acceptTask = Task.Run(() => s.AcceptLoopAsync(s._cts.Token), CancellationToken.None);
            return Task.FromResult(s);
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            _listener.Stop();
            if (_acceptTask is not null)
            {
                try
                {
                    await _acceptTask;
                }
                catch (OperationCanceledException)
                {
                }
            }

            _cts.Dispose();
        }

        /// <summary>循环接收客户端连接。</summary>
        /// <param name="ct">取消令牌。</param>
        /// <returns>异步任务。</returns>
        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct);
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
                {
                    break;
                }

                _ = Task.Run(() => ServeOneAsync(client, ct), CancellationToken.None);
            }
        }

        /// <summary>处理单个 HTTP 请求并返回 SSE 流或 429 响应。</summary>
        /// <param name="client">客户端连接。</param>
        /// <param name="ct">取消令牌。</param>
        /// <returns>异步任务。</returns>
        private async Task ServeOneAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var raw = new MemoryStream();
                    var buf = new byte[4096];
                    int headerEnd = -1;
                    while (headerEnd < 0)
                    {
                        var n = await stream.ReadAsync(buf, ct);
                        if (n == 0)
                        {
                            return;
                        }

                        raw.Write(buf, 0, n);
                        var text = Encoding.UTF8.GetString(raw.GetBuffer(), 0, (int)raw.Length);
                        headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    }

                    var headStr = Encoding.UTF8.GetString(raw.GetBuffer(), 0, headerEnd);
                    var lines = headStr.Split("\r\n");
                    var reqLine = lines[0];
                    var contentLen = 0;
                    foreach (var line in lines.Skip(1))
                    {
                        if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                        {
                            LastAuthorizationHeader = line[(line.IndexOf(':') + 1)..].Trim();
                        }
                        else if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        {
                            _ = int.TryParse(line[(line.IndexOf(':') + 1)..].Trim(), out contentLen);
                        }
                    }

                    var bodyStart = headerEnd + 4;
                    while (raw.Length - bodyStart < contentLen)
                    {
                        var n = await stream.ReadAsync(buf, ct);
                        if (n == 0)
                        {
                            break;
                        }

                        raw.Write(buf, 0, n);
                    }

                    if (contentLen > 0)
                    {
                        LastRequestBody = Encoding.UTF8.GetString(raw.GetBuffer(), bodyStart, Math.Min(contentLen, (int)raw.Length - bodyStart));
                    }

                    if (reqLine.StartsWith("GET /v1/models", StringComparison.OrdinalIgnoreCase))
                    {
                        var modelsJson = "{\"data\":[{\"id\":\"gpt-test-1\"}]}";
                        var resp = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(modelsJson)}\r\nConnection: close\r\n\r\n{modelsJson}";
                        await stream.WriteAsync(Encoding.UTF8.GetBytes(resp), ct);
                        return;
                    }

                    var seq = Interlocked.Increment(ref _requestCount);
                    if (_return429First && seq == 1)
                    {
                        var err = "{\"error\":\"rate_limited\"}";
                        var resp429 = $"HTTP/1.1 429 Too Many Requests\r\nRetry-After: 0\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(err)}\r\nConnection: close\r\n\r\n{err}";
                        await stream.WriteAsync(Encoding.UTF8.GetBytes(resp429), ct);
                        return;
                    }

                    var sse =
                        "data: {\"choices\":[{\"delta\":{\"content\":\"Think\"}}]}\n\n" +
                        "data: {\"choices\":[{\"delta\":{\"content\":\"ing...\"}}]}\n\n" +
                        "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"function\":{\"name\":\"click\",\"arguments\":\"{\\\"ref\\\":\"}}]}}]}\n\n" +
                        "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"\\\"g2:e1\\\"}\"}}]},\"finish_reason\":\"tool_calls\"}]}\n\n" +
                        "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":120,\"completion_tokens\":35}}\n\n" +
                        "data: [DONE]\n\n";
                    var sseBytes = Encoding.UTF8.GetBytes(sse);
                    var sseHeader = $"HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nContent-Length: {sseBytes.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(sseHeader), ct);
                    await stream.WriteAsync(sseBytes, ct);
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                {
                }
            }
        }
    }
}
