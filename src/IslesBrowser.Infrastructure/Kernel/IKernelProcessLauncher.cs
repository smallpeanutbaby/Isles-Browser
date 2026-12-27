namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 匿名管道内核进程启动器抽象接口（隔离 Win32 <c>CreateProcessW</c> 调用以支持会话管理器单元测试）。
/// </summary>
public interface IKernelProcessLauncher
{
    /// <summary>
    /// 通过匿名管道向内核注入指纹配置 JSON 与 32 字节密钥并启动隔离浏览器进程。
    /// </summary>
    /// <param name="executablePath">
    /// 已验证的 <c>chrome.exe</c> 绝对路径。
    /// </param>
    /// <param name="userDataDirectory">
    /// 环境隔离资料目录。
    /// </param>
    /// <param name="fingerprintJson">
    /// 已通过预检的指纹人格 JSON 文本。
    /// </param>
    /// <param name="osCryptKey">
    /// 32 字节环境 Cookie 加密密钥。
    /// </param>
    /// <param name="localSocks5Port">
    /// 可选本机 SOCKS5 中继端口。
    /// </param>
    /// <param name="initialUrl">
    /// 可选初始打开的 HTTP/HTTPS 页面地址。
    /// </param>
    /// <param name="remoteDebuggingPort">
    /// 可选本地回环 CDP 调试端口（<c>0</c> 表示由 Chromium 自动分配空闲端口，<c>1..65535</c> 表示显式端口；为空时关闭远程调试）。
    /// </param>
    /// <param name="headless">
    /// 是否以无头模式（<c>--headless=new</c>）启动浏览器。
    /// </param>
    /// <returns>
    /// 已启动的受管进程抽象句柄。
    /// </returns>
    IKernelProcess StartWithPipes(
        string executablePath,
        string userDataDirectory,
        string fingerprintJson,
        byte[] osCryptKey,
        int? localSocks5Port,
        string? initialUrl = null,
        int? remoteDebuggingPort = null,
        bool headless = false);

    /// <summary>
    /// 支持一次性打开多个默认启动页 URL 的管道启动重载；未重写该方法的实现自动兼容回退至首个 URL。
    /// </summary>
    /// <param name="executablePath">已验证的内核可执行文件路径。</param>
    /// <param name="userDataDirectory">环境隔离资料目录。</param>
    /// <param name="fingerprintJson">已通过预检的指纹人格 JSON 文本。</param>
    /// <param name="osCryptKey">32 字节环境 Cookie 加密密钥。</param>
    /// <param name="localSocks5Port">可选本机 SOCKS5 中继端口。</param>
    /// <param name="startupUrls">有序且均已校验的绝对 <c>http(s)://</c> 启动页列表。</param>
    /// <param name="remoteDebuggingPort">可选本地回环 CDP 调试端口。</param>
    /// <param name="headless">是否以无头模式启动。</param>
    /// <returns>已启动的受管进程抽象句柄。</returns>
    IKernelProcess StartWithPipes(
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
            startupUrls is { Count: > 0 } ? startupUrls[0] : null,
            remoteDebuggingPort,
            headless);

    /// <summary>
    /// 支持一次性打开多条启动页并隔离挂载本地已解压扩展目录的管道启动重载；未重写时自动兼容回退至多启动页重载。
    /// </summary>
    /// <param name="executablePath">已验证的内核可执行文件路径。</param>
    /// <param name="userDataDirectory">环境隔离资料目录。</param>
    /// <param name="fingerprintJson">已通过预检的指纹人格 JSON 文本。</param>
    /// <param name="osCryptKey">32 字节环境 Cookie 加密密钥。</param>
    /// <param name="localSocks5Port">可选本机 SOCKS5 中继端口。</param>
    /// <param name="startupUrls">有序且均已校验的绝对 <c>http(s)://</c> 启动页列表。</param>
    /// <param name="remoteDebuggingPort">可选本地回环 CDP 调试端口。</param>
    /// <param name="headless">是否以无头模式启动。</param>
    /// <param name="extensionPaths">可选已通过 <c>manifest.json</c> 校验的本地已解压扩展目录列表。</param>
    /// <returns>已启动的受管进程抽象句柄。</returns>
    IKernelProcess StartWithPipes(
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
            headless);

    /// <summary>
    /// 支持 Agent 严格出网模式（禁用 QUIC 与回环旁路，全部经由本地 SOCKS5 闸门中继）的管道启动重载；
    /// 未重写时仅接受非严格模式，请求严格出网则直接失败，绝不静默降级。
    /// </summary>
    /// <param name="executablePath">已验证的内核可执行文件路径。</param>
    /// <param name="userDataDirectory">环境隔离资料目录。</param>
    /// <param name="fingerprintJson">已通过预检的指纹人格 JSON 文本。</param>
    /// <param name="osCryptKey">32 字节环境 Cookie 加密密钥。</param>
    /// <param name="localSocks5Port">可选本机 SOCKS5 中继端口。</param>
    /// <param name="startupUrls">有序且均已校验的绝对 <c>http(s)://</c> 启动页列表。</param>
    /// <param name="remoteDebuggingPort">可选本地回环 CDP 调试端口。</param>
    /// <param name="headless">是否以无头模式启动。</param>
    /// <param name="extensionPaths">可选已通过校验的本地已解压扩展目录列表。</param>
    /// <param name="agentStrictEgress">是否启用 Agent 严格出网命令行保护（禁用 QUIC 与回环旁路）。</param>
    /// <returns>已启动的受管进程抽象句柄。</returns>
    IKernelProcess StartWithPipes(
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
        agentStrictEgress
            ? throw new InvalidOperationException("This kernel launcher does not support strict agent egress.")
            : StartWithPipes(
                executablePath,
                userDataDirectory,
                fingerprintJson,
                osCryptKey,
                localSocks5Port,
                startupUrls,
                remoteDebuggingPort,
                headless,
                extensionPaths);
}
