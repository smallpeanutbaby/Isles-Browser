using System.Text;
using System.Text.Json.Nodes;
using IslesBrowser.Core.Fingerprints;

namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 在环境首次启动前写入初始窗口位置，使首个窗口不会大于指纹人格声明的屏幕。
/// </summary>
/// <remarks>
/// 不使用 <c>--window-size</c>：该开关同时会改变网页弹窗尺寸，并在每次启动时覆盖用户调整过的窗口。
/// </remarks>
public static class ChromiumWindowPlacementSeeder
{
    private const int EdgePadding = 10;
    private const int MaxDefaultWidth = 1050;

    /// <summary>
    /// 仅当资料目录尚无 <c>Default/Preferences</c> 时写入初始窗口位置；已有文件一律不改动。
    /// </summary>
    /// <param name="userDataDirectory">环境隔离用户资料目录。</param>
    /// <param name="persona">本次启动使用的指纹人格。</param>
    public static void Seed(string userDataDirectory, FingerprintPersona persona)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userDataDirectory);
        ArgumentNullException.ThrowIfNull(persona);

        var defaultDir = Path.Combine(userDataDirectory, "Default");
        var preferencesPath = Path.Combine(defaultDir, "Preferences");
        if (File.Exists(preferencesPath))
        {
            return;
        }

        // 与 Chromium 在同尺寸屏幕上的默认窗口算法一致；宿主屏幕更小时由 Chromium 依据 work_area 自行收缩。
        var isWideScreen = persona.ScreenAvailWidth > 1600 && persona.ScreenWidth * 10 >= persona.ScreenHeight * 16;
        var width = isWideScreen
            ? (persona.ScreenAvailWidth - (3 * EdgePadding)) / 2
            : Math.Min(persona.ScreenAvailWidth - (2 * EdgePadding), MaxDefaultWidth);
        var height = persona.ScreenAvailHeight - (2 * EdgePadding);

        var preferences = new JsonObject
        {
            ["browser"] = new JsonObject
            {
                ["window_placement"] = new JsonObject
                {
                    ["left"] = EdgePadding,
                    ["top"] = EdgePadding,
                    ["right"] = EdgePadding + width,
                    ["bottom"] = EdgePadding + height,
                    ["maximized"] = false,
                    ["work_area_left"] = 0,
                    ["work_area_top"] = 0,
                    ["work_area_right"] = persona.ScreenAvailWidth,
                    ["work_area_bottom"] = persona.ScreenAvailHeight,
                },
            },
        };

        Directory.CreateDirectory(defaultDir);
        File.WriteAllText(preferencesPath, preferences.ToJsonString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
