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
public sealed record ProfileSessionInfo(
    Guid ProfileId,
    int ProcessId,
    string KernelVersion,
    int? LocalRelayPort,
    string PublicIp,
    string Timezone,
    string Locale,
    DateTimeOffset StartedAt);
