namespace IslesBrowser.Core.Kernel;

/// <summary>
/// Isles Browser Chromium 内核识别的命令行开关与退出码常量。
/// 指纹配置 JSON 与 32 字节加密密钥均通过匿名管道传入，不落盘且不出现在进程命令行中。
/// </summary>
public static class KernelSwitches
{
    /// <summary>
    /// Windows 下传入指纹配置匿名管道句柄的开关名（由 Fury 补丁 0001 定义）。
    /// </summary>
    public const string FingerprintHandle = "--fury-fp-file-handle";

    /// <summary>
    /// Windows 下传入 32 字节 os_crypt 密钥匿名管道句柄的开关名（由 Fury 补丁 0110 定义）。
    /// </summary>
    public const string OsCryptHandle = "--fury-oscrypt-file-handle";

    /// <summary>
    /// POSIX（Linux / macOS）下传入指纹配置匿名管道文件描述符的开关名（由 Fury 补丁 0001 定义）。
    /// </summary>
    public const string FingerprintFd = "--fury-fp-fd";

    /// <summary>
    /// POSIX（Linux / macOS）下传入 32 字节 os_crypt 密钥匿名管道文件描述符的开关名（由 Fury 补丁 0110 定义）。
    /// </summary>
    public const string OsCryptFd = "--fury-oscrypt-fd";

    /// <summary>
    /// 仅限本地开发调试使用的无指纹配置放行开关（由 <c>isles-0010</c> 定义）。
    /// </summary>
    public const string AllowUnconfiguredDevOnly = "--isles-allow-unconfigured";

    /// <summary>
    /// 当指纹配置缺失或未通过严格校验时内核主动拒绝启动的退出码（<c>isles-0010</c> / <c>isles-0019</c>）。
    /// </summary>
    public const int ConfigRejectedExitCode = 78;
}
