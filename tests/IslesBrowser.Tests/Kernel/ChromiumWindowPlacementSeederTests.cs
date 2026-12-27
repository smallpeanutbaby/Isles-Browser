using System.Text.Json.Nodes;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Infrastructure.Kernel;
using Xunit;

namespace IslesBrowser.Tests.Kernel;

/// <summary>
/// 验证 <see cref="ChromiumWindowPlacementSeeder"/> 写入的初始窗口始终落在人格屏幕内，且不改动已有首选项。
/// </summary>
public sealed class ChromiumWindowPlacementSeederTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-wnd-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证首次启动时写入的窗口尺寸与 Chromium 在该屏幕上的默认窗口一致且不超出可用区域。
    /// </summary>
    /// <param name="screenWidth">人格屏幕宽度。</param>
    /// <param name="screenHeight">人格屏幕高度。</param>
    /// <param name="expectedWidth">预期窗口宽度。</param>
    [Theory]
    [InlineData(1366, 768, 1050)]
    [InlineData(1920, 1080, 945)]
    [InlineData(2560, 1440, 1265)]
    [InlineData(800, 600, 780)]
    public void Seed_NewProfile_KeepsWindowInsidePersonaScreen(int screenWidth, int screenHeight, int expectedWidth)
    {
        var persona = CreatePersona(screenWidth, screenHeight);

        ChromiumWindowPlacementSeeder.Seed(_tempDir, persona);

        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(_tempDir, "Default", "Preferences")))!;
        var placement = root["browser"]!["window_placement"]!;
        var left = placement["left"]!.GetValue<int>();
        var right = placement["right"]!.GetValue<int>();
        var bottom = placement["bottom"]!.GetValue<int>();
        Assert.Equal(expectedWidth, right - left);
        Assert.InRange(right, 1, persona.ScreenAvailWidth);
        Assert.InRange(bottom, 1, persona.ScreenAvailHeight);
        Assert.Equal(persona.ScreenAvailWidth, placement["work_area_right"]!.GetValue<int>());
        Assert.Equal(persona.ScreenAvailHeight, placement["work_area_bottom"]!.GetValue<int>());
    }

    /// <summary>
    /// 验证已有 <c>Preferences</c>（含用户保存的窗口位置）保持逐字节不变。
    /// </summary>
    [Fact]
    public void Seed_ExistingPreferences_AreNotModified()
    {
        var preferencesPath = Path.Combine(_tempDir, "Default", "Preferences");
        Directory.CreateDirectory(Path.GetDirectoryName(preferencesPath)!);
        const string existing = "{\"browser\":{\"window_placement\":{\"left\":5}}}";
        File.WriteAllText(preferencesPath, existing);

        ChromiumWindowPlacementSeeder.Seed(_tempDir, CreatePersona(1920, 1080));

        Assert.Equal(existing, File.ReadAllText(preferencesPath));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// 创建指定屏幕尺寸的指纹人格。
    /// </summary>
    /// <param name="screenWidth">屏幕宽度。</param>
    /// <param name="screenHeight">屏幕高度。</param>
    /// <returns>指纹人格。</returns>
    private static FingerprintPersona CreatePersona(int screenWidth, int screenHeight)
    {
        var now = DateTimeOffset.UtcNow;
        var profile = new BrowserProfile(Guid.NewGuid(), "Window-Test", null, null, null, now, now)
        {
            FingerprintOverrides = new FingerprintOverrides { ScreenWidth = screenWidth, ScreenHeight = screenHeight },
        };
        return FingerprintPersonaGenerator.Generate(profile, "159.0.8154.59");
    }
}
