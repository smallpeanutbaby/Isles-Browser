namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 控制单次隔离浏览器环境启动的可选参数（初始页面、本地回环 CDP 远程调试与无头运行模式）。
/// </summary>
/// <param name="InitialUrl">
/// 可选初始打开的 HTTP/HTTPS 页面地址（如本地离线指纹自检页）。
/// </param>
/// <param name="EnableRemoteDebugging">
/// 是否为本次会话启用仅绑定 <c>127.0.0.1</c> 的本地 CDP 远程调试端口：
/// <see langword="true"/> 表示显式开启，<see langword="false"/> 表示显式关闭（覆盖全局设置），
/// <see langword="null"/> 表示跟随全局设置（若指定了 <see cref="RemoteDebuggingPort"/> 则自动视为开启）。
/// </param>
/// <param name="RemoteDebuggingPort">
/// 可选本地 CDP 调试端口；为 <see langword="null"/> 或 <c>0</c> 时由 Chromium 自动分配空闲回环端口，
/// 指定 <c>1..65535</c> 时使用显式端口。
/// </param>
/// <param name="Headless">
/// 是否以 Chromium 新版无头模式（<c>--headless=new</c>）启动。
/// </param>
public sealed record ProfileLaunchOptions(
    string? InitialUrl = null,
    bool? EnableRemoteDebugging = null,
    int? RemoteDebuggingPort = null,
    bool Headless = false)
{
    /// <summary>
    /// 校验启动参数中的端口号、开关一致性与初始 URL 合法性，防止非法端口或命令行开关注入。
    /// </summary>
    public void Validate()
    {
        if (EnableRemoteDebugging == false && RemoteDebuggingPort.HasValue)
        {
            throw new ArgumentException(
                "Cannot specify RemoteDebuggingPort when EnableRemoteDebugging is explicitly disabled.",
                nameof(RemoteDebuggingPort));
        }

        if (RemoteDebuggingPort.HasValue && (RemoteDebuggingPort.Value < 0 || RemoteDebuggingPort.Value > 65535))
        {
            throw new ArgumentOutOfRangeException(
                nameof(RemoteDebuggingPort),
                RemoteDebuggingPort.Value,
                "Remote debugging port must be between 0 and 65535.");
        }

        if (!string.IsNullOrWhiteSpace(InitialUrl))
        {
            var trimmed = InitialUrl.Trim();
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) ||
                (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException("Initial URL must be an absolute HTTP or HTTPS URI.", nameof(InitialUrl));
            }
        }
    }
}
