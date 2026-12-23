using IslesBrowser.Core.Proxies;
using Microsoft.Extensions.Logging;

namespace IslesBrowser.Infrastructure.Networking;

/// <summary>
/// 默认的本地回环 SOCKS5 中继工厂实现。
/// </summary>
public sealed class LocalSocks5RelayFactory : IProxyRelayFactory
{
    private readonly ILoggerFactory? _loggerFactory;

    /// <summary>
    /// 初始化本地 SOCKS5 中继工厂。
    /// </summary>
    /// <param name="loggerFactory">
    /// 可选日志工厂（用于为每个中继实例提供脱敏诊断日志）。
    /// </param>
    public LocalSocks5RelayFactory(ILoggerFactory? loggerFactory = null)
    {
        _loggerFactory = loggerFactory;
    }

    /// <inheritdoc />
    public IProxyRelay Create(ProxyCredentials credentials)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        return new LocalSocks5Relay(credentials, _loggerFactory?.CreateLogger<LocalSocks5Relay>());
    }
}
