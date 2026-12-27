using System.Buffers;
using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Win32;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 浏览器内 Side Panel Native Messaging 宿主清单生成器与可选 HKCU 注册/卸载工具。
/// 严格遵循 Chromium Native Messaging 规范：清单 <c>path</c> 直接指向真实可执行二进制（Windows 下必须为 <c>.exe</c>，严禁 <c>.cmd</c>/<c>.bat</c> 包装脚本），
/// 并将 <c>allowed_origins</c> 锁定为固定扩展 ID <see cref="SidePanelExtensionConstants.FixedExtensionId"/>。
/// </summary>
public static class NativeMessagingHostRegistrar
{
    private static readonly SearchValues<char> ForbiddenPathChars = SearchValues.Create("&|<>^%\"\r\n`;");

    /// <summary>
    /// 在 <c>&lt;dataDir&gt;\sidepanel\</c> 下生成直接指向真实 <c>isles.exe</c> 的 Native Messaging 宿主清单 JSON，并返回清单绝对路径。
    /// </summary>
    /// <param name="paths">应用存储路径。</param>
    /// <param name="islesCliExecutablePath">真实 <c>isles.exe</c> 绝对路径（Windows 下必须以 <c>.exe</c> 结尾）。</param>
    /// <returns>生成的 <c>org.islesbrowser.agent.sidepanel.json</c> 绝对路径。</returns>
    public static string WriteHostManifestFiles(AppPaths paths, string islesCliExecutablePath)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(islesCliExecutablePath);

        var fullCliPath = Path.GetFullPath(islesCliExecutablePath.Trim());
        var fullDataDir = Path.GetFullPath(paths.DataDirectory);
        ValidateSafePath(fullCliPath, nameof(islesCliExecutablePath));
        ValidateSafePath(fullDataDir, nameof(paths));

        if (OperatingSystem.IsWindows() && !fullCliPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "Windows Native Messaging host manifest 'path' must point directly to a real .exe binary (batch/cmd wrappers are forbidden).",
                nameof(islesCliExecutablePath));
        }

        var manifestPath = GetHostManifestPath(paths);
        var dir = Path.GetDirectoryName(manifestPath)!;
        Directory.CreateDirectory(dir);

        // 若历史残留过旧 .cmd 包装脚本，顺手清除。
        var legacyCmd = Path.Combine(dir, "isles-sidepanel-host.cmd");
        if (File.Exists(legacyCmd))
        {
            File.Delete(legacyCmd);
        }

        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("name", SidePanelExtensionConstants.NativeHostName);
            writer.WriteString("description", "Isles Browser zero-footprint in-browser Agent Side Panel native host");
            writer.WriteString("path", fullCliPath);
            writer.WriteString("type", "stdio");
            writer.WritePropertyName("allowed_origins");
            writer.WriteStartArray();
            writer.WriteStringValue($"chrome-extension://{SidePanelExtensionConstants.FixedExtensionId}/");
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        File.WriteAllBytes(manifestPath, ms.ToArray());
        return manifestPath;
    }

    /// <summary>返回本数据目录对应的 Native Messaging 宿主清单绝对路径（文件不一定已生成）。</summary>
    /// <param name="paths">应用存储路径。</param>
    /// <returns>清单绝对路径。</returns>
    public static string GetHostManifestPath(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return Path.Combine(Path.GetFullPath(paths.DataDirectory), "sidepanel", $"{SidePanelExtensionConstants.NativeHostName}.json");
    }

    /// <summary>检查 Windows 当前用户注册表中的全部 Native Messaging 宿主登记项是否都指向指定清单。</summary>
    /// <param name="manifestPath">宿主清单绝对路径。</param>
    /// <returns>全部指向该清单返回 <see langword="true"/>；非 Windows 系统始终返回 <see langword="false"/>。</returns>
    public static bool AreCurrentUserWindowsHostsRegistered(string manifestPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        foreach (var subKey in GetWindowsRegistrySubKeys())
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey);
            if (!string.Equals(key?.GetValue(null) as string, manifestPath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 在 Windows 当前用户注册表（HKCU）下为 Chromium 与 Chrome 登记 Native Messaging 清单路径（仅显式 Opt-In 时调用）。
    /// </summary>
    /// <param name="manifestPath">已生成的宿主清单绝对路径。</param>
    public static void RegisterCurrentUserWindowsHosts(string manifestPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        var fullPath = Path.GetFullPath(manifestPath);
        foreach (var subKey in GetWindowsRegistrySubKeys())
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);
            key?.SetValue(null, fullPath, RegistryValueKind.String);
        }
    }

    /// <summary>
    /// 清理 Windows 当前用户注册表中的 Native Messaging 宿主登记项。
    /// </summary>
    public static void UnregisterCurrentUserWindowsHosts()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (var subKey in GetWindowsRegistrySubKeys())
        {
            try
            {
                Registry.CurrentUser.DeleteSubKey(subKey, throwOnMissingSubKey: false);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
            }
        }
    }

    /// <summary>返回需要写入的 HKCU NativeMessagingHosts 子键路径列表。</summary>
    /// <returns>子键路径数组。</returns>
    public static IReadOnlyList<string> GetWindowsRegistrySubKeys() =>
    [
        $@"Software\Chromium\NativeMessagingHosts\{SidePanelExtensionConstants.NativeHostName}",
        $@"Software\Google\Chrome\NativeMessagingHosts\{SidePanelExtensionConstants.NativeHostName}",
    ];

    /// <summary>校验路径不含危险字符。</summary>
    /// <param name="path">待校验绝对路径。</param>
    /// <param name="paramName">参数名。</param>
    private static void ValidateSafePath(string path, string paramName)
    {
        if (path.AsSpan().IndexOfAny(ForbiddenPathChars) >= 0)
        {
            throw new ArgumentException($"Path contains unsafe characters and cannot be written to Native Messaging manifest: '{path}'.", paramName);
        }
    }
}
