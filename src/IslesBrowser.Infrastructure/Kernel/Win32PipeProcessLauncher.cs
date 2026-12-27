using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using Microsoft.Win32.SafeHandles;

namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 通过 Windows 原生匿名管道与 <c>PROC_THREAD_ATTRIBUTE_HANDLE_LIST</c> 精确继承白名单拉起 Chromium 内核。
/// 指纹配置 JSON 与 32 字节 <c>os_crypt</c> 密钥全程仅在内存管道中流转，既不落盘也不出现在进程命令行参数中。
/// </summary>
public static partial class Win32PipeProcessLauncher
{
    private const uint HandleFlagInherit = 0x00000001;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const nint ProcThreadAttributeHandleList = 0x00020002;

    /// <summary>
    /// 创建两个匿名管道、写入指纹配置与加密密钥，并以最小继承句柄白名单启动目标内核进程。
    /// </summary>
    /// <param name="executablePath">
    /// 已验证的 <c>chrome.exe</c> 绝对路径。
    /// </param>
    /// <param name="userDataDirectory">
    /// 浏览器环境隔离资料目录（<c>--user-data-dir</c>）。
    /// </param>
    /// <param name="fingerprintJson">
    /// 已通过预检的严格指纹配置 JSON 文本。
    /// </param>
    /// <param name="osCryptKey">
    /// 32 字节环境 Cookie 加密密钥。
    /// </param>
    /// <param name="localSocks5Port">
    /// 可选本机 SOCKS5 中继端口；非空时注入 <c>--proxy-server</c>、回环放行 <c>--proxy-bypass-list</c> 与防 DNS 泄露的 <c>--host-resolver-rules</c>。
    /// </param>
    /// <param name="initialUrl">
    /// 可选初始打开的 HTTP/HTTPS 页面地址（如本地离线指纹自检页）。
    /// </param>
    /// <param name="remoteDebuggingPort">
    /// 可选本地回环 CDP 远程调试端口（<c>0</c> 表示自动分配空闲端口，<c>1..65535</c> 表示显式端口；为空时关闭远程调试）。
    /// </param>
    /// <param name="headless">
    /// 是否以无头模式（<c>--headless=new</c>）启动浏览器。
    /// </param>
    /// <returns>
    /// 已启动的 <see cref="Process"/> 对象（由调用方负责释放与生命周期管理）。
    /// </returns>
    public static Process StartWithPipes(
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

    /// <summary>
    /// 创建两个匿名管道、写入指纹配置与加密密钥，并以最小继承句柄白名单、多启动页 URL 及可选隔离扩展目录启动目标内核进程。
    /// </summary>
    /// <param name="executablePath">已验证的 <c>chrome.exe</c> 绝对路径。</param>
    /// <param name="userDataDirectory">浏览器环境隔离资料目录（<c>--user-data-dir</c>）。</param>
    /// <param name="fingerprintJson">已通过预检的严格指纹配置 JSON 文本。</param>
    /// <param name="osCryptKey">32 字节环境 Cookie 加密密钥。</param>
    /// <param name="localSocks5Port">可选本机 SOCKS5 中继端口。</param>
    /// <param name="startupUrls">可选有序绝对 <c>http(s)://</c> 启动页列表。</param>
    /// <param name="remoteDebuggingPort">可选本地回环 CDP 远程调试端口。</param>
    /// <param name="headless">是否以无头模式（<c>--headless=new</c>）启动浏览器。</param>
    /// <param name="extensionPaths">可选已校验的本地已解压扩展目录绝对路径列表。</param>
    /// <param name="agentStrictEgress">是否启用 Agent 严格出网命令行保护（禁用 QUIC 与回环旁路）。</param>
    /// <returns>已启动的 <see cref="Process"/> 对象。</returns>
    public static Process StartWithPipes(
        string executablePath,
        string userDataDirectory,
        string fingerprintJson,
        byte[] osCryptKey,
        int? localSocks5Port,
        IReadOnlyList<string>? startupUrls,
        int? remoteDebuggingPort = null,
        bool headless = false,
        IReadOnlyList<string>? extensionPaths = null,
        bool agentStrictEgress = false)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Win32 anonymous-pipe kernel launch is supported on Windows only.");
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
        var fpPipeBuffer = (uint)Math.Max(65536, fpBytes.Length + 4096);

        var sa = new SecurityAttributes
        {
            Length = Marshal.SizeOf<SecurityAttributes>(),
            SecurityDescriptor = nint.Zero,
            InheritHandle = 1,
        };

        if (!CreatePipe(out var fpReadRaw, out var fpWriteRaw, ref sa, fpPipeBuffer))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create fingerprint config anonymous pipe.");
        }

