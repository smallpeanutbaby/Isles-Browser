namespace IslesBrowser.Core.Proxies;

/// <summary>
/// 表示条件删除上游代理操作的结果状态。
/// </summary>
public enum ProxyDeleteStatus
{
    /// <summary>
    /// 当前绑定集合与确认快照一致，代理已原子删除。
    /// </summary>
    Deleted,

    /// <summary>
    /// 目标代理记录已不存在。
    /// </summary>
    NotFound,

    /// <summary>
    /// 确认弹窗打开后该代理的绑定环境集合发生了变化，已中止删除等待用户重新确认。
    /// </summary>
    BindingsChanged,
}
