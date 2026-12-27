namespace IslesBrowser.Core.Agent;

/// <summary>
/// 表示长连接 <c>CdpSessionHub</c> 的当前连接与安全闸门状态（供重连网络闸门与测试断言读取）。
/// </summary>
public enum CdpHubConnectionState
{
    /// <summary>
    /// 尚未建立浏览器级 CDP 长连接。
    /// </summary>
    Disconnected = 0,

    /// <summary>
    /// 长连接已建立并完成 <c>Target.setAutoAttach</c> 与域能力探测。
    /// </summary>
    Connected = 1,

    /// <summary>
    /// 长连接异常中断正在受控重连：期间立即吊销 Relay Heartbeat（fail-closed）并取消全部未完成飞行中命令。
    /// </summary>
    Reconnecting = 2,

    /// <summary>
    /// 会话已永久释放。
    /// </summary>
    Disposed = 3,
}
