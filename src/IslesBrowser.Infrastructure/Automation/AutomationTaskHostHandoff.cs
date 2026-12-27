using IslesBrowser.Core.Automation;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 桌面端把单次任务专用宿主的地址与令牌经环境变量交给子进程 <c>isles</c> CLI 的交接约定。
/// 仅传递普通 Bearer 令牌（绝不含管理员凭证），且子进程读取后立即清除，避免继续泄漏给 Node.js 脚本或命令行。
/// </summary>
public static class AutomationTaskHostHandoff
{
    /// <summary>任务宿主回环地址环境变量名。</summary>
    public const string UrlVariable = "ISLES_HOST_API_URL";

    /// <summary>任务宿主 Bearer 令牌环境变量名。</summary>
    public const string TokenVariable = "ISLES_HOST_API_TOKEN";

    /// <summary>
    /// 将任务宿主连接信息写入子进程环境变量表。
    /// </summary>
    /// <param name="environment">子进程环境变量表。</param>
    /// <param name="endpoint">任务宿主连接信息。</param>
    public static void Apply(IDictionary<string, string?> environment, AutomationDiscoveryInfo endpoint)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(endpoint);
        environment[UrlVariable] = endpoint.BaseUrl;
        environment[TokenVariable] = endpoint.Token;
    }

    /// <summary>
    /// 读取并清除当前进程中的任务宿主连接信息。
    /// </summary>
    /// <returns>合法的本机回环宿主信息；未提供或不合法时返回 <see langword="null"/>。</returns>
    public static AutomationDiscoveryInfo? TryConsume()
    {
        var url = Environment.GetEnvironmentVariable(UrlVariable);
        var token = Environment.GetEnvironmentVariable(TokenVariable);
        Environment.SetEnvironmentVariable(UrlVariable, null);
        Environment.SetEnvironmentVariable(TokenVariable, null);
        return TryParse(url, token);
    }

    /// <summary>
    /// 校验交接内容并还原为宿主连接信息（仅接受本机回环 HTTP 地址）。
    /// </summary>
    /// <param name="url">任务宿主地址。</param>
    /// <param name="token">任务宿主 Bearer 令牌。</param>
    /// <returns>合法的宿主信息；缺失或不合法时返回 <see langword="null"/>。</returns>
    internal static AutomationDiscoveryInfo? TryParse(string? url, string? token)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            string.IsNullOrWhiteSpace(token) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            !AutomationDiscoveryStore.IsValidLoopbackBaseUrl(url, uri.Port))
        {
            return null;
        }

        return new AutomationDiscoveryInfo
        {
            Port = uri.Port,
            BaseUrl = uri.GetLeftPart(UriPartial.Authority),
            Token = token.Trim(),
            Mode = "task",
        };
    }
}
