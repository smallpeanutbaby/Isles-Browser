using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Desktop;
using IslesBrowser.Desktop.Services;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IslesBrowser.Tests.Desktop;

/// <summary>
/// 验证桌面工作区控制器在部分失败时的行为：批量删除逐项回报、初始数据分块加载、停机步骤互不影响。
/// </summary>
public sealed class WorkspaceControllerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-ctrl-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证批量删除时某个环境的本地目录清理失败会被单独报告，其余环境照常删除，已不存在的环境不算失败。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task BulkDelete_ReportsDiskCleanupFailurePerProfile()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        var profiles = services.GetRequiredService<IProfileRepository>();
        var clean = await profiles.CreateAsync(new ProfileDraft("Clean"), ct);
        var locked = await profiles.CreateAsync(new ProfileDraft("Locked"), ct);
        var controller = CreateController(services, dataStore: new LockedDataStore(locked.Id));

        var result = await controller.BulkDeleteProfilesAsync([clean.Id, locked.Id, Guid.NewGuid()], ct);

        Assert.Equal(3, result.Deleted);
        Assert.Equal(0, result.SkippedRunning);
        Assert.Empty(result.Failures);
        var leftover = Assert.Single(result.DiskCleanupErrors);
        Assert.Equal(locked.Id, leftover.Key);
        Assert.Equal("in use", leftover.Value);
        Assert.Empty(await profiles.ListAsync(ct));
    }

    /// <summary>
    /// 验证初始加载时某一部分读取失败只影响该部分，设置、环境与代理仍然可用。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LoadInitialSnapshot_KeepsOtherPartsWhenOneFails()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        await services.GetRequiredService<IProfileRepository>().CreateAsync(new ProfileDraft("Kept"), ct);
        await using (var connection = await services.GetRequiredService<SqliteDatabase>().OpenConnectionAsync(ct))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "ALTER TABLE automation_schedules RENAME TO automation_schedules_hidden;";
            await command.ExecuteNonQueryAsync(ct);
        }

        var snapshot = await services.GetRequiredService<WorkspaceController>().LoadInitialSnapshotAsync(ct);

        Assert.Null(snapshot.Schedules);
        Assert.Single(snapshot.Errors);
        Assert.NotNull(snapshot.Settings);
        Assert.NotNull(snapshot.Profiles);
        Assert.Equal("Kept", Assert.Single(snapshot.Profiles).Name);
        Assert.NotNull(snapshot.Proxies);
        Assert.NotNull(snapshot.Templates);
    }

    /// <summary>
    /// 验证前面的停机步骤抛出异常时，仍会停止全部浏览器会话。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Shutdown_StopsSessionsEvenWhenAnEarlierStepThrows()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        using var launcher = new RecordingLauncher();
        using var scheduler = new FailingScheduler();
        var controller = CreateController(services, launcher, scheduler: scheduler);

        await controller.ShutdownAllSessionsAsync();

        Assert.Equal(1, launcher.StopAllCalls);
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

    /// <summary>用容器中的真实仓储与可选测试桩构造控制器。</summary>
    /// <param name="services">桌面端服务容器。</param>
    /// <param name="launcher">可选启动器测试桩。</param>
    /// <param name="dataStore">可选环境目录清理测试桩。</param>
    /// <param name="scheduler">可选定时调度器测试桩。</param>
    /// <returns>待测控制器。</returns>
    private static WorkspaceController CreateController(
        IServiceProvider services,
        IProfileLauncher? launcher = null,
        IProfileDataStore? dataStore = null,
        IAutomationScheduleBackgroundRunner? scheduler = null) =>
        new(
            services.GetRequiredService<IProfileRepository>(),
            services.GetRequiredService<IProxyRepository>(),
            services.GetRequiredService<ISettingsStore>(),
            services.GetRequiredService<IKernelLocator>(),
            launcher ?? services.GetRequiredService<IProfileLauncher>(),
            services.GetRequiredService<ICheckupServer>(),
            services.GetRequiredService<IWorkspaceTransferService>(),
            services.GetRequiredService<IAppStoragePaths>(),
            dataStore ?? services.GetRequiredService<IProfileDataStore>(),
            automationScheduler: scheduler);

    /// <summary>清理指定环境目录时总是报告文件被占用的测试桩。</summary>
    /// <param name="lockedId">目录被占用的环境 ID。</param>
    private sealed class LockedDataStore(Guid lockedId) : IProfileDataStore
    {
        /// <inheritdoc />
        public bool DeleteProfileData(Guid profileId) =>
            profileId == lockedId ? throw new IOException("in use") : true;
    }

    /// <summary>停机时抛出异常的定时调度器测试桩。</summary>
    private sealed class FailingScheduler : IAutomationScheduleBackgroundRunner
    {
        /// <inheritdoc />
        public event EventHandler? ScheduleExecuted
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public bool IsRunning => false;

        /// <inheritdoc />
        public void Start()
        {
        }

        /// <inheritdoc />
        public Task<(bool Succeeded, int ExitCode, string Summary)> RunScheduleNowAsync(
            AutomationSchedule schedule,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<(bool Succeeded, int ExitCode, string Summary)> RunScriptForProfileAsync(
            string scriptPath,
            Guid profileId,
            bool headless = true,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task StopAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Scheduler failed to stop.");

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }

    /// <summary>只统计停止全部会话调用次数的启动器测试桩。</summary>
    private sealed class RecordingLauncher : IProfileLauncher
    {
        /// <inheritdoc />
        public event EventHandler? SessionsChanged
        {
            add { }
            remove { }
        }

        /// <summary>获取停止全部会话的调用次数。</summary>
        public int StopAllCalls { get; private set; }

        /// <inheritdoc />
        public IReadOnlyDictionary<Guid, ProfileSessionInfo> GetRunningSessions() =>
            new Dictionary<Guid, ProfileSessionInfo>();

        /// <inheritdoc />
        public bool IsRunning(Guid profileId) => false;

        /// <inheritdoc />
        public bool IsLaunching(Guid profileId) => false;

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
        public Task<bool> StopAllAsync(CancellationToken cancellationToken = default)
        {
            StopAllCalls++;
            return Task.FromResult(true);
        }

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}
