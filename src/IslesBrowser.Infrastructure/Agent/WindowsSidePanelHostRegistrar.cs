using System.Security;
using IslesBrowser.Core.Agent;
using IslesBrowser.Infrastructure.Storage;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// Windows 当前用户（HKCU）Native Messaging 宿主显式 Opt-In 注册器实现。
/// 严格解析同级真实 <c>isles.exe</c> 可执行文件（绝不生成 <c>.cmd</c> 包装脚本），失败按 Fail-Closed 返回明确错误。
/// </summary>
public sealed class WindowsSidePanelHostRegistrar : ISidePanelHostRegistrar
{
    private readonly AppPaths _paths;
    private readonly string? _cliExeOverride;
    private readonly Action<string> _registerAction;
    private readonly Action _unregisterAction;
    private readonly Func<string, bool> _isRegisteredCheck;

    /// <summary>初始化 Side Panel Native Messaging 宿主注册器。</summary>
    /// <param name="paths">应用存储路径。</param>
    /// <param name="cliExeOverride">可选 <c>isles.exe</c> 绝对路径覆盖（测试用）。</param>
    /// <param name="registerAction">可选注册表写入动作覆盖（测试用，避免污染宿主机 HKCU）。</param>
    /// <param name="unregisterAction">可选注册表清理动作覆盖（测试用）。</param>
    /// <param name="isRegisteredCheck">可选注册表检查覆盖，参数为清单路径（测试用）。</param>
    public WindowsSidePanelHostRegistrar(
        AppPaths paths,
        string? cliExeOverride = null,
        Action<string>? registerAction = null,
        Action? unregisterAction = null,
        Func<string, bool>? isRegisteredCheck = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _cliExeOverride = cliExeOverride;
        _registerAction = registerAction ?? NativeMessagingHostRegistrar.RegisterCurrentUserWindowsHosts;
        _unregisterAction = unregisterAction ?? NativeMessagingHostRegistrar.UnregisterCurrentUserWindowsHosts;
        _isRegisteredCheck = isRegisteredCheck ?? NativeMessagingHostRegistrar.AreCurrentUserWindowsHostsRegistered;
    }

    /// <inheritdoc />
    public bool TryEnsureRegistered(out string? errorMessage)
    {
        try
        {
            var exePath = ResolveIslesCliExecutable();
            if (string.IsNullOrWhiteSpace(exePath))
            {
                errorMessage = "Unable to locate sibling 'isles.exe' native host executable; Side Panel remains disabled (fail-closed).";
                return false;
            }

            var manifestPath = NativeMessagingHostRegistrar.WriteHostManifestFiles(_paths, exePath);
            _registerAction(manifestPath);
            errorMessage = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            errorMessage = $"Failed to register Side Panel Native Messaging host: {ex.Message}";
            return false;
        }
    }

    /// <inheritdoc />
    public bool IsRegistered()
    {
        try
        {
            var manifestPath = NativeMessagingHostRegistrar.GetHostManifestPath(_paths);
            return File.Exists(manifestPath) && _isRegisteredCheck(manifestPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void Unregister()
    {
        try
        {
            _unregisterAction();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>定位与当前桌面端同级的真实 <c>isles.exe</c> 可执行文件。</summary>
    /// <returns>真实可执行文件绝对路径或 <see langword="null"/>。</returns>
    private string? ResolveIslesCliExecutable()
    {
        if (!string.IsNullOrWhiteSpace(_cliExeOverride))
        {
            return File.Exists(_cliExeOverride) ? Path.GetFullPath(_cliExeOverride) : null;
        }

        var exeName = OperatingSystem.IsWindows() ? "isles.exe" : "isles";
        var sibling = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(sibling))
        {
            return Path.GetFullPath(sibling);
        }

        // 开发调试目录回退定位相邻 CLI 构建输出（src/IslesBrowser.Cli/bin/<Config>/net10.0/isles.exe）。
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir is not null; i++)
        {
            var relRelease = Path.Combine(dir.FullName, "src", "IslesBrowser.Cli", "bin", "Release", "net10.0", exeName);
            if (File.Exists(relRelease))
            {
                return Path.GetFullPath(relRelease);
            }

            var relDebug = Path.Combine(dir.FullName, "src", "IslesBrowser.Cli", "bin", "Debug", "net10.0", exeName);
            if (File.Exists(relDebug))
            {
                return Path.GetFullPath(relDebug);
            }

            dir = dir.Parent;
        }

        return null;
    }
}
