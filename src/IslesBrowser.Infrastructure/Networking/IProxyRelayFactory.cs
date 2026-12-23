using IslesBrowser.Core.Proxies;

namespace IslesBrowser.Infrastructure.Networking;

/// <summary>
/// 按上游代理凭据创建本地回环中继实例的工厂接口。
/// </summary>
public interface IProxyRelayFactory
{
    /// <summary>
    /// 创建面向指定上游代理凭据的本地回环代理中继实例。
    /// </summary>
    /// <param name="credentials">
    /// 已解密的上游代理连接凭据。
    /// </param>
    /// <returns>
    /// 尚未启动的 <see cref="IProxyRelay"/> 实例。
    /// </returns>
    IProxyRelay Create(ProxyCredentials credentials);
}