        using var fpRead = new SafeFileHandle(fpReadRaw, ownsHandle: true);
        using var fpWrite = new SafeFileHandle(fpWriteRaw, ownsHandle: true);

        if (!CreatePipe(out var keyReadRaw, out var keyWriteRaw, ref sa, 4096))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create os_crypt key anonymous pipe.");
        }

        using var keyRead = new SafeFileHandle(keyReadRaw, ownsHandle: true);
        using var keyWrite = new SafeFileHandle(keyWriteRaw, ownsHandle: true);

        // 写端绝不继承给子进程，否则父进程关闭写端后子进程仍持有写端引用，导致 ReadFile 永远阻塞不返回 EOF。
        if (!SetHandleInformation(fpWrite.DangerousGetHandle(), HandleFlagInherit, 0) ||
            !SetHandleInformation(keyWrite.DangerousGetHandle(), HandleFlagInherit, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to clear inherit flag on pipe write handles.");
        }

        // 先将完整载荷写入足额缓冲的匿名管道，再拉起子进程；随后父进程关闭写端，内核读完即收到 ERROR_BROKEN_PIPE (EOF)。
        WriteAllToPipe(fpWrite, fpBytes);
        WriteAllToPipe(keyWrite, osCryptKey);

        var fpHandleValue = unchecked((uint)fpRead.DangerousGetHandle().ToInt64());
        var keyHandleValue = unchecked((uint)keyRead.DangerousGetHandle().ToInt64());
        var commandLine = BuildCommandLine(
            executablePath,
            userDataDirectory,
            fpHandleValue,
            keyHandleValue,
            localSocks5Port,
            startupUrls,
            remoteDebuggingPort,
            headless,
            extensionPaths,
            agentStrictEgress);

        var process = SpawnWithExplicitHandles(
            executablePath,
            commandLine,
            Path.GetDirectoryName(executablePath),
            [fpRead.DangerousGetHandle(), keyRead.DangerousGetHandle()]);

        // 关闭父进程持有的读写句柄；子进程已继承两个读端，写端关闭后内核可立即读到完整配置与 EOF。
        fpWrite.Dispose();
        keyWrite.Dispose();
        fpRead.Dispose();
        keyRead.Dispose();

        return process;
    }

    /// <summary>
    /// 组装启动 Chromium 内核所需的完整命令行参数（不含任何敏感指纹内容或代理明文凭据）。
    /// </summary>
    /// <param name="executablePath">
    /// 内核可执行文件路径。
    /// </param>
    /// <param name="userDataDirectory">
    /// 隔离资料目录路径。
    /// </param>
    /// <param name="fpHandleValue">
    /// 继承给子进程的指纹配置管道读端句柄数值。
    /// </param>
    /// <param name="keyHandleValue">
    /// 继承给子进程的 32 字节密钥管道读端句柄数值。
    /// </param>
    /// <param name="localSocks5Port">
    /// 可选本机 SOCKS5 中继端口。
    /// </param>
    /// <param name="initialUrl">
    /// 可选初始打开的 HTTP/HTTPS 页面地址（非合法 HTTP/HTTPS URL 时抛出 <see cref="ArgumentException"/> 以防止命令行开关注入）。
    /// </param>
    /// <param name="remoteDebuggingPort">
    /// 可选受控本地回环 CDP 调试端口（仅允许 <c>0..65535</c>，并始终强制配合 <c>--remote-debugging-address=127.0.0.1</c>）。
    /// </param>
    /// <param name="headless">
    /// 是否以无头模式（<c>--headless=new</c>）启动。
    /// </param>
    /// <returns>
    /// 转义后的完整 Windows 命令行字符串。
    /// </returns>
    public static string BuildCommandLine(
        string executablePath,
        string userDataDirectory,
        uint fpHandleValue,
        uint keyHandleValue,
        int? localSocks5Port,
        string? initialUrl = null,
        int? remoteDebuggingPort = null,
        bool headless = false) =>
        BuildCommandLine(
            executablePath,
            userDataDirectory,
            fpHandleValue,
            keyHandleValue,
            localSocks5Port,
            string.IsNullOrWhiteSpace(initialUrl) ? null : [initialUrl],
            remoteDebuggingPort,
            headless);

    /// <summary>
    /// 组装启动 Chromium 内核所需的完整命令行参数（支持多条已校验的绝对 <c>http(s)://</c> 启动页 URL 与隔离本地扩展目录）。
    /// </summary>
    /// <param name="executablePath">内核可执行文件路径。</param>
    /// <param name="userDataDirectory">隔离资料目录路径。</param>
    /// <param name="fpHandleValue">指纹配置管道读端句柄数值。</param>
    /// <param name="keyHandleValue">32 字节密钥管道读端句柄数值。</param>
    /// <param name="localSocks5Port">可选本机 SOCKS5 中继端口。</param>
    /// <param name="startupUrls">可选有序绝对 <c>http(s)://</c> 启动页列表。</param>
    /// <param name="remoteDebuggingPort">可选受控本地回环 CDP 调试端口。</param>
    /// <param name="headless">是否以无头模式启动。</param>
    /// <param name="extensionPaths">可选已通过防注入校验的本地已解压扩展目录绝对路径列表。</param>
    /// <param name="agentStrictEgress">是否启用 Agent 严格出网保护（禁用 QUIC 并用 <c>&lt;-loopback&gt;</c> 禁止回环直连绕过）。</param>
    /// <returns>转义后的完整 Windows 命令行字符串。</returns>
    public static string BuildCommandLine(
        string executablePath,
        string userDataDirectory,
        uint fpHandleValue,
        uint keyHandleValue,
        int? localSocks5Port,
        IReadOnlyList<string>? startupUrls,
        int? remoteDebuggingPort = null,
        bool headless = false,
        IReadOnlyList<string>? extensionPaths = null,
        bool agentStrictEgress = false)
    {
        if (remoteDebuggingPort.HasValue && (remoteDebuggingPort.Value < 0 || remoteDebuggingPort.Value > 65535))
        {
            throw new ArgumentOutOfRangeException(
                nameof(remoteDebuggingPort),
                remoteDebuggingPort.Value,
                "Remote debugging port must be between 0 and 65535.");
        }

        var args = new List<string>
        {
            QuoteArg(executablePath),
            QuoteArg($"--user-data-dir={userDataDirectory}"),
            $"{KernelSwitches.FingerprintHandle}={fpHandleValue.ToString(CultureInfo.InvariantCulture)}",
            $"{KernelSwitches.OsCryptHandle}={keyHandleValue.ToString(CultureInfo.InvariantCulture)}",
            "--no-first-run",
            "--no-default-browser-check",
        };

        if (localSocks5Port.HasValue)
        {
            args.Add($"--proxy-server=socks5://127.0.0.1:{localSocks5Port.Value.ToString(CultureInfo.InvariantCulture)}");
            args.Add(QuoteArg(agentStrictEgress ? "--proxy-bypass-list=<-loopback>" : "--proxy-bypass-list=127.0.0.1;localhost"));
            args.Add(QuoteArg("--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1"));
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
            args.Add(QuoteArg($"--disable-extensions-except={joined}"));
            args.Add(QuoteArg($"--load-extension={joined}"));
        }

        var validatedUrls = ProfileStartupValidator.NormalizeStartupUrls(startupUrls);
        if (validatedUrls is not null)
        {
            foreach (var rawUrl in validatedUrls)
            {
                var parsed = new Uri(rawUrl, UriKind.Absolute);
                args.Add(QuoteArg(parsed.AbsoluteUri));
            }
        }

        return string.Join(' ', args);
    }

    /// <summary>
    /// 将字节数组全部写入匿名管道写端。
    /// </summary>
    /// <param name="writeHandle">
    /// 匿名管道写端句柄。
    /// </param>
    /// <param name="payload">
    /// 待写入字节数据。
    /// </param>
    private static unsafe void WriteAllToPipe(SafeFileHandle writeHandle, byte[] payload)
    {
        var offset = 0;
        fixed (byte* basePtr = payload)
        {
            while (offset < payload.Length)
            {
                if (!WriteFile(
                    writeHandle.DangerousGetHandle(),
                    basePtr + offset,
                    (uint)(payload.Length - offset),
                    out var written,
                    nint.Zero))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to write payload to anonymous pipe.");
                }

                if (written == 0)
                {
                    throw new IOException("WriteFile wrote 0 bytes to anonymous pipe.");
                }

                offset += (int)written;
            }
        }
    }

    /// <summary>
    /// 使用 <c>PROC_THREAD_ATTRIBUTE_HANDLE_LIST</c> 仅向子进程继承指定句柄列表并创建进程。
    /// </summary>
    /// <param name="applicationName">
    /// 目标可执行文件路径。
    /// </param>
    /// <param name="commandLine">
    /// 完整命令行字符串。
    /// </param>
    /// <param name="workingDirectory">
    /// 子进程工作目录。
    /// </param>
    /// <param name="inheritableHandles">
    /// 允许继承给子进程的句柄白名单。
    /// </param>
    /// <returns>
    /// 新建子进程的托管 <see cref="Process"/> 对象（在关闭原始内核进程句柄前获取，避免极短命进程丢退出码）。
    /// </returns>
    private static unsafe Process SpawnWithExplicitHandles(
        string applicationName,
        string commandLine,
        string? workingDirectory,
        nint[] inheritableHandles)
    {
        nuint listSize = 0;
        InitializeProcThreadAttributeList(nint.Zero, 1, 0, ref listSize);

        var attrList = Marshal.AllocHGlobal((nint)listSize);
        var handleArrayPtr = Marshal.AllocHGlobal(Marshal.SizeOf<nint>() * inheritableHandles.Length);
        var attrInitialized = false;

        try
        {
            for (var i = 0; i < inheritableHandles.Length; i++)
            {
                Marshal.WriteIntPtr(handleArrayPtr, i * Marshal.SizeOf<nint>(), inheritableHandles[i]);
            }

            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref listSize))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "InitializeProcThreadAttributeList failed.");
            }

            attrInitialized = true;

            if (!UpdateProcThreadAttribute(
                attrList,
                0,
                ProcThreadAttributeHandleList,
                handleArrayPtr,
                (nuint)(Marshal.SizeOf<nint>() * inheritableHandles.Length),
                nint.Zero,
                nint.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateProcThreadAttribute(HANDLE_LIST) failed.");
            }

            var startupInfo = new StartupInfoEx
            {
                StartupInfo = new StartupInfo { Size = Marshal.SizeOf<StartupInfoEx>() },
                AttributeList = attrList,
            };

            // CreateProcessW 可能会原地修改 lpCommandLine 缓冲区，须传入独立可写 UTF-16 字符数组（含结尾 '\0'）。
            var cmdChars = new char[commandLine.Length + 1];
            commandLine.CopyTo(0, cmdChars, 0, commandLine.Length);

            fixed (char* cmdPtr = cmdChars)
            {
                if (!CreateProcessW(
                    applicationName,
                    cmdPtr,
                    nint.Zero,
                    nint.Zero,
                    inheritHandles: true,
                    ExtendedStartupInfoPresent,
                    nint.Zero,
                    workingDirectory,
                    ref startupInfo,
                    out var procInfo))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), $"CreateProcessW failed for '{applicationName}'.");
                }

                try
                {
                    var process = Process.GetProcessById((int)procInfo.ProcessId);

                    // Process 默认按需打开句柄：须趁原始句柄仍阻止 PID 被复用时取得自己的句柄，否则之后可能指向无关进程。
                    _ = process.SafeHandle;
                    return process;
                }
                finally
                {
                    CloseHandle(procInfo.ThreadHandle);
                    CloseHandle(procInfo.ProcessHandle);
                }
            }
        }
        finally
        {
            if (attrInitialized)
            {
                DeleteProcThreadAttributeList(attrList);
            }

            Marshal.FreeHGlobal(handleArrayPtr);
            Marshal.FreeHGlobal(attrList);
        }
    }

    /// <summary>
    /// 按 Windows <c>CommandLineToArgvW</c> 规则安全转义包含空格、双引号或尾部反斜杠的命令行参数。
    /// </summary>
    /// <param name="arg">
    /// 原始参数文本。
    /// </param>
    /// <returns>
    /// 转义后的命令行参数片段。
    /// </returns>
    public static string EscapeWindowsArg(string arg)
    {
        ArgumentNullException.ThrowIfNull(arg);
        if (arg.Length == 0)
        {
            return "\"\"";
        }

        if (!arg.Any(c => char.IsWhiteSpace(c) || c == '"'))
        {
            return arg;
        }

        var sb = new StringBuilder(arg.Length + 8);
        sb.Append('"');

        var backslashes = 0;
        foreach (var ch in arg)
        {
            if (ch == '\\')
            {
                backslashes++;
            }
            else if (ch == '"')
            {
                sb.Append('\\', (backslashes * 2) + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }

                sb.Append(ch);
            }
        }

        if (backslashes > 0)
        {
            sb.Append('\\', backslashes * 2);
        }

        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>
    /// 按 Windows 命令行解析规则安全包裹参数（委托给 <see cref="EscapeWindowsArg"/>）。
    /// </summary>
    /// <param name="arg">
    /// 原始参数文本。
    /// </param>
    /// <returns>
    /// 转义后的命令行参数片段。
    /// </returns>
    private static string QuoteArg(string arg) => EscapeWindowsArg(arg);

    /// <summary>
    /// 调用 Win32 <c>CreatePipe</c> 创建单向匿名管道。
    /// </summary>
    /// <param name="readPipe">输出的读端句柄。</param>
    /// <param name="writePipe">输出的写端句柄。</param>
    /// <param name="pipeAttributes">句柄继承安全属性。</param>
    /// <param name="size">建议管道缓冲区字节数。</param>
    /// <returns>调用成功返回 <see langword="true"/>。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreatePipe(out nint readPipe, out nint writePipe, ref SecurityAttributes pipeAttributes, uint size);

    /// <summary>
    /// 调用 Win32 <c>SetHandleInformation</c> 修改内核句柄继承标志。
    /// </summary>
    /// <param name="handle">目标内核句柄。</param>
    /// <param name="mask">修改位掩码。</param>
    /// <param name="flags">新标志值。</param>
    /// <returns>调用成功返回 <see langword="true"/>。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetHandleInformation(nint handle, uint mask, uint flags);

    /// <summary>
    /// 调用 Win32 <c>WriteFile</c> 向匿名管道写端同步写入字节缓冲区。
    /// </summary>
    /// <param name="fileHandle">管道写端句柄。</param>
    /// <param name="buffer">源内存指针。</param>
    /// <param name="bytesToWrite">待写入字节数。</param>
    /// <param name="bytesWritten">实际写入字节数。</param>
    /// <param name="overlapped">重叠 I/O 结构指针（同步写入时为 0）。</param>
    /// <returns>调用成功返回 <see langword="true"/>。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool WriteFile(nint fileHandle, byte* buffer, uint bytesToWrite, out uint bytesWritten, nint overlapped);

    /// <summary>
    /// 调用 Win32 <c>InitializeProcThreadAttributeList</c> 计算或初始化进程启动属性列表。
    /// </summary>
    /// <param name="attributeList">属性列表缓冲区指针。</param>
    /// <param name="attributeCount">属性条目数。</param>
    /// <param name="flags">保留标志（固定为 0）。</param>
    /// <param name="size">输入/输出缓冲区字节长度。</param>
    /// <returns>调用成功返回 <see langword="true"/>。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(nint attributeList, int attributeCount, int flags, ref nuint size);

    /// <summary>
    /// 调用 Win32 <c>UpdateProcThreadAttribute</c> 向属性列表写入精确句柄继承白名单。
    /// </summary>
    /// <param name="attributeList">属性列表指针。</param>
    /// <param name="flags">保留标志（固定为 0）。</param>
    /// <param name="attribute">属性常量标识符。</param>
    /// <param name="value">属性值缓冲区指针。</param>
    /// <param name="size">属性值字节长度。</param>
    /// <param name="previousValue">保留参数（固定为 0）。</param>
    /// <param name="returnSize">保留参数（固定为 0）。</param>
    /// <returns>调用成功返回 <see langword="true"/>。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateProcThreadAttribute(
        nint attributeList,
        uint flags,
        nint attribute,
        nint value,
        nuint size,
        nint previousValue,
        nint returnSize);

    /// <summary>
    /// 调用 Win32 <c>DeleteProcThreadAttributeList</c> 释放进程启动属性列表内部状态。
    /// </summary>
    /// <param name="attributeList">已初始化的属性列表指针。</param>
    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(nint attributeList);

    /// <summary>
    /// 调用 Win32 <c>CreateProcessW</c> 以扩展启动信息创建子进程。
    /// </summary>
    /// <param name="applicationName">可执行文件完整路径。</param>
    /// <param name="commandLine">可写 UTF-16 命令行缓冲区指针。</param>
    /// <param name="processAttributes">进程安全属性指针。</param>
    /// <param name="threadAttributes">主线程安全属性指针。</param>
    /// <param name="inheritHandles">是否启用句柄继承。</param>
    /// <param name="creationFlags">进程创建标志位。</param>
    /// <param name="environment">环境变量块指针。</param>
    /// <param name="currentDirectory">子进程工作目录。</param>
    /// <param name="startupInfo">包含句柄白名单的扩展启动结构体。</param>
    /// <param name="processInformation">输出的新进程信息结构体。</param>
    /// <returns>创建成功返回 <see langword="true"/>。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CreateProcessW(
        string? applicationName,
        char* commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        nint environment,
        string? currentDirectory,
        ref StartupInfoEx startupInfo,
        out ProcessInformation processInformation);

    /// <summary>
    /// 调用 Win32 <c>CloseHandle</c> 关闭操作系统内核句柄。
    /// </summary>
    /// <param name="handle">待关闭的句柄。</param>
    /// <returns>关闭成功返回 <see langword="true"/>。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    /// <summary>
    /// 对应 Win32 <c>SECURITY_ATTRIBUTES</c> 结构。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        /// <summary>结构体字节大小。</summary>
        public int Length;

        /// <summary>安全描述符指针。</summary>
        public nint SecurityDescriptor;

        /// <summary>新建句柄是否允许被子进程继承（非 0 表示允许）。</summary>
        public int InheritHandle;
    }

    /// <summary>
    /// 对应 Win32 <c>STARTUPINFOW</c> 结构。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        /// <summary>结构体字节大小。</summary>
        public int Size;

        /// <summary>保留字段。</summary>
        public nint Reserved;

        /// <summary>桌面名称指针。</summary>
        public nint Desktop;

        /// <summary>控制台窗口标题指针。</summary>
        public nint Title;

        /// <summary>窗口初始 X 坐标。</summary>
        public int X;

        /// <summary>窗口初始 Y 坐标。</summary>
        public int Y;

        /// <summary>窗口初始宽度。</summary>
        public int XSize;

        /// <summary>窗口初始高度。</summary>
        public int YSize;

        /// <summary>控制台缓冲区列数。</summary>
        public int XCountChars;

        /// <summary>控制台缓冲区行数。</summary>
        public int YCountChars;

        /// <summary>控制台填充属性。</summary>
        public int FillAttribute;

        /// <summary>生效字段标志位。</summary>
        public int Flags;

        /// <summary>窗口显示方式。</summary>
        public short ShowWindow;

        /// <summary>保留字段 2。</summary>
        public short Reserved2;

        /// <summary>保留指针 2。</summary>
        public nint Reserved3;

        /// <summary>标准输入句柄。</summary>
        public nint StdInput;

        /// <summary>标准输出句柄。</summary>
        public nint StdOutput;

        /// <summary>标准错误句柄。</summary>
        public nint StdError;
    }

    /// <summary>
    /// 对应 Win32 <c>STARTUPINFOEXW</c> 结构。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        /// <summary>基础启动信息。</summary>
        public StartupInfo StartupInfo;

        /// <summary>指向进程线程属性列表的指针。</summary>
        public nint AttributeList;
    }

    /// <summary>
    /// 对应 Win32 <c>PROCESS_INFORMATION</c> 结构。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        /// <summary>新建进程内核句柄。</summary>
        public nint ProcessHandle;

        /// <summary>新建主线程内核句柄。</summary>
        public nint ThreadHandle;

        /// <summary>新建进程 ID。</summary>
        public uint ProcessId;

        /// <summary>新建主线程 ID。</summary>
        public uint ThreadId;
    }
}
