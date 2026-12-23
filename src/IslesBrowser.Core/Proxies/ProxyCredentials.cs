namespace IslesBrowser.Core.Proxies;

/// <summary>
/// 包含已解密明文密码的上游代理连接凭据，仅在启动本地代理中继瞬间于内存中短暂使用，不进入界面状态与日志。
/// </summary>
/// <param name="Protocol">
/// 上游代理协议类型。
/// </param>
/// <param name="Host">
/// 上游代理主机名或 IP 地址。
/// </param>
/// <param name="Port">
/// 上游代理服务端口。
/// </param>
/// <param name="Username">
/// 可选认证用户名。
/// </param>
/// <param name="Password">
/// 可选已解密认证密码。
/// </param>
public sealed record ProxyCredentials(
    ProxyProtocol Protocol,
    string Host,
    int Port,
    string? Username,
    string? Password);
