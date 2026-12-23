namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 表示当前正在运行中的隔离浏览器环境会话快照。
/// </summary>
/// <param name="ProfileId">
/// 浏览器环境唯一标识。
/// </param>
/// <param name="ProcessId">
/// Chromium 浏览器主进程操作系统 PID。
/// </param>
/// <param name="KernelVersion">
/// 本次会话使用的 Chromium 内核版本。
/// </param>
/// <param name="LocalRelayPort">
/// 本机回环 SOCKS5 代理中继监听端口；直连模式时为 <see langword="null"/>。
/// </param>
/// <param name="PublicIp">
/// 注入本次会话 WebRTC 合成候选的公网 IPv4 地址。
/// </param>
/// <param name="Timezone">
/// 注入本次会话的 IANA 时区标识。
/// </param>
/// <param name="Locale">
/// 注入本次会话的 BCP-47 区域语言标识。
/// </param>
/// <param name="StartedAt">
/// 会话启动的 UTC 时间戳。
/// </param>
/// <param name="CdpPort">
/// 本地回环 CDP 远程调试监听端口；未启用 CDP 时为 <see langword="null"/>。
/// </param>
/// <param name="CdpHttpUrl">
/// 本地回环 CDP HTTP 发现地址（如 <c>http://127.0.0.1:9222</c>）；未启用 CDP 时为 <see langword="null"/>。
/// </param>
/// <param name="CdpWebSocketUrl">
/// 本地回环浏览器级 CDP WebSocket 地址（如 <c>ws://127.0.0.1:9222/devtools/browser/...</c>）；未启用 CDP 时为 <see langword="null"/>。
/// </param>
/// <param name="SessionId">
/// 本次会话实例唯一标识（每次新拉起均重新生成，用于按会话实例执行条件停机，防止误杀被替换的新会话）。
/// </param>
/// <param name="ReusedExisting">
/// 指示本次启动调用是否复用了已处于运行态的既有会话（用于调用方区分归属权）。
/// </param>
public sealed record ProfileSessionInfo(
    Guid ProfileId,
    int ProcessId,
    string KernelVersion,
    int? LocalRelayPort,
    string PublicIp,
    string Timezone,
    string Locale,
    DateTimeOffset StartedAt,
    int? CdpPort = null,
    string? CdpHttpUrl = null,
    string? CdpWebSocketUrl = null,
    Guid SessionId = default,
    bool ReusedExisting = false);
