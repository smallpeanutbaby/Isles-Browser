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
}
