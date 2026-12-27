using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Desktop.Localization;
using IslesBrowser.Desktop.Services;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Kernel;
using IslesBrowser.Infrastructure.Logging;
using IslesBrowser.Infrastructure.Networking;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Settings;
using IslesBrowser.Infrastructure.Storage;
using IslesBrowser.Infrastructure.Transfer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace IslesBrowser.Desktop;

/// <summary>
/// 桌面端依赖注入组合根（唯一引用 Infrastructure 具体实现的类型），集中装配 Core 接口、脱敏日志、工作区控制器与本地基础设施。
/// </summary>
public static class AppServices
{
    /// <summary>
    /// 构建包含存储、日志、加密、配置、内核定位、离线自检、批量迁移、工作区控制器与运行时启动器服务的 <see cref="ServiceProvider"/>。
    /// </summary>
    /// <param name="dataDirectoryOverride">
    /// 可选数据根目录覆盖路径（供自动化测试或便携运行使用）。
    /// </param>
    /// <param name="preAcquiredHostLock">
    /// 可选已在桌面进程启动阶段获取的 <c>workspace-host.lock</c> 独占句柄（防止 API 未启用时桌面端无锁运行）。
    /// </param>
    /// <returns>
    /// 已配置完成的服务提供者（由调用方负责释放）。
    /// </returns>
    public static ServiceProvider Build(
        string? dataDirectoryOverride = null,
        WorkspaceHostLockHandle? preAcquiredHostLock = null)
    {
        var services = new ServiceCollection();
        var paths = new AppPaths(dataDirectoryOverride);

        services.AddSingleton(paths);
        services.AddSingleton<IAppStoragePaths>(paths);
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddProvider(new LocalFileLoggerProvider(paths));
        });

        services.AddSingleton(_ => PlatformSecretProtectorFactory.Create(paths));
        services.AddSingleton<IProfileLeaseManager, FileProfileLeaseManager>();
        services.AddSingleton<ProfileKeyStore>();
        services.AddSingleton<IProfileDataStore>(sp => sp.GetRequiredService<ProfileKeyStore>());
        services.AddSingleton<ISettingsStore, JsonSettingsStore>();
        services.AddSingleton<SqliteDatabase>();
        services.AddSingleton<IWorkspaceInitializer>(sp => sp.GetRequiredService<SqliteDatabase>());
        services.AddSingleton<IProfileRepository, SqliteProfileRepository>();
        services.AddSingleton<IProfileTemplateRepository, SqliteProfileTemplateRepository>();
        services.AddSingleton<IProxyRepository, SqliteProxyRepository>();
        services.AddSingleton<IAutomationScheduleRepository, SqliteAutomationScheduleRepository>();
        services.AddSingleton<IAutomationReceiptStore, FileAutomationReceiptStore>();
        services.AddSingleton<IAutomationTaskRunner>(sp => new LocalAutomationTaskRunner(
            sp.GetRequiredService<IAppStoragePaths>(),
            sp.GetRequiredService<IAutomationScheduleRepository>(),
            taskHostFactory: ct => AutomationTaskHost.StartAsync(
                sp.GetRequiredService<IProfileLauncher>(),
                launcher => CreateAutomationApiServer(sp, launcher, preAcquiredHostLock),
                ct)));
        services.AddSingleton<IAutomationScheduleBackgroundRunner, AutomationScheduleBackgroundRunner>();
        services.AddSingleton<IKernelLocator>(_ => new LocalKernelLocator());
        services.AddSingleton<ICdpEndpointResolver>(_ => new CdpEndpointResolver());
        services.AddSingleton<IKernelProcessLauncher, PlatformKernelProcessLauncher>();
        services.AddSingleton<IProxyRelayFactory, LocalSocks5RelayFactory>();
        services.AddSingleton<IEgressIpLookupClient, HttpEgressIpLookupClient>();
        services.AddSingleton<IProxyHealthChecker, ProxyHealthCheckService>();
        services.AddSingleton<ProfileOperationGate>();
        services.AddSingleton<IProfileLauncher, ProfileSessionManager>();
        services.AddSingleton<IWindowLayoutService, Win32WindowLayoutService>();
        services.AddSingleton<IWindowSynchronizer, CdpWindowSynchronizer>();
        services.AddSingleton<ICheckupServer, LocalCheckupServer>();
        services.AddSingleton<IWorkspaceTransferService, WorkspaceTransferService>();
        services.AddSingleton<IAgentAuditSink, FileAgentAuditSink>();
        services.AddSingleton<AgentHostSecurityContext>(_ =>
            preAcquiredHostLock is not null
                ? new AgentHostSecurityContext("desktop", preAcquiredHostLock.Record.InstanceNonce, preAcquiredHostLock.Record.OwnerId)
                : new AgentHostSecurityContext("desktop"));
        services.AddSingleton<ISidePanelHostRegistrar, WindowsSidePanelHostRegistrar>();
        services.AddSingleton<SidePanelExtensionMaterializer>(sp =>
        {
            var ctx = sp.GetRequiredService<AgentHostSecurityContext>();
            return new SidePanelExtensionMaterializer(
                sp.GetRequiredService<AppPaths>(),
                ctx.CapabilityAuthority,
                ctx.HostNonce,
                ctx.OwnerId,
                ctx.SidePanelPipeName,
                auditSink: sp.GetRequiredService<IAgentAuditSink>(),
                language: () => AppLocalizer.ResolveEffectiveCode(
                    sp.GetRequiredService<ISettingsStore>().LoadAsync().GetAwaiter().GetResult().Language));
        });
        services.AddSingleton<ISidePanelSessionProvisioner>(sp => sp.GetRequiredService<SidePanelExtensionMaterializer>());
        services.AddSingleton<SidePanelPipeBridge>(sp =>
        {
            var materializer = sp.GetRequiredService<SidePanelExtensionMaterializer>();
            var auditSink = sp.GetRequiredService<IAgentAuditSink>();
            var agentController = sp.GetRequiredService<AgentWorkspaceController>();
            SidePanelPipeBridge? bridgeRef = null;
            bridgeRef = new SidePanelPipeBridge(
                materializer,
                (session, cmdType, payload, cmdCt) =>
                {
                    if (string.Equals(cmdType, "start_run", StringComparison.Ordinal))
                    {
                        var goal = payload.TryGetProperty("goal", out var gEl) && gEl.ValueKind == System.Text.Json.JsonValueKind.String
                            ? gEl.GetString()
                            : null;
                        if (string.IsNullOrWhiteSpace(goal))
                        {
                            return Task.FromResult<string?>(SidePanelPipeBridge.BuildErrorJson("invalid_goal", "Side Panel start_run requires a non-empty 'goal'."));
                        }

                        var providerId = payload.TryGetProperty("provider", out var prEl) && prEl.ValueKind == System.Text.Json.JsonValueKind.String
                            ? prEl.GetString()
                            : null;
                        int? windowId = payload.TryGetProperty("windowId", out var winEl) &&
                                        winEl.ValueKind == System.Text.Json.JsonValueKind.Number &&
                                        winEl.TryGetInt32(out var parsedWindowId)
                            ? parsedWindowId
                            : null;

                        // 允许访问的网站只能在应用里设置：侧边栏任务一律沿用这个浏览器当前的允许域名。
                        var capturedBridge = bridgeRef;
                        _ = Task.Run(
                            async () =>
                            {
                                try
                                {
                                    await agentController.StartAgentRunFromSidePanelAsync(
                                        session,
                                        goal,
                                        providerId,
                                        windowId: windowId,
                                        cancellationToken: CancellationToken.None).ConfigureAwait(false);
                                }
                                catch (Exception ex) when (ex is not OutOfMemoryException)
                                {
                                    capturedBridge?.BroadcastProfileEvent(
                                        session.ProfileId,
                                        new AgentUiEvent(Guid.Empty, session.ProfileId, "error", AgentRunStatus.Failed, 0, Summary: AgentObservationSanitizer.RedactSecrets(ex.Message)));
                                }
                            },
                            CancellationToken.None);

                        return Task.FromResult<string?>($"{{\"type\":\"status\",\"profileId\":\"{session.ProfileId:D}\",\"status\":\"Running\"}}");
                    }

                    if (string.Equals(cmdType, "sync_run", StringComparison.Ordinal))
                    {
                        Guid? lastRunId = payload.TryGetProperty("runId", out var sRunEl) &&
                                          sRunEl.ValueKind == System.Text.Json.JsonValueKind.String &&
                                          Guid.TryParse(sRunEl.GetString(), out var parsedRunId)
                            ? parsedRunId
                            : null;
                        return BuildRunStateJsonAsync(agentController, session.ProfileId, lastRunId, cmdCt);
                    }

                    if (string.Equals(cmdType, "pause_run", StringComparison.Ordinal) &&
                        payload.TryGetProperty("runId", out var pRunEl) &&
                        Guid.TryParse(pRunEl.GetString(), out var pauseRunId))
                    {
                        if (!agentController.DoesRunBelongToProfile(pauseRunId, session.ProfileId))
                        {
                            return Task.FromResult<string?>(SidePanelPipeBridge.BuildErrorJson("cross_profile_denied", "Run does not belong to the authenticated Side Panel profile."));
                        }

                        var ok = agentController.TryPauseRun(pauseRunId, session.ProfileId);
                        return Task.FromResult<string?>(ok
                            ? $"{{\"type\":\"status\",\"runId\":\"{pauseRunId:D}\",\"status\":\"Pausing\"}}"
                            : SidePanelPipeBridge.BuildErrorJson("pause_rejected", "Run is not pausable."));
                    }

                    if (string.Equals(cmdType, "resume_run", StringComparison.Ordinal) &&
                        payload.TryGetProperty("runId", out var rRunEl) &&
                        Guid.TryParse(rRunEl.GetString(), out var resumeRunId))
                    {
                        if (!agentController.DoesRunBelongToProfile(resumeRunId, session.ProfileId))
                        {
                            return Task.FromResult<string?>(SidePanelPipeBridge.BuildErrorJson("cross_profile_denied", "Run does not belong to the authenticated Side Panel profile."));
                        }

                        var ok = agentController.TryResumeRun(resumeRunId, session.ProfileId);
                        return Task.FromResult<string?>(ok
                            ? $"{{\"type\":\"status\",\"runId\":\"{resumeRunId:D}\",\"status\":\"Running\"}}"
                            : SidePanelPipeBridge.BuildErrorJson("resume_rejected", "Run is not paused."));
                    }

                    if (string.Equals(cmdType, "cancel_run", StringComparison.Ordinal) &&
                        payload.TryGetProperty("runId", out var cRunEl) &&
                        Guid.TryParse(cRunEl.GetString(), out var cancelRunId))
                    {
                        if (!agentController.DoesRunBelongToProfile(cancelRunId, session.ProfileId))
                        {
                            return Task.FromResult<string?>(SidePanelPipeBridge.BuildErrorJson("cross_profile_denied", "Run does not belong to the authenticated Side Panel profile."));
                        }

                        var ok = agentController.TryCancelRun(cancelRunId, session.ProfileId);
                        return Task.FromResult<string?>(ok
                            ? $"{{\"type\":\"status\",\"runId\":\"{cancelRunId:D}\",\"status\":\"Cancelling\"}}"
                            : SidePanelPipeBridge.BuildErrorJson("cancel_rejected", "Run is not active."));
                    }

                    if (string.Equals(cmdType, "approval_decision", StringComparison.Ordinal) &&
                        payload.TryGetProperty("runId", out var aRunEl) &&
                        Guid.TryParse(aRunEl.GetString(), out var appRunId) &&
                        payload.TryGetProperty("approvalGeneration", out var genEl) &&
                        genEl.TryGetInt64(out var gen) &&
                        payload.TryGetProperty("approved", out var appEl))
                    {
                        if (!agentController.DoesRunBelongToProfile(appRunId, session.ProfileId))
                        {
                            return Task.FromResult<string?>(SidePanelPipeBridge.BuildErrorJson("cross_profile_denied", "Approval target run does not belong to the authenticated Side Panel profile."));
                        }

                        var approved = appEl.ValueKind == System.Text.Json.JsonValueKind.True;
                        var ok = agentController.TrySubmitApproval(appRunId, gen, approved, session.ProfileId);
                        return Task.FromResult<string?>(ok
                            ? $"{{\"type\":\"status\",\"runId\":\"{appRunId:D}\",\"status\":\"{(approved ? "Running" : "Pausing")}\"}}"
                            : SidePanelPipeBridge.BuildErrorJson("stale_approval", "Approval generation mismatch or no pending approval."));
                    }

                    return Task.FromResult<string?>(SidePanelPipeBridge.BuildErrorJson("unknown_command", $"Unsupported Side Panel command '{cmdType}'."));
                },
                auditSink);

            // 共享事件总线双向订阅：桌面端或侧边栏发起的任何运行事件，按 ProfileId 严格隔离实时推送至对应侧边栏！
            var liveBridge = bridgeRef;
            agentController.GlobalAgentEventsPublished += batch =>
            {
                foreach (var evt in batch)
                {
                    liveBridge.BroadcastProfileEvent(evt.ProfileId, evt);
                }
            };

            return bridgeRef;
        });
        services.AddSingleton<AgentRelayKillSwitchRegistry>();
        services.AddSingleton<IProfileActionLeaseCoordinator, InMemoryProfileActionLeaseCoordinator>();
        services.AddSingleton<IApprovalGrantStore, InMemoryApprovalGrantStore>();
        services.AddSingleton(_ => RiskPolicyTable.CreateDefault());
        services.AddSingleton<IAgentSecretStore, FileAgentSecretStore>();
        services.AddSingleton<IAgentArtifactStore, FileAgentArtifactStore>();
        services.AddSingleton<IAgentRepository, SqliteAgentRepository>();
        services.AddSingleton<ILlmProvider, OpenAiCompatibleLlmClient>();
        services.AddSingleton<BrowserToolRuntime>(sp => new BrowserToolRuntime(
            sp.GetRequiredService<AgentHostSecurityContext>().CapabilityAuthority,
            sp.GetRequiredService<IProfileActionLeaseCoordinator>(),
            sp.GetRequiredService<IApprovalGrantStore>(),
            sp.GetRequiredService<RiskPolicyTable>(),
            sp.GetRequiredService<IAgentAuditSink>(),
            killSwitchRegistry: sp.GetRequiredService<AgentRelayKillSwitchRegistry>()));
        services.AddSingleton<LocalAutomationApiServer>(sp =>
            CreateAutomationApiServer(sp, sp.GetRequiredService<IProfileLauncher>(), preAcquiredHostLock));
        services.AddSingleton<IAutomationApiHost>(sp => sp.GetRequiredService<LocalAutomationApiServer>());
        services.AddSingleton<WorkspaceController>();
        services.AddSingleton<AgentWorkspaceController>(sp => new AgentWorkspaceController(
            sp.GetRequiredService<WorkspaceController>(),
            sp.GetRequiredService<IAgentRepository>(),
            sp.GetRequiredService<IAgentSecretStore>(),
            sp.GetRequiredService<ILlmProvider>(),
            sp.GetRequiredService<IProfileActionLeaseCoordinator>(),
            sp.GetRequiredService<IApprovalGrantStore>(),
            sp.GetRequiredService<RiskPolicyTable>(),
            sp.GetRequiredService<IAgentAuditSink>(),
            sp.GetRequiredService<IAgentArtifactStore>(),
            sp.GetRequiredService<AgentRelayKillSwitchRegistry>(),
            hostContext: sp.GetRequiredService<AgentHostSecurityContext>(),
            sidePanelRegistrar: sp.GetRequiredService<ISidePanelHostRegistrar>(),
            sharedToolRuntime: sp.GetRequiredService<BrowserToolRuntime>()));
        return services.BuildServiceProvider();
    }

    /// <summary>生成侧边栏打开或重连后索取的任务现状帧；没有任务可显示时为 <c>Idle</c>。</summary>
    /// <param name="agentController">Agent 工作台控制器。</param>
    /// <param name="profileId">已认证的环境 ID。</param>
    /// <param name="lastRunId">可选侧边栏断开前显示的任务 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>JSON 帧文本。</returns>
    private static async Task<string?> BuildRunStateJsonAsync(
        AgentWorkspaceController agentController,
        Guid profileId,
        Guid? lastRunId,
        CancellationToken cancellationToken)
    {
        var state = await agentController.GetRunStateAsync(profileId, lastRunId, cancellationToken).ConfigureAwait(false);
        return state is null
            ? $"{{\"type\":\"status\",\"profileId\":\"{profileId:D}\",\"status\":\"Idle\",\"runState\":true}}"
            : SidePanelPipeBridge.SerializeAgentEventJson(state, isRunState: true);
    }

    /// <summary>
    /// 以桌面共享的仓储、安全上下文与宿主锁构造一个本地自动化 API 服务端（常驻 API 与单次任务宿主共用同一套装配）。
    /// </summary>
    /// <param name="sp">服务提供者。</param>
    /// <param name="launcher">服务端使用的会话启动器。</param>
    /// <param name="preAcquiredHostLock">桌面进程已持有的宿主锁。</param>
    /// <returns>尚未启动的 API 服务端。</returns>
    private static LocalAutomationApiServer CreateAutomationApiServer(
        IServiceProvider sp,
        IProfileLauncher launcher,
        WorkspaceHostLockHandle? preAcquiredHostLock) =>
        new(
            sp.GetRequiredService<IProfileRepository>(),
            sp.GetRequiredService<IProxyRepository>(),
            sp.GetRequiredService<ISettingsStore>(),
            sp.GetRequiredService<IKernelLocator>(),
            launcher,
            sp.GetRequiredService<IProfileDataStore>(),
            sp.GetRequiredService<IWorkspaceTransferService>(),
            sp.GetRequiredService<IAppStoragePaths>(),
            sp.GetRequiredService<ProfileOperationGate>(),
            sp.GetService<ILogger<LocalAutomationApiServer>>(),
            sp.GetRequiredService<IProfileLeaseManager>(),
            templates: sp.GetRequiredService<IProfileTemplateRepository>(),
            proxyHealthChecker: sp.GetRequiredService<IProxyHealthChecker>(),
            windowLayout: sp.GetRequiredService<IWindowLayoutService>(),
            windowSynchronizer: sp.GetRequiredService<IWindowSynchronizer>(),
            auditSink: sp.GetRequiredService<IAgentAuditSink>(),
            preAcquiredHostLock: preAcquiredHostLock,
            sharedHostContext: sp.GetRequiredService<AgentHostSecurityContext>(),
            killSwitchRegistry: sp.GetRequiredService<AgentRelayKillSwitchRegistry>(),
            leaseCoordinator: sp.GetRequiredService<IProfileActionLeaseCoordinator>(),
            approvalStore: sp.GetRequiredService<IApprovalGrantStore>(),
            riskPolicy: sp.GetRequiredService<RiskPolicyTable>(),
            agentRepository: sp.GetRequiredService<IAgentRepository>(),
            agentArtifactStore: sp.GetRequiredService<IAgentArtifactStore>(),
            llmProvider: sp.GetRequiredService<ILlmProvider>(),
            sharedToolRuntime: sp.GetRequiredService<BrowserToolRuntime>(),
            sidePanelRegistrar: sp.GetRequiredService<ISidePanelHostRegistrar>());
}
