namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 描述批量代理文本解析过程中单行解析失败的详细信息。
/// </summary>
/// <param name="LineNumber">
/// 出错行在原始文本中的 1-based 行号。
/// </param>
/// <param name="RawLine">
/// 原始输入行文本（不包含密码时可直接用于展示；若含凭据仅用于诊断提示）。
/// </param>
/// <param name="ErrorMessage">
/// 解析失败原因。
/// </param>
public sealed record BatchProxyLineError(int LineNumber, string RawLine, string ErrorMessage);
