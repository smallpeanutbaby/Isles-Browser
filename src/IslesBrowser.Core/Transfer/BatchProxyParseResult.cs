using IslesBrowser.Core.Proxies;

namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 描述多行代理文本的批量解析结果，将成功草稿与逐行错误分离返回。
/// </summary>
/// <param name="ValidDrafts">
/// 所有解析成功并归一化后的代理草稿列表。
/// </param>
/// <param name="Errors">
/// 逐行解析失败列表。
/// </param>
/// <param name="SkippedLines">
/// 自动跳过的空行与以 <c>#</c> 开头的注释行数量。
/// </param>
public sealed record BatchProxyParseResult(
    IReadOnlyList<ProxyDraft> ValidDrafts,
    IReadOnlyList<BatchProxyLineError> Errors,
    int SkippedLines);
