namespace IslesBrowser.Core.Agent;

/// <summary>
/// 浏览器内零侵入侧边栏扩展（形态 2）的会话级隔离物化与进程归属绑定契约。
/// </summary>
public interface ISidePanelSessionProvisioner
{
    /// <summary>
    /// 为指定环境会话在隔离数据目录下物化本次会话专属的侧边栏扩展副本，
    /// 并签发绑定 <c>ProfileId + SessionId + PipeName + ConnectionNonce</c>、随浏览器会话失效的 <c>Audience=SidePanel</c> 能力令牌。
    /// </summary>
    /// <param name="profileId">目标浏览器环境 ID。</param>
    /// <param name="sessionId">本次会话实例唯一 ID。</param>
    /// <param name="relayIdentity">可选关联的 Agent 中继身份标识。</param>
    /// <param name="sessionGeneration">本次会话单调递增代次（与 <c>ProfileSessionInfo.SessionGeneration</c> 保持一致）。</param>
    /// <returns>物化后的扩展目录绝对路径；若基础扩展资产缺失则返回 <see langword="null"/>。</returns>
    string? ProvisionSessionExtension(Guid profileId, Guid sessionId, string? relayIdentity, long sessionGeneration = 1);

    /// <summary>
    /// 将已启动的 Chromium 主进程 PID 与启动时间戳绑定至该侧边栏会话，
    /// 供命名管道宿主校验父进程谱系归属（防止跨 Profile 伪造控制）。
    /// </summary>
    /// <param name="profileId">目标浏览器环境 ID。</param>
    /// <param name="sessionId">会话实例 ID。</param>
    /// <param name="browserProcessId">Chromium 主进程 PID。</param>
    /// <param name="cdpWebSocketUrl">可选受控 CDP WebSocket 地址。</param>
    void BindSessionProcess(Guid profileId, Guid sessionId, int browserProcessId, string? cdpWebSocketUrl);

    /// <summary>
    /// 会话退出或启动失败时立即撤销该会话侧边栏能力令牌并清理隔离物化目录。
    /// </summary>
    /// <param name="profileId">目标浏览器环境 ID。</param>
    /// <param name="sessionId">会话实例 ID。</param>
    void ReleaseSession(Guid profileId, Guid sessionId);
}
