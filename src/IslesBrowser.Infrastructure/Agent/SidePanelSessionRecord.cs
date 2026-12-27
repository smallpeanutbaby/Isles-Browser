namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 记录单个隔离浏览器会话所物化的零侵入 Side Panel 扩展目录、会话能力凭据与 Chromium 进程归属快照。
/// </summary>
/// <param name="ProfileId">目标浏览器环境 ID。</param>
/// <param name="SessionId">本次会话实例唯一 ID。</param>
/// <param name="RelayIdentity">可选关联的 Agent 出网中继身份。</param>
/// <param name="PipeName">宿主监听的命名管道名称。</param>
/// <param name="ConnectionNonce">本次会话专属的随机连接 Nonce。</param>
/// <param name="MaterializedDirectory">隔离物化到数据目录下的本次会话扩展目录绝对路径。</param>
/// <param name="BrowserProcessId">已启动的 Chromium 主进程 PID（未绑定前为 0）。</param>
/// <param name="BrowserStartTicks">Chromium 主进程启动 UTC FILETIME（防 PID 复用伪造）。</param>
/// <param name="CdpWebSocketUrl">可选已就绪的本地回环 CDP WebSocket 地址。</param>
/// <param name="SessionGeneration">本次会话单调递增代次。</param>
public sealed record SidePanelSessionRecord(
    Guid ProfileId,
    Guid SessionId,
    string? RelayIdentity,
    string PipeName,
    string ConnectionNonce,
    string MaterializedDirectory,
    int BrowserProcessId,
    long BrowserStartTicks,
    string? CdpWebSocketUrl,
    long SessionGeneration = 1);
