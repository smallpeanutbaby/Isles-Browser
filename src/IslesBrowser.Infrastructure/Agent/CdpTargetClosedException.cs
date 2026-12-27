namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 标签页、子帧或后台脚本已关闭，发给它的 CDP 命令不会再有回应。
/// </summary>
/// <param name="message">错误说明。</param>
internal sealed class CdpTargetClosedException(string message) : IOException(message);
