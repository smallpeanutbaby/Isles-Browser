namespace IslesBrowser.Core.Environments;

/// <summary>
/// 当创建或更新浏览器环境引用的上游代理标识在数据库中不存在（或已被并发删除）时抛出的领域校验异常。
/// </summary>
public sealed class ProxyReferenceNotFoundException : ArgumentException
{
    /// <summary>
    /// 初始化缺失代理引用异常实例。
    /// </summary>
    /// <param name="proxyId">不存在的上游代理标识。</param>
    public ProxyReferenceNotFoundException(Guid proxyId)
        : base($"Referenced proxy ID '{proxyId}' does not exist.", nameof(proxyId))
    {
        ProxyId = proxyId;
    }

    /// <summary>
    /// 获取不存在的上游代理唯一标识。
    /// </summary>
    public Guid ProxyId { get; }
}
