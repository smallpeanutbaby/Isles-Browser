using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;

namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 面向 Linux / macOS 的 POSIX 匿名管道内核启动器：
/// 使用 <c>libc pipe()</c> 创建两条匿名管道，通过 <c>ioctl(FIOCLEX)</c> 禁止写端被子进程继承，
/// 将指纹人格 JSON 与 32 字节 <c>os_crypt</c> 密钥写入内存管道后经 <c>--fury-fp-fd</c> 与 <c>--fury-oscrypt-fd</c> 传递给 Chromium 内核，
/// 拉起后父进程立即关闭全部读写端描述符送达 EOF（零落盘、零命令行敏感泄露）。
/// </summary>
public sealed partial class PosixPipeProcessLauncher : IKernelProcessLauncher
{
    private static readonly Lock LaunchLock = new();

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
        StartWithPipes(
            executablePath,
            userDataDirectory,
            fingerprintJson,
            osCryptKey,
            localSocks5Port,
            string.IsNullOrWhiteSpace(initialUrl) ? null : [initialUrl],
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
        StartWithPipes(
            executablePath,
            userDataDirectory,
            fingerprintJson,
            osCryptKey,
            localSocks5Port,
            startupUrls,
            remoteDebuggingPort,
            headless,
            extensionPaths: null);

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
        StartWithPipes(
            executablePath,
            userDataDirectory,
            fingerprintJson,
            osCryptKey,
            localSocks5Port,
            startupUrls,
            remoteDebuggingPort,
            headless,
            extensionPaths,
            agentStrictEgress: false);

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
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("POSIX fd-pipe launcher is supported on Linux and macOS only.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(userDataDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprintJson);
        ArgumentNullException.ThrowIfNull(osCryptKey);
        if (osCryptKey.Length != 32)
        {
            throw new ArgumentException("os_crypt key must be exactly 32 bytes.", nameof(osCryptKey));
        }

        var fpBytes = Encoding.UTF8.GetBytes(fingerprintJson);

        // 读端在拉起子进程期间可被继承：并发启动必须互斥，否则一个环境的浏览器会拿到另一个环境的密钥管道。
        lock (LaunchLock)
        {
            CreatePipePair(out var fpReadFd, out var fpWriteFd);
            var keyReadFd = -1;
            var keyWriteFd = -1;
            try
            {
                CreatePipePair(out keyReadFd, out keyWriteFd);

                // 写端标记 FD_CLOEXEC 防止泄漏至子进程；读端清除 FD_CLOEXEC 允许子进程直接按 fd 读取。
                SetCloExec(fpWriteFd, enable: true);
                SetCloExec(keyWriteFd, enable: true);
                SetCloExec(fpReadFd, enable: false);
                SetCloExec(keyReadFd, enable: false);

                WriteAllToFd(fpWriteFd, fpBytes);
                WriteAllToFd(keyWriteFd, osCryptKey);

                // 提前关闭父进程写端：数据已驻留内核管道缓冲区，子进程读完后立即收到 EOF。
                SafeCloseFd(ref fpWriteFd);
                SafeCloseFd(ref keyWriteFd);

                var args = BuildArguments(
                    userDataDirectory,
                    fpReadFd,
                    keyReadFd,
                    localSocks5Port,
                    startupUrls,
                    remoteDebuggingPort,
                    headless,
                    extensionPaths,
                    agentStrictEgress);

                var psi = new ProcessStartInfo
                {
                    FileName = executablePath,
                    WorkingDirectory = Path.GetDirectoryName(executablePath) ?? string.Empty,
                    UseShellExecute = false,
                };
                foreach (var arg in args)
                {
                    psi.ArgumentList.Add(arg);
                }

                var process = Process.Start(psi)
                    ?? throw new InvalidOperationException($"Failed to start POSIX Chromium process '{executablePath}'.");
                return new SystemKernelProcess(process);
            }
            finally
            {
                SafeCloseFd(ref fpWriteFd);
                SafeCloseFd(ref keyWriteFd);
                SafeCloseFd(ref fpReadFd);
                SafeCloseFd(ref keyReadFd);
            }
        }
    }

    /// <summary>
    /// 构造 POSIX Chromium 启动参数数组（不含任何敏感指纹内容或代理明文凭据，可在任意平台上独立单测）。
    /// </summary>
    /// <param name="userDataDirectory">隔离资料目录。</param>
    /// <param name="fpReadFd">指纹管道读端文件描述符编号。</param>
    /// <param name="keyReadFd">32 字节密钥管道读端文件描述符编号。</param>
    /// <param name="localSocks5Port">可选本机回环 SOCKS5 中继端口。</param>
    /// <param name="startupUrls">可选有序绝对 <c>http(s)://</c> 启动页列表。</param>
    /// <param name="remoteDebuggingPort">可选受控本地回环 CDP 调试端口。</param>
    /// <param name="headless">是否启用无头模式。</param>
    /// <param name="extensionPaths">可选已校验的本地已解压扩展目录绝对路径列表。</param>
    /// <param name="agentStrictEgress">是否启用 Agent 严格出网保护（禁用 QUIC 并禁止回环旁路）。</param>
    /// <returns>按顺序排列的命令行参数列表。</returns>
    public static IReadOnlyList<string> BuildArguments(
        string userDataDirectory,
        int fpReadFd,
        int keyReadFd,
        int? localSocks5Port,
        IReadOnlyList<string>? startupUrls = null,
        int? remoteDebuggingPort = null,
        bool headless = false,
        IReadOnlyList<string>? extensionPaths = null,
        bool agentStrictEgress = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userDataDirectory);
        if (fpReadFd < 0 || keyReadFd < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(fpReadFd), "POSIX pipe file descriptors must be non-negative.");
        }

