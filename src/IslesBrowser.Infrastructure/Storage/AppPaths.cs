using IslesBrowser.Core.Storage;

namespace IslesBrowser.Infrastructure.Storage;

/// <summary>
/// 跨平台计算并创建本机客户端数据目录、SQLite 数据库、配置文件、日志目录、锁目录与浏览器资料目录路径：
/// <list type="bullet">
/// <item><description>Windows：<c>%LOCALAPPDATA%\IslesBrowser</c></description></item>
/// <item><description>macOS：<c>~/Library/Application Support/IslesBrowser</c></description></item>
/// <item><description>Linux：<c>$XDG_DATA_HOME/isles-browser</c>（回退 <c>~/.local/share/isles-browser</c>）</description></item>
/// </list>
/// </summary>
public sealed class AppPaths : IAppStoragePaths
{
    /// <summary>
    /// 初始化路径解析器。
    /// </summary>
    /// <param name="dataDirectoryOverride">
    /// 可选自定义数据根目录（供测试或便携模式覆盖各操作系统默认数据目录）。
    /// </param>
    public AppPaths(string? dataDirectoryOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(dataDirectoryOverride))
        {
            DataDirectory = Path.GetFullPath(dataDirectoryOverride);
        }
        else
        {
            DataDirectory = ResolveDefaultDataDirectory(
                isWindows: OperatingSystem.IsWindows(),
                isMacOs: OperatingSystem.IsMacOS(),
                envReader: Environment.GetEnvironmentVariable,
                localAppDataDir: Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                userProfileDir: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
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

    /// <summary>
    /// 获取 POSIX 平台本机主加密密钥文件（<c>.isles-master.key</c>，权限 <c>0600</c>）的绝对路径。
    /// </summary>
    public string MasterKeyPath => Path.Combine(DataDirectory, ".isles-master.key");

    /// <summary>
    /// 获取 POSIX 平台主口令派生盐文件（<c>.isles-master.salt</c>，权限 <c>0600</c>）的绝对路径。
    /// </summary>
    public string MasterSaltPath => Path.Combine(DataDirectory, ".isles-master.salt");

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

    /// <summary>
    /// 按目标操作系统规范解析默认数据根目录（独立可单测，支持在任意宿主平台上验证 Windows/macOS/Linux 路径规则）。
    /// </summary>
    /// <param name="isWindows">是否为 Windows 平台。</param>
    /// <param name="isMacOs">是否为 macOS 平台。</param>
    /// <param name="envReader">环境变量读取委托。</param>
    /// <param name="localAppDataDir">系统 <c>LocalApplicationData</c> 路径。</param>
    /// <param name="userProfileDir">系统用户主目录路径。</param>
    /// <returns>默认数据目录路径。</returns>
    public static string ResolveDefaultDataDirectory(
        bool isWindows,
        bool isMacOs,
        Func<string, string?> envReader,
        string localAppDataDir,
        string userProfileDir)
    {
        ArgumentNullException.ThrowIfNull(envReader);

        if (isWindows)
        {
            return Path.Combine(localAppDataDir, "IslesBrowser");
        }

        if (isMacOs)
        {
            var home = !string.IsNullOrWhiteSpace(userProfileDir) ? userProfileDir : (envReader("HOME") ?? ".");
            return Path.Combine(home, "Library", "Application Support", "IslesBrowser");
        }

        // Linux / BSD：遵循 XDG Base Directory 规范。
        var xdgDataHome = envReader("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdgDataHome))
        {
            return Path.Combine(xdgDataHome.Trim(), "isles-browser");
        }

        var linuxHome = !string.IsNullOrWhiteSpace(userProfileDir) ? userProfileDir : (envReader("HOME") ?? ".");
        return Path.Combine(linuxHome, ".local", "share", "isles-browser");
    }
}
