using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Desktop;
using IslesBrowser.Desktop.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IslesBrowser.Tests.Desktop;

/// <summary>
/// 验证桌面端高频 UX 与重构辅助服务（#8）：分组快捷筛选胶囊、全局快捷键分发与防误触边界、
/// 指纹编辑器扩展目录无损往返以及“关闭时最小化至系统托盘”偏好持久化。
/// </summary>
public sealed class DesktopUxAndShortcutsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-ux-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证 <see cref="ProfileGroupFilter"/> 正确构建计数胶囊、与关键字组合过滤并在分组被移除后安全回退至“全部”。
    /// </summary>
    [Fact]
    public void ProfileGroupFilter_BuildsSortedChipsAppliesCombinedFilterAndCoercesStaleSelection()
    {
        var now = DateTimeOffset.UtcNow;
        var pxId = Guid.NewGuid();
        var proxies = new Dictionary<Guid, ProxyServer>
        {
            [pxId] = new ProxyServer(pxId, "JP-01", ProxyProtocol.Socks5, "198.51.100.88", 1080, null, false, null, now, now),
        };
        var profiles = new List<BrowserProfile>
        {
            new(Guid.NewGuid(), "Shop-US", "US", null, "alpha", now, now),
            new(Guid.NewGuid(), "Shop-JP", "JP", pxId, "beta", now, now),
            new(Guid.NewGuid(), "Shop-US-2", "US", null, "gamma", now, now),
            new(Guid.NewGuid(), "Standalone", null, null, null, now, now),
        };

        var chips = ProfileGroupFilter.BuildChips(profiles, "All", "Ungrouped");
        Assert.Equal(4, chips.Count);
        Assert.Equal((ProfileGroupFilter.AllGroupKey, 4), (chips[0].Key, chips[0].Count));
        Assert.Equal((ProfileGroupFilter.UngroupedKey, 1), (chips[1].Key, chips[1].Count));
        Assert.Equal(("JP", 1), (chips[2].Key, chips[2].Count));
        Assert.Equal(("US", 2), (chips[3].Key, chips[3].Count));

        // 单独分组筛选
        Assert.Equal(2, ProfileGroupFilter.Apply(profiles, proxies, "US", string.Empty).Count);
        Assert.Single(ProfileGroupFilter.Apply(profiles, proxies, ProfileGroupFilter.UngroupedKey, string.Empty));

        // 分组 + 关键字组合筛选（命中代理主机）
        var combined = ProfileGroupFilter.Apply(profiles, proxies, "JP", "198.51.100.88");
        Assert.Single(combined);
        Assert.Equal("Shop-JP", combined[0].Name);

        // 分组不存在时安全回退为 AllGroupKey
        Assert.Equal(ProfileGroupFilter.AllGroupKey, ProfileGroupFilter.CoerceSelection("DeletedGroup", profiles));
        Assert.Equal("US", ProfileGroupFilter.CoerceSelection("US", profiles));
    }

    /// <summary>
    /// 回归测试（P2-1）：验证当工作区内所有环境均未设置分组时，<see cref="ProfileGroupFilter.BuildChips"/> 仍返回“未分组”筛选胶囊且可正常筛选。
    /// </summary>
    [Fact]
    public void ProfileGroupFilter_AllUngroupedProfiles_StillIncludesUngroupedChip()
    {
        var now = DateTimeOffset.UtcNow;
        var profiles = new List<BrowserProfile>
        {
            new(Guid.NewGuid(), "Solo-1", null, null, null, now, now),
            new(Guid.NewGuid(), "Solo-2", "   ", null, null, now, now),
        };

        var chips = ProfileGroupFilter.BuildChips(profiles, "All", "Ungrouped");
        Assert.Equal(2, chips.Count);
        Assert.Equal((ProfileGroupFilter.AllGroupKey, 2), (chips[0].Key, chips[0].Count));
        Assert.Equal((ProfileGroupFilter.UngroupedKey, 2), (chips[1].Key, chips[1].Count));
        Assert.Equal(2, ProfileGroupFilter.Apply(profiles, new Dictionary<Guid, ProxyServer>(), ProfileGroupFilter.UngroupedKey, string.Empty).Count);
    }

    /// <summary>
    /// 验证 <see cref="ShellShortcutDispatcher.Resolve"/> 准确映射五组全局快捷键并在模态弹窗、IME 组合态、长按重复与额外修饰键下保持防误触。
    /// </summary>
    [Fact]
    public void ShellShortcutDispatcher_ResolvesShortcutsAndEnforcesModalImeAndModifierGuards()
    {
        Assert.Equal(ShellShortcutAction.FocusSearch, ShellShortcutDispatcher.Resolve("k", true, false, false, false, false));
        Assert.Equal(ShellShortcutAction.CreatePrimary, ShellShortcutDispatcher.Resolve("N", true, false, false, false, false));
        Assert.Equal(ShellShortcutAction.TileWindows, ShellShortcutDispatcher.Resolve("t", true, false, false, false, false));
        Assert.Equal(ShellShortcutAction.Refresh, ShellShortcutDispatcher.Resolve("r", true, false, false, false, false));
        Assert.Equal(ShellShortcutAction.Refresh, ShellShortcutDispatcher.Resolve("F5", false, false, false, false, false));
        Assert.Equal(ShellShortcutAction.CloseTopModal, ShellShortcutDispatcher.Resolve("Escape", false, false, false, false, true));

        // 边界防护
        Assert.Equal(ShellShortcutAction.None, ShellShortcutDispatcher.Resolve("Escape", false, false, false, false, false));
        Assert.Equal(ShellShortcutAction.None, ShellShortcutDispatcher.Resolve("n", true, false, false, false, true));
        Assert.Equal(ShellShortcutAction.None, ShellShortcutDispatcher.Resolve("F5", false, false, false, false, true));
        Assert.Equal(ShellShortcutAction.None, ShellShortcutDispatcher.Resolve("k", true, false, true, false, false));
        Assert.Equal(ShellShortcutAction.None, ShellShortcutDispatcher.Resolve("n", true, false, false, true, false));
        Assert.Equal(ShellShortcutAction.None, ShellShortcutDispatcher.Resolve("t", true, true, false, false, false));
    }

    /// <summary>
    /// 验证 <see cref="FingerprintFormState"/> 对扩展目录列表无操作保存往返精确相等，且“重置指纹为自动”保留扩展列表。
    /// </summary>
    [Fact]
    public void FingerprintFormState_PreservesExtensionPathsAcrossNoOpRoundTripAndReset()
    {
        var ext1 = Path.GetFullPath(Path.Combine(_tempDir, "ext-alpha"));
        var ext2 = Path.GetFullPath(Path.Combine(_tempDir, "ext-beta"));
        var now = DateTimeOffset.UtcNow;
        var profile = new BrowserProfile(
            Guid.NewGuid(),
            "Ext-RoundTrip",
            "TeamA",
            null,
            "note",
            now,
            now,
            ExtensionPaths: [ext1, ext2]);

        var form = FingerprintFormState.FromProfile(profile);
        var draft = form.BuildDraft();
        Assert.Equal([ext1, ext2], draft.ExtensionPaths);

        var reset = form.WithResetFingerprint().BuildDraft();
        Assert.Equal([ext1, ext2], reset.ExtensionPaths);
    }

    /// <summary>
    /// 验证 <see cref="WorkspaceController.PersistMinimizeToTrayAsync"/> 可将系统托盘关闭行为偏好原子持久化并跨重新加载恢复。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task WorkspaceController_PersistMinimizeToTray_PersistsSettingAcrossReload()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = AppServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);

        var controller = services.GetRequiredService<WorkspaceController>();
        var settingsStore = services.GetRequiredService<ISettingsStore>();

        Assert.False((await settingsStore.LoadAsync(ct)).MinimizeToTrayOnClose);

        await controller.PersistMinimizeToTrayAsync(true, ct);
        Assert.True((await settingsStore.LoadAsync(ct)).MinimizeToTrayOnClose);

        await controller.PersistMinimizeToTrayAsync(false, ct);
        Assert.False((await settingsStore.LoadAsync(ct)).MinimizeToTrayOnClose);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
