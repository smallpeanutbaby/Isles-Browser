namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 基于 <see cref="Win32PipeProcessLauncher"/> 的默认 Windows 匿名管道内核启动器实现。
/// </summary>
public sealed class Win32KernelProcessLauncher : IKernelProcessLauncher
{
    /// <inheritdoc />
    public IKernelProcess StartWithPipes(
        string executablePath,
        string userDataDirectory,
        string fingerprintJson,
        byte[] osCryptKey,
        int? localSocks5Port,
        string? initialUrl = null,
        int? remoteDebuggingPort = null,
        bool headless = false)
    {
        var process = Win32PipeProcessLauncher.StartWithPipes(
            executablePath,
            userDataDirectory,
            fingerprintJson,
            osCryptKey,
            localSocks5Port,
            initialUrl,
            remoteDebuggingPort,
            headless);
        return new SystemKernelProcess(process);
    }

    /// <inheritdoc />
    public IKernelProcess StartWithPipes(
        string executablePath,
        string userDataDirectory,
        string fingerprintJson,
        byte[] osCryptKey,
        int? localSocks5Port,
        IReadOnlyList<string>? startupUrls,
        int? remoteDebuggingPort = null,
        bool headless = false)
    {
        var process = Win32PipeProcessLauncher.StartWithPipes(
            executablePath,
            userDataDirectory,
            fingerprintJson,
            osCryptKey,
            localSocks5Port,
            startupUrls,
            remoteDebuggingPort,
            headless);
        return new SystemKernelProcess(process);
    }

    /// <inheritdoc />
    public IKernelProcess StartWithPipes(
        string executablePath,
        string userDataDirectory,
        string fingerprintJson,
        byte[] osCryptKey,
        int? localSocks5Port,
        IReadOnlyList<string>? startupUrls,
        int? remoteDebuggingPort,
        bool headless,
        IReadOnlyList<string>? extensionPaths)
    {
        var process = Win32PipeProcessLauncher.StartWithPipes(
            executablePath,
            userDataDirectory,
            fingerprintJson,
            osCryptKey,
            localSocks5Port,
            startupUrls,
            remoteDebuggingPort,
            headless,
            extensionPaths);
        return new SystemKernelProcess(process);
    }

    /// <inheritdoc />
    public IKernelProcess StartWithPipes(
        string executablePath,
        string userDataDirectory,
        string fingerprintJson,
        byte[] osCryptKey,
        int? localSocks5Port,
        IReadOnlyList<string>? startupUrls,
        int? remoteDebuggingPort,
        bool headless,
        IReadOnlyList<string>? extensionPaths,
        bool agentStrictEgress)
    {
        var process = Win32PipeProcessLauncher.StartWithPipes(
            executablePath,
            userDataDirectory,
            fingerprintJson,
            osCryptKey,
            localSocks5Port,
            startupUrls,
            remoteDebuggingPort,
            headless,
            extensionPaths,
            agentStrictEgress);
        return new SystemKernelProcess(process);
    }
}
