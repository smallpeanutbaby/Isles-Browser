using System.Net;
using System.Net.Sockets;
using AwA.Arc;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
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
    /// 验证 <see cref="WorkspaceController.UpdateProfileAsync"/> 与 <see cref="WorkspaceController.PreviewEffectivePersona"/>
    /// 能正确预检并持久化合法自定义指纹，且在输入非法配置时直接拒绝而不污染数据库。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task WorkspaceController_UpdateProfile_PersistsValidFingerprintOverridesAndRejectsInvalid()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        var controller = services.GetRequiredService<WorkspaceController>();
        var (created, _) = await controller.CreateProfileAsync(new ProfileDraft("Tune-Target"), ct);

        var form = FingerprintFormState.FromProfile(created) with
        {
            GpuPreset = "rtx-4070",
            WebGpuMode = FingerprintFormState.WebGpuDisabledValue,
            CpuCores = "16",
            DeviceMemory = "32",
            Timezone = "Asia/Tokyo",
        };

        var (preview, previewErr) = WorkspaceController.PreviewEffectivePersona(created, form, "159.0.8154.59");
        Assert.Null(previewErr);
        Assert.NotNull(preview);
        Assert.True(preview.NoWebGpuAdapter);
        Assert.Equal("Asia/Tokyo", preview.Timezone);

        var (updated, list) = await controller.UpdateProfileAsync(
            created.Id,
            form.BuildDraft(),
            "159.0.8154.59",
            expectedUpdatedAt: created.UpdatedAt,
            cancellationToken: ct);
        Assert.Single(list);
        Assert.NotNull(updated.FingerprintOverrides);
        Assert.Equal("rtx-4070", updated.FingerprintOverrides.GpuPresetId);
        Assert.True(updated.FingerprintOverrides.NoWebGpuAdapter);

        // 过期版本令牌（created.UpdatedAt）必须触发 ProfileConcurrencyException，避免静默覆盖较新修改。
        await Assert.ThrowsAsync<ProfileConcurrencyException>(() => controller.UpdateProfileAsync(
            created.Id,
            new ProfileDraft("Stale-Overwrite"),
            "159.0.8154.59",
            expectedUpdatedAt: created.UpdatedAt,
            cancellationToken: ct));

        // 非法时区覆写必须在入库前直接拒绝，数据库保留前一次合法配置。
        var badDraft = new ProfileDraft(
            "Tune-Target",
            FingerprintOverrides: new FingerprintOverrides { Timezone = "Not/A_Zone" });
        await Assert.ThrowsAsync<ArgumentException>(() => controller.UpdateProfileAsync(
            created.Id,
            badDraft,
            "159.0.8154.59",
            expectedUpdatedAt: updated.UpdatedAt,
            cancellationToken: ct));

        var reloaded = Assert.Single((await controller.RefreshListsAsync(ct)).Profiles);
        Assert.Equal("Asia/Tokyo", reloaded.FingerprintOverrides?.Timezone);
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
    /// P0-5 回归测试：验证 Desktop 启动早期调用 <see cref="Program.TryAcquireDesktopHostLock"/> 始终独占持有
    /// <c>workspace-host.lock</c>（即使未启用 Local Automation API），阻断同目录第二实例启动；
    /// 并且桌面端自身启停 Local Automation API 时复用外层锁且不会提前释放外层宿主锁。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Program_TryAcquireDesktopHostLock_HoldsSingleHostLockEvenWithoutApi_AndSurvivesApiStop()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);

        Assert.True(Program.TryAcquireDesktopHostLock(paths, out var hostLock, out var err), err);
        Assert.NotNull(hostLock);

        try
        {
            // 同目录第二个 Desktop 宿主（或无 API 宿主）尝试获取锁必须 Fail-Closed 失败。
            Assert.False(Program.TryAcquireDesktopHostLock(paths, out var secondLock, out var secondErr));
            Assert.Null(secondLock);
            Assert.Contains("workspace-host.lock", secondErr, StringComparison.OrdinalIgnoreCase);

            // Desktop 使用外层锁装配服务后，启停 API 不会冲突也不会释放外层锁。
            await using var services = AppServices.Build(_tempDir, hostLock);
            await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
            var api = services.GetRequiredService<Core.Automation.IAutomationApiHost>();
            var discovery = await api.StartAsync(0, mode: "desktop", writeDiscoveryFile: true, ct);
            Assert.True(api.IsRunning);
            Assert.Equal(hostLock!.Record.InstanceNonce, discovery.InstanceNonce);

            await api.StopAsync(ct);
            Assert.False(api.IsRunning);

            // API 停止后 Desktop 仍持有 workspace-host.lock，外部第二宿主依然被阻止！
            Assert.False(Program.TryAcquireDesktopHostLock(paths, out var thirdLock, out _));
            Assert.Null(thirdLock);
        }
        finally
        {
            hostLock!.Dispose();
        }

        // 释放后新 Desktop 实例可正常获取锁。
        Assert.True(Program.TryAcquireDesktopHostLock(paths, out var afterRelease, out _));
        afterRelease?.Dispose();
    }

    /// <summary>
    /// 验证 <see cref="BrandAssets.CreateWindowIcon"/> 生成 64×64 高清非空圆角图标，
    /// 且桌面端可执行图标资源 <c>Assets/isles-browser.ico</c> 合法包含 16/24/32/48/64/256 全套多分辨率条目。
    /// </summary>
    [Fact]
    public void BrandAssets_WindowIconAndExecutableIco_AreValidMultiResolutionAssets()
    {
        using var bitmap = BrandAssets.CreateWindowIcon();
        Assert.Equal(64, bitmap.Width);
        Assert.Equal(64, bitmap.Height);

        var rgba = bitmap.ToRgbaUnpremultiplied();
        Assert.Equal(64 * 64 * 4, rgba.Length);

        // 圆角矩形外四角必须透明，中心区域必须不透明。
        Assert.Equal(0, rgba[3]);
        var centerAlpha = rgba[(((32 * 64) + 32) * 4) + 3];
        Assert.Equal(255, centerAlpha);

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "IslesBrowser.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var icoPath = Path.Combine(dir.FullName, "src", "IslesBrowser.Desktop", "Assets", "isles-browser.ico");
        Assert.True(File.Exists(icoPath), $"Missing desktop application icon at {icoPath}");

        var bytes = File.ReadAllBytes(icoPath);
        Assert.True(bytes.Length > 64);
        Assert.Equal(0, BitConverter.ToUInt16(bytes, 0));
        Assert.Equal(1, BitConverter.ToUInt16(bytes, 2));
        var count = BitConverter.ToUInt16(bytes, 4);
        Assert.Equal(6, count);

        var sizes = new HashSet<int>();
        for (var i = 0; i < count; i++)
        {
            var entryOffset = 6 + (i * 16);
            var w = bytes[entryOffset] == 0 ? 256 : bytes[entryOffset];
            var h = bytes[entryOffset + 1] == 0 ? 256 : bytes[entryOffset + 1];
            Assert.Equal(w, h);
            sizes.Add(w);
        }

        Assert.Equal([16, 24, 32, 48, 64, 256], sizes.OrderBy(x => x).ToArray());
    }

    /// <summary>
    /// 验证全局样式表 <see cref="ShellStyles.Css"/> 已抑制 <c>ArcSelect</c> 首次打开时的错位滑块高亮层，
    /// 并改由 <c>button[data-slot="arc-select-item"]</c> 整行响应悬停与键盘焦点。
    /// </summary>
    [Fact]
    public void ShellStyles_SuppressesBrokenArcSelectGliderAndHighlightsFullRow()
    {
        Assert.Contains("span[data-slot=\"arc-list-highlight\"]", ShellStyles.Css, StringComparison.Ordinal);
        Assert.Contains("display: none !important;", ShellStyles.Css, StringComparison.Ordinal);
        Assert.Contains("button[data-slot=\"arc-select-item\"][data-highlighted=\"true\"]", ShellStyles.Css, StringComparison.Ordinal);
        Assert.Contains("div[data-slot=\"arc-input\"]", ShellStyles.Css, StringComparison.Ordinal);
        Assert.DoesNotContain("arc-field-frame", ShellStyles.Css, StringComparison.Ordinal);
        Assert.Contains(".isles-field-label-row", ShellStyles.Css, StringComparison.Ordinal);
        Assert.Contains(".isles-link-btn", ShellStyles.Css, StringComparison.Ordinal);
    }

    /// <summary>
    /// 冒烟遍历桌面端全部页面（环境、代理池、设置）、侧边栏、标题栏与全部 7 个模态对话框，
    /// 验证中英文双语、空态/满态/运行态/搜索过滤及 <c>socks5://host:port:user:pass</c> 实时预览均可无异常构建。
    /// </summary>
    [Fact]
    public void DesktopViews_BuildAllPagesAndDialogsCleanlyInBothLocales()
    {
        ArcControls.Register();
        ArcTheme.Register();

        var proxyId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var sampleProxy = new ProxyServer(proxyId, "US-Res-01", ProxyProtocol.Socks5, "198.51.100.10", 45001, "demoUser", HasPassword: true, null, now, now);
        var sampleProfile = new BrowserProfile(profileId, "Shop-US-01", "TeamA", proxyId, "Primary store", now, now);
        var runningMap = new Dictionary<Guid, ProfileSessionInfo>
        {
            [profileId] = new ProfileSessionInfo(
                profileId,
                ProcessId: 4242,
                KernelVersion: "159.0.8154.59",
                LocalRelayPort: 50001,
                PublicIp: "198.51.100.10",
                Timezone: "America/New_York",
                Locale: "en-US",
                StartedAt: now,
                CdpPort: 9222,
                CdpHttpUrl: "http://127.0.0.1:9222",
                CdpWebSocketUrl: "ws://127.0.0.1:9222/devtools/browser/test",
                SessionId: Guid.NewGuid()),
        };
        var launchingSet = new HashSet<Guid>();
        var selectedSet = new HashSet<Guid> { sampleProfile.Id };
        var checkingProxies = new HashSet<Guid>();
        var idleSync = new WindowSyncStatus(false, null, [], 0, 20, 120, null);
        var pausedSync = new WindowSyncStatus(true, profileId, [Guid.NewGuid()], 3, 20, 120, now, [profileId]);
        var boundCounts = new Dictionary<Guid, int> { [proxyId] = 1 };
        var kernel = new KernelInfo(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings);

        foreach (var locale in new[] { AppLocalizer.ZhCnCode, AppLocalizer.EnUsCode })
        {
            Assert.NotNull(ShellSidebar.Build(locale, NavSection.Profiles, isDark: true, 1, 1, 2, 0, kernel, _ => { }, _ => { }, _ => { }));
            Assert.NotNull(ShellWindowTitleBar.Build(maximized: false, () => { }, () => { }, () => { }));
            Assert.NotNull(ShellWindowTitleBar.Build(maximized: true, () => { }, () => { }, () => { }));

            // 环境页：空态、已填充运行态（含多选批量操作栏与分组快捷筛选）、按代理主机搜索命中态
            Assert.NotNull(ProfilesPageView.Build(locale, [], [], new Dictionary<Guid, ProfileSessionInfo>(), launchingSet, new HashSet<Guid>(), CreateProfileDialogView.DirectProxyOptionValue, string.Empty, false, idleSync, false, string.Empty, ProfileGroupFilter.AllGroupKey, null, _ => { }, _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, _ => { }, () => { }, _ => { }, _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, _ => { }, _ => { }, _ => { }, (_, _) => { }, (_, _) => { }));
            Assert.NotNull(ProfilesPageView.Build(locale, [sampleProfile], [sampleProxy], runningMap, launchingSet, selectedSet, CreateProfileDialogView.DirectProxyOptionValue, "GroupA", false, idleSync, true, "198.51.100.10", "TeamA", null, _ => { }, _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, _ => { }, () => { }, _ => { }, _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, _ => { }, _ => { }, _ => { }, (_, _) => { }, (_, _) => { }));

            // 代理池页：空态、带绑定计数与健康检测填充态、按端口搜索命中态
            Assert.NotNull(ProxiesPageView.Build(locale, [], new Dictionary<Guid, int>(), checkingProxies, false, string.Empty, null, _ => { }, () => { }, () => { }, (_, _) => { }, () => { }, () => { }, (_, _, _) => { }));
            Assert.NotNull(ProxiesPageView.Build(locale, [sampleProxy], boundCounts, checkingProxies, false, "45001", null, _ => { }, () => { }, () => { }, (_, _) => { }, () => { }, () => { }, (_, _, _) => { }));

            // 自动化任务中心页：空态与已填充态
            Assert.NotNull(AutomationPageView.Build(locale, [sampleProfile], [], [], false, string.Empty, string.Empty, AutomationPageView.NoTargetProfileOptionValue, string.Empty, "60", true, null, false, new HashSet<string>(), () => { }, _ => { }, _ => { }, _ => { }, _ => { }, _ => { }, _ => { }, _ => { }, () => { }, _ => { }, (_, _) => { }, _ => { }, _ => { }, _ => { }));
            Assert.NotNull(AutomationPageView.Build(
                locale,
                [sampleProfile],
                [new AutomationSchedule(Guid.NewGuid(), "Daily Check", @"D:\scripts\check.mjs", sampleProfile.Id, null, 30, true, true, now, true, null, now, now)],
                [new AutomationRunRecord("run-1", "single", true, @"D:\scripts\check.mjs", sampleProfile.Id, sampleProfile.Name, "playwright", now, now, 1234, @"D:\data\artifacts\run-1", @"D:\data\artifacts\run-1\receipt.json", ["shot.png"])],
                true,
                "Hourly",
                @"D:\scripts\a.mjs",
                AutomationPageView.NoTargetProfileOptionValue,
                "TeamA",
                "60",
                true,
                "Sample error",
                false,
                new HashSet<string>(["receipt:run-1"]),
                () => { },
                _ => { },
                _ => { },
                _ => { },
                _ => { },
                _ => { },
                _ => { },
                _ => { },
                () => { },
                _ => { },
                (_, _) => { },
                _ => { },
                _ => { },
                _ => { }));

            // 设置页：未保存/保存中、API 开启/关闭、托盘开关
            Assert.NotNull(SettingsPageView.Build(locale, "auto", true, true, kernel, string.Empty, AppSettings.DefaultIpLookupUrl, true, true, "0", "http://127.0.0.1:48000", @"D:\data\automation-api.json", @"D:\data", false, false, _ => { }, _ => { }, _ => { }, _ => { }, _ => { }, () => { }, _ => { }, _ => { }, _ => { }, () => { }));
            Assert.NotNull(SettingsPageView.Build(locale, locale, false, false, null, string.Empty, string.Empty, false, false, "0", null, @"D:\data\automation-api.json", @"D:\data", true, true, _ => { }, _ => { }, _ => { }, _ => { }, _ => { }, () => { }, _ => { }, _ => { }, _ => { }, () => { }));

            // 全部 8 个弹窗
            Assert.NotNull(CreateProfileDialogView.Build(locale, true, [], [], string.Empty, string.Empty, CreateProfileDialogView.DirectProxyOptionValue, CreateProfileDialogView.NoTemplateOptionValue, string.Empty, null, false, _ => { }, _ => { }, _ => { }, _ => { }, _ => { }, () => { }, _ => { }, () => { }));
            Assert.NotNull(CreateProfileDialogView.Build(locale, true, [sampleProxy], [], "Test", "Grp", proxyId.ToString("D"), CreateProfileDialogView.RandomHardwareOptionValue, "Notes", "err", true, _ => { }, _ => { }, _ => { }, _ => { }, _ => { }, () => { }, _ => { }, () => { }));
            Assert.NotNull(CreateProxyDialogView.Build(locale, true, "socks5://198.51.100.10:45001:demoUser:demoPass", string.Empty, null, false, _ => { }, _ => { }, _ => { }, () => { }));
            Assert.NotNull(CreateProxyDialogView.Build(locale, true, "bad", string.Empty, "err", true, _ => { }, _ => { }, _ => { }, () => { }));
            Assert.NotNull(BatchProxyImportDialogView.Build(locale, true, "socks5://198.51.100.10:45001:demoUser:demoPass\ninvalid-line", null, false, _ => { }, _ => { }, () => { }));
            Assert.NotNull(WorkspaceBackupDialogView.Build(locale, true, false, @"D:\tmp\a.islesbackup", "secret123", true, null, false, false, _ => { }, _ => { }, _ => { }, _ => { }, _ => { }, () => { }));
            Assert.NotNull(DeleteProfileDialogView.Build(locale, true, "Shop-US-01", [], false, _ => { }, () => { }));
            Assert.NotNull(DeleteProxyDialogView.Build(locale, true, "US-Res-01", boundProfileCount: 0, notice: null, busy: false, confirmationGeneration: 1, cancelButtonRef: null, _ => { }, () => { }));
            Assert.NotNull(DeleteProxyDialogView.Build(locale, true, "US-Res-01", boundProfileCount: 2, notice: "Bindings changed", busy: true, confirmationGeneration: 2, cancelButtonRef: null, _ => { }, () => { }));
            Assert.NotNull(FingerprintEditorDialogView.Build(locale, sampleProfile, FingerprintFormState.FromProfile(sampleProfile), [sampleProxy], "159.0.8154.59", true, null, false, null, _ => { }, _ => { }, () => { }, () => { }));
            Assert.NotNull(WindowSyncDialogView.Build(locale, true, [sampleProfile], runningMap, idleSync, sampleProfile.Id.ToString("D"), new HashSet<Guid>(), "20", "120", null, false, _ => { }, _ => { }, _ => { }, _ => { }, _ => { }, () => { }, () => { }));
            Assert.NotNull(WindowSyncDialogView.Build(locale, true, [sampleProfile], runningMap, pausedSync, sampleProfile.Id.ToString("D"), new HashSet<Guid>(), "20", "120", null, false, _ => { }, _ => { }, _ => { }, _ => { }, _ => { }, () => { }, () => { }));
        }
    }

    /// <summary>
    /// 回归测试（Round 2 P1 — 长按 Enter 自动重复 + 同帧旧按钮陈旧回调 + 正常二次确认对照）：
    /// 在真实无头 <see cref="AwAUI.UI.UIRoot"/> 与真实 SQLite 上挂载 <see cref="MainShellView"/>，验证：
    /// 1) 外部客户端并发追加绑定后，首次按 Enter 触发 <c>BindingsChanged</c> 中止删除，焦点立即迁至安全“取消”按钮；
    /// 2) 同一按键 550ms 后投递的 <c>IsRepeat=true</c> 重复 Enter 被彻底拦截，代理与全部绑定保持完好；
    /// 3) 同帧对旧确认按钮实例再次触发点击回调因快照代次过期被拒绝；
    /// 4) 重新聚焦新确认按钮并执行一次新的明确 Enter（<c>IsRepeat=false</c>）后，代理正常删除且所有环境解绑为直连。
    /// </summary>
    /// <param name="locale">测试语言代码（中英文双覆盖）。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public async Task MainShellView_DeleteProxyConflict_BlocksRepeatEnterAndStaleCallbackUntilExplicitReconfirm(string locale)
    {
        ArcControls.Register();
        ArcTheme.Register();

        var ct = TestContext.Current.CancellationToken;
        var caseDir = Path.Combine(_tempDir, $"reconfirm-{locale}");
        var paths = new AppPaths(caseDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var profileRepo = new SqliteProfileRepository(db);
        var proxyRepo = new SqliteProxyRepository(db, new StubSecretProtector());
        var transfer = new Infrastructure.Transfer.WorkspaceTransferService(db, new StubSecretProtector(), profileRepo, proxyRepo);
        using var checkup = new Infrastructure.Networking.LocalCheckupServer();

        var controller = new WorkspaceController(
            profileRepo,
            proxyRepo,
            new Infrastructure.Settings.JsonSettingsStore(paths),
            new Infrastructure.Kernel.LocalKernelLocator(caseDir, _ => null),
            new StubProfileLauncher(),
            checkup,
            transfer,
            paths,
            new ProfileKeyStore(paths, new StubSecretProtector()));

        var (proxy, _) = await controller.CreateProxyAsync(
            new ProxyDraft("US-Shared", ProxyProtocol.Socks5, "198.51.100.10", 45001, "demoUser", "demoPass"),
            ct);
        var (firstProfile, _) = await controller.CreateProfileAsync(new ProfileDraft("Desktop-P1", ProxyId: proxy.Id), ct);
        await controller.PersistLanguageAsync(locale, ct);

        var root = new AwAUI.UI.UIRoot();
        using var view = new MainShellView(controller, initialDarkTheme: locale == "zh-CN", initialLanguage: locale);
        root.Mount(view);
        await WaitUntilAsync(
            () =>
            {
                root.RunUntilIdle();
                return FindMountedButtonByText(root, ShellLocalization.T(locale, "nav.proxies")) is not null ||
                       CollectMountedTexts(root).Contains(ShellLocalization.T(locale, "nav.proxies"));
            },
            ct);

        // 切到代理池页面并点击代理删除图标打开二次确认弹窗（初始仅 1 个绑定）。
        var proxiesNav = FindMountedElementByText(root, ShellLocalization.T(locale, "nav.proxies"));
        Assert.NotNull(proxiesNav);
        root.Input.DispatchClick(proxiesNav);
        await WaitUntilAsync(
            () =>
            {
                root.RunUntilIdle();
                return FindMountedElementByClass(root, "isles-icon-danger") is not null;
            },
            ct);

        var deleteIcon = FindMountedElementByClass(root, "isles-icon-danger");
        Assert.NotNull(deleteIcon);
        root.Input.DispatchClick(deleteIcon);

        var confirmText = ShellLocalization.T(locale, "dialog.deleteProxy.submit");
        var cancelText = ShellLocalization.T(locale, "common.cancel");
        await WaitUntilAsync(
            () =>
            {
                root.RunUntilIdle();
                return FindMountedButtonByText(root, confirmText) is not null;
            },
            ct);

        var oldConfirmBtn = FindMountedButtonByText(root, confirmText);
        var cancelBtn = FindMountedButtonByText(root, cancelText);
        Assert.NotNull(oldConfirmBtn);
        Assert.NotNull(cancelBtn);
        Assert.True(oldConfirmBtn.Focus());
        Assert.Same(oldConfirmBtn, root.FocusManager.FocusedElement);

        // 模拟外部客户端（如独立 CLI）并发新增第 2 个环境绑定到同一代理。
        var externalDb = new SqliteDatabase(paths);
        var externalProfiles = new SqliteProfileRepository(externalDb);
        var secondProfile = await externalProfiles.CreateAsync(new ProfileDraft("NewFromOtherClient", ProxyId: proxy.Id), ct);

        // 1) 首次 Enter Down（IsRepeat=false）：必须在写事务内中止删除并切换为新确认代次，焦点移回安全“取消”按钮。
        var enterDown = new AwAUI.Platform.RawKeyEvent(
            AwAUI.Platform.RawKeyEventType.Down,
            AwAUI.Platform.PhysicalKey.Enter,
            AwAUI.Platform.KeyModifiers.None,
            isRepeat: false,
            nativeCode: 13,
            TimeSpan.Zero,
            "Enter");
        root.Input.DispatchKey(in enterDown);

        var expectedNotice = ShellLocalization.Tf(locale, "dialog.deleteProxy.bindingsChanged", 2);
        await WaitUntilAsync(
            () =>
            {
                root.RunUntilIdle();
                return CollectMountedTexts(root).Contains(expectedNotice);
            },
            ct);

        Assert.NotNull(await proxyRepo.GetByIdAsync(proxy.Id, ct));
        Assert.Equal(proxy.Id, (await profileRepo.GetByIdAsync(firstProfile.Id, ct))?.ProxyId);
        Assert.Equal(proxy.Id, (await profileRepo.GetByIdAsync(secondProfile.Id, ct))?.ProxyId);
        Assert.Same(cancelBtn, root.FocusManager.FocusedElement);

        // 2) 550ms 后系统自动重复投递 Enter Down（IsRepeat=true）：必须被屏蔽，既不误删代理，也不提前关掉告警弹窗。
        var repeatEnter = new AwAUI.Platform.RawKeyEvent(
            AwAUI.Platform.RawKeyEventType.Down,
            AwAUI.Platform.PhysicalKey.Enter,
            AwAUI.Platform.KeyModifiers.None,
            isRepeat: true,
            nativeCode: 13,
            TimeSpan.FromMilliseconds(550),
            "Enter");
        root.Input.DispatchKey(in repeatEnter);
        var enterUp = new AwAUI.Platform.RawKeyEvent(
            AwAUI.Platform.RawKeyEventType.Up,
            AwAUI.Platform.PhysicalKey.Enter,
            AwAUI.Platform.KeyModifiers.None,
            isRepeat: false,
            nativeCode: 13,
            TimeSpan.FromMilliseconds(600),
            "Enter");
        root.Input.DispatchKey(in enterUp);
        await Task.Delay(80, ct);
        root.RunUntilIdle();

        Assert.NotNull(await proxyRepo.GetByIdAsync(proxy.Id, ct));
        Assert.Equal(proxy.Id, (await profileRepo.GetByIdAsync(firstProfile.Id, ct))?.ProxyId);
        Assert.Equal(proxy.Id, (await profileRepo.GetByIdAsync(secondProfile.Id, ct))?.ProxyId);
        Assert.Contains(expectedNotice, CollectMountedTexts(root));

        // 3) 对陈旧的旧确认按钮实例再次投递点击回调（模拟同帧双点击旧元素）：必须因确认代次过期被拒绝。
        var newConfirmBtn = FindMountedButtonByText(root, confirmText);
        Assert.NotNull(newConfirmBtn);
        Assert.NotSame(oldConfirmBtn, newConfirmBtn);
        root.Input.DispatchClick(oldConfirmBtn);
        await Task.Delay(80, ct);
        root.RunUntilIdle();

        Assert.NotNull(await proxyRepo.GetByIdAsync(proxy.Id, ct));
        Assert.Equal(proxy.Id, (await profileRepo.GetByIdAsync(firstProfile.Id, ct))?.ProxyId);
        Assert.Equal(proxy.Id, (await profileRepo.GetByIdAsync(secondProfile.Id, ct))?.ProxyId);

        // 4) 对照：即使焦点移到新确认按钮，若投递 IsRepeat=true 同样不得误删；只有明确的新 Enter（IsRepeat=false）才执行删除。
        Assert.True(newConfirmBtn.Focus());
        root.Input.DispatchKey(in repeatEnter);
        await Task.Delay(80, ct);
        root.RunUntilIdle();
        Assert.NotNull(await proxyRepo.GetByIdAsync(proxy.Id, ct));

        var freshEnter = new AwAUI.Platform.RawKeyEvent(
            AwAUI.Platform.RawKeyEventType.Down,
            AwAUI.Platform.PhysicalKey.Enter,
            AwAUI.Platform.KeyModifiers.None,
            isRepeat: false,
            nativeCode: 13,
            TimeSpan.FromMilliseconds(900),
            "Enter");
        root.Input.DispatchKey(in freshEnter);

        await WaitUntilAsync(
            async () =>
            {
                root.RunUntilIdle();
                return await proxyRepo.GetByIdAsync(proxy.Id, ct) is null;
            },
            ct);

        Assert.Null(await proxyRepo.GetByIdAsync(proxy.Id, ct));
        Assert.Null((await profileRepo.GetByIdAsync(firstProfile.Id, ct))?.ProxyId);
        Assert.Null((await profileRepo.GetByIdAsync(secondProfile.Id, ct))?.ProxyId);

        root.Unmount();
    }

    /// <summary>
    /// 回归测试（P1 ①）：打开删除代理确认弹窗后，若另一客户端（独立 SQLite 连接/CLI）并发向同一代理新增了环境绑定，
    /// <see cref="WorkspaceController.DeleteProxyIfBindingsMatchAsync"/> 必须在单个写事务内中止删除并返回最新绑定集合，
    /// 保持代理与全部环境绑定完整不变，直至基于最新绑定集合重新确认后才执行删除。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task WorkspaceController_DeleteProxyIfBindingsMatch_AbortsWhenConcurrentClientAddsBinding()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var profileRepo = new SqliteProfileRepository(db);
        var proxyRepo = new SqliteProxyRepository(db, new StubSecretProtector());
        var transfer = new Infrastructure.Transfer.WorkspaceTransferService(db, new StubSecretProtector(), profileRepo, proxyRepo);
        using var checkup = new Infrastructure.Networking.LocalCheckupServer();

        var controller = new WorkspaceController(
            profileRepo,
            proxyRepo,
            new Infrastructure.Settings.JsonSettingsStore(paths),
            new Infrastructure.Kernel.LocalKernelLocator(_tempDir, _ => null),
            new StubProfileLauncher(),
            checkup,
            transfer,
            paths,
            new ProfileKeyStore(paths, new StubSecretProtector()));

        var (proxy, _) = await controller.CreateProxyAsync(
            new ProxyDraft("US-Shared", ProxyProtocol.Socks5, "198.51.100.10", 45001, "demoUser", "demoPass"),
            ct);
        var (firstProfile, _) = await controller.CreateProfileAsync(new ProfileDraft("Desktop-P1", ProxyId: proxy.Id), ct);

        // 桌面打开确认弹窗前查询绑定快照：此时仅有 1 个绑定。
        var confirmedSnapshot = await controller.GetBoundProfileIdsAsync(proxy.Id, ct);
        Assert.Equal([firstProfile.Id], confirmedSnapshot);

        // 模拟另一进程（如 CLI）使用独立 SQLite 仓储向同一代理追加第 2 个环境绑定。
        var externalDb = new SqliteDatabase(paths);
        var externalProfiles = new SqliteProfileRepository(externalDb);
        var secondProfile = await externalProfiles.CreateAsync(new ProfileDraft("NewFromOtherClient", ProxyId: proxy.Id), ct);

        // 桌面基于旧快照 [firstProfile.Id] 确认删除，必须在写事务内被拦截且代理和全部绑定均保留。
        var aborted = await controller.DeleteProxyIfBindingsMatchAsync(proxy.Id, confirmedSnapshot, ct);
        Assert.Equal(ProxyDeleteStatus.BindingsChanged, aborted.Status);
        Assert.Equal(2, aborted.CurrentBoundProfileIds.Count);
        Assert.Contains(firstProfile.Id, aborted.CurrentBoundProfileIds);
        Assert.Contains(secondProfile.Id, aborted.CurrentBoundProfileIds);
        Assert.NotNull(await proxyRepo.GetByIdAsync(proxy.Id, ct));
        Assert.Equal(proxy.Id, (await profileRepo.GetByIdAsync(firstProfile.Id, ct))?.ProxyId);
        Assert.Equal(proxy.Id, (await profileRepo.GetByIdAsync(secondProfile.Id, ct))?.ProxyId);

        // 基于刷新后的最新绑定集合重新确认删除，应成功删除并将两个环境置为直连。
        var confirmed = await controller.DeleteProxyIfBindingsMatchAsync(proxy.Id, aborted.CurrentBoundProfileIds, ct);
        Assert.Equal(ProxyDeleteStatus.Deleted, confirmed.Status);
        Assert.Null(await proxyRepo.GetByIdAsync(proxy.Id, ct));
        Assert.Null((await profileRepo.GetByIdAsync(firstProfile.Id, ct))?.ProxyId);
        Assert.Null((await profileRepo.GetByIdAsync(secondProfile.Id, ct))?.ProxyId);
    }

    /// <summary>
    /// 回归测试（P1 ② 与 P2 ②）：验证 <see cref="BatchProxyImportDialogView"/> 在中英文下渲染含 <c>://</c> 的畸形密码错行时
    /// 绝不回显任何密码片段，且在弹窗关闭态不渲染预览错误行。
    /// </summary>
    [Fact]
    public void BatchProxyImportDialogView_RedactsMalformedSchemeLikeSecretsAndSkipsClosedPreview()
    {
        ArcControls.Register();
        ArcTheme.Register();

        const string malformedWithAt = "198.51.100.10:99999:demo:FakeMarker://part@tail";
        const string malformedWithoutAt = "198.51.100.10:99999:demo:FakeMarker://part";

        foreach (var locale in new[] { AppLocalizer.ZhCnCode, AppLocalizer.EnUsCode })
        {
            foreach (var payload in new[] { malformedWithAt, malformedWithoutAt })
            {
                var openDialog = BatchProxyImportDialogView.Build(locale, open: true, payload, null, false, _ => { }, _ => { }, () => { });
                var texts = CollectTextNodes(openDialog);
                Assert.Contains(texts, t => t.Contains("[redacted malformed proxy]", StringComparison.Ordinal));
                Assert.DoesNotContain(texts, t => t.Contains("FakeMarker", StringComparison.Ordinal));
                Assert.DoesNotContain(texts, t => t.Contains("part", StringComparison.Ordinal));
                Assert.DoesNotContain(texts, t => t.Contains("tail", StringComparison.Ordinal));
            }

            var closedDialog = BatchProxyImportDialogView.Build(locale, open: false, malformedWithAt, null, false, _ => { }, _ => { }, () => { });
            var closedTexts = CollectTextNodes(closedDialog);
            Assert.DoesNotContain(closedTexts, t => t.Contains("[redacted malformed proxy]", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// 回归测试（P2 ③）：验证“创建浏览器环境”弹窗内的快捷“添加代理”入口使用原生可聚焦的 <see cref="AwA.Arc.Button"/>
    /// 而非不可聚焦的 <c>Div</c>，支持键盘 Tab 导航、Enter/Space 激活与提交中禁用态。
    /// </summary>
    [Fact]
    public void CreateProfileDialogView_QuickAddProxyUsesFocusableArcButton()
    {
        ArcControls.Register();
        ArcTheme.Register();

        foreach (var locale in new[] { AppLocalizer.ZhCnCode, AppLocalizer.EnUsCode })
        {
            var expectedLabel = ShellLocalization.T(locale, "dialog.profile.quickAddProxy");
            var dialog = CreateProfileDialogView.Build(
                locale,
                open: true,
                proxies: [],
                templates: [],
                name: string.Empty,
                group: string.Empty,
                selectedProxyId: CreateProfileDialogView.DirectProxyOptionValue,
                selectedTemplateId: CreateProfileDialogView.NoTemplateOptionValue,
                notes: string.Empty,
                error: null,
                busy: false,
                _ => { },
                _ => { },
                _ => { },
                _ => { },
                _ => { },
                () => { },
                _ => { },
                () => { });

            var buttons = CollectNodesOfType<AwA.Arc.Button>(dialog);
            var quickAddBtn = Assert.Single(buttons, b => CollectTextNodes(b).Contains(expectedLabel));
            Assert.False(quickAddBtn.Disabled);
            Assert.Equal(ButtonVariant.Text, quickAddBtn.Variant);

            var busyDialog = CreateProfileDialogView.Build(
                locale,
                open: true,
                proxies: [],
                templates: [],
                name: string.Empty,
                group: string.Empty,
                selectedProxyId: CreateProfileDialogView.DirectProxyOptionValue,
                selectedTemplateId: CreateProfileDialogView.NoTemplateOptionValue,
                notes: string.Empty,
                error: null,
                busy: true,
                _ => { },
                _ => { },
                _ => { },
                _ => { },
                _ => { },
                () => { },
                _ => { },
                () => { });
            var busyBtn = Assert.Single(CollectNodesOfType<AwA.Arc.Button>(busyDialog), b => CollectTextNodes(b).Contains(expectedLabel));
            Assert.True(busyBtn.Disabled);
        }
    }

    /// <summary>
    /// 递归收集声明式 UI 节点树中的全部文本内容（用于弹窗预览与脱敏断言）。
    /// </summary>
    /// <param name="root">起始节点。</param>
    /// <returns>文本内容列表。</returns>
    private static List<string> CollectTextNodes(AwAUI.UI.Node root)
    {
        var texts = new List<string>();
        VisitNode(root, n =>
        {
            if (n is AwAUI.UI.Text textNode && !string.IsNullOrEmpty(textNode.Content))
            {
                texts.Add(textNode.Content);
            }
        });
        return texts;
    }

    /// <summary>
    /// 递归收集声明式 UI 节点树中指定类型的全部节点。
    /// </summary>
    /// <typeparam name="T">目标节点类型。</typeparam>
    /// <param name="root">起始节点。</param>
    /// <returns>匹配节点列表。</returns>
    private static List<T> CollectNodesOfType<T>(AwAUI.UI.Node root)
        where T : AwAUI.UI.Node
    {
        var found = new List<T>();
        VisitNode(root, n =>
        {
            if (n is T typed)
            {
                found.Add(typed);
            }
        });
        return found;
    }

    /// <summary>
    /// 深度优先遍历 AwAUI 声明式节点与复合控件（支持 <see cref="AwAUI.UI.ElementNode"/>、<see cref="AwA.Arc.Dialog"/>、<see cref="AwA.Arc.DialogContent"/> 与 <see cref="AwA.Arc.Button"/>）。
    /// </summary>
    /// <param name="node">当前节点。</param>
    /// <param name="visitor">访问回调。</param>
    private static void VisitNode(AwAUI.UI.Node? node, Action<AwAUI.UI.Node> visitor)
    {
        if (node is null)
        {
            return;
        }

        visitor(node);

        IEnumerable<AwAUI.UI.Node>? children = node switch
        {
            AwAUI.UI.ElementNode el => el.Children,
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

        foreach (var child in children)
        {
            VisitNode(child, visitor);
        }
    }

    /// <summary>
    /// 轮询等待异步 UI 状态条件达成（限时 5 秒，避免测试挂死）。
    /// </summary>
    /// <param name="predicate">同步条件判断函数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>等待任务。</returns>
    private static Task WaitUntilAsync(Func<bool> predicate, CancellationToken cancellationToken) =>
        WaitUntilAsync(() => Task.FromResult(predicate()), cancellationToken);

    /// <summary>
    /// 轮询等待异步条件达成（限时 5 秒，避免测试挂死）。
    /// </summary>
    /// <param name="predicate">异步条件判断函数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>等待任务。</returns>
    private static async Task WaitUntilAsync(Func<Task<bool>> predicate, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (await predicate())
            {
                return;
            }

            await Task.Delay(20, cancellationToken);
        }

        Assert.True(await predicate(), "Timed out waiting for expected UI state.");
    }

    /// <summary>
    /// 遍历已挂载的 <see cref="AwAUI.UI.UIRoot"/>（含主树与弹窗浮层）收集全部可见文本内容。
    /// </summary>
    /// <param name="root">无头 UI 根节点。</param>
    /// <returns>文本内容列表。</returns>
    private static List<string> CollectMountedTexts(AwAUI.UI.UIRoot root)
    {
        var list = new List<string>();
        foreach (var el in EnumerateMountedElements(root))
        {
            if (el is AwAUI.UI.TextElement text && !string.IsNullOrEmpty(text.Content))
            {
                list.Add(text.Content);
            }
        }

        return list;
    }

    /// <summary>
    /// 在已挂载元素树（含弹窗浮层）中查找包含指定文本的 <see cref="AwAUI.UI.ButtonElement"/>。
    /// </summary>
    /// <param name="root">无头 UI 根节点。</param>
    /// <param name="label">按钮文本。</param>
    /// <returns>匹配的按钮元素，未找到返回 <see langword="null"/>。</returns>
    private static AwAUI.UI.ButtonElement? FindMountedButtonByText(AwAUI.UI.UIRoot root, string label)
    {
        foreach (var el in EnumerateMountedElements(root))
        {
            if (el is AwAUI.UI.ButtonElement btn && ElementContainsText(btn, label))
            {
                return btn;
            }
        }

        return null;
    }

    /// <summary>
    /// 在已挂载元素树中查找带点击处理且包含指定文本的元素。
    /// </summary>
    /// <param name="root">无头 UI 根节点。</param>
    /// <param name="label">包含文本。</param>
    /// <returns>匹配元素，未找到返回 <see langword="null"/>。</returns>
    private static AwAUI.UI.Element? FindMountedElementByText(AwAUI.UI.UIRoot root, string label)
    {
        foreach (var el in EnumerateMountedElements(root))
        {
            var cls = el.GetAttribute("class");
            if (!string.IsNullOrEmpty(cls) &&
                cls.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("isles-nav-item", StringComparer.Ordinal) &&
                ElementContainsText(el, label))
            {
                return el;
            }
        }

        return null;
    }

    /// <summary>
    /// 在已挂载元素树中查找指定 CSS 类名的首个元素。
    /// </summary>
    /// <param name="root">无头 UI 根节点。</param>
    /// <param name="className">CSS 类名。</param>
    /// <returns>匹配元素，未找到返回 <see langword="null"/>。</returns>
    private static AwAUI.UI.Element? FindMountedElementByClass(AwAUI.UI.UIRoot root, string className)
    {
        foreach (var el in EnumerateMountedElements(root))
        {
            var cls = el.GetAttribute("class");
            if (!string.IsNullOrEmpty(cls) && cls.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(className, StringComparer.Ordinal))
            {
                return el;
            }
        }

        return null;
    }

    /// <summary>
    /// 判断指定元素的子树内是否包含目标精确文本。
    /// </summary>
    /// <param name="element">起始元素。</param>
    /// <param name="expected">期望文本。</param>
    /// <returns>包含返回 <see langword="true"/>。</returns>
    private static bool ElementContainsText(AwAUI.UI.Element element, string expected)
    {
        foreach (var child in EnumerateSubtree(element))
        {
            if (child is AwAUI.UI.TextElement text && string.Equals(text.Content, expected, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 枚举 <see cref="AwAUI.UI.UIRoot"/> 的主树与全部弹窗/浮层元素。
    /// </summary>
    /// <param name="root">无头 UI 根节点。</param>
    /// <returns>所有已挂载元素序列。</returns>
    private static IEnumerable<AwAUI.UI.Element> EnumerateMountedElements(AwAUI.UI.UIRoot root)
    {
        foreach (var el in EnumerateSubtree(root.RootElement))
        {
            yield return el;
        }

        if (root.Overlay.Element is not null && !ReferenceEquals(root.Overlay.Element, root.RootElement))
        {
            foreach (var el in EnumerateSubtree(root.Overlay.Element))
            {
                yield return el;
            }
        }
    }

    /// <summary>
    /// 深度优先枚举指定元素子树。
    /// </summary>
    /// <param name="root">子树根元素。</param>
    /// <returns>子树元素序列。</returns>
    private static IEnumerable<AwAUI.UI.Element> EnumerateSubtree(AwAUI.UI.Element root)
    {
        yield return root;
        for (var i = 0; i < root.Children.Count; i++)
        {
            foreach (var nested in EnumerateSubtree(root.Children[i]))
            {
                yield return nested;
            }
        }
    }

    /// <summary>
    /// 验证 <see cref="WorkspaceController.StopProfileWithOutcomeAsync"/> 能准确区分“已停止”、“未运行”与“停机失败”，
    /// 避免界面对停机失败静默无反馈。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task WorkspaceController_StopProfileWithOutcome_DistinguishesStoppedNotRunningAndFailed()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var profileRepo = new SqliteProfileRepository(db);
        var proxyRepo = new SqliteProxyRepository(db, new StubSecretProtector());
        var transfer = new Infrastructure.Transfer.WorkspaceTransferService(db, new StubSecretProtector(), profileRepo, proxyRepo);
        using var checkup = new Infrastructure.Networking.LocalCheckupServer();
        var launcher = new StubProfileLauncher();

        var controller = new WorkspaceController(
            profileRepo,
            proxyRepo,
            new Infrastructure.Settings.JsonSettingsStore(paths),
            new Infrastructure.Kernel.LocalKernelLocator(_tempDir, _ => null),
            launcher,
            checkup,
            transfer,
            paths,
            new ProfileKeyStore(paths, new StubSecretProtector()));

        var id = Guid.NewGuid();

        // 1. 未运行
        Assert.Equal(ProfileStopOutcome.NotRunning, await controller.StopProfileWithOutcomeAsync(id, ct));

        // 2. 运行中但拒绝退出 -> Failed
        launcher.RunningIds.Add(id);
        launcher.NextStopResult = false;
        Assert.Equal(ProfileStopOutcome.Failed, await controller.StopProfileWithOutcomeAsync(id, ct));

        // 3. 运行中且正常停止 -> Stopped
        launcher.NextStopResult = true;
        Assert.Equal(ProfileStopOutcome.Stopped, await controller.StopProfileWithOutcomeAsync(id, ct));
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

        /// <summary>
        /// 控制 <see cref="StopAsync(Guid, Guid?, CancellationToken)"/> 的模拟返回值。
        /// </summary>
        public bool NextStopResult { get; set; }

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
            StopAsync(profileId, null, cancellationToken);

        /// <inheritdoc />
        public Task<bool> StopAsync(Guid profileId, Guid? expectedSessionId, CancellationToken cancellationToken = default)
        {
            if (NextStopResult)
            {
                RunningIds.Remove(profileId);
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }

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
