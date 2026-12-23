using IslesBrowser.Core.Proxies;

namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 用于口令加密备份包序列化与跨机迁移的代理记录模型。
/// </summary>
/// <param name="Id">
/// 原始代理唯一标识（导入时用于重建环境到代理的绑定映射）。
/// </param>
/// <param name="Name">
/// 代理显示名称。
/// </param>
/// <param name="Protocol">
/// 上游代理协议类型。
/// </param>
/// <param name="Host">
/// 上游主机名或 IP。
/// </param>
/// <param name="Port">
/// 上游服务端口。
/// </param>
/// <param name="Username">
/// 可选认证用户名。
/// </param>
/// <param name="Password">
/// 可选认证密码（仅存在于口令加密的备份密文中，或当用户选择不含凭据导出时为 <see langword="null"/>）。
/// </param>
/// <param name="Notes">
/// 可选备注。
/// </param>
public sealed record ProxyTransferRecord(
    Guid Id,
    string Name,
    ProxyProtocol Protocol,
    string Host,
    int Port,
    string? Username,
    string? Password,
    string? Notes);
