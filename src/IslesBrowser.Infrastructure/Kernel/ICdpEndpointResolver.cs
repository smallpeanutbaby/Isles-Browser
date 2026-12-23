namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 本地回环 CDP 调试端点发现器抽象接口（隔离磁盘 <c>DevToolsActivePort</c> 读取与 HTTP 探测以便单元测试）。
/// </summary>
public interface ICdpEndpointResolver
{
    /// <summary>
    /// 在拉起浏览器内核前清理旧会话遗留的 <c>DevToolsActivePort</c> 文件，防止误读过时端口。
    /// </summary>
    /// <param name="userDataDirectory">
    /// 隔离环境的 <c>--user-data-dir</c> 目录路径。
    /// </param>
    void PrepareBeforeLaunch(string userDataDirectory);

    /// <summary>
    /// 等待已启动的 Chromium 进程在 <c>127.0.0.1</c> 上就绪 CDP 调试服务并返回经过校验的回环端点。
    /// </summary>
    /// <param name="userDataDirectory">
    /// 隔离环境的 <c>--user-data-dir</c> 目录路径。
    /// </param>
    /// <param name="requestedPort">
    /// 期望监听端口；<c>0</c> 表示由 Chromium 自动分配空闲端口。
    /// </param>
    /// <param name="process">
    /// 当前正在启动的内核进程抽象句柄（进程提前退出时立即中止等待）。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 就绪的回环 CDP 端点；若进程提前退出或等待超时则返回 <see langword="null"/>。
    /// </returns>
    Task<CdpEndpointInfo?> WaitForEndpointAsync(
        string userDataDirectory,
        int requestedPort,
        IKernelProcess process,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 向运行中的本地回环 CDP 浏览器端点发送 <c>Browser.close</c> 以触发优雅退出并刷盘 Cookie/资料库（兼容无头模式）。
    /// </summary>
    /// <param name="browserWebSocketUrl">
    /// 浏览器级本地回环 CDP WebSocket 地址。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 成功送达关闭指令返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    Task<bool> TryCloseGracefullyAsync(string browserWebSocketUrl, CancellationToken cancellationToken = default);
}
