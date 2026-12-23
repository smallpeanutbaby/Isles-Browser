namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 表示 Chromium DevTools Protocol（CDP）命令返回协议级错误或通信失败的异常。
/// </summary>
public sealed class CdpCommandException : InvalidOperationException
{
    /// <summary>
    /// 初始化 CDP 协议异常实例。
    /// </summary>
    /// <param name="method">
    /// 失败的 CDP 方法名。
    /// </param>
    /// <param name="message">
    /// 错误摘要消息。
    /// </param>
    /// <param name="errorCode">
    /// 可选 CDP JSON-RPC 错误码。
    /// </param>
    public CdpCommandException(string method, string message, int? errorCode = null)
        : base(errorCode.HasValue
            ? $"CDP '{method}' failed ({errorCode.Value}): {message}"
            : $"CDP '{method}' failed: {message}")
    {
        Method = method;
        ErrorCode = errorCode;
    }

    /// <summary>
    /// 获取失败的 CDP 方法名。
    /// </summary>
    public string Method { get; }

    /// <summary>
    /// 获取可选 CDP JSON-RPC 错误码。
    /// </summary>
    public int? ErrorCode { get; }
}
