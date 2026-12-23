using System.Net;
using System.Net.Sockets;
using AwA.Arc;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Desktop;
using IslesBrowser.Desktop.Localization;
using IslesBrowser.Desktop.Services;
using IslesBrowser.Desktop.Views;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace IslesBrowser.Tests.Desktop;

/// <summary>
/// 验证桌面端依赖注入容器、文件日志装配、<see cref="WorkspaceController"/> 删除与目录清理行为、
/// 内核来源双语映射以及 <see cref="MainShellView"/> 初始化的测试集合。
/// </summary>
public sealed class DesktopShellSmokeTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-shell-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证 <see cref="ArcControls"/>、<see cref="ArcTheme"/>、<see cref="AppServices"/>、<see cref="WorkspaceController"/> 与 <see cref="MainShellView"/> 可无异常初始化。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AppServicesAndMainShellView_InitializeCleanlyWithAwAUIAndArc()
    {
        ArcControls.Register();
        ArcTheme.Register();

        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(TestContext.Current.CancellationToken);

        var controller = services.GetRequiredService<WorkspaceController>();
        using var view = new MainShellView(
            controller,
            initialDarkTheme: false,
            initialLanguage: "en-US",
            logger: services.GetRequiredService<ILogger<MainShellView>>());

        Assert.Equal(NavSection.Profiles, view.ActiveSection);
        Assert.Equal("en-US", view.ActiveLocale);
    }

    /// <summary>
    /// 验证删除环境时会自动拦截运行中或启动中状态，并在环境已停止时同步删除数据库记录与磁盘 <c>profiles/&lt;guid&gt;/</c> 目录。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task WorkspaceController_DeleteProfile_BlocksActiveStatesAndCleansDiskWhenStopped()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var profileRepo = new SqliteProfileRepository(db);
        var proxyRepo = new SqliteProxyRepository(db, new StubSecretProtector());
        var settingsStore = new Infrastructure.Settings.JsonSettingsStore(paths);
        var keyStore = new ProfileKeyStore(paths, new StubSecretProtector());
        var fakeLauncher = new StubProfileLauncher();
        var transfer = new Infrastructure.Transfer.WorkspaceTransferService(db, new StubSecretProtector(), profileRepo, proxyRepo);
        using var checkup = new Infrastructure.Networking.LocalCheckupServer();

        var controller = new WorkspaceController(
            profileRepo,
            proxyRepo,
            settingsStore,
            new Infrastructure.Kernel.LocalKernelLocator(_tempDir, _ => null),
            fakeLauncher,
            checkup,
            transfer,
            paths,
            keyStore);

        var (created, _) = await controller.CreateProfileAsync(new ProfileDraft("Cleanup-Test"), ct);
        _ = await keyStore.GetOrCreateKeyAsync(created.Id, ct);
        var userDataDir = keyStore.GetUserDataDirectory(created.Id);
        Directory.CreateDirectory(userDataDir);
        await File.WriteAllTextAsync(Path.Combine(userDataDir, "Local State"), "{}", ct);

        fakeLauncher.LaunchingIds.Add(created.Id);
        var launchingResult = await controller.DeleteProfileAsync(created.Id, ct);
        Assert.Equal(ProfileDeleteStatus.Launching, launchingResult.Status);
        Assert.True(Directory.Exists(keyStore.GetProfileRootDirectory(created.Id)));

        fakeLauncher.LaunchingIds.Clear();
        fakeLauncher.RunningIds.Add(created.Id);
        var runningResult = await controller.DeleteProfileAsync(created.Id, ct);
        Assert.Equal(ProfileDeleteStatus.Running, runningResult.Status);
        Assert.True(Directory.Exists(keyStore.GetProfileRootDirectory(created.Id)));

        fakeLauncher.RunningIds.Clear();
        var deletedResult = await controller.DeleteProfileAsync(created.Id, ct);
        Assert.Equal(ProfileDeleteStatus.Deleted, deletedResult.Status);
        Assert.Empty(deletedResult.UpdatedProfiles!);
        Assert.Null(deletedResult.DiskCleanupError);
        Assert.False(Directory.Exists(keyStore.GetProfileRootDirectory(created.Id)));
    }

    /// <summary>
    /// 并发回归测试：当 <see cref="WorkspaceController.LaunchProfileAsync"/> 暂停在读取设置阶段（尚未进入底层启动器）时，
    /// <see cref="WorkspaceController.DeleteProfileAsync"/> 必须被按环境互斥锁立即拦截为 <see cref="ProfileDeleteStatus.Launching"/>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task WorkspaceController_DeleteDuringSettingsLoadPhase_IsBlockedAsLaunching()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var profileRepo = new SqliteProfileRepository(db);
        var proxyRepo = new SqliteProxyRepository(db, new StubSecretProtector());
        var enteredSettings = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSettings = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingSettings = new BlockingSettingsStore(enteredSettings, releaseSettings);
        var keyStore = new ProfileKeyStore(paths, new StubSecretProtector());
        var fakeLauncher = new StubProfileLauncher();
        var transfer = new Infrastructure.Transfer.WorkspaceTransferService(db, new StubSecretProtector(), profileRepo, proxyRepo);
        using var checkup = new Infrastructure.Networking.LocalCheckupServer();

        var controller = new WorkspaceController(
            profileRepo,
            proxyRepo,
            blockingSettings,
            new Infrastructure.Kernel.LocalKernelLocator(_tempDir, _ => null),
            fakeLauncher,
            checkup,
            transfer,
            paths,
            keyStore);

        var (created, _) = await controller.CreateProfileAsync(new ProfileDraft("Race-Test"), ct);
        var kernel = new KernelInfo(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings);

        var launchTask = controller.LaunchProfileAsync(created, kernel, null, ct);
        await enteredSettings.Task;

        // 此时 launcher 尚未置忙，但控制器级互斥区必须已拦截删除。
        var deleteResult = await controller.DeleteProfileAsync(created.Id, ct);
        Assert.Equal(ProfileDeleteStatus.Launching, deleteResult.Status);

        releaseSettings.SetResult();
        _ = await launchTask;
    }

    /// <summary>
    /// 验证当磁盘环境目录清理失败时，<see cref="WorkspaceController.DeleteProfileAsync"/> 会返回非空 <c>DiskCleanupError</c> 供界面告警，
    /// 并且解除占用后可通过 <see cref="WorkspaceController.RetryProfileDiskCleanup"/> 单独重试完成清理。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task WorkspaceController_DeleteProfile_SurfacesDiskCleanupErrorAndSupportsRetry()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var profileRepo = new SqliteProfileRepository(db);
        var proxyRepo = new SqliteProxyRepository(db, new StubSecretProtector());
        var transfer = new Infrastructure.Transfer.WorkspaceTransferService(db, new StubSecretProtector(), profileRepo, proxyRepo);
        using var checkup = new Infrastructure.Networking.LocalCheckupServer();
        var dataStore = new ToggleableProfileDataStore { ShouldFail = true };

        var controller = new WorkspaceController(
            profileRepo,
            proxyRepo,
            new Infrastructure.Settings.JsonSettingsStore(paths),
            new Infrastructure.Kernel.LocalKernelLocator(_tempDir, _ => null),
            new StubProfileLauncher(),
            checkup,
            transfer,
            paths,
            dataStore);

        var (created, _) = await controller.CreateProfileAsync(new ProfileDraft("Locked-Dir"), ct);
        var result = await controller.DeleteProfileAsync(created.Id, ct);

        Assert.Equal(ProfileDeleteStatus.Deleted, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.DiskCleanupError));

        // 仍被占用时重试应继续返回错误；释放占用后重试应返回 null 并完成目录删除。
        Assert.False(string.IsNullOrWhiteSpace(controller.RetryProfileDiskCleanup(created.Id)));
        dataStore.ShouldFail = false;
        Assert.Null(controller.RetryProfileDiskCleanup(created.Id));
        Assert.Contains(created.Id, dataStore.DeletedIds);
    }

    /// <summary>
    /// 验证全部 <see cref="KernelSourceKind"/> 枚举值在中英文下均有明确本地化文案，不会回退为原始枚举名或未翻译字面量。
    /// </summary>
    [Fact]
    public void ShellLocalization_LocalizesAllKernelSourceKindsInBothLanguages()
    {
        foreach (var kind in Enum.GetValues<KernelSourceKind>())
        {
            var zh = ShellLocalization.LocalizeKernelSource(AppLocalizer.ZhCnCode, kind);
            var en = ShellLocalization.LocalizeKernelSource(AppLocalizer.EnUsCode, kind);

            Assert.False(string.IsNullOrWhiteSpace(zh));
            Assert.False(string.IsNullOrWhiteSpace(en));
            Assert.NotEqual(kind.ToString(), zh);
            Assert.NotEqual(kind.ToString(), en);
            Assert.NotEqual(zh, en);
        }
    }

    /// <summary>
    /// 验证桌面端 DI 容器已正确接入本地滚动文件日志并落盘到 <c>logs/isles-*.log</c>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AppServices_WiresFileLoggerAndWritesDiagnosticsLog()
    {
        await using var services = AppServices.Build(_tempDir);
        var logger = services.GetRequiredService<ILogger<WorkspaceController>>();
        logger.Log(LogLevel.Information, default, "Smoke diagnostic entry", null, static (state, _) => state);

        var paths = services.GetRequiredService<IAppStoragePaths>();
        var files = Directory.GetFiles(paths.LogsDirectory, "isles-*.log");
        var logFile = Assert.Single(files);
        var text = await File.ReadAllTextAsync(logFile, TestContext.Current.CancellationToken);
        Assert.Contains("Smoke diagnostic entry", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证通过 <see cref="WorkspaceController.SaveAutomationSettingsAsync"/> 可动态启停本地回环自动化 HTTP API 并原子持久化设置。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task WorkspaceController_SaveAutomationSettings_TogglesLocalApiAndPersists()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        var controller = services.GetRequiredService<WorkspaceController>();
        Assert.Null(controller.AutomationApiBaseUrl);

        var baseUrl = await controller.SaveAutomationSettingsAsync(
            enableRemoteDebugging: true,
            enableAutomationApi: true,
            automationApiPort: 0,
            cancellationToken: ct);

        Assert.False(string.IsNullOrWhiteSpace(baseUrl));
        Assert.StartsWith("http://127.0.0.1:", baseUrl, StringComparison.Ordinal);
        Assert.True(File.Exists(controller.AutomationDiscoveryPath));

        var saved = await services.GetRequiredService<ISettingsStore>().LoadAsync(ct);
        Assert.True(saved.EnableRemoteDebugging);
        Assert.True(saved.EnableAutomationApi);

        var stoppedUrl = await controller.SaveAutomationSettingsAsync(
            enableRemoteDebugging: false,
            enableAutomationApi: false,
            automationApiPort: 0,
            cancellationToken: ct);

        Assert.Null(stoppedUrl);
        Assert.Null(controller.AutomationApiBaseUrl);
        Assert.False(File.Exists(controller.AutomationDiscoveryPath));
    }

    /// <summary>
    /// 验证当其他进程持有同一环境的跨进程租约时，<see cref="WorkspaceController.DeleteProfileAsync"/> 与
    /// <see cref="WorkspaceController.RetryProfileDiskCleanup"/> 均必须拒绝删库与删目录，直至租约释放后才允许删除。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task WorkspaceController_CrossProcessLease_BlocksDeleteAndRetryCleanupUntilReleased()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var profileRepo = new SqliteProfileRepository(db);
        var proxyRepo = new SqliteProxyRepository(db, new StubSecretProtector());
        var settingsStore = new Infrastructure.Settings.JsonSettingsStore(paths);
        var keyStore = new ProfileKeyStore(paths, new StubSecretProtector());
        var transfer = new Infrastructure.Transfer.WorkspaceTransferService(db, new StubSecretProtector(), profileRepo, proxyRepo);
        using var checkup = new Infrastructure.Networking.LocalCheckupServer();

        var controller = new WorkspaceController(
            profileRepo,
            proxyRepo,
            settingsStore,
            new Infrastructure.Kernel.LocalKernelLocator(_tempDir, _ => null),
            new StubProfileLauncher(),
            checkup,
            transfer,
            paths,
            keyStore);

        var (created, _) = await controller.CreateProfileAsync(new ProfileDraft("Lease-Protected"), ct);
        _ = await keyStore.GetOrCreateKeyAsync(created.Id, ct);
        var profileRoot = keyStore.GetProfileRootDirectory(created.Id);
        Assert.True(Directory.Exists(profileRoot));

        var externalLeaseManager = new FileProfileLeaseManager(paths);
        using (var externalLease = externalLeaseManager.TryAcquire(created.Id))
        {
            Assert.NotNull(externalLease);

            var blockedDelete = await controller.DeleteProfileAsync(created.Id, ct);
            Assert.Equal(ProfileDeleteStatus.Running, blockedDelete.Status);
            Assert.NotNull(await profileRepo.GetByIdAsync(created.Id, ct));
            Assert.True(Directory.Exists(profileRoot));

            var retryErr = controller.RetryProfileDiskCleanup(created.Id);
            Assert.False(string.IsNullOrWhiteSpace(retryErr));
            Assert.True(Directory.Exists(profileRoot));
        }

        var deleted = await controller.DeleteProfileAsync(created.Id, ct);
        Assert.Equal(ProfileDeleteStatus.Deleted, deleted.Status);
        Assert.Null(await profileRepo.GetByIdAsync(created.Id, ct));
        Assert.False(Directory.Exists(profileRoot));
    }

    /// <summary>
    /// 验证通过 <see cref="WorkspaceController.SaveAutomationSettingsAsync"/> 切换至已被占用的端口失败时，
    /// 既不会把冲突端口写入 <c>settings.json</c>，也会自动回滚恢复原先监听中的自动化 API 服务。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task WorkspaceController_SaveAutomationSettings_RollsBackOnOccupiedPortWithoutPersisting()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        var controller = services.GetRequiredService<WorkspaceController>();
        var initialUrl = await controller.SaveAutomationSettingsAsync(
            enableRemoteDebugging: true,
            enableAutomationApi: true,
            automationApiPort: 0,
            cancellationToken: ct);
        Assert.False(string.IsNullOrWhiteSpace(initialUrl));
        var initialPort = new Uri(initialUrl!).Port;

        using var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        var occupiedPort = ((IPEndPoint)blocker.LocalEndpoint).Port;

        await Assert.ThrowsAsync<SocketException>(() => controller.SaveAutomationSettingsAsync(
            enableRemoteDebugging: true,
            enableAutomationApi: true,
            automationApiPort: occupiedPort,
            cancellationToken: ct));

        // 旧监听应已回滚恢复，且持久化设置未写入冲突端口。
        Assert.Equal(initialUrl, controller.AutomationApiBaseUrl);
        var saved = await services.GetRequiredService<ISettingsStore>().LoadAsync(ct);
        Assert.True(saved.EnableAutomationApi);
        Assert.NotEqual(occupiedPort, saved.AutomationApiPort);
        Assert.Equal(0, saved.AutomationApiPort);

        var live = Infrastructure.Automation.AutomationDiscoveryStore.TryReadLive(controller.AutomationDiscoveryPath);
        Assert.NotNull(live);
        Assert.Equal(initialPort, live.Port);
    }

    /// <summary>
    /// 回归测试（P1 #2）：当同数据目录已有其他自动化 API 发布者（如 <c>isles serve</c>）运行时，
    /// 桌面端启动分支 <see cref="Program.TryStartAutomationApiOnStartup"/> 必须捕获发布者冲突并优雅降级（返回 <see langword="false"/> 不抛异常），
    /// 且完整保留原发布者的 <c>automation-api.json</c>。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Program_TryStartAutomationApiOnStartup_DegradesGracefullyWhenDaemonAlreadyPublishing()
    {
        var ct = TestContext.Current.CancellationToken;
        using var daemonServices = Cli.CliServices.Build(_tempDir);
        await daemonServices.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        var daemonApi = daemonServices.GetRequiredService<Core.Automation.IAutomationApiHost>();
        var daemonDiscovery = await daemonApi.StartAsync(0, mode: "daemon", writeDiscoveryFile: true, ct);
        try
        {
            await using var desktopServices = AppServices.Build(_tempDir);
            await desktopServices.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

            var desktopApi = desktopServices.GetRequiredService<Core.Automation.IAutomationApiHost>();
            var logger = desktopServices.GetRequiredService<ILogger<WorkspaceController>>();
            var started = Program.TryStartAutomationApiOnStartup(
                desktopApi,
                logger,
                new AppSettings { EnableAutomationApi = true },
                enableApiOverride: true,
                apiPortOverride: null);

            Assert.False(started);
            Assert.False(desktopApi.IsRunning);

            // 原守护进程的发现文件与监听必须完整保留。
            var live = Infrastructure.Automation.AutomationDiscoveryStore.TryReadLive(
                desktopServices.GetRequiredService<IAppStoragePaths>().AutomationDiscoveryPath);
            Assert.NotNull(live);
            Assert.Equal(daemonDiscovery.Port, live.Port);
            Assert.Equal(daemonDiscovery.Token, live.Token);
        }
        finally
        {
            await daemonApi.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// 清理测试创建的临时目录。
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
    /// 测试用内存密钥保护器。
    /// </summary>
    private sealed class StubSecretProtector : ISecretProtector
    {
        /// <inheritdoc />
        public byte[] Protect(string plaintext) => System.Text.Encoding.UTF8.GetBytes("s:" + plaintext);

        /// <inheritdoc />
        public string Unprotect(byte[] ciphertext) => System.Text.Encoding.UTF8.GetString(ciphertext)[2..];
    }

    /// <summary>
    /// 可控运行态与启动态的启动器测试桩。
    /// </summary>
    private sealed class StubProfileLauncher : IProfileLauncher
    {
        /// <summary>
        /// 模拟运行中的环境集合。
        /// </summary>
        public HashSet<Guid> RunningIds { get; } = [];

        /// <summary>
        /// 模拟正在启动中的环境集合。
        /// </summary>
        public HashSet<Guid> LaunchingIds { get; } = [];

        /// <inheritdoc />
        public event EventHandler? SessionsChanged
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<Guid, ProfileSessionInfo> GetRunningSessions() =>
            new Dictionary<Guid, ProfileSessionInfo>();

        /// <inheritdoc />
        public bool IsRunning(Guid profileId) => RunningIds.Contains(profileId);

        /// <inheritdoc />
        public bool IsLaunching(Guid profileId) => LaunchingIds.Contains(profileId);

        /// <inheritdoc />
        public Task<ProfileLaunchResult> LaunchAsync(
            BrowserProfile profile,
            KernelInfo kernel,
            AppSettings settings,
            string? initialUrl = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProfileLaunchResult(false, null, "Not used"));

        /// <inheritdoc />
        public Task<ProfileLaunchResult> LaunchAsync(
            BrowserProfile profile,
            KernelInfo kernel,
            AppSettings settings,
            ProfileLaunchOptions? options,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProfileLaunchResult(false, null, "Not used"));

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, Guid? expectedSessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        /// <inheritdoc />
        public Task<bool> StopAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }

    /// <summary>
    /// 在读取设置时阻塞以复现启动/删除竞态窗口的配置存储桩。
    /// </summary>
    private sealed class BlockingSettingsStore(TaskCompletionSource entered, TaskCompletionSource release) : ISettingsStore
    {
        /// <inheritdoc />
        public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new AppSettings();
        }

        /// <inheritdoc />
        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> updater, CancellationToken cancellationToken = default) =>
            Task.FromResult(updater(new AppSettings()));
    }

    /// <summary>
    /// 可切换占用失败与恢复成功的环境目录清理器桩。
    /// </summary>
    private sealed class ToggleableProfileDataStore : IProfileDataStore
    {
        /// <summary>
        /// 获取或设置是否模拟磁盘目录被占用抛出 <see cref="IOException"/>。
        /// </summary>
        public bool ShouldFail { get; set; }

        /// <summary>
        /// 已成功删除本地目录的环境标识集合。
        /// </summary>
        public HashSet<Guid> DeletedIds { get; } = [];

        /// <inheritdoc />
        public bool DeleteProfileData(Guid profileId)
        {
            if (ShouldFail)
            {
                throw new IOException("Directory is locked by another process.");
            }

            DeletedIds.Add(profileId);
            return true;
        }
    }
}
