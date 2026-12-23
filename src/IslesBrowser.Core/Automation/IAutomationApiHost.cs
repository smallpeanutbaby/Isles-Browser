namespace IslesBrowser.Core.Automation;

/// <summary>
/// 本地回环自动化控制 HTTP API 宿主契约（严格绑定 <c>127.0.0.1</c> 并强制 Bearer 鉴权）。
/// </summary>
public interface IAutomationApiHost : IDisposable
{
    /// <summary>
    /// 获取本地 API 宿主当前是否正在监听。
    /// </summary>
    bool IsRunning { get; }

    /// <summary>
    /// 获取当前监听的回环端口；未启动时为 <see langword="null"/>。
    /// </summary>
    int? ListeningPort { get; }

    /// <summary>
    /// 获取当前本地回环基础地址（如 <c>http://127.0.0.1:19422</c>）；未启动时为 <see langword="null"/>。
    /// </summary>
    string? BaseUrl { get; }

    /// <summary>
    /// 获取运行时发现文件（<c>automation-api.json</c>）的绝对路径。
    /// </summary>
    string DiscoveryFilePath { get; }

    /// <summary>
    /// 在指定回环端口（<c>0</c> 表示自动分配空闲端口）启动本地自动化控制 API 并写入发现文件。
    /// </summary>
    /// <param name="port">
    /// 期望监听端口（<c>0..65535</c>）。
    /// </param>
    /// <param name="mode">
    /// 宿主模式标签（如 <c>desktop</c> 或 <c>daemon</c>）。
    /// </param>
    /// <param name="writeDiscoveryFile">
    /// 是否将发现信息写入 <see cref="DiscoveryFilePath"/>（临时进程内单次运行传 <see langword="false"/> 以避免覆盖外部守护进程状态）。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 启动成功后的运行时发现信息。
    /// </returns>
    Task<AutomationDiscoveryInfo> StartAsync(
        int port = 0,
        string mode = "desktop",
        bool writeDiscoveryFile = true,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 优雅停止本地自动化控制 API、排空在途请求并安全移除属于当前实例的发现文件。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 停止完成后的异步任务。
    /// </returns>
    Task StopAsync(CancellationToken cancellationToken = default);
}
