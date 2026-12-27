using IslesBrowser.Core.Settings;
using IslesBrowser.Infrastructure.Settings;
using IslesBrowser.Infrastructure.Storage;
using Xunit;

namespace IslesBrowser.Tests.Settings;

/// <summary>
/// <see cref="JsonSettingsStore"/> 读写归一化、损坏文件备份恢复与并发原子更新的单元测试。
/// </summary>
public sealed class JsonSettingsStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-settings-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证配置写入并重新读取后字段均去除多余空白并保持原值。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
    [Fact]
    public async Task SaveAndLoad_RoundTripsNormalizedValues()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        using var store = new JsonSettingsStore(paths);

        await store.SaveAsync(new AppSettings
        {
            KernelPath = @"  D:\kernels\oss  ",
            IpLookupUrl = " https://example.com/ip ",
            Language = "  en-US  ",
            PreferDarkTheme = true,
        }, ct);

        var loaded = await store.LoadAsync(ct);
        Assert.Equal(@"D:\kernels\oss", loaded.KernelPath);
        Assert.Equal("https://example.com/ip", loaded.IpLookupUrl);
        Assert.Equal("en-US", loaded.Language);
        Assert.True(loaded.PreferDarkTheme);

        // 显式留空 IpLookupUrl 可持久化关闭公网出口探测（纯离线模式），重新读取不会回弹默认值。
        await store.SaveAsync(loaded with { IpLookupUrl = "   " }, ct);
        var offline = await store.LoadAsync(ct);
        Assert.Equal(string.Empty, offline.IpLookupUrl);
    }

    /// <summary>
    /// 验证配置文件 JSON 损坏时会先改名备份为 <c>settings.json.bad-*</c> 再返回默认配置。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
    [Fact]
    public async Task Load_BacksUpCorruptFileAndReturnsDefaults()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        paths.EnsureDirectories();
        await File.WriteAllTextAsync(paths.SettingsPath, "{ invalid json !!!", ct);

        using var store = new JsonSettingsStore(paths);
        var loaded = await store.LoadAsync(ct);

        Assert.Equal(AppSettings.DefaultIpLookupUrl, loaded.IpLookupUrl);
        Assert.False(File.Exists(paths.SettingsPath));
        var backups = Directory.GetFiles(_tempDir, "settings.json.bad-*");
        Assert.Single(backups);
    }

    /// <summary>
    /// 并发回归测试：验证手动保存内核路径与并发切换主题交错执行时，双方修改均被完整保留而不会互相覆盖。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
    [Fact]
    public async Task UpdateAsync_SerializesConcurrentThemeAndKernelSavesWithoutLostUpdates()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        using var store = new JsonSettingsStore(paths);
        using var firstEntered = new ManualResetEventSlim(false);
        using var releaseFirst = new ManualResetEventSlim(false);

        var themeTask = Task.Run(
            () => store.UpdateAsync(
                current =>
                {
                    firstEntered.Set();
                    releaseFirst.Wait(TimeSpan.FromSeconds(5), ct);
                    return current with { PreferDarkTheme = true };
                },
                ct),
            ct);

        Assert.True(firstEntered.Wait(TimeSpan.FromSeconds(5), ct));

        using var secondStarted = new ManualResetEventSlim(false);
        var settingsTask = Task.Run(
            () =>
            {
                secondStarted.Set();
                return store.UpdateAsync(
                    current => current with
                    {
                        KernelPath = @"D:\kernels\windows-x64-oss",
                        IpLookupUrl = "https://ip.example.test/",
                    },
                    ct);
            },
            ct);

        Assert.True(secondStarted.Wait(TimeSpan.FromSeconds(5), ct));
        Assert.False(settingsTask.IsCompleted);
        releaseFirst.Set();

        await Task.WhenAll(themeTask, settingsTask);

        var finalSettings = await store.LoadAsync(ct);
        Assert.True(finalSettings.PreferDarkTheme);
        Assert.Equal(@"D:\kernels\windows-x64-oss", finalSettings.KernelPath);
        Assert.Equal("https://ip.example.test/", finalSettings.IpLookupUrl);
    }

    /// <summary>
    /// 验证默认 AI 模型可保存、读取和清除；没有该字段的旧配置文件照常读取。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
    [Fact]
    public async Task DefaultAgentModelId_RoundTrips_AndOldFilesStillLoad()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        paths.EnsureDirectories();
        await File.WriteAllTextAsync(paths.SettingsPath, """{ "Language": "en-US" }""", ct);
        using var store = new JsonSettingsStore(paths);
        var old = await store.LoadAsync(ct);
        Assert.Equal("en-US", old.Language);
        Assert.Null(old.DefaultAgentModelId);

        var modelId = Guid.NewGuid();
        await store.UpdateAsync(current => current with { DefaultAgentModelId = modelId }, ct);
        Assert.Equal(modelId, (await store.LoadAsync(ct)).DefaultAgentModelId);

        await store.UpdateAsync(current => current with { DefaultAgentModelId = Guid.Empty }, ct);
        Assert.Null((await store.LoadAsync(ct)).DefaultAgentModelId);
    }

    /// <summary>
    /// 验证两个独立的存储实例（相当于桌面端与 CLI）同时修改不同设置时互不覆盖。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
    [Fact]
    public async Task UpdateAsync_FromTwoInstances_KeepsBothChanges()
    {
        var ct = TestContext.Current.CancellationToken;
        using var desktop = new JsonSettingsStore(new AppPaths(_tempDir));
        using var cli = new JsonSettingsStore(new AppPaths(_tempDir));
        using var cliStarted = new ManualResetEventSlim(false);

        Task<AppSettings>? cliUpdate = null;
        await desktop.UpdateAsync(
            current =>
            {
                cliUpdate = Task.Run(
                    () =>
                    {
                        cliStarted.Set();
                        return cli.UpdateAsync(settings => settings with { Language = "en-US" }, ct);
                    },
                    ct);
                Assert.True(cliStarted.Wait(TimeSpan.FromSeconds(5), ct));
                return current with { PreferDarkTheme = true };
            },
            ct);
        Assert.NotNull(cliUpdate);
        await cliUpdate;

        var final = await desktop.LoadAsync(ct);
        Assert.True(final.PreferDarkTheme);
        Assert.Equal("en-US", final.Language);
    }

    /// <summary>
    /// 验证保存失败时抛出异常且不留下临时文件。
    /// </summary>
    /// <returns>
    /// 异步测试任务。
    /// </returns>
    [Fact]
    public async Task SaveAsync_WhenFileCannotBeReplaced_LeavesNoTempFile()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_tempDir);
        Directory.CreateDirectory(paths.SettingsPath);
        using var store = new JsonSettingsStore(paths);

        await Assert.ThrowsAnyAsync<Exception>(() => store.SaveAsync(new AppSettings(), ct));

        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    /// <summary>
    /// 清理测试创建的临时目录。
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
