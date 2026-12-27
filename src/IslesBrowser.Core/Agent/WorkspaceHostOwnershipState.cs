namespace IslesBrowser.Core.Agent;

/// <summary>
/// 表示数据目录唯一宿主锁与生命周期原子状态机的当前阶段。
/// </summary>
public enum WorkspaceHostOwnershipState
{
    /// <summary>
    /// 尚未被任何活跃宿主抢占。
    /// </summary>
    Unclaimed = 0,

    /// <summary>
    /// 已被唯一活跃宿主独占持有。
    /// </summary>
    ActiveHost = 1,

    /// <summary>
    /// 活跃宿主正在优雅排空（先清理发现文件、停止受管会话，再释放独占锁）。
    /// </summary>
    Draining = 2,

    /// <summary>
    /// 宿主已完成优雅释放。
    /// </summary>
    Released = 3,
}
