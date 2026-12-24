using System.Net;

namespace IslesBrowser.Core.Proxies;

/// <summary>
/// 创建或导入上游代理时的输入草稿，负责校验协议枚举、主机地址、端口范围与字段长度。
/// </summary>
/// <param name="Name">
/// 代理显示名称；为空时自动回退为 <c>host:port</c>。
/// </param>
/// <param name="Protocol">
/// 代理协议类型（必须为 <see cref="ProxyProtocol"/> 中已定义的枚举值）。
/// </param>
/// <param name="Host">
/// 纯域名或 IP 地址（可带 IPv6 方括号，归一化时自动去除）。
/// </param>
/// <param name="Port">
/// 端口号（1–65535）。
/// </param>
/// <param name="Username">
/// 可选认证用户名。
/// </param>
/// <param name="Password">
/// 可选认证密码（持久化前由基础设施层加密）。
/// </param>
/// <param name="Notes">
/// 可选备注信息。
/// </param>
public sealed record ProxyDraft(
    string Name,
    ProxyProtocol Protocol,
    string Host,
    int Port,
    string? Username = null,
    string? Password = null,
    string? Notes = null)
{
    /// <summary>
    /// 代理名称允许的最大字符数。
    /// </summary>
    public const int MaxNameLength = 120;

    /// <summary>
    /// 主机名允许的最大字符数。
    /// </summary>
    public const int MaxHostLength = 255;

    /// <summary>
    /// 归一化并校验协议、主机、端口与凭据字段，非法输入抛出参数异常。
    /// </summary>
    /// <returns>
    /// 归一化且通过校验的 <see cref="ProxyDraft"/> 实例。
    /// </returns>
    public ProxyDraft NormalizeAndValidate()
    {
        if (!Enum.IsDefined(Protocol))
        {
            throw new ArgumentOutOfRangeException(nameof(Protocol), Protocol, $"Unsupported proxy protocol value '{(int)Protocol}'.");
        }

        if (Host is not null && Host.Any(char.IsControl))
        {
            throw new ArgumentException("Proxy host must not contain control characters.", nameof(Host));
        }

        var host = (Host ?? string.Empty).Trim();
        if (host.Contains('[', StringComparison.Ordinal) || host.Contains(']', StringComparison.Ordinal))
        {
            if (!host.StartsWith('[') || !host.EndsWith(']') || host.Length <= 2)
            {
                throw new ArgumentException($"Invalid bracketed proxy host: '{host}'.", nameof(Host));
            }

            host = host[1..^1];
            if (!IPAddress.TryParse(host, out var bracketedIp) || bracketedIp.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
            {
                throw new ArgumentException($"Bracketed proxy host must be a valid IPv6 address: '[{host}]'.", nameof(Host));
            }
        }

        if (host.Length == 0 || host.Length > MaxHostLength)
        {
            throw new ArgumentException("Proxy host is required and must be a valid hostname or IP address.", nameof(Host));
        }

        if (host.Contains("://", StringComparison.Ordinal) || host.Contains('/', StringComparison.Ordinal) || host.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("Proxy host must be a bare hostname or IP address without scheme, whitespace, or control characters.", nameof(Host));
        }

        if (!IPAddress.TryParse(host, out _) && Uri.CheckHostName(host) == UriHostNameType.Unknown)
        {
            throw new ArgumentException($"Invalid proxy host: '{host}'.", nameof(Host));
        }

        if (Port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(Port), Port, "Proxy port must be between 1 and 65535.");
        }

        if (Name is not null && Name.Any(char.IsControl))
        {
            throw new ArgumentException("Proxy name must not contain control characters.", nameof(Name));
        }

        var name = string.IsNullOrWhiteSpace(Name) ? $"{host}:{Port}" : Name.Trim();
        if (name.Length > MaxNameLength)
        {
            throw new ArgumentException($"Proxy name cannot exceed {MaxNameLength} characters.", nameof(Name));
        }

        if (Username is not null && Username.Any(char.IsControl))
        {
            throw new ArgumentException("Proxy username must not contain control characters.", nameof(Username));
        }

        if (Password is not null && Password.Any(char.IsControl))
        {
            throw new ArgumentException("Proxy password must not contain control characters.", nameof(Password));
        }

        var username = string.IsNullOrWhiteSpace(Username) ? null : Username.Trim();
        var password = string.IsNullOrEmpty(Password) ? null : Password;
        if (password is not null && username is null)
        {
            throw new ArgumentException("Proxy password requires a non-empty username.", nameof(Username));
        }

        var notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();

        return new ProxyDraft(name, Protocol, host, Port, username, password, notes);
    }
}
