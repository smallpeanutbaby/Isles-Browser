namespace IslesBrowser.Infrastructure.Storage;

/// <summary>
/// 统一计算并创建本机客户端数据目录、SQLite 数据库、配置文件与浏览器资料目录路径。
/// </summary>
public sealed class AppPaths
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

    /// <summary>
    /// 获取客户端本机数据根目录的绝对路径。
    /// </summary>
    public string DataDirectory { get; }

    /// <summary>
    /// 获取本地 SQLite 数据库文件（<c>isles.db</c>）的绝对路径。
    /// </summary>
    public string DatabasePath => Path.Combine(DataDirectory, "isles.db");

    /// <summary>
    /// 获取本机 JSON 配置文件（<c>settings.json</c>）的绝对路径。
    /// </summary>
    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    /// <summary>
    /// 获取各浏览器环境隔离资料根目录（<c>profiles</c>）的绝对路径。
    /// </summary>
    public string ProfilesDirectory => Path.Combine(DataDirectory, "profiles");

    /// <summary>
    /// 确保数据根目录及浏览器资料目录均已在磁盘上创建。
    /// </summary>
    public void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ProfilesDirectory);
    }
}
