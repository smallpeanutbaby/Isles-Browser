using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Runtime;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 单次自动化任务专用的短生命周期本地宿主：本地自动化 API 未开启时，桌面端用它让子进程 <c>isles</c> CLI
/// 复用桌面已持有的 <c>workspace-host.lock</c>，不写发现文件，任务结束即关闭并回收由本任务启动的浏览器。
/// </summary>
public sealed class AutomationTaskHost : IAsyncDisposable
{
    private readonly LocalAutomationApiServer _server;
    private readonly RunScopedProfileLauncher _launcher;

    /// <summary>初始化任务宿主。</summary>
    /// <param name="server">已启动的专用 API 服务端。</param>
    /// <param name="launcher">记录本任务启动会话的启动器包装。</param>
    /// <param name="endpoint">连接信息。</param>
    private AutomationTaskHost(
        LocalAutomationApiServer server,
        RunScopedProfileLauncher launcher,
        AutomationDiscoveryInfo endpoint)
    {
        _server = server;
        _launcher = launcher;
        Endpoint = endpoint;
    }

    /// <summary>
    /// 获取任务宿主连接信息（仅限同进程交接，切勿写入日志或命令行）。
    /// </summary>
    public AutomationDiscoveryInfo Endpoint { get; }

    /// <summary>
    /// 启动一个监听随机回环端口的任务宿主。
    /// </summary>
    /// <param name="launcher">宿主进程共享的会话启动器。</param>
    /// <param name="serverFactory">以指定启动器构造 API 服务端的工厂。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已就绪的任务宿主，由调用方负责异步释放。</returns>
    public static async Task<AutomationTaskHost> StartAsync(
        IProfileLauncher launcher,
        Func<IProfileLauncher, LocalAutomationApiServer> serverFactory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(serverFactory);

        var scopedLauncher = new RunScopedProfileLauncher(launcher);
        var server = serverFactory(scopedLauncher);
        try
        {
            var endpoint = await server.StartAsync(0, mode: "task", writeDiscoveryFile: false, cancellationToken).ConfigureAwait(false);
            return new AutomationTaskHost(server, scopedLauncher, endpoint);
        }
        catch
        {
            server.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            // 先停服务端，确保不再受理新的启动请求，再回收仍在运行的会话（正常结束时 CLI 已自行停止）。
            await _server.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _server.Dispose();
            await _launcher.CloseAsync().ConfigureAwait(false);
        }
    }
}
