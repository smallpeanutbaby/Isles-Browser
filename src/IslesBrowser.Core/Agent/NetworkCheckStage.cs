namespace IslesBrowser.Core.Agent;

/// <summary>
/// 网络复核发生在请求的哪个阶段。
/// </summary>
public enum NetworkCheckStage
{
    /// <summary>请求尚未发出。</summary>
    Request,

    /// <summary>服务器要求跳转，浏览器随后会发出新请求。</summary>
    Redirect,

    /// <summary>已收到最终回应，或连接出错。</summary>
    Response,
}
