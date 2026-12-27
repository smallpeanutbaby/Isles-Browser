using System.Text;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Storage;
using Xunit;

namespace IslesBrowser.Tests.Automation;

/// <summary>
/// 验证桌面端“自动化任务中心”（#5）的全部后端与调度组件：
/// <see cref="AutomationScheduleDraft"/> 校验、<see cref="SqliteAutomationScheduleRepository"/> 持久化与目标环境删除后的停用标记、
/// <see cref="FileAutomationReceiptStore"/> 回执扫描解析（单任务/批量/损坏容错）以及
/// <see cref="AutomationScheduleBackgroundRunner"/> 到期判定、防并发重叠与安全停机。
/// </summary>
public sealed class AutomationTaskCenterTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-autotask-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证 <see cref="AutomationScheduleDraft.NormalizeAndValidate"/> 拒绝非法脚本扩展名、相对路径、引号、越界间隔及同时指定环境与分组。
    /// </summary>
    [Fact]
    public void AutomationScheduleDraft_ValidatesScriptPathTargetExclusivityAndIntervalBounds()
    {
        var validScript = Path.Combine(_tempDir, "job.mjs");
        var normalized = new AutomationScheduleDraft("  Daily  ", $" {validScript} ", null, " TeamA ", 30, true, true).NormalizeAndValidate();
        Assert.Equal("Daily", normalized.Name);
        Assert.Equal(Path.GetFullPath(validScript), normalized.ScriptPath);
        Assert.Equal("TeamA", normalized.TargetGroupName);

        Assert.Throws<ArgumentException>(() => new AutomationScheduleDraft("A", "relative.mjs").NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new AutomationScheduleDraft("A", Path.Combine(_tempDir, "bad.ps1")).NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new AutomationScheduleDraft("A", Path.Combine(_tempDir, "bad\"quote.mjs")).NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new AutomationScheduleDraft("A", validScript, Guid.NewGuid(), "TeamA").NormalizeAndValidate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new AutomationScheduleDraft("A", validScript, IntervalMinutes: 0).NormalizeAndValidate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new AutomationScheduleDraft("A", validScript, IntervalMinutes: 20000).NormalizeAndValidate());
    }

    /// <summary>
    /// 验证 <see cref="SqliteAutomationScheduleRepository"/> 完整 CRUD、运行结果回写，以及删除目标环境后任务必须停用并标记，绝不能变成“对全部环境执行”。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SqliteAutomationScheduleRepository_SupportsCrudRunResultsAndDisablesOrphans()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(Path.Combine(_tempDir, "sched-db"));
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var profiles = new SqliteProfileRepository(db);
        var schedules = new SqliteAutomationScheduleRepository(db);

        var profile = await profiles.CreateAsync(new ProfileDraft("Auto-Target"), ct);
        var scriptPath = Path.Combine(_tempDir, "daily.mjs");

        var created = await schedules.CreateAsync(
            new AutomationScheduleDraft("Daily Check", scriptPath, profile.Id, null, 15, Headless: true, Enabled: true),
            ct);
        Assert.Equal(profile.Id, created.TargetProfileId);
        Assert.Null(created.LastRunAtUtc);

        var ranAt = DateTimeOffset.UtcNow;
        await schedules.RecordRunResultAsync(created.Id, ranAt, succeeded: false, errorMessage: "Timeout waiting #btn", ct);
        var afterRun = await schedules.GetByIdAsync(created.Id, ct);
        Assert.NotNull(afterRun);
        Assert.Equal(false, afterRun.LastRunSucceeded);
        Assert.Equal("Timeout waiting #btn", afterRun.LastError);

        var updated = await schedules.UpdateAsync(
            created.Id,
            new AutomationScheduleDraft("Daily Check V2", scriptPath, profile.Id, null, 60, Headless: false, Enabled: false),
            ct);
        Assert.Equal("Daily Check V2", updated.Name);
        Assert.False(updated.Enabled);
        Assert.False(updated.Headless);

        await schedules.UpdateAsync(
            created.Id,
            new AutomationScheduleDraft("Daily Check V2", scriptPath, profile.Id, null, 60, Headless: false, Enabled: true),
            ct);
        var everyProfile = await schedules.CreateAsync(new AutomationScheduleDraft("All Profiles", scriptPath, null, null, 15), ct);

        // 删除目标环境后任务保留，但必须停用并标记目标丢失（目标为空本身表示“全部环境”）
        Assert.True(await profiles.DeleteAsync(profile.Id, ct));
        var afterProfileDelete = await schedules.GetByIdAsync(created.Id, ct);
        Assert.NotNull(afterProfileDelete);
        Assert.Null(afterProfileDelete.TargetProfileId);
        Assert.True(afterProfileDelete.TargetDeleted);
        Assert.False(afterProfileDelete.Enabled);

        // 真正面向全部环境的任务不受影响
        var untouched = await schedules.GetByIdAsync(everyProfile.Id, ct);
        Assert.NotNull(untouched);
        Assert.False(untouched.TargetDeleted);
        Assert.True(untouched.Enabled);

        // 未指定新目标时禁止重新启用；换成新目标后恢复正常
        await Assert.ThrowsAsync<InvalidOperationException>(() => schedules.UpdateAsync(
            created.Id,
            new AutomationScheduleDraft("Daily Check V2", scriptPath, null, null, 60, Headless: false, Enabled: true),
            ct));
        var retargeted = await schedules.UpdateAsync(
            created.Id,
            new AutomationScheduleDraft("Daily Check V2", scriptPath, null, "TeamA", 60, Headless: false, Enabled: true),
            ct);
        Assert.False(retargeted.TargetDeleted);
        Assert.True(retargeted.Enabled);

        Assert.True(await schedules.DeleteAsync(everyProfile.Id, ct));
        Assert.True(await schedules.DeleteAsync(created.Id, ct));
        Assert.Empty(await schedules.ListAsync(ct));
    }

    /// <summary>
    /// 验证 <see cref="FileAutomationReceiptStore"/> 能解析单任务 <c>receipt.json</c> 与批量 <c>batch-report.json</c>、
    /// 按开始时间倒序排列、收集关联产物文件并在遇到损坏 JSON 时安全跳过不抛异常。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task FileAutomationReceiptStore_ParsesSingleAndBatchReceiptsAndIgnoresCorruptJson()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(Path.Combine(_tempDir, "receipts"));
        var artifactsRoot = Path.Combine(paths.DataDirectory, "artifacts");

        var singleDir = Path.Combine(artifactsRoot, "run-older");
        Directory.CreateDirectory(singleDir);
        var pid = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(singleDir, "shot.png"), "png", Encoding.UTF8, ct);
        await File.WriteAllTextAsync(
            Path.Combine(singleDir, "receipt.json"),
            $$"""
            {
              "ok": true,
              "driver": "playwright",
              "script": "D:\\scripts\\check.mjs",
              "profileId": "{{pid:D}}",
              "profileName": "Shop-01",
              "startedAt": "2026-12-24T01:00:00Z",
              "finishedAt": "2026-12-24T01:00:03Z",
              "durationMs": 3000
            }
            """,
            Encoding.UTF8,
            ct);

        var batchDir = Path.Combine(artifactsRoot, "batch-newer");
        Directory.CreateDirectory(batchDir);
        await File.WriteAllTextAsync(
            Path.Combine(batchDir, "batch-report.json"),
            """
            {
              "scriptPath": "D:\\scripts\\batch.mjs",
              "startedAtUtc": "2026-12-24T02:00:00Z",
              "finishedAtUtc": "2026-12-24T02:00:10Z",
              "totalDurationMs": 10000,
              "totalProfiles": 3,
              "succeededCount": 2,
              "failedCount": 1,
              "results": [
                { "profileName": "A", "succeeded": true },
                { "profileName": "B", "succeeded": true },
                { "profileName": "C", "succeeded": false, "error": "Navigation failed" }
              ]
            }
            """,
            Encoding.UTF8,
            ct);

        var corruptDir = Path.Combine(artifactsRoot, "corrupt-run");
        Directory.CreateDirectory(corruptDir);
        await File.WriteAllTextAsync(Path.Combine(corruptDir, "receipt.json"), "{broken", Encoding.UTF8, ct);

        // 结果列表里混入非对象元素、字符串含无效字符，也只影响各自的内容，不能让整个列表读不出来。
        var oddItemsDir = Path.Combine(artifactsRoot, "batch-odd-items");
        Directory.CreateDirectory(oddItemsDir);
        await File.WriteAllTextAsync(
            Path.Combine(oddItemsDir, "batch-report.json"),
            """{"totalProfiles":2,"succeededCount":1,"finishedAtUtc":"2026-12-23T00:00:00Z","results":["text",null,{"error":"Real error"}]}""",
            ct);
        var badTextDir = Path.Combine(artifactsRoot, "bad-text");
        Directory.CreateDirectory(badTextDir);
        await File.WriteAllTextAsync(Path.Combine(badTextDir, "receipt.json"), """{"ok":true,"script":"\ud800"}""", ct);

        var store = new FileAutomationReceiptStore(paths);
        var runs = await store.ListRecentRunsAsync(20, ct);

        Assert.Equal(3, runs.Count);
        Assert.Equal("Real error", runs[2].ErrorMessage);
        Assert.Equal("batch", runs[0].Kind);
        Assert.False(runs[0].Succeeded);
        Assert.Equal(3, runs[0].TotalProfiles);
        Assert.Equal(2, runs[0].SucceededProfiles);
        Assert.Equal(1, runs[0].FailedProfiles);

        Assert.Equal("single", runs[1].Kind);
        Assert.True(runs[1].Succeeded);
        Assert.Equal(pid, runs[1].ProfileId);
        Assert.Equal("playwright", runs[1].Driver);
        Assert.Single(runs[1].ArtifactFiles);
    }

    /// <summary>
    /// 验证 <see cref="AutomationScheduleBackgroundRunner"/> 的到期计算、防同任务重叠并发触发以及后台循环优雅停机。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AutomationScheduleBackgroundRunner_ExecutesDueSchedulesWithoutOverlapAndStopsCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(Path.Combine(_tempDir, "runner-db"));
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);

        var repo = new SqliteAutomationScheduleRepository(db);
        var scriptPath = Path.Combine(_tempDir, "tick.mjs");
        var dueTask = await repo.CreateAsync(new AutomationScheduleDraft("Due-Job", scriptPath, IntervalMinutes: 5, Enabled: true), ct);
        var pausedTask = await repo.CreateAsync(new AutomationScheduleDraft("Paused-Job", scriptPath, IntervalMinutes: 5, Enabled: false), ct);

        var now = DateTimeOffset.UtcNow;
        Assert.False(AutomationScheduleBackgroundRunner.IsScheduleDue(dueTask, dueTask.CreatedAt.AddMinutes(4)));
        Assert.True(AutomationScheduleBackgroundRunner.IsScheduleDue(dueTask, dueTask.CreatedAt.AddMinutes(5)));
        Assert.False(AutomationScheduleBackgroundRunner.IsScheduleDue(pausedTask, pausedTask.CreatedAt.AddHours(2)));

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stubRunner = new BlockingTaskRunner(entered, release);
        var eventCount = 0;

        using var bg = new AutomationScheduleBackgroundRunner(repo, stubRunner, TimeSpan.FromMinutes(10));
        bg.ScheduleExecuted += (_, _) => Interlocked.Increment(ref eventCount);

        var future = now.AddMinutes(10);
        var firstTick = bg.ExecuteDueSchedulesOnceAsync(future, ct);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        // 在首个任务执行未结束期间再次触发一轮到期扫描：必须跳过已在途的同一任务，不重叠执行
        var overlappingExecuted = await bg.ExecuteDueSchedulesOnceAsync(future, ct);
        Assert.Equal(0, overlappingExecuted);

        release.TrySetResult();
        var firstExecuted = await firstTick;
        Assert.Equal(1, firstExecuted);
        Assert.Equal(1, stubRunner.ScheduleRunCount);
        Assert.Equal(1, Volatile.Read(ref eventCount));

        // 启动并优雅停止后台循环
        bg.Start();
        Assert.True(bg.IsRunning);
        await bg.StopAsync(ct);
        Assert.False(bg.IsRunning);
    }

    /// <summary>
    /// 安全回归测试：验证 <see cref="LocalAutomationTaskRunner.RunScriptForProfileAsync"/> 在拉起子进程前拦截相对路径、
    /// 非 <c>.mjs</c>/<c>.js</c> 后缀、带引号及 <c>--flag</c> 形式的非法脚本路径（防范篡改回执触发重跑注入）。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LocalAutomationTaskRunner_RejectsUnsafeScriptPathsBeforeProcessSpawn()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(Path.Combine(_tempDir, "runner-sec"));
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);
        var runner = new LocalAutomationTaskRunner(paths, new SqliteAutomationScheduleRepository(db));
        var pid = Guid.NewGuid();

        await Assert.ThrowsAsync<ArgumentException>(() => runner.RunScriptForProfileAsync("--headless", pid, true, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => runner.RunScriptForProfileAsync("relative/a.mjs", pid, true, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => runner.RunScriptForProfileAsync(Path.Combine(_tempDir, "evil.exe"), pid, true, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => runner.RunScriptForProfileAsync(Path.Combine(_tempDir, "bad\"quote.mjs"), pid, true, ct));

        var missing = await runner.RunScriptForProfileAsync(Path.Combine(_tempDir, "missing.mjs"), pid, true, ct);
        Assert.False(missing.Succeeded);
        Assert.Contains("not found", missing.Summary, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 回归测试：目标环境已删除的任务即使被直接要求运行也必须拒绝，且不得拉起任务宿主或子进程。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LocalAutomationTaskRunner_RefusesScheduleWhoseTargetProfileWasDeleted()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(Path.Combine(_tempDir, "runner-orphan"));
        var db = new SqliteDatabase(paths);
        await db.InitializeAsync(ct);
        var profiles = new SqliteProfileRepository(db);
        var schedules = new SqliteAutomationScheduleRepository(db);
        var scriptPath = Path.Combine(paths.DataDirectory, "job.mjs");
        await File.WriteAllTextAsync(scriptPath, "export default async () => {};", ct);

        var profile = await profiles.CreateAsync(new ProfileDraft("Doomed"), ct);
        var created = await schedules.CreateAsync(new AutomationScheduleDraft("Orphan", scriptPath, profile.Id, null, 15), ct);
        Assert.True(await profiles.DeleteAsync(profile.Id, ct));
        var orphan = await schedules.GetByIdAsync(created.Id, ct);
        Assert.NotNull(orphan);

        var hostRequested = false;
        var runner = new LocalAutomationTaskRunner(
            paths,
            schedules,
            taskHostFactory: _ =>
            {
                hostRequested = true;
                throw new InvalidOperationException("must not be called");
            });
        var result = await runner.RunScheduleAsync(orphan, ct);

        Assert.False(result.Succeeded);
        Assert.Contains("deleted", result.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.False(hostRequested);
        var after = await schedules.GetByIdAsync(created.Id, ct);
        Assert.Equal(false, after?.LastRunSucceeded);
    }

    /// <summary>
    /// 验证任务宿主交接只携带地址与普通令牌（不含管理员凭证），且只接受本机回环地址。
    /// </summary>
    [Fact]
    public void AutomationTaskHostHandoff_CarriesOnlyUrlAndToken_AndRejectsNonLoopback()
    {
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal);
        AutomationTaskHostHandoff.Apply(
            environment,
            new AutomationDiscoveryInfo { Port = 19500, BaseUrl = "http://127.0.0.1:19500", Token = "task-token", AdminToken = "admin-token" });

        Assert.Equal(2, environment.Count);
        Assert.DoesNotContain("admin-token", environment.Values);

        var parsed = AutomationTaskHostHandoff.TryParse(
            environment[AutomationTaskHostHandoff.UrlVariable],
            environment[AutomationTaskHostHandoff.TokenVariable]);
        Assert.NotNull(parsed);
        Assert.Equal("http://127.0.0.1:19500", parsed.BaseUrl);
        Assert.Equal("task-token", parsed.Token);
        Assert.Null(parsed.AdminToken);

        Assert.Null(AutomationTaskHostHandoff.TryParse("http://evil.example:19500", "task-token"));
        Assert.Null(AutomationTaskHostHandoff.TryParse("https://127.0.0.1:19500", "task-token"));
        Assert.Null(AutomationTaskHostHandoff.TryParse("not a url", "task-token"));
        Assert.Null(AutomationTaskHostHandoff.TryParse("http://127.0.0.1:19500", " "));
        Assert.Null(AutomationTaskHostHandoff.TryParse(null, null));
    }

    /// <summary>
    /// 回归测试（P1-1）：验证当后台轮询循环正在执行耗时任务且 <see cref="AutomationScheduleBackgroundRunner.StopAsync"/> 处于停机等待中时，
    /// 并发调用 <see cref="AutomationScheduleBackgroundRunner.Start"/> 必须被拒绝（不得产生双循环或停机后残留运行循环），
    /// 且停机彻底完成后才允许再次启动。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AutomationScheduleBackgroundRunner_ConcurrentStartDuringStop_NeverSpawnsDualOrResidualLoops()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var dueSchedule = new AutomationSchedule(
            Guid.NewGuid(),
            "Slow-Poll-Job",
            Path.Combine(_tempDir, "slow.mjs"),
            null,
            null,
            IntervalMinutes: 1,
            Headless: true,
            Enabled: true,
            LastRunAtUtc: now.AddMinutes(-5),
            LastRunSucceeded: null,
            LastError: null,
            CreatedAt: now.AddMinutes(-10),
            UpdatedAt: now.AddMinutes(-10));

        var repo = new StaticScheduleRepo([dueSchedule]);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new CancellableBlockingTaskRunner(entered, release, respectCancellation: false);

        using var bg = new AutomationScheduleBackgroundRunner(repo, runner, TimeSpan.FromMilliseconds(15));
        bg.Start();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        // 发起 StopAsync（此时后台任务尚未释放）
        var stopTask = bg.StopAsync(ct);
        await Task.Delay(40, ct);
        Assert.False(stopTask.IsCompleted);

        // 在停机中途并发调用 Start()：必须被 _stopping 守卫拒绝，不得发布新循环
        bg.Start();
        Assert.False(bg.IsRunning);

        // 放行旧任务后 StopAsync 返回，且无残留后台循环
        release.TrySetResult();
        await stopTask.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.False(bg.IsRunning);
        Assert.Equal(1, runner.MaxConcurrentRuns);

        // 停机彻底结束后，允许重新 Start 并再次正常停止
        bg.Start();
        Assert.True(bg.IsRunning);
        await bg.StopAsync(ct);
        Assert.False(bg.IsRunning);
    }

    /// <summary>
    /// 回归测试（P1-2 / P2-6）：验证手动“立即运行”与定时轮询共享按任务 ID 单飞闸门（绝不并发双启），
    /// 且 <see cref="AutomationScheduleBackgroundRunner.StopAsync"/> 会向在途手动任务传播取消信号、等待其退出并遵守调用方超时令牌。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AutomationScheduleBackgroundRunner_ManualAndScheduledRuns_ShareSingleFlightAndCancelOnStop()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var schedule = new AutomationSchedule(
            Guid.NewGuid(),
            "Shared-Flight-Job",
            Path.Combine(_tempDir, "shared.mjs"),
            null,
            null,
            IntervalMinutes: 1,
            Headless: true,
            Enabled: true,
            LastRunAtUtc: now.AddMinutes(-10),
            LastRunSucceeded: null,
            LastError: null,
            CreatedAt: now.AddMinutes(-20),
            UpdatedAt: now.AddMinutes(-20));

        var repo = new StaticScheduleRepo([schedule]);
        var entered1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new CancellableBlockingTaskRunner(entered1, release1, respectCancellation: true);

        using var bg = new AutomationScheduleBackgroundRunner(repo, runner, TimeSpan.FromMinutes(10));

        // 1. 定时轮询启动该任务期间，手动 RunScheduleNowAsync 必须命中同一单飞闸门并返回忙拒绝
        var scheduledTick = bg.ExecuteDueSchedulesOnceAsync(now, ct);
        await entered1.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        var manualDuringTick = await bg.RunScheduleNowAsync(schedule, ct);
        Assert.False(manualDuringTick.Succeeded);
        Assert.Contains("already running", manualDuringTick.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, runner.ScheduleRunCount);

        release1.TrySetResult();
        Assert.Equal(1, await scheduledTick);

        // 2. 启动一条阻塞中的手动重跑脚本，再调用 StopAsync：必须向手动任务传播取消并等待其退出
        var scriptEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scriptCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.ResetForScriptCancel(scriptEntered, scriptCancelled);

        var manualScriptTask = bg.RunScriptForProfileAsync(schedule.ScriptPath, Guid.NewGuid(), headless: true, CancellationToken.None);
        await scriptEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        await bg.StopAsync(ct);
        Assert.True(scriptCancelled.Task.IsCompleted);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manualScriptTask);
    }

    /// <summary>
    /// 回归测试（P2-5）：验证后台调度循环遇到仓储瞬时 <see cref="IOException"/> 时记录告警而不死亡，并在后续周期自动恢复执行到期任务。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AutomationScheduleBackgroundRunner_TransientRepositoryFailure_LogsAndKeepsLoopAlive()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var schedule = new AutomationSchedule(
            Guid.NewGuid(),
            "Retry-After-Io",
            Path.Combine(_tempDir, "retry.mjs"),
            null,
            null,
            IntervalMinutes: 1,
            Headless: true,
            Enabled: true,
            LastRunAtUtc: now.AddMinutes(-5),
            LastRunSucceeded: null,
            LastError: null,
            CreatedAt: now.AddMinutes(-10),
            UpdatedAt: now.AddMinutes(-10));

        var flakyRepo = new FlakyOnceScheduleRepo([schedule]);
        var ranTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new SignalOnRunTaskRunner(ranTcs);

        using var bg = new AutomationScheduleBackgroundRunner(flakyRepo, runner, TimeSpan.FromMilliseconds(20));
        bg.Start();
        try
        {
            await ranTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.True(bg.IsRunning);
            Assert.True(flakyRepo.ListCalls >= 2);
        }
        finally
        {
            await bg.StopAsync(ct);
        }
    }

    /// <summary>
    /// 验证系统时间被调回后任务仍会触发，而不是停到上次记录的那个将来时刻。
    /// </summary>
    [Fact]
    public void AutomationScheduleBackgroundRunner_ClockSetBack_ScheduleIsStillDue()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(AutomationScheduleBackgroundRunner.IsScheduleDue(CreateSchedule("Clock", now.AddHours(8)), now));
        Assert.False(AutomationScheduleBackgroundRunner.IsScheduleDue(CreateSchedule("Clock", now.AddSeconds(5)), now));
    }

    /// <summary>
    /// 验证同一轮里前面的任务运行期间，已被停用、删除或由别处跑过的任务不再执行；未变的任务照常执行并使用最新设置。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AutomationScheduleBackgroundRunner_SchedulesChangedDuringTick_AreCheckedAgainBeforeRunning()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var first = CreateSchedule("First", now.AddMinutes(-5));
        var disabled = CreateSchedule("Disabled", now.AddMinutes(-5));
        var deleted = CreateSchedule("Deleted", now.AddMinutes(-5));
        var alreadyRun = CreateSchedule("Already-Run", now.AddMinutes(-5));
        var renamed = CreateSchedule("Old-Name", now.AddMinutes(-5));
        var repo = new EditableScheduleRepo([first, disabled, deleted, alreadyRun, renamed]);
        var ranNames = new List<string>();
        var runner = new DelegateTaskRunner((schedule, _) =>
        {
            ranNames.Add(schedule.Name);
            if (schedule.Id == first.Id)
            {
                repo.Current[disabled.Id] = disabled with { Enabled = false };
                repo.Current.Remove(deleted.Id);
                repo.Current[alreadyRun.Id] = alreadyRun with { LastRunAtUtc = now };
                repo.Current[renamed.Id] = renamed with { Name = "New-Name" };
            }

            return Task.FromResult((true, 0, "ok"));
        });
        using var bg = new AutomationScheduleBackgroundRunner(repo, runner);

        var executed = await bg.ExecuteDueSchedulesOnceAsync(now, ct);

        Assert.Equal(2, executed);
        Assert.Equal(["First", "New-Name"], ranNames);
        Assert.Equal(5, repo.ReleaseCount);
    }

    /// <summary>
    /// 验证续租偶尔报错时任务继续运行并正常完成，结束后释放租约。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AutomationScheduleBackgroundRunner_HeartbeatFailsTemporarily_RunContinues()
    {
        var ct = TestContext.Current.CancellationToken;
        var schedule = CreateSchedule("Busy-Database", lastRunAtUtc: null);
        var repo = new EditableScheduleRepo([schedule]) { RenewFailures = 2 };
        var runner = new DelegateTaskRunner(async (_, runCt) =>
        {
            await repo.Renewed.Task.WaitAsync(TimeSpan.FromSeconds(10), runCt);
            return (true, 0, "ok");
        });
        using var bg = new AutomationScheduleBackgroundRunner(repo, runner, claimLeaseDuration: TimeSpan.FromSeconds(3));

        var result = await bg.RunScheduleNowAsync(schedule, ct);

        Assert.True(result.Succeeded, result.Summary);
        Assert.Equal(1, repo.ReleaseCount);
    }

    /// <summary>
    /// 验证一直无法续租、租约可能已过期时终止任务，记为失败并释放自己的租约。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AutomationScheduleBackgroundRunner_HeartbeatNeverSucceeds_AbortsAndRecordsFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        var schedule = CreateSchedule("Broken-Database", lastRunAtUtc: null);
        var repo = new EditableScheduleRepo([schedule]) { RenewFailures = int.MaxValue };
        var runner = new DelegateTaskRunner(async (_, runCt) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), runCt);
            return (true, 0, "ok");
        });
        using var bg = new AutomationScheduleBackgroundRunner(repo, runner, claimLeaseDuration: TimeSpan.FromMilliseconds(200));

        var result = await bg.RunScheduleNowAsync(schedule, ct);

        Assert.False(result.Succeeded);
        Assert.Contains("lost", result.Summary, StringComparison.Ordinal);
        Assert.Equal(1, repo.ReleaseCount);
        Assert.Equal(result.Summary, repo.Current[schedule.Id].LastError);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>构造一条已启用、间隔 1 分钟的定时任务。</summary>
    /// <param name="name">任务名称。</param>
    /// <param name="lastRunAtUtc">上次运行时间。</param>
    /// <returns>定时任务记录。</returns>
    private static AutomationSchedule CreateSchedule(string name, DateTimeOffset? lastRunAtUtc)
    {
        var createdAt = DateTimeOffset.UtcNow.AddDays(-1);
        return new AutomationSchedule(
            Guid.NewGuid(),
            name,
            Path.Combine(Path.GetTempPath(), "job.mjs"),
            null,
            null,
            IntervalMinutes: 1,
            Headless: true,
            Enabled: true,
            LastRunAtUtc: lastRunAtUtc,
            LastRunSucceeded: null,
            LastError: null,
            CreatedAt: createdAt,
            UpdatedAt: createdAt);
    }

    /// <summary>列表固定、单条记录可在测试中途改动，并可让续租报错的仓储桩。</summary>
    private sealed class EditableScheduleRepo(IReadOnlyList<AutomationSchedule> listed) : IAutomationScheduleRepository
    {
        private readonly IReadOnlyList<AutomationSchedule> _listed = listed;

        /// <summary>获取当前记录；按标识读取时返回这里的内容。</summary>
        public Dictionary<Guid, AutomationSchedule> Current { get; } = listed.ToDictionary(s => s.Id);

        /// <summary>获取或设置接下来有多少次续租报错。</summary>
        public int RenewFailures { get; set; }

        /// <summary>获取续租首次成功的信号。</summary>
        public TaskCompletionSource Renewed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>获取释放租约的次数。</summary>
        public int ReleaseCount { get; private set; }

        /// <inheritdoc />
        public Task<IReadOnlyList<AutomationSchedule>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_listed);

        /// <inheritdoc />
        public Task<AutomationSchedule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current.GetValueOrDefault(id));

        /// <inheritdoc />
        public Task<AutomationSchedule> CreateAsync(AutomationScheduleDraft draft, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<AutomationSchedule> UpdateAsync(Guid id, AutomationScheduleDraft draft, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task RecordRunResultAsync(Guid id, DateTimeOffset ranAtUtc, bool succeeded, string? errorMessage, CancellationToken cancellationToken = default)
        {
            Current[id] = Current[id] with { LastRunAtUtc = ranAtUtc, LastRunSucceeded = succeeded, LastError = errorMessage };
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current.Remove(id));

        /// <inheritdoc />
        public Task<bool> RenewClaimHeartbeatAsync(
            Guid id,
            string claimToken,
            TimeSpan leaseDuration,
            DateTimeOffset utcNow,
            CancellationToken cancellationToken = default)
        {
            if (RenewFailures > 0)
            {
                RenewFailures--;
                throw new IOException("database is locked");
            }

            Renewed.TrySetResult();
            return Task.FromResult(true);
        }

        /// <inheritdoc />
        public Task<bool> ReleaseClaimAsync(Guid id, string claimToken, CancellationToken cancellationToken = default)
        {
            ReleaseCount++;
            return Task.FromResult(true);
        }
    }

    /// <summary>用委托执行定时任务的任务执行器桩。</summary>
    private sealed class DelegateTaskRunner(
        Func<AutomationSchedule, CancellationToken, Task<(bool Succeeded, int ExitCode, string Summary)>> run) : IAutomationTaskRunner
    {
        /// <inheritdoc />
        public Task<(bool Succeeded, int ExitCode, string Summary)> RunScriptForProfileAsync(
            string scriptPath,
            Guid profileId,
            bool headless = true,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<(bool Succeeded, int ExitCode, string Summary)> RunScheduleAsync(
            AutomationSchedule schedule,
            CancellationToken cancellationToken = default) => run(schedule, cancellationToken);
    }

    /// <summary>可控阻塞式测试任务执行器桩。</summary>
    private sealed class BlockingTaskRunner(TaskCompletionSource entered, TaskCompletionSource release) : IAutomationTaskRunner
    {
        /// <summary>获取定时任务执行触发次数。</summary>
        public int ScheduleRunCount { get; private set; }

        /// <inheritdoc />
        public Task<(bool Succeeded, int ExitCode, string Summary)> RunScriptForProfileAsync(
            string scriptPath,
            Guid profileId,
            bool headless = true,
            CancellationToken cancellationToken = default) =>
            Task.FromResult((true, 0, "ok"));

        /// <inheritdoc />
        public async Task<(bool Succeeded, int ExitCode, string Summary)> RunScheduleAsync(
            AutomationSchedule schedule,
            CancellationToken cancellationToken = default)
        {
            ScheduleRunCount++;
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return (true, 0, "ok");
        }
    }

    /// <summary>返回固定定时任务集合的内存仓储桩。</summary>
    private sealed class StaticScheduleRepo(IReadOnlyList<AutomationSchedule> items) : IAutomationScheduleRepository
    {
        /// <inheritdoc />
        public Task<IReadOnlyList<AutomationSchedule>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(items);

        /// <inheritdoc />
        public Task<AutomationSchedule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(items.FirstOrDefault(s => s.Id == id));

        /// <inheritdoc />
        public Task<AutomationSchedule> CreateAsync(AutomationScheduleDraft draft, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<AutomationSchedule> UpdateAsync(Guid id, AutomationScheduleDraft draft, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task RecordRunResultAsync(Guid id, DateTimeOffset ranAtUtc, bool succeeded, string? errorMessage, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        /// <inheritdoc />
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    /// <summary>首次读取抛出瞬时 <see cref="IOException"/>、后续返回正常列表的仓储桩。</summary>
    private sealed class FlakyOnceScheduleRepo(IReadOnlyList<AutomationSchedule> items) : IAutomationScheduleRepository
    {
        private int _calls;

        /// <summary>获取总调用次数。</summary>
        public int ListCalls => Volatile.Read(ref _calls);

        /// <inheritdoc />
        public Task<IReadOnlyList<AutomationSchedule>> ListAsync(CancellationToken cancellationToken = default)
        {
            var seq = Interlocked.Increment(ref _calls);
            if (seq == 1)
            {
                throw new IOException("Transient SQLite lock error.");
            }

            return Task.FromResult(items);
        }

        /// <inheritdoc />
        public Task<AutomationSchedule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(items.FirstOrDefault(s => s.Id == id));

        /// <inheritdoc />
        public Task<AutomationSchedule> CreateAsync(AutomationScheduleDraft draft, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<AutomationSchedule> UpdateAsync(Guid id, AutomationScheduleDraft draft, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task RecordRunResultAsync(Guid id, DateTimeOffset ranAtUtc, bool succeeded, string? errorMessage, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        /// <inheritdoc />
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    /// <summary>执行一次即发出完成信号的轻量任务执行器桩。</summary>
    private sealed class SignalOnRunTaskRunner(TaskCompletionSource signal) : IAutomationTaskRunner
    {
        /// <inheritdoc />
        public Task<(bool Succeeded, int ExitCode, string Summary)> RunScriptForProfileAsync(
            string scriptPath,
            Guid profileId,
            bool headless = true,
            CancellationToken cancellationToken = default) =>
            Task.FromResult((true, 0, "ok"));

        /// <inheritdoc />
        public Task<(bool Succeeded, int ExitCode, string Summary)> RunScheduleAsync(
            AutomationSchedule schedule,
            CancellationToken cancellationToken = default)
        {
            signal.TrySetResult();
            return Task.FromResult((true, 0, "ok"));
        }
    }

    /// <summary>记录并发度并支持取消传播验证的阻塞式任务执行器桩。</summary>
    private sealed class CancellableBlockingTaskRunner(
        TaskCompletionSource entered,
        TaskCompletionSource release,
        bool respectCancellation) : IAutomationTaskRunner
    {
        private int _active;
        private int _maxConcurrent;
        private int _scheduleRuns;
        private TaskCompletionSource? _scriptEntered;
        private TaskCompletionSource? _scriptCancelled;

        /// <summary>获取历史观测到的最大并发执行数。</summary>
        public int MaxConcurrentRuns => Volatile.Read(ref _maxConcurrent);

        /// <summary>获取定时任务总调用次数。</summary>
        public int ScheduleRunCount => Volatile.Read(ref _scheduleRuns);

        /// <summary>配置单脚本取消信号源。</summary>
        /// <param name="scriptEntered">进入单脚本执行信号。</param>
        /// <param name="scriptCancelled">收到取消信号时置位。</param>
        public void ResetForScriptCancel(TaskCompletionSource scriptEntered, TaskCompletionSource scriptCancelled)
        {
            _scriptEntered = scriptEntered;
            _scriptCancelled = scriptCancelled;
        }

        /// <inheritdoc />
        public async Task<(bool Succeeded, int ExitCode, string Summary)> RunScriptForProfileAsync(
            string scriptPath,
            Guid profileId,
            bool headless = true,
            CancellationToken cancellationToken = default)
        {
            _scriptEntered?.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                return (true, 0, "ok");
            }
            catch (OperationCanceledException)
            {
                _scriptCancelled?.TrySetResult();
                throw;
            }
        }

        /// <inheritdoc />
        public async Task<(bool Succeeded, int ExitCode, string Summary)> RunScheduleAsync(
            AutomationSchedule schedule,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _scheduleRuns);
            var current = Interlocked.Increment(ref _active);
            while (true)
            {
                var snap = Volatile.Read(ref _maxConcurrent);
                if (current <= snap || Interlocked.CompareExchange(ref _maxConcurrent, current, snap) == snap)
                {
                    break;
                }
            }

            try
            {
                entered.TrySetResult();
                if (respectCancellation)
                {
                    await release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await release.Task.ConfigureAwait(false);
                }

                return (true, 0, "ok");
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }
}
