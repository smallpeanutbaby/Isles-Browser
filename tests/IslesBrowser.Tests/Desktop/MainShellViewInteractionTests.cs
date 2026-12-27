using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Desktop;
using IslesBrowser.Desktop.Services;
using IslesBrowser.Desktop.Views;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Tests.Agent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace IslesBrowser.Tests.Desktop;

/// <summary>
/// 在无界面的 AwAUI 根节点上操作主窗口，验证用户能看到的行为：保存冲突不丢输入、删除前确认、
/// 审批逐个显示并在失效时说明原因，以及侧边栏发起的任务可在桌面端控制。
/// </summary>
public sealed class MainShellViewInteractionTests : IDisposable
{
    private const string Locale = "en-US";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-shell-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证导入备份后，若有环境换了新编号，提示会列出名称并使用警告样式。
    /// </summary>
    [Fact]
    public void ImportMessage_NamesProfilesThatGotNewIds()
    {
        var plain = MainShellView.DescribeImportOutcome(Locale, new WorkspaceImportOutcome(new WorkspaceImportResult(3, 1), [], []));
        Assert.Equal(AlertTone.Success, plain.Tone);

        var renewed = MainShellView.DescribeImportOutcome(
            Locale,
            new WorkspaceImportOutcome(new WorkspaceImportResult(7, 1, ["A1", "A2", "A3", "A4", "A5", "A6"]), [], []));
        Assert.Equal(AlertTone.Warning, renewed.Tone);
        Assert.Contains("A1, A2, A3, A4, A5 …", renewed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("A6", renewed.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证编辑期间环境在别处被修改时，不覆盖也不丢失用户的输入，再次保存以用户的内容为准。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task FingerprintConflict_KeepsInput_AndSavesOnSecondTry()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = await BuildServicesAsync(ct);
        var controller = services.GetRequiredService<WorkspaceController>();
        var (profile, _) = await controller.CreateProfileAsync(new ProfileDraft("Shop-01"), ct);
        var root = new UIRoot();
        using var view = MountShell(root, services, services.GetRequiredService<AgentWorkspaceController>());

        var editLabel = Localized("profiles.action.editFp");
        await WaitUntilAsync(root, () => Elements(root).Any(e => e is ButtonElement && e.AriaLabel == editLabel), ct);
        root.Input.DispatchClick(Elements(root).First(e => e is ButtonElement && e.AriaLabel == editLabel));
        root.RunUntilIdle();
        Click(root, "dialog.fp.rerollSeeds");
        await controller.UpdateProfileAsync(profile.Id, new ProfileDraft("Renamed-Elsewhere"), null, cancellationToken: ct);

        Click(root, "dialog.fp.submit");
        await WaitUntilAsync(root, () => FindButton(root, Localized("dialog.fp.reloadLatest")) is not null, ct);
        Assert.True(HasText(root, Localized("dialog.fp.concurrencyConflict")));
        var untouched = await controller.GetProfileByIdAsync(profile.Id, ct);
        Assert.Equal("Renamed-Elsewhere", untouched!.Name);
        Assert.Null(untouched.FingerprintOverrides?.CanvasSeed);

        Click(root, "dialog.fp.submit");
        await WaitUntilAsync(root, () => HasText(root, ShellLocalization.Tf(Locale, "profiles.fingerprintSaved", "Shop-01")), ct);
        var saved = await controller.GetProfileByIdAsync(profile.Id, ct);
        Assert.Equal("Shop-01", saved!.Name);
        Assert.NotNull(saved.FingerprintOverrides?.CanvasSeed);
        root.Unmount();
    }

    /// <summary>
    /// 验证删除模型前先请用户确认，取消时什么都不删，确认后才删除。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task DeleteModel_AsksFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = await BuildServicesAsync(ct);
        var agent = services.GetRequiredService<AgentWorkspaceController>();
        var repository = services.GetRequiredService<IAgentRepository>();
        var (vendor, _) = await agent.SaveOperatorAsync(null, "Vendor", "https://api.example.test/v1", "sk-synthetic-delete-model-key", ct);
        await agent.AddOperatorModelAsync(vendor.Id, "model-a", ct);
        var root = new UIRoot();
        using var view = MountShell(root, services, agent);
        Navigate(root, "nav.agentModels");
        await WaitUntilAsync(root, () => FindByClass(root, "isles-icon-danger") is not null, ct);

        root.Input.DispatchClick(FindByClass(root, "isles-icon-danger")!);
        root.RunUntilIdle();
        Assert.True(HasText(root, Localized("confirm.deleteModel.title")));
        Click(root, "common.cancel");
        Assert.Single(await repository.ListProvidersAsync(ct));

        root.Input.DispatchClick(FindByClass(root, "isles-icon-danger")!);
        root.RunUntilIdle();
        Click(root, "common.delete");
        await WaitUntilAsync(root, () => FindByClass(root, "isles-icon-danger") is null, ct);
        Assert.Empty(await repository.ListProvidersAsync(ct));
        root.Unmount();
    }

    /// <summary>
    /// 验证供应商没有保存成功时，用户输入的 API Key 仍留在表单里。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SaveOperator_KeepsTypedKey_WhenSavingFails()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = await BuildServicesAsync(ct);
        await ExecuteSqlAsync(
            services,
            "CREATE TRIGGER block_operator BEFORE INSERT ON agent_operators BEGIN SELECT RAISE(ABORT, 'blocked by test'); END;",
            ct);
        var root = new UIRoot();
        using var view = MountShell(root, services, services.GetRequiredService<AgentWorkspaceController>());
        Navigate(root, "nav.agentOperators");
        view.SetNewProviderApiKeyForTest("sk-synthetic-keep-on-failure");
        root.RunUntilIdle();

        Click(root, "operators.form.saveBtn");
        await WaitUntilAsync(root, () => Texts(root).Any(t => t.Contains("blocked by test", StringComparison.Ordinal)), ct);
        Assert.Equal("sk-synthetic-keep-on-failure", view.NewProviderApiKeyForTest);
        root.Unmount();
    }