        if (remoteDebuggingPort.HasValue && (remoteDebuggingPort.Value < 0 || remoteDebuggingPort.Value > 65535))
        {
            throw new ArgumentOutOfRangeException(
                nameof(remoteDebuggingPort),
                remoteDebuggingPort.Value,
                "Remote debugging port must be between 0 and 65535.");
        }

        var args = new List<string>
        {
            $"--user-data-dir={userDataDirectory}",
            $"{KernelSwitches.FingerprintFd}={fpReadFd.ToString(CultureInfo.InvariantCulture)}",
            $"{KernelSwitches.OsCryptFd}={keyReadFd.ToString(CultureInfo.InvariantCulture)}",
            "--no-first-run",
            "--no-default-browser-check",
        };

        if (localSocks5Port.HasValue)
        {
            args.Add($"--proxy-server=socks5://127.0.0.1:{localSocks5Port.Value.ToString(CultureInfo.InvariantCulture)}");
            args.Add(agentStrictEgress ? "--proxy-bypass-list=<-loopback>" : "--proxy-bypass-list=127.0.0.1;localhost");
            args.Add("--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1");
        }

        if (agentStrictEgress)
        {
            args.Add("--disable-quic");
        }

        if (remoteDebuggingPort.HasValue)
        {
            args.Add("--remote-debugging-address=127.0.0.1");
            args.Add($"--remote-debugging-port={remoteDebuggingPort.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        if (headless)
        {
            args.Add("--headless=new");
        }

        var validatedExtensions = ProfileExtensionValidator.NormalizeExtensionPaths(extensionPaths);
        if (validatedExtensions is not null)
        {
            var joined = string.Join(',', validatedExtensions);
            args.Add($"--disable-extensions-except={joined}");
            args.Add($"--load-extension={joined}");
        }

        var validated = ProfileStartupValidator.NormalizeStartupUrls(startupUrls);
        if (validated is not null)
        {
            foreach (var rawUrl in validated)
            {
                args.Add(new Uri(rawUrl, UriKind.Absolute).AbsoluteUri);
            }
        }

        return args;
    }

    /// <summary>调用 POSIX <c>pipe(2)</c> 创建一对读写文件描述符。</summary>
    /// <param name="readFd">输出读端描述符。</param>
    /// <param name="writeFd">输出写端描述符。</param>
    private static unsafe void CreatePipePair(out int readFd, out int writeFd)
    {
        var fds = stackalloc int[2];
        if (PosixPipe(fds) != 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "POSIX pipe() failed.");
        }

        readFd = fds[0];
        writeFd = fds[1];
    }

