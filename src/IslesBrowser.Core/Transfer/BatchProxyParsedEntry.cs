using IslesBrowser.Core.Proxies;

namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 描述批量代理文本中单条解析成功的记录及其原始 1-based 行号（供后续入库失败时精确定位错误行）。
/// </summary>
/// <param name="LineNumber">
/// 该代理在原始多行文本中的 1-based 行号。
/// </param>
/// <param name="Draft">
/// 解析并归一化后的代理草稿。
/// </param>
public sealed record BatchProxyParsedEntry(int LineNumber, ProxyDraft Draft);
