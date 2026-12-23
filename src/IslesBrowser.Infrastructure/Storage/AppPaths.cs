using IslesBrowser.Core.Storage;

namespace IslesBrowser.Infrastructure.Storage;

/// <summary>
/// 统一计算并创建本机客户端数据目录、SQLite 数据库、配置文件、日志目录与浏览器资料目录路径。
/// </summary>
public sealed class AppPaths : IAppStoragePaths
{
    /// <summary>
    /// 初始化路径解析器。
    /// </summary>
    /// <param name="dataDirectoryOverride">
    /// 可选自定义数据根目录（供测试或便携模式覆盖默认 <c>%LOCALAPPDATA%\IslesBrowser</c>）。
    /// </param>
    public AppPaths(string? dataDirectoryOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(dataDirectoryOverride))
        {
            DataDirectory = Path.GetFullPath(dataDirectoryOverride);
        }
        else
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            DataDirectory = Path.Combine(localAppData, "IslesBrowser");
        }
    }

    /// <inheritdoc />
    public string DataDirectory { get; }

    /// <summary>
    /// 获取本地 SQLite 数据库文件（<c>isles.db</c>）的绝对路径。
    /// </summary>
    public string DatabasePath => Path.Combine(DataDirectory, "isles.db");

    /// <summary>
    /// 获取本机 JSON 配置文件（<c>settings.json</c>）的绝对路径。
    /// </summary>
    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    /// <inheritdoc />
    public string ProfilesDirectory => Path.Combine(DataDirectory, "profiles");

    /// <inheritdoc />
    public string LogsDirectory => Path.Combine(DataDirectory, "logs");

    /// <inheritdoc />
    public string AutomationDiscoveryPath => Path.Combine(DataDirectory, "automation-api.json");

    /// <inheritdoc />
    public string LocksDirectory => Path.Combine(DataDirectory, "locks");

    /// <summary>
    /// 确保数据根目录及浏览器资料目录均已在磁盘上创建。
    /// </summary>
    public void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ProfilesDirectory);
    }
}