    /// <summary>设置或清除指定文件描述符的 <c>FD_CLOEXEC</c> 标志。</summary>
    /// <param name="fd">目标描述符。</param>
    /// <param name="enable">是否启用关闭继承。</param>
    private static void SetCloExec(int fd, bool enable)
    {
        // fcntl 的标志值是可变参数，在 macOS arm64 上无法经 P/Invoke 正确传递；FIOCLEX / FIONCLEX 不带该参数。
        nuint request = OperatingSystem.IsMacOS()
            ? (enable ? 0x20006601u : 0x20006602u)
            : (enable ? 0x5451u : 0x5450u);
        if (PosixIoctl(fd, request) != 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"POSIX ioctl(FIOCLEX) failed for fd {fd}.");
        }
    }

    /// <summary>循环将全部字节写入 POSIX 管道写端。</summary>
    /// <param name="fd">写端文件描述符。</param>
    /// <param name="payload">待写入字节数组。</param>
    private static unsafe void WriteAllToFd(int fd, byte[] payload)
    {
        var offset = 0;
        fixed (byte* basePtr = payload)
        {
            while (offset < payload.Length)
            {
                var written = PosixWrite(fd, basePtr + offset, (nuint)(payload.Length - offset));
                if (written < 0)
                {
                    var err = Marshal.GetLastPInvokeError();
                    if (err == 4)
                    {
                        // EINTR: 重试写入
                        continue;
                    }

                    throw new Win32Exception(err, $"POSIX write() failed on fd {fd}.");
                }

                if (written == 0)
                {
                    throw new IOException("POSIX write() returned 0 bytes before completing pipe payload.");
                }

                offset += (int)written;
            }
        }
    }

    /// <summary>幂等关闭有效 POSIX 文件描述符。</summary>
    /// <param name="fd">描述符引用（关闭后置为 -1）。</param>
    private static void SafeCloseFd(ref int fd)
    {
        if (fd >= 0)
        {
            _ = PosixClose(fd);
            fd = -1;
        }
    }

    /// <summary>POSIX <c>pipe(2)</c> 创建匿名管道。</summary>
    /// <param name="pipefd">双整数数组指针。</param>
    /// <returns>成功返回 0。</returns>
    [LibraryImport("libc", EntryPoint = "pipe", SetLastError = true)]
    private static unsafe partial int PosixPipe(int* pipefd);

    /// <summary>POSIX <c>ioctl(2)</c> 设置描述符标志位。</summary>
    /// <param name="fd">文件描述符。</param>
    /// <param name="request">不带附加参数的控制命令。</param>
    /// <returns>成功返回 0。</returns>
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int PosixIoctl(int fd, nuint request);

    /// <summary>POSIX <c>write(2)</c> 写入字节流。</summary>
    /// <param name="fd">目标描述符。</param>
    /// <param name="buf">缓冲区指针。</param>
    /// <param name="count">字节长度。</param>
    /// <returns>实际写入字节数。</returns>
    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static unsafe partial nint PosixWrite(int fd, byte* buf, nuint count);

    /// <summary>POSIX <c>close(2)</c> 关闭文件描述符。</summary>
    /// <param name="fd">目标描述符。</param>
    /// <returns>成功返回 0。</returns>
    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int PosixClose(int fd);
}
