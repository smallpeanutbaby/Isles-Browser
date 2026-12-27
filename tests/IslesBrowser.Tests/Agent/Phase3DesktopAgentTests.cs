using AwA.Arc;
using AwAUI.Platform;
using AwAUI.UI;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Storage;
using IslesBrowser.Desktop;
using IslesBrowser.Desktop.Services;
using IslesBrowser.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace IslesBrowser.Tests.Agent;

/// <summary>
/// Phase 3A 桌面端 AwAUI Agent 工作台与安全审批弹窗回归测试（覆盖双语词条、默认拒绝、重复键防误触、代次隔离、卸载事件丢弃与密钥清理）。
/// </summary>
public sealed class Phase3DesktopAgentTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-p3a-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证中英文高危审批弹窗：默认拒绝按钮拥有焦点引用、批准按钮按代次重建 Key、
    /// <c>Enter</c> 与长按重复键触发 <c>PreventDefault</c>、关闭/Escape 一律走默认拒绝路径、陈旧代次回调被丢弃。
    /// </summary>
    /// <param name="locale">界面语言代码。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public async Task AgentApprovalDialog_EnforcesDefaultReject_GenerationKey_AndRepeatKeySuppression(string locale)
    {
        var ct = TestContext.Current.CancellationToken;
        ArcControls.Register();
        ArcTheme.Register();

        var runId = Guid.NewGuid();
        var pendingGen1 = new AgentPendingApproval(
            runId,
            Guid.NewGuid(),
            StepIndex: 1,
            ApprovalGeneration: 1,
            IsPostNavigationHold: false,
            ToolName: "click_ref",
            ActionHash: "hash-1",
            InitialOrigin: "https://shop.example",
            InitialUrl: "https://shop.example/cart",
            RefId: "g2:e9",
            DocumentEpoch: 2,
            TargetDescription: "Pay Now button",
            DestinationUrl: null,
            HttpMethod: null,
            RiskTier: AgentToolTier.Tier2ApprovalRequired,
            MatchedRuleIds: ["payment_submit"],
            Reason: "Payment submission requires explicit confirmation.",
            CreatedAtUtc: DateTimeOffset.UtcNow);

        var rejectRef = new Ref<Element>();
        var decisions = new List<(Guid RunId, long Gen, bool Approved)>();

        var dlg1 = AgentApprovalDialogView.Build(
            locale,
            pendingGen1,
            "Shop-01",
            rejectRef,
            (rid, g) => decisions.Add((rid, g, false)),
            (rid, g) => decisions.Add((rid, g, true)));

        var buttons1 = CollectNodes<AwA.Arc.Button>(dlg1);
        var rejectBtn1 = Assert.Single(buttons1, b => string.Equals(b.Key?.ToString(), "agent-reject-1", StringComparison.Ordinal));
        var approveBtn1 = Assert.Single(buttons1, b => string.Equals(b.Key?.ToString(), "agent-approve-1", StringComparison.Ordinal));
        Assert.Same(rejectRef, rejectBtn1.Ref);
        Assert.Equal(ButtonVariant.Primary, rejectBtn1.Variant);
        Assert.Equal(ButtonVariant.Secondary, approveBtn1.Variant);

        // 关闭弹窗（Escape / Backdrop）必须触发默认拒绝。
        dlg1.OpenChanged!(false);
        var d0 = Assert.Single(decisions);
        Assert.False(d0.Approved);
        Assert.Equal(1, d0.Gen);

        // 审批升级到第 2 代后，按钮 Key 重建为 agent-approve-2。
        var pendingGen2 = pendingGen1 with { ApprovalGeneration = 2, RefId = "g3:e4", DocumentEpoch = 3 };
        var dlg2 = AgentApprovalDialogView.Build(
            locale,
            pendingGen2,
            "Shop-01",
            rejectRef,
            (rid, g) => decisions.Add((rid, g, false)),
            (rid, g) => decisions.Add((rid, g, true)));

        var buttons2 = CollectNodes<AwA.Arc.Button>(dlg2);
        Assert.Contains(buttons2, b => string.Equals(b.Key?.ToString(), "agent-approve-2", StringComparison.Ordinal));
        Assert.DoesNotContain(buttons2, b => string.Equals(b.Key?.ToString(), "agent-approve-1", StringComparison.Ordinal));

        // 在真实无头 AwAUI UIRoot 上验证：注入待审批 -> 聚焦“批准”后投递 Enter 与长按重复 Space 绝不能触发批准；按 Escape 必须默认拒绝。
        var localDir = Path.Combine(_tempDir, $"ui-{locale}");
        await using var services = AppServices.Build(localDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        await services.GetRequiredService<Core.Settings.ISettingsStore>().UpdateAsync(s => s with { Language = locale }, ct);

        var root = new UIRoot();
        using var view = new MainShellView(
            services.GetRequiredService<WorkspaceController>(),
            initialDarkTheme: locale == "zh-CN",
            initialLanguage: locale,
            logger: services.GetRequiredService<ILogger<MainShellView>>(),
            agentController: services.GetRequiredService<AgentWorkspaceController>());
        root.Mount(view);
        root.RunUntilIdle();

        view.InjectPendingApprovalForTest(pendingGen2);
        root.RunUntilIdle();

        var approveLabel = ShellLocalization.T(locale, "agent.approval.approveBtn");
        var approveEl = FindMountedButtonByText(root, approveLabel);
        Assert.NotNull(approveEl);
        approveEl.Focus();
        root.RunUntilIdle();

        var enterDown = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.None, isRepeat: false, nativeCode: 13, TimeSpan.Zero, "Enter");
        root.Input.DispatchKey(in enterDown);
        var repeatEnter = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.None, isRepeat: true, nativeCode: 13, TimeSpan.FromMilliseconds(550), "Enter");
        root.Input.DispatchKey(in repeatEnter);
        root.RunUntilIdle();
        Assert.Equal(0, view.LastApprovalResolutionForTest.Count);

        // 投递 Escape -> 必须触发默认拒绝并记录 Decision = false、Generation = 2。
        var escDown = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, isRepeat: false, nativeCode: 27, TimeSpan.FromMilliseconds(700), "Escape");
        root.Input.DispatchKey(in escDown);
        root.RunUntilIdle();
        Assert.Equal(1, view.LastApprovalResolutionForTest.Count);
        Assert.False(view.LastApprovalResolutionForTest.Decision);
        Assert.Equal(2, view.LastApprovalResolutionForTest.Generation);

        root.Unmount();
        view.Dispose();
        await services.GetRequiredService<WorkspaceController>().ShutdownAllSessionsAsync();
    }

    /// <summary>
    /// 验证 <see cref="MainShellView"/>：
    /// 1. 挂载期间可接收批处理 Agent 事件并展示待审批快照；
    /// 2. 卸载（<c>Dispose</c>）后继续到达的后台流式事件被严格丢弃，且明文 API Key 状态自动清空；
    /// 3. <see cref="AgentWorkspaceController"/> 保存供应商时将密钥仅落盘独立 DPAPI 文件，不写入 SQLite 明文。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task MainShellView_DropsEventsAfterUnmount_ClearsProviderApiKey_AndPersistsSecretRefOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        ArcControls.Register();
        ArcTheme.Register();

        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        var controller = services.GetRequiredService<WorkspaceController>();
        var agentController = services.GetRequiredService<AgentWorkspaceController>();

        // 1. 创建供应商与模型并确认 DPAPI secret_ref 隔离（不落盘 SQLite 明文）。
        const string fakeKey = "sk-synthetic-desktop-agent-test-key-0001";
        var (savedOperator, _) = await agentController.SaveOperatorAsync(null, "Local Test", "https://api.example.test/v1", fakeKey, ct);
        var (created, all) = await agentController.AddOperatorModelAsync(savedOperator.Id, "gpt-test", ct);
        Assert.Single(all);
        Assert.Equal(savedOperator.SecretRef, created.SecretRef);
        Assert.False(string.IsNullOrWhiteSpace(created.SecretRef));
        Assert.DoesNotContain(fakeKey, created.SecretRef, StringComparison.Ordinal);

        // 2. 渲染 AgentPageView 与 SettingsPageView 验证双语无异常。
        var agentNodeZh = AgentPageView.Build(
            "zh-CN",
            [new BrowserProfile(Guid.NewGuid(), "Profile-A", "Group1", null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)],
            all,
            [],
            [],
            string.Empty,
            created.Id.ToString("D"),
            "Check dashboard",
            "example.com",
            false,
            true,
            null,
            null,
            string.Empty,
            [],
            null,
            false,
            true,
            _ => { },
            _ => { },
            _ => { },
            _ => { },
            _ => { },
            _ => { },
            () => { },
            () => { },
            () => { },
            () => { },
            () => { },
            _ => { },
            () => { });
        Assert.NotEmpty(CollectNodes<Text>(agentNodeZh));

        // 3. 验证 MainShellView 卸载后严格丢弃后续流式事件并清空密钥状态。
        var root = new UIRoot();
        using var view = new MainShellView(
            controller,
            initialDarkTheme: true,
            initialLanguage: "en-US",
            logger: services.GetRequiredService<ILogger<MainShellView>>(),
            agentController: agentController);
        root.Mount(view);

        var runId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        view.ApplyAgentEventsForTest([new AgentUiEvent(runId, profileId, "delta", AgentRunStatus.Running, 1, TextDelta: "Thinking...")]);
        var countWhileMounted = view.AgentEventAppliedCountForTest;
        Assert.True(countWhileMounted >= 1);

        // 卸载组件后再投递事件 -> 必须完全丢弃且无异常。
        root.Unmount();
        view.Dispose();
        Assert.Equal(string.Empty, view.NewProviderApiKeyForTest);

        view.ApplyAgentEventsForTest([new AgentUiEvent(runId, profileId, "delta", AgentRunStatus.Running, 2, TextDelta: "Late delta after unmount")]);
        Assert.Equal(countWhileMounted, view.AgentEventAppliedCountForTest);

        // 4. 删除供应商后级联删除模型并同步吊销独立 DPAPI 密钥。
        var remaining = await agentController.DeleteOperatorAsync(savedOperator.Id, ct);
        Assert.Empty(remaining.Operators);
        Assert.Empty(remaining.Providers);
        var secretStore = services.GetRequiredService<IAgentSecretStore>();
        Assert.Null(await secretStore.ReadAsync(created.SecretRef!, ct));
    }

    /// <summary>
    /// 验证一个供应商下的多个模型共用同一份密钥：重复添加不产生副本、删除单个模型不影响密钥、
    /// 留空保存沿用旧密钥、更换密钥与地址会同步到全部模型并吊销旧密钥。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentOperator_SharesOneKeyAcrossModels_AndPropagatesUpdates()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        var controller = services.GetRequiredService<AgentWorkspaceController>();
        var secrets = services.GetRequiredService<IAgentSecretStore>();

        var (op, _) = await controller.SaveOperatorAsync(null, "Vendor", "https://api.example.test/v1/", "sk-synthetic-operator-key-old", ct);
        Assert.Equal("https://api.example.test/v1", op.BaseUrl);
        var (first, _) = await controller.AddOperatorModelAsync(op.Id, "model-a", ct);
        var (again, _) = await controller.AddOperatorModelAsync(op.Id, " model-a ", ct);
        var (second, all) = await controller.AddOperatorModelAsync(op.Id, "model-b", ct);
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(2, all.Count);
        Assert.Equal(25, second.DefaultMaxSteps);

        // 删除其中一个模型后，另一个模型仍能读到供应商密钥。
        Assert.Equal(second.Id, Assert.Single(await controller.DeleteProviderAsync(first.Id, ct)).Id);
        Assert.Equal("sk-synthetic-operator-key-old", await secrets.ReadAsync(second.SecretRef!, ct));

        // API Key 留空保存：只改名称，密钥引用不变。
        var (renamed, renamedSnapshot) = await controller.SaveOperatorAsync(op.Id, "Vendor 2", op.BaseUrl, "  ", ct);
        Assert.Equal(op.SecretRef, renamed.SecretRef);
        Assert.Equal("Vendor 2", Assert.Single(renamedSnapshot.Providers).Name);

        // 更换密钥与地址：同步到模型，并吊销旧密钥。
        var (rotated, rotatedSnapshot) = await controller.SaveOperatorAsync(op.Id, "Vendor 2", "https://api2.example.test/v1", "sk-synthetic-operator-key-new", ct);
        var model = Assert.Single(rotatedSnapshot.Providers);
        Assert.Equal(op.Id, Assert.Single(rotatedSnapshot.Operators).Id);
        Assert.NotEqual(op.SecretRef, rotated.SecretRef);
        Assert.Equal(rotated.SecretRef, model.SecretRef);
        Assert.Equal("https://api2.example.test/v1", model.BaseUrl);
        Assert.Equal("sk-synthetic-operator-key-new", await secrets.ReadAsync(model.SecretRef!, ct));
        Assert.Null(await secrets.ReadAsync(op.SecretRef!, ct));
    }

    /// <summary>
    /// 验证内置 AI 供应商与推荐模型目录均已升级至 2026 最新官方模型标识且不含任何硬编码密钥或已下线旧模型。
    /// </summary>
    [Fact]
    public void AgentProviderPresetCatalog_ContainsLatest2026OperatorsAndModels_NoDeprecatedIds()
    {
        var presets = AgentProviderPreset.BuiltIn;
        Assert.True(presets.Count >= 12);

        var deepseek = Assert.Single(presets, p => p.Id == "deepseek");
        Assert.Contains(deepseek.Models, m => m.ModelId == "deepseek-flash");
        Assert.Contains(deepseek.Models, m => m.ModelId == "deepseek-v4-pro");

        var openai = Assert.Single(presets, p => p.Id == "openai");
        Assert.Contains(openai.Models, m => m.ModelId == "gpt-6.3-astra");
        Assert.Contains(openai.Models, m => m.ModelId == "gpt-6.2-sol");

        var gemini = Assert.Single(presets, p => p.Id == "gemini");
        Assert.Contains(gemini.Models, m => m.ModelId == "gemini-4-neon");
        Assert.Contains(gemini.Models, m => m.ModelId == "gemini-3.8-flash");

        var openrouter = Assert.Single(presets, p => p.Id == "openrouter");
        Assert.Contains(openrouter.Models, m => m.ModelId == "anthropic/claude-sonnet-5-6");

        Assert.Contains(presets, p => p.Id == "dashscope" && p.Models.Any(m => m.ModelId == "qwen4-max"));
        Assert.Contains(presets, p => p.Id == "zhipu" && p.Models.Any(m => m.ModelId == "glm-5.4"));
        Assert.Contains(presets, p => p.Id == "moonshot" && p.Models.Any(m => m.ModelId == "kimi-k3.1-pro"));
        Assert.Contains(presets, p => p.Id == "volcengine" && p.Models.Any(m => m.ModelId == "doubao-seed-2-1-pro-260915"));
        Assert.Contains(presets, p => p.Id == "xai" && p.Models.Any(m => m.ModelId == "grok-4.7"));
        Assert.Contains(presets, p => p.Id == "minimax" && p.Models.Any(m => m.ModelId == "MiniMax-M4"));
        Assert.Contains(presets, p => p.Id == "ollama" && !p.RequiresApiKey);
        Assert.Contains(presets, p => p.Id == "custom");

        // 不得残留已下线的旧模型标识。
        var allModelIds = presets.SelectMany(p => p.Models).Select(m => m.ModelId).ToList();
        Assert.DoesNotContain("gpt-4o-mini", allModelIds);
        Assert.DoesNotContain("deepseek-chat", allModelIds);
        Assert.DoesNotContain("qwen2.5:14b", allModelIds);
    }

    /// <summary>
    /// 在真实无头 <see cref="UIRoot"/>（<c>1200×760</c> 与最小窗口 <c>960×620</c>）上执行真实 AwAUI Flexbox 布局计算，
    /// 验证侧栏「+ 新增任务 / 供应商配置 / 模型配置 / 技能配置 / 插件配置 / 任务」导航结构、居中极简新增任务画布零裁切、
    /// 供应商配置页切换与离开时自动清空明文 API Key、模型配置页的空态引导与添加模型，以及技能与插件配置页渲染完整。
    /// </summary>
    /// <param name="locale">界面语言代码。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public async Task AgentAndSettingsViews_RealAwAuiLayoutGeometry_ZeroClippingAndAlignedControls(string locale)
    {
        var ct = TestContext.Current.CancellationToken;
        ArcControls.Register();
        ArcTheme.Register();

        var localDir = Path.Combine(_tempDir, $"layout-{locale}");
        await using var services = AppServices.Build(localDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        await services.GetRequiredService<Core.Settings.ISettingsStore>().UpdateAsync(s => s with { Language = locale }, ct);

        var root = new UIRoot();
        var pipeline = new RenderPipeline(OperatingSystem.IsWindows()
            ? new AwAUI.Text.DefaultTextEngine(AwAUI.Text.SystemFonts.CreateCollection())
            : new AwAUI.Text.Testing.TestTextEngine());
        pipeline.SetViewport(new AwAUI.Size(1200, 760), 1f);
        root.Pipeline = pipeline;
        using var view = new MainShellView(
            services.GetRequiredService<WorkspaceController>(),
            initialDarkTheme: true,
            initialLanguage: locale,
            logger: services.GetRequiredService<ILogger<MainShellView>>(),
            agentController: services.GetRequiredService<AgentWorkspaceController>());
        root.Mount(view);
        root.RunUntilIdle();

        // 1) 点击左侧「+ 新增任务」进入居中极简 AI 画布并检验 1200×760 与 960×620 几何不越界、无裁切。
        var newTaskNav = FindMountedElementByText(root, ShellLocalization.T(locale, "nav.newTask"));
        Assert.NotNull(newTaskNav);
        root.Input.DispatchClick(newTaskNav);
        root.RunUntilIdle();
        Assert.Equal(NavSection.Agent, view.ActiveSection);

        foreach (var viewport in new[] { new AwAUI.Size(1200, 760), new AwAUI.Size(960, 620) })
        {
            pipeline.SetViewport(viewport, 1f);
            root.RunUntilIdle();
            pipeline.Run(root);

            var avatarTitle = FindMountedElementByText(root, "Isles AI");
            var sendBtn = FindMountedElementByTestId(root, "agent-send-btn");
            var scopePill = FindMountedElementByText(root, ShellLocalization.T(locale, "agent.scopeWhitelist"));
            Assert.NotNull(avatarTitle);
            Assert.NotNull(sendBtn);
            Assert.NotNull(scopePill);

            Assert.True(avatarTitle.BoundingRect.X > 232, "Centered Isles AI hero card must sit inside main stage to the right of sidebar.");
            Assert.True(sendBtn.BoundingRect.Y > avatarTitle.BoundingRect.Y, "Unified prompt box must sit below the hero greeting row.");
            Assert.True(
                sendBtn.BoundingRect.Y + sendBtn.BoundingRect.Height <= viewport.Height + 0.5,
                $"Send button overflowed viewport bottom (btnBottom={sendBtn.BoundingRect.Y + sendBtn.BoundingRect.Height}, viewportH={viewport.Height}).");
            Assert.InRange(sendBtn.BoundingRect.Width, 28, 38);
            Assert.InRange(sendBtn.BoundingRect.Height, 28, 38);
            var composerBar = FindAncestorWithClass(sendBtn, "isles-agent-composer-bar");
            Assert.NotNull(composerBar);
            Assert.Same(composerBar, FindAncestorWithClass(scopePill, "isles-agent-composer-bar"));
            Assert.True(sendBtn.BoundingRect.X > scopePill.BoundingRect.X, "Send button must sit on the right side of the prompt bar.");
        }

        // 2) 尚无供应商时「模型配置」只显示引导，点击后进入「供应商配置」。
        var modelsNav = FindMountedElementByText(root, ShellLocalization.T(locale, "nav.agentModels"));
        Assert.NotNull(modelsNav);
        root.Input.DispatchClick(modelsNav);
        root.RunUntilIdle();
        Assert.Equal(NavSection.AgentModels, view.ActiveSection);
        var addOperatorBtn = FindMountedButtonByText(root, ShellLocalization.T(locale, "models.noOperator.btn"));
        Assert.NotNull(addOperatorBtn);
        root.Input.DispatchClick(addOperatorBtn);
        root.RunUntilIdle();
        Assert.Equal(NavSection.AgentOperators, view.ActiveSection);

        // 「供应商配置」：在 1200×760 与 960×620 两种视口下验证双栏布局不裁切，且不再出现模型与最大步数输入；
        // 并验证点击切换、Ctrl+K 与从设置页按 Ctrl+N 离开均无条件擦除明文 API Key。
        foreach (var viewport in new[] { new AwAUI.Size(1200, 760), new AwAUI.Size(960, 620) })
        {
            pipeline.SetViewport(viewport, 1f);
            root.RunUntilIdle();
            pipeline.Run(root);

            var deepSeekOp = FindMountedElementByText(root, "DeepSeek");
            var formTitle = FindMountedElementByText(root, ShellLocalization.T(locale, "operators.form.addTitle"));
            var keyInput = FindMountedElementByClass(root, "isles-operator-key-input");
            var stickyFooter = FindMountedElementByClass(root, "isles-sticky-footer");
            Assert.NotNull(deepSeekOp);
            Assert.NotNull(formTitle);
            Assert.NotNull(keyInput);
            Assert.NotNull(stickyFooter);
            Assert.Null(FindMountedElementByClass(root, "isles-model-id-input"));
            Assert.True(
                formTitle.BoundingRect.X > deepSeekOp.BoundingRect.X + 120,
                $"Operator form must sit right of operator list at {viewport.Width}x{viewport.Height}.");
            Assert.True(
                keyInput.BoundingRect.X + keyInput.BoundingRect.Width <= viewport.Width + 0.5,
                $"Operator form clipped right edge at {viewport.Width}x{viewport.Height}.");
            if (OperatingSystem.IsWindows())
            {
                Assert.True(
                    keyInput.BoundingRect.Y + keyInput.BoundingRect.Height <= stickyFooter.BoundingRect.Y + 0.5,
                    $"API key input was clipped by sticky footer at {viewport.Width}x{viewport.Height} (inputBottom={keyInput.BoundingRect.Y + keyInput.BoundingRect.Height}, footerTop={stickyFooter.BoundingRect.Y}).");
            }
        }

        pipeline.SetViewport(new AwAUI.Size(1200, 760), 1f);
        root.RunUntilIdle();

        // 点击 OpenAI 供应商后，左侧选中项立即切换。
        var openAiOp = FindMountedElementByText(root, "OpenAI");
        Assert.NotNull(openAiOp);
        root.Input.DispatchClick(openAiOp);
        root.RunUntilIdle();
        var activeOp = FindMountedElementByClass(root, "isles-operator-item-active");
        Assert.NotNull(activeOp);
        Assert.Contains(EnumerateSubtree(activeOp).OfType<TextElement>(), t => t.Content == "OpenAI");

        // Blocker 1 回归：供应商配置页输入明文 API Key 后按 Ctrl+K 切到环境管理，必须立即擦除明文状态！
        view.SetNewProviderApiKeyForTest("sk-synthetic-ctrl-k-leak-check-01");
        Assert.NotEmpty(view.NewProviderApiKeyForTest);
        var ctrlK = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyK, KeyModifiers.Control, isRepeat: false, nativeCode: 75, TimeSpan.Zero, "k");
        root.Input.DispatchKey(in ctrlK);
        root.RunUntilIdle();
        Assert.Equal(NavSection.Profiles, view.ActiveSection);
        Assert.Equal(string.Empty, view.NewProviderApiKeyForTest);

        // Blocker 1 回归（路径 2）：在设置页残留明文 API Key 时按 Ctrl+N 切到环境管理，同样必须立即擦除！
        var settingsNav = FindMountedElementByText(root, ShellLocalization.T(locale, "nav.settings"));
        Assert.NotNull(settingsNav);
        root.Input.DispatchClick(settingsNav);
        root.RunUntilIdle();
        Assert.Equal(NavSection.Settings, view.ActiveSection);
        view.SetNewProviderApiKeyForTest("sk-synthetic-ctrl-n-leak-check-02");
        var ctrlN = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyN, KeyModifiers.Control, isRepeat: false, nativeCode: 78, TimeSpan.FromMilliseconds(100), "n");
        root.Input.DispatchKey(in ctrlN);
        root.RunUntilIdle();
        Assert.Equal(NavSection.Profiles, view.ActiveSection);
        Assert.Equal(string.Empty, view.NewProviderApiKeyForTest);

        // 关闭 Ctrl+N 打开的创建环境弹窗后继续测试技能与插件页。
        var escModal = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, isRepeat: false, nativeCode: 27, TimeSpan.FromMilliseconds(200), "Escape");
        root.Input.DispatchKey(in escModal);
        root.RunUntilIdle();

        // 已有供应商后，「模型配置」展示其推荐模型；点击推荐模型并添加后落库到该供应商下，页面不出现任何密钥输入。
        var agentCtrl = services.GetRequiredService<AgentWorkspaceController>();
        var (openAi, _) = await agentCtrl.SaveOperatorAsync(null, "OpenAI", "https://api.openai.com/v1", "sk-synthetic-models-page-key-03", ct);
        modelsNav = FindMountedElementByText(root, ShellLocalization.T(locale, "nav.agentModels"));
        Assert.NotNull(modelsNav);
        root.Input.DispatchClick(modelsNav);
        var modelsDeadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < modelsDeadline && FindMountedElementByText(root, "GPT-6.3 Astra") is null)
        {
            root.RunUntilIdle();
            await Task.Delay(20, ct);
        }

        Assert.Equal(NavSection.AgentModels, view.ActiveSection);
        Assert.NotNull(FindMountedElementByText(root, "GPT-6.2 Sol"));
        Assert.Null(FindMountedElementByClass(root, "isles-operator-key-input"));
        foreach (var viewport in new[] { new AwAUI.Size(960, 620), new AwAUI.Size(1200, 760) })
        {
            pipeline.SetViewport(viewport, 1f);
            root.RunUntilIdle();
            pipeline.Run(root);

            var modelIdInput = FindMountedElementByClass(root, "isles-model-id-input");
            var stickyFooter = FindMountedElementByClass(root, "isles-sticky-footer");
            Assert.NotNull(modelIdInput);
            Assert.NotNull(stickyFooter);
            Assert.True(
                modelIdInput.BoundingRect.Y + modelIdInput.BoundingRect.Height <= stickyFooter.BoundingRect.Y + 0.5,
                $"Model ID input was clipped by sticky footer at {viewport.Width}x{viewport.Height} (inputBottom={modelIdInput.BoundingRect.Y + modelIdInput.BoundingRect.Height}, footerTop={stickyFooter.BoundingRect.Y}).");
        }

        var astraChip = FindMountedElementByText(root, "GPT-6.3 Astra");
        Assert.NotNull(astraChip);
        root.Input.DispatchClick(astraChip);
        root.RunUntilIdle();
        var addModelBtn = FindMountedButtonByText(root, ShellLocalization.T(locale, "models.add.saveBtn"));
        Assert.NotNull(addModelBtn);
        root.Input.DispatchClick(addModelBtn);
        var agentRepo = services.GetRequiredService<IAgentRepository>();
        var addDeadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < addDeadline && (await agentRepo.ListProvidersAsync(ct)).Count == 0)
        {
            root.RunUntilIdle();
            await Task.Delay(20, ct);
        }

        var addedModel = Assert.Single(await agentRepo.ListProvidersAsync(ct));
        Assert.Equal("gpt-6.3-astra", addedModel.Model);
        Assert.Equal(openAi.Id, addedModel.OperatorId);
        Assert.Equal(openAi.SecretRef, addedModel.SecretRef);

        // 3) Blocker 2 回归：创建空域名技能 -> 技能页展示“默认拒绝” -> 点击“立即使用”后严禁越权升级为任意公网！
        _ = await agentCtrl.SaveSkillAsync("Blank-Domain-Skill", "Inspect dashboard only", [], ct);

        var skillsNav = FindMountedElementByText(root, ShellLocalization.T(locale, "nav.agentSkills"));
        Assert.NotNull(skillsNav);
        root.Input.DispatchClick(skillsNav);
        var useBtnLabel = ShellLocalization.T(locale, "skills.list.useBtn");
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && FindMountedButtonByText(root, useBtnLabel) is null)
        {
            root.RunUntilIdle();
            await Task.Delay(20, ct);
        }

        Assert.Equal(NavSection.AgentSkills, view.ActiveSection);
        Assert.NotNull(FindMountedElementByText(root, ShellLocalization.T(locale, "skills.create.title")));
        Assert.Contains(
            EnumerateSubtree(root.RootElement).OfType<TextElement>().Select(t => t.Content),
            txt => txt is not null && txt.Contains(ShellLocalization.T(locale, "skills.list.defaultDenyDomains"), StringComparison.Ordinal));

        var useSkillBtn = FindMountedButtonByText(root, useBtnLabel);
        Assert.NotNull(useSkillBtn);
        root.Input.DispatchClick(useSkillBtn);
        root.RunUntilIdle();
        Assert.Equal(NavSection.Agent, view.ActiveSection);
        Assert.False(view.AgentAllowAnyPublicForTest, "Applying an empty-domain skill must NEVER escalate default-deny to AllowAnyPublicDomain.");

        // 4) 切换到「插件配置」验证形态 2 侧边栏插件、MCP 连接器与本地 API 卡片均完整渲染。
        var pluginsNav = FindMountedElementByText(root, ShellLocalization.T(locale, "nav.agentPlugins"));
        Assert.NotNull(pluginsNav);
        root.Input.DispatchClick(pluginsNav);
        root.RunUntilIdle();
        Assert.Equal(NavSection.AgentPlugins, view.ActiveSection);
        Assert.NotNull(FindMountedElementByText(root, ShellLocalization.T(locale, "plugins.sidepanel.title")));
        Assert.NotNull(FindMountedElementByText(root, ShellLocalization.T(locale, "plugins.mcp.title")));

        // 5) 启动加载竞态回归：新建环境后重新加载视图，Agent 默认选中环境 ID 必须自动同步非空。
        var (createdProfile, _) = await services.GetRequiredService<WorkspaceController>().CreateProfileAsync(new ProfileDraft("Sync-Default-Profile"), ct);
        var refreshBtn = FindMountedElementByText(root, ShellLocalization.T(locale, "nav.profiles"));
        Assert.NotNull(refreshBtn);
        root.Input.DispatchClick(refreshBtn);
        root.RunUntilIdle();
        var f5Key = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.F5, KeyModifiers.None, isRepeat: false, nativeCode: 116, TimeSpan.FromMilliseconds(300), "F5");
        root.Input.DispatchKey(in f5Key);
        var syncDeadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < syncDeadline && string.IsNullOrEmpty(view.AgentSelectedProfileIdForTest))
        {
            root.RunUntilIdle();
            await Task.Delay(20, ct);
        }

        Assert.Equal(createdProfile.Id.ToString("D"), view.AgentSelectedProfileIdForTest);

        root.Unmount();
        view.Dispose();
        await services.GetRequiredService<WorkspaceController>().ShutdownAllSessionsAsync();
    }

    /// <summary>
    /// 验证尚无任何环境时，新增任务输入框不再渲染会弹出空白面板的环境下拉，
    /// 而是显示「暂无环境 · 去创建」引导入口，点击后跳转「环境管理」页面。
    /// </summary>
    /// <param name="locale">界面语言代码。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public async Task AgentComposer_WithoutProfiles_ShowsCreateProfileEntry_AndNavigatesToProfiles(string locale)
    {
        var ct = TestContext.Current.CancellationToken;
        ArcControls.Register();
        ArcTheme.Register();

        var localDir = Path.Combine(_tempDir, $"no-profile-{locale}");
        await using var services = AppServices.Build(localDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        await services.GetRequiredService<Core.Settings.ISettingsStore>().UpdateAsync(s => s with { Language = locale }, ct);

        var root = new UIRoot();
        var pipeline = new RenderPipeline(OperatingSystem.IsWindows()
            ? new AwAUI.Text.DefaultTextEngine(AwAUI.Text.SystemFonts.CreateCollection())
            : new AwAUI.Text.Testing.TestTextEngine());
        pipeline.SetViewport(new AwAUI.Size(1200, 760), 1f);
        root.Pipeline = pipeline;
        using var view = new MainShellView(
            services.GetRequiredService<WorkspaceController>(),
            initialDarkTheme: true,
            initialLanguage: locale,
            logger: services.GetRequiredService<ILogger<MainShellView>>(),
            agentController: services.GetRequiredService<AgentWorkspaceController>());
        root.Mount(view);
        root.RunUntilIdle();

        var newTaskNav = FindMountedElementByText(root, ShellLocalization.T(locale, "nav.newTask"));
        Assert.NotNull(newTaskNav);
        root.Input.DispatchClick(newTaskNav);
        root.RunUntilIdle();
        pipeline.Run(root);
        Assert.Equal(NavSection.Agent, view.ActiveSection);

        Assert.Null(FindMountedElementByText(root, ShellLocalization.T(locale, "agent.selectProfileShort")));
        var createEntry = FindMountedElementByText(root, ShellLocalization.T(locale, "agent.noProfileCreate"));
        Assert.NotNull(createEntry);

        root.Input.DispatchClick(createEntry);
        root.RunUntilIdle();
        Assert.Equal(NavSection.Profiles, view.ActiveSection);

        root.Unmount();
        view.Dispose();
        await services.GetRequiredService<WorkspaceController>().ShutdownAllSessionsAsync();
    }

    /// <summary>在已挂载元素树中按 <c>data-testid</c> 属性查找元素。</summary>
    /// <param name="root">无头 UI 根节点。</param>
    /// <param name="testId">目标测试标识。</param>
    /// <returns>匹配元素或 <see langword="null"/>。</returns>
    private static Element? FindMountedElementByTestId(UIRoot root, string testId)
    {
        foreach (var el in EnumerateSubtree(root.RootElement))
        {
            if (el.Attributes.Any(kv =>
                string.Equals(kv.Key, "data-testid", StringComparison.Ordinal) &&
                string.Equals(kv.Value, testId, StringComparison.Ordinal)))
            {
                return el;
            }
        }

        return null;
    }

    /// <summary>在已挂载元素树中查找首个带有指定 CSS 类名的元素。</summary>
    /// <param name="root">无头 UI 根节点。</param>
    /// <param name="className">CSS 类名。</param>
    /// <returns>匹配元素或 <see langword="null"/>。</returns>
    private static Element? FindMountedElementByClass(UIRoot root, string className) =>
        EnumerateSubtree(root.RootElement).FirstOrDefault(e => e.Classes.Contains(className));

    /// <summary>在已挂载元素树中查找精确包含指定文本的最近非文本容器元素。</summary>
    /// <param name="root">无头 UI 根节点。</param>
    /// <param name="text">目标文本。</param>
    /// <returns>匹配的容器元素或 <see langword="null"/>。</returns>
    private static Element? FindMountedElementByText(UIRoot root, string text)
    {
        foreach (var el in EnumerateSubtree(root.RootElement))
        {
            if (el is TextElement te && string.Equals(te.Content, text, StringComparison.Ordinal))
            {
                return te.Parent ?? te;
            }
        }

        return null;
    }

    /// <summary>向上查找带有指定 CSS 类名的祖先元素。</summary>
    /// <param name="start">起始元素。</param>
    /// <param name="className">CSS 类名。</param>
    /// <returns>匹配的祖先元素或 <see langword="null"/>。</returns>
    private static Element? FindAncestorWithClass(Element start, string className)
    {
        for (var cur = start.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur.Classes.Contains(className))
            {
                return cur;
            }
        }

        return null;
    }

    /// <summary>在已挂载元素树（含弹窗浮层）中查找包含指定文本的按钮元素。</summary>
    /// <param name="root">无头 UI 根节点。</param>
    /// <param name="label">按钮文本。</param>
    /// <returns>匹配的按钮元素或 <see langword="null"/>。</returns>
    private static ButtonElement? FindMountedButtonByText(UIRoot root, string label)
    {
        foreach (var el in EnumerateSubtree(root.RootElement).Concat(root.Overlay.Element is not null && !ReferenceEquals(root.Overlay.Element, root.RootElement) ? EnumerateSubtree(root.Overlay.Element) : []))
        {
            if (el is ButtonElement btn && EnumerateSubtree(btn).OfType<TextElement>().Any(t => string.Equals(t.Content, label, StringComparison.Ordinal)))
            {
                return btn;
            }
        }

        return null;
    }

    /// <summary>深度优先遍历已挂载元素子树。</summary>
    /// <param name="root">子树根。</param>
    /// <returns>元素序列。</returns>
    private static IEnumerable<Element> EnumerateSubtree(Element root)
    {
        yield return root;
        for (var i = 0; i < root.Children.Count; i++)
        {
            foreach (var child in EnumerateSubtree(root.Children[i]))
            {
                yield return child;
            }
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

        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 9)
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException) when (attempt < 9)
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>递归收集声明式节点树中指定类型的节点。</summary>
    /// <typeparam name="T">目标节点类型。</typeparam>
    /// <param name="node">起始节点。</param>
    /// <returns>匹配列表。</returns>
    private static List<T> CollectNodes<T>(Node node)
        where T : Node
    {
        var list = new List<T>();
        Visit(node, list);
        return list;

        static void Visit(Node? n, List<T> acc)
        {
            if (n is null)
            {
                return;
            }

            if (n is T t)
            {
                acc.Add(t);
            }

            IEnumerable<Node>? children = n switch
            {
                ElementNode el => el.Children,
                AwA.Arc.Dialog dlg => dlg.Children,
                AwA.Arc.DialogContent content => content.Children,
                AwA.Arc.Button btn => btn.Children,
                AwA.Arc.Tooltip tip => tip.Children,
                _ => null,
            };
            if (children is null)
            {
                return;
            }

            foreach (var c in children)
            {
                Visit(c, acc);
            }
        }
    }
}