    /// <summary>
    /// 验证内容在应用之外被改动过的技能标记为不可用，点击“立即使用”不会带入新任务。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task TamperedSkill_CannotBeUsed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = await BuildServicesAsync(ct);
        var agent = services.GetRequiredService<AgentWorkspaceController>();
        await agent.SaveSkillAsync("Daily check", "Open the dashboard", ["shop.example"], ct);
        await ExecuteSqlAsync(services, "UPDATE agent_skills SET prompt_template = 'Do something else';", ct);
        var root = new UIRoot();
        using var view = MountShell(root, services, agent);

        Navigate(root, "nav.agentSkills");
        await WaitUntilAsync(root, () => HasText(root, Localized("skills.list.unusable")), ct);
        Click(root, "skills.list.useBtn");
        Assert.Equal(NavSection.AgentSkills, view.ActiveSection);
        root.Unmount();
    }

    /// <summary>
    /// 验证几个任务同时等待审批时逐个显示，处理完一项后紧接着的点击不会批准下一项，决定未被接受时说明原因。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Approvals_ShowOneAtATime_AndTellWhenNoLongerNeeded()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = await BuildServicesAsync(ct);
        var root = new UIRoot();
        using var view = MountShell(root, services, services.GetRequiredService<AgentWorkspaceController>());
        var first = CreateApproval(Guid.NewGuid(), Guid.NewGuid(), 1, "First order");
        var second = CreateApproval(Guid.NewGuid(), Guid.NewGuid(), 2, "Second order");

        view.InjectPendingApprovalForTest(first);
        view.InjectPendingApprovalForTest(second);
        root.RunUntilIdle();
        Assert.True(HasText(root, "First order"));
        Assert.True(HasText(root, "Detail of First order"));
        Assert.True(HasText(root, Localized("agent.approval.reason.payment")));
        Assert.False(HasText(root, "Second order"));

        // 视图里没有真正运行的任务，决定一定不会被接受。
        var startedAt = Environment.TickCount64;
        Click(root, "agent.approval.rejectBtn");
        Assert.Equal((1L, (bool?)false, 1L), view.LastApprovalResolutionForTest);
        Assert.True(HasText(root, Localized("agent.approval.stale")));
        Assert.True(HasText(root, "Second order"));

        Click(root, "agent.approval.approveBtn");
        if (Environment.TickCount64 - startedAt < 500)
        {
            Assert.Equal(1, view.LastApprovalResolutionForTest.Count);
        }

        await Task.Delay(TimeSpan.FromMilliseconds(600), ct);
        if (view.LastApprovalResolutionForTest.Count == 1)
        {
            Click(root, "agent.approval.approveBtn");
        }

        Assert.Equal((2L, (bool?)true, 2L), view.LastApprovalResolutionForTest);
        root.Unmount();
    }

    /// <summary>
    /// 验证浏览器侧边栏发起的任务可在桌面端暂停、恢复和取消：真正停下前显示“正在暂停”，操作没有生效时说明原因，
    /// 在别处处理过的审批会自动收起。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SidePanelRun_CanBeControlledFromDesktop()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = await BuildServicesAsync(ct);
        var orchestrator = new ScriptedOrchestrator();
        using var agent = CreateAgentController(services, orchestrator);
        var root = new UIRoot();
        using var view = MountShell(root, services, agent);
        Navigate(root, "nav.newTask");
        var profileId = (await services.GetRequiredService<IProfileRepository>().CreateAsync(new ProfileDraft("Side-Panel"), ct)).Id;
        using var killSwitch = new AgentRelayKillSwitch("relay-desktop-control", profileId);
        var runTask = StartSidePanelRunAsync(services, agent, killSwitch, profileId, ct);
        await WaitUntilAsync(root, () => FindButton(root, Localized("agent.pauseBtn")) is not null, ct);

        Click(root, "agent.pauseBtn");
        Assert.NotNull(FindButton(root, Localized("agent.pausingBtn")));
        orchestrator.Emit("status", AgentRunStatus.Paused);
        await WaitUntilAsync(root, () => FindButton(root, Localized("agent.resumeBtn")) is not null, ct);

        orchestrator.AcceptResume = false;
        Click(root, "agent.resumeBtn");
        Assert.True(HasText(root, Localized("agent.err.controlRefused")));
        Assert.NotNull(FindButton(root, Localized("agent.resumeBtn")));
        orchestrator.AcceptResume = true;
        Click(root, "agent.resumeBtn");
        Assert.NotNull(FindButton(root, Localized("agent.pauseBtn")));

        orchestrator.Pending = CreateApproval(orchestrator.RunId, profileId, 7, "Pay order");
        orchestrator.Emit("approval", AgentRunStatus.WaitingApproval, orchestrator.Pending);
        await WaitUntilAsync(root, () => FindButton(root, Localized("agent.approval.rejectBtn")) is not null, ct);
        orchestrator.Pending = null;
        orchestrator.Emit("status", AgentRunStatus.Running);
        await WaitUntilAsync(root, () => HasText(root, Localized("agent.approval.stale")), ct);

        root.Input.DispatchClick(FindByTestId(root, "agent-cancel-btn")!);
        Assert.Equal(AgentRunStatus.Cancelled, (await runTask.WaitAsync(TimeSpan.FromSeconds(10), ct)).Status);
        await WaitUntilAsync(root, () => FindByTestId(root, "agent-send-btn") is not null, ct);
        root.Unmount();
    }

    /// <summary>
    /// 验证用户离开侧边栏任务去新建任务后，该任务后续的进度不会再占用画布，发送按钮一直可用。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SidePanelRun_DoesNotTakeOverAgain_AfterUserOpensNewTask()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = await BuildServicesAsync(ct);
        var orchestrator = new ScriptedOrchestrator();
        using var agent = CreateAgentController(services, orchestrator);
        var root = new UIRoot();
        using var view = MountShell(root, services, agent);
        Navigate(root, "nav.newTask");
        var profileId = (await services.GetRequiredService<IProfileRepository>().CreateAsync(new ProfileDraft("Side-Panel"), ct)).Id;
        using var killSwitch = new AgentRelayKillSwitch("relay-new-task", profileId);
        var runTask = StartSidePanelRunAsync(services, agent, killSwitch, profileId, ct);
        await WaitUntilAsync(root, () => FindButton(root, Localized("agent.pauseBtn")) is not null, ct);

        Navigate(root, "nav.newTask");
        Assert.NotNull(FindByTestId(root, "agent-send-btn"));
        var applied = view.AgentEventAppliedCountForTest;
        orchestrator.Emit("status", AgentRunStatus.Running);
        await WaitUntilAsync(root, () => view.AgentEventAppliedCountForTest > applied, ct);
        root.RunUntilIdle();
        Assert.NotNull(FindByTestId(root, "agent-send-btn"));

        await agent.CancelAllRunsAsync(TimeSpan.FromSeconds(10));
        await runTask.WaitAsync(TimeSpan.FromSeconds(5), ct);
        root.Unmount();
    }

    /// <summary>
    /// 清理测试临时目录与 SQLite 连接池。
    /// </summary>
    public void Dispose()
    {
        // 视图卸载时后台读取可能刚好还没结束，文件短暂被占用时稍等再删。
        for (var attempt = 0; Directory.Exists(_tempDir); attempt++)
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 20)
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>构建服务容器并初始化工作区，界面语言固定为英文。</summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>服务容器。</returns>
    private async Task<ServiceProvider> BuildServicesAsync(CancellationToken ct)
    {
        ArcControls.Register();
        ArcTheme.Register();
        var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        await services.GetRequiredService<ISettingsStore>().UpdateAsync(s => s with { Language = Locale }, ct);
        return services;
    }

    /// <summary>在测试数据库上执行一条 SQL。</summary>
    /// <param name="services">服务容器。</param>
    /// <param name="sql">固定的测试 SQL 文本。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>执行完成后的异步任务。</returns>
    private static async Task ExecuteSqlAsync(ServiceProvider services, string sql, CancellationToken ct)
    {
        await using var connection = await services.GetRequiredService<SqliteDatabase>().OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>用指定编排器创建 Agent 控制器，其余依赖取自服务容器。</summary>
    /// <param name="services">服务容器。</param>
    /// <param name="orchestrator">编排器测试桩。</param>
    /// <returns>Agent 控制器。</returns>
    private static AgentWorkspaceController CreateAgentController(ServiceProvider services, ScriptedOrchestrator orchestrator) =>
        new(
            services.GetRequiredService<WorkspaceController>(),
            services.GetRequiredService<IAgentRepository>(),
            services.GetRequiredService<IAgentSecretStore>(),
            services.GetRequiredService<ILlmProvider>(),
            services.GetRequiredService<IProfileActionLeaseCoordinator>(),
            services.GetRequiredService<IApprovalGrantStore>(),
            services.GetRequiredService<RiskPolicyTable>(),
            services.GetRequiredService<IAgentAuditSink>(),
            services.GetRequiredService<IAgentArtifactStore>(),
            services.GetRequiredService<AgentRelayKillSwitchRegistry>(),
            hubFactory: _ => new Phase4CoordinatorAndScheduleTests.DummyHub(),
            orchestratorOverride: orchestrator);

    /// <summary>添加一个模型并像浏览器侧边栏那样发起任务。</summary>
    /// <param name="services">服务容器。</param>
    /// <param name="agent">Agent 控制器。</param>
    /// <param name="killSwitch">该会话的中继闸门。</param>
    /// <param name="profileId">侧边栏所属环境 ID。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>任务结束时完成的异步任务。</returns>
    private async Task<AgentRun> StartSidePanelRunAsync(
        ServiceProvider services,
        AgentWorkspaceController agent,
        AgentRelayKillSwitch killSwitch,
        Guid profileId,
        CancellationToken ct)
    {
        await services.GetRequiredService<IAgentRepository>().CreateProviderAsync(
            new AgentProviderDraft("Mock", "openai-compatible", "http://127.0.0.1:11434/v1", "mock-1"), ct);
        killSwitch.BeginTask(AllowedDomainSet.ParseStrict(["shop.example"]));
        services.GetRequiredService<AgentRelayKillSwitchRegistry>().Register(killSwitch);
        return await agent.StartAgentRunFromSidePanelAsync(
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
    }

    /// <summary>把主窗口视图挂载到无界面根节点。</summary>
    /// <param name="root">无界面根节点。</param>
    /// <param name="services">服务容器。</param>
    /// <param name="agent">Agent 控制器。</param>
    /// <returns>已挂载的视图。</returns>
    private static MainShellView MountShell(UIRoot root, ServiceProvider services, AgentWorkspaceController agent)
    {
        var view = new MainShellView(
            services.GetRequiredService<WorkspaceController>(),
            initialDarkTheme: true,
            initialLanguage: Locale,
            logger: services.GetRequiredService<ILogger<MainShellView>>(),
            agentController: agent);
        root.Mount(view);
        root.RunUntilIdle();
        return view;
    }

    /// <summary>构造一项待审批动作。</summary>
    /// <param name="runId">任务 ID。</param>
    /// <param name="profileId">环境 ID。</param>
    /// <param name="generation">审批代次。</param>
    /// <param name="target">操作对象说明。</param>
    /// <returns>待审批动作。</returns>
    private static AgentPendingApproval CreateApproval(Guid runId, Guid profileId, long generation, string target) =>
        new(
            runId,
            profileId,
            StepIndex: 1,
            ApprovalGeneration: generation,
            IsPostNavigationHold: false,
            ToolName: "click",
            ActionHash: "hash",
            InitialOrigin: "https://shop.example",
            InitialUrl: "https://shop.example/cart",
            RefId: "g1:e1",
            DocumentEpoch: 1,
            TargetDescription: target,
            DestinationUrl: null,
            HttpMethod: null,
            RiskTier: AgentToolTier.Tier2ApprovalRequired,
            MatchedRuleIds: [RiskPolicyTable.PaymentRuleId],
            Reason: "Payment",
            CreatedAtUtc: DateTimeOffset.UtcNow,
            ActionDetail: $"Detail of {target}");

    /// <summary>取测试语言的界面文案。</summary>
    /// <param name="key">词条键名。</param>
    /// <returns>文案。</returns>
    private static string Localized(string key) => ShellLocalization.T(Locale, key);

    /// <summary>点击侧边导航项。</summary>
    /// <param name="root">无界面根节点。</param>
    /// <param name="key">导航项词条键名。</param>
    private static void Navigate(UIRoot root, string key)
    {
        root.Input.DispatchClick(Elements(root).OfType<TextElement>().First(t => t.Content == Localized(key)).Parent!);
        root.RunUntilIdle();
    }

    /// <summary>点击带有指定文案的按钮。</summary>
    /// <param name="root">无界面根节点。</param>
    /// <param name="key">按钮词条键名。</param>
    private static void Click(UIRoot root, string key)
    {
        var button = FindButton(root, Localized(key));
        Assert.NotNull(button);
        root.Input.DispatchClick(button);
        root.RunUntilIdle();
    }

    /// <summary>反复推进界面直到条件成立，超时则断言失败。</summary>
    /// <param name="root">无界面根节点。</param>
    /// <param name="condition">等待的条件。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>条件成立后完成的异步任务。</returns>
    private static async Task WaitUntilAsync(UIRoot root, Func<bool> condition, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        root.RunUntilIdle();
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, ct);
            root.RunUntilIdle();
        }

        Assert.True(condition(), "The expected UI state did not appear in time.");
    }

    /// <summary>查找包含指定文案的按钮（含弹窗）。</summary>
    /// <param name="root">无界面根节点。</param>
    /// <param name="label">按钮文案。</param>
    /// <returns>按钮元素；没有时为 <see langword="null"/>。</returns>
    private static ButtonElement? FindButton(UIRoot root, string label) =>
        Elements(root).OfType<ButtonElement>().FirstOrDefault(b => Subtree(b).OfType<TextElement>().Any(t => t.Content == label));

    /// <summary>查找带有指定 CSS 类名的元素。</summary>
    /// <param name="root">无界面根节点。</param>
    /// <param name="className">CSS 类名。</param>
    /// <returns>元素；没有时为 <see langword="null"/>。</returns>
    private static Element? FindByClass(UIRoot root, string className) =>
        Elements(root).FirstOrDefault(e => e.Classes.Contains(className));

    /// <summary>按 <c>data-testid</c> 查找元素。</summary>
    /// <param name="root">无界面根节点。</param>
    /// <param name="testId">测试标识。</param>
    /// <returns>元素；没有时为 <see langword="null"/>。</returns>
    private static Element? FindByTestId(UIRoot root, string testId) =>
        Elements(root).FirstOrDefault(e => e.Attributes.Any(kv => kv.Key == "data-testid" && kv.Value == testId));

    /// <summary>判断界面上是否显示了指定文案。</summary>
    /// <param name="root">无界面根节点。</param>
    /// <param name="text">文案。</param>
    /// <returns>已显示返回 <see langword="true"/>。</returns>
    private static bool HasText(UIRoot root, string text) => Texts(root).Contains(text);

    /// <summary>列出界面上的全部文案。</summary>
    /// <param name="root">无界面根节点。</param>
    /// <returns>文案列表。</returns>
    private static List<string> Texts(UIRoot root) =>
        [.. Elements(root).OfType<TextElement>().Select(t => t.Content ?? string.Empty)];

    /// <summary>列出主界面与弹窗浮层中的全部元素。</summary>
    /// <param name="root">无界面根节点。</param>
    /// <returns>元素列表。</returns>
    private static List<Element> Elements(UIRoot root)
    {
        List<Element> all = [.. Subtree(root.RootElement)];
        if (root.Overlay.Element is { } overlay && !ReferenceEquals(overlay, root.RootElement))
        {
            all.AddRange(Subtree(overlay));
        }

        return all;
    }

    /// <summary>深度优先遍历元素子树。</summary>
    /// <param name="element">子树根。</param>
    /// <returns>元素序列。</returns>
    private static IEnumerable<Element> Subtree(Element element)
    {
        yield return element;
        for (var i = 0; i < element.Children.Count; i++)
        {
            foreach (var child in Subtree(element.Children[i]))
            {
                yield return child;
            }
        }
    }

    /// <summary>由测试决定何时发出事件、一直运行到被取消的编排器测试桩。</summary>
    private sealed class ScriptedOrchestrator : IAgentOrchestrator
    {
        private Action<AgentUiEvent>? _onEvent;
        private Guid _profileId;

        /// <summary>获取任务 ID。</summary>
        public Guid RunId { get; } = Guid.NewGuid();

        /// <summary>获取或设置正在等待的审批。</summary>
        public AgentPendingApproval? Pending { get; set; }

        /// <summary>获取或设置是否接受恢复请求。</summary>
        public bool AcceptResume { get; set; } = true;

        /// <summary>发出一个任务事件。</summary>
        /// <param name="kind">事件类型。</param>
        /// <param name="status">任务状态。</param>
        /// <param name="approval">可选待审批动作。</param>
        public void Emit(string kind, AgentRunStatus status, AgentPendingApproval? approval = null) =>
            _onEvent!(new AgentUiEvent(RunId, _profileId, kind, status, 1, PendingApproval: approval));

        /// <inheritdoc />
        public async Task<AgentRun> RunAsync(
            AgentRunRequest request,
            ICdpSessionHub hub,
            Action<AgentUiEvent>? onEvent = null,
            CancellationToken cancellationToken = default)
        {
            _profileId = request.ProfileId;
            _onEvent = onEvent;
            Emit("status", AgentRunStatus.Running);
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }

            Emit("error", AgentRunStatus.Cancelled);
            var now = DateTimeOffset.UtcNow;
            return new AgentRun(
                RunId,
                ParentRunId: null,
                request.ProfileId,
                ProviderId: null,
                SkillId: null,
                "Test goal",
                AgentRunStatus.Cancelled,
                "test-owner",
                CurrentStep: 1,
                MaxSteps: 10,
                InputTokens: 0,
                OutputTokens: 0,
                FinalSummary: null,
                LastError: null,
                now,
                now);
        }

        /// <inheritdoc />
        public bool TryApprove(Guid runId, long approvalGeneration) => false;

        /// <inheritdoc />
        public bool TryRejectAndPause(Guid runId, long approvalGeneration, string? guidance = null) => false;

        /// <inheritdoc />
        public bool TryPause(Guid runId) => runId == RunId;

        /// <inheritdoc />
        public bool TryResume(Guid runId, string? userGuidance = null) => AcceptResume;

        /// <inheritdoc />
        public bool TryCancel(Guid runId) => false;

        /// <inheritdoc />
        public AgentPendingApproval? GetPendingApproval(Guid runId) => Pending;
    }
}
