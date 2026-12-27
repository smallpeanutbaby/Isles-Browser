using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Environments;

namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 控制单次隔离浏览器环境启动的可选参数（初始页面、启动页列表、本地回环 CDP 远程调试与无头运行模式）。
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
/// <param name="AdditionalStartupUrls">
/// 可选本次启动额外打开的绝对 <c>http(s)://</c> 启动页列表（若为空则自动回退使用环境自身的 <see cref="BrowserProfile.StartupUrls"/>）。
/// </param>
/// <param name="AdditionalExtensionPaths">
/// 可选本次启动额外挂载的本地已解压扩展目录绝对路径列表（将与环境自身的 <see cref="BrowserProfile.ExtensionPaths"/> 合并去重）。
/// </param>
/// <param name="AgentControlled">
/// 是否以 Agent 受控安全模式启动（强制启用本地回环 CDP、挂载 <c>AgentEgressRelay</c> 独立 Kill Switch 出网闸门、
/// 禁用 QUIC 与回环旁路，且拒绝静默复用普通非 Agent 会话）。
/// </param>
/// <param name="AgentAllowedDomains">
/// 当 <see cref="AgentControlled"/> 为 <see langword="true"/> 时，该会话出网闸门在首个任务开始前使用的允许域名白名单（缺省时拒绝全部外部域名）；之后每个任务各用自己的白名单。
/// </param>
/// <param name="EnableAgentSidePanel">
/// 是否为本次会话按需挂载零侵入 MV3 浏览器内置 Agent 侧边栏扩展（形态 2，默认关闭 Opt-In）。
/// </param>
public sealed record ProfileLaunchOptions(
    string? InitialUrl = null,
    bool? EnableRemoteDebugging = null,
    int? RemoteDebuggingPort = null,
    bool Headless = false,
    IReadOnlyList<string>? AdditionalStartupUrls = null,
    IReadOnlyList<string>? AdditionalExtensionPaths = null,
    bool AgentControlled = false,
    AllowedDomainSet? AgentAllowedDomains = null,
    bool EnableAgentSidePanel = false)
{
    /// <summary>
    /// 校验启动参数中的端口号、开关一致性与初始 URL / 附加启动页列表合法性，防止非法端口或命令行开关注入。
    /// </summary>
    public void Validate()
    {
        if (EnableRemoteDebugging == false && RemoteDebuggingPort.HasValue)
        {
            throw new ArgumentException(
                "Cannot specify RemoteDebuggingPort when EnableRemoteDebugging is explicitly disabled.",
                nameof(RemoteDebuggingPort));
        }

        if (AgentControlled && EnableRemoteDebugging == false)
        {
            throw new ArgumentException(
                "Cannot disable remote debugging when AgentControlled is enabled.",
                nameof(EnableRemoteDebugging));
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
            _ = ProfileStartupValidator.ValidateHttpUrl(InitialUrl, nameof(InitialUrl));
        }

        _ = ProfileStartupValidator.NormalizeStartupUrls(AdditionalStartupUrls);
        _ = ProfileExtensionValidator.NormalizeExtensionPaths(AdditionalExtensionPaths);
    }
}
