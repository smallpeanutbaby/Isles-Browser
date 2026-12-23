namespace IslesBrowser.Infrastructure.Networking;

/// <summary>
/// 本地回环代理中继实例契约（便于运行时会话管理器进行生命周期管理与单元测试替身注入）。
/// </summary>
public interface IProxyRelay : IAsyncDisposable, IDisposable
{
    /// <summary>
    /// 获取中继监听的本机回环端口号（在调用 <see cref="Start"/> 后有效）。
    /// </summary>
    int Port { get; }

    /// <summary>
    /// 启动本地回环监听并开始受理转发连接。
    /// </summary>
    void Start();
}
