namespace IslesBrowser.Core.Proxies;

/// <summary>
/// 表示本地代理池中的一条上游代理配置（不包含明文密码）。
/// </summary>
/// <param name="Id">
/// 代理唯一标识。
/// </param>
/// <param name="Name">
/// 代理显示名称。
/// </param>
/// <param name="Protocol">
/// 代理协议类型。
/// </param>
/// <param name="Host">
/// 纯主机名或 IP 地址（IPv6 不含方括号）。
/// </param>
/// <param name="Port">
/// 端口号（1–65535）。
/// </param>
/// <param name="Username">
/// 可选认证用户名。
/// </param>
/// <param name="HasPassword">
/// 是否已加密保存认证密码。
/// </param>
/// <param name="Notes">
/// 可选备注信息。
/// </param>
/// <param name="CreatedAt">
/// 创建时间（UTC）。
/// </param>
/// <param name="UpdatedAt">
/// 最后修改时间（UTC）。
/// </param>
/// <param name="LastHealth">
/// 可选最近一次代理连通性测速与出口健康检测快照。
/// </param>
public sealed record ProxyServer(
    Guid Id,
    string Name,
    ProxyProtocol Protocol,
    string Host,
    int Port,
    string? Username,
    bool HasPassword,
    string? Notes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    ProxyHealthSnapshot? LastHealth = null)
{
    /// <summary>
    /// 获取供界面展示的无凭据代理端点文本（如 <c>socks5://198.51.100.1:1080</c>）。
    /// </summary>
    public string EndpointDisplay => Host.Contains(':', StringComparison.Ordinal)
        ? $"{Protocol.ToString().ToLowerInvariant()}://[{Host}]:{Port}"
        : $"{Protocol.ToString().ToLowerInvariant()}://{Host}:{Port}";
}
