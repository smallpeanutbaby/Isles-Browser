namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 跨平台匿名管道内核启动器分发器：Windows 委托至 <see cref="Win32KernelProcessLauncher"/>，
/// Linux 与 macOS 委托至 <see cref="PosixPipeProcessLauncher"/>。
/// </summary>
public sealed class PlatformKernelProcessLauncher : IKernelProcessLauncher
{
    private readonly IKernelProcessLauncher _inner = OperatingSystem.IsWindows()
        ? new Win32KernelProcessLauncher()
        : new PosixPipeProcessLauncher();

    /// <inheritdoc />
    public IKernelProcess StartWithPipes(
        string executablePath,
        string userDataDirectory,
        string fingerprintJson,
        byte[] osCryptKey,
        int? localSocks5Port,
        string? initialUrl = null,
        int? remoteDebuggingPort = null,
        bool headless = false) =>
        _inner.StartWithPipes(
            executablePath,
            userDataDirectory,
            fingerprintJson,
            osCryptKey,
            localSocks5Port,
            initialUrl,
            remoteDebuggingPort,
            headless);

    /// <inheritdoc />
    public IKernelProcess StartWithPipes(
        string executablePath,
        string userDataDirectory,
        string fingerprintJson,
        byte[] osCryptKey,
        int? localSocks5Port,
        IReadOnlyList<string>? startupUrls,
        int? remoteDebuggingPort = null,
        bool headless = false) =>
        _inner.StartWithPipes(
            executablePath,
            userDataDirectory,
            fingerprintJson,
            osCryptKey,
            localSocks5Port,
            startupUrls,
            remoteDebuggingPort,
            headless);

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
        IReadOnlyList<string>? extensionPaths) =>
        _inner.StartWithPipes(
            executablePath,
            userDataDirectory,
            fingerprintJson,
            osCryptKey,
            localSocks5Port,
            startupUrls,
            remoteDebuggingPort,
            headless,
            extensionPaths);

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
        bool agentStrictEgress) =>
        _inner.StartWithPipes(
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
}
