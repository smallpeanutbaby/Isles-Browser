namespace IslesBrowser.Core.Agent;

/// <summary>
/// 当工具请求使用的元素短引用（<c>g{epoch}:e{n}</c>）因页面导航、DOM 重建、目标切换或断线重连而失效时抛出的强类型异常，
/// 引导编排器重新执行 <c>observe_page</c> 刷新快照代次，杜绝盲点误操作。
/// </summary>
public sealed class StaleRefException : InvalidOperationException
{
    /// <summary>
    /// 初始化陈旧引用异常。
    /// </summary>
    /// <param name="refId">失效的元素引用标识。</param>
    /// <param name="expectedEpoch">调用方持有的旧代次。</param>
    /// <param name="currentEpoch">页面当前有效代次。</param>
    /// <param name="message">可读错误说明。</param>
    public StaleRefException(string refId, long expectedEpoch, long currentEpoch, string message)
        : base(message)
    {
        RefId = refId;
        ExpectedEpoch = expectedEpoch;
        CurrentEpoch = currentEpoch;
    }

    /// <summary>
    /// 获取失效的元素引用标识。
    /// </summary>
    public string RefId { get; }

    /// <summary>
    /// 获取引用携带的旧代次。
    /// </summary>
    public long ExpectedEpoch { get; }

    /// <summary>
    /// 获取页面当前有效代次。
    /// </summary>
    public long CurrentEpoch { get; }
}
