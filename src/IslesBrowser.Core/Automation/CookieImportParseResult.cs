namespace IslesBrowser.Core.Automation;

/// <summary>
/// 表示一次 Cookie 导入文本解析后的有效记录集合与脱敏错误清单。
/// </summary>
/// <param name="Cookies">
/// 通过校验且完成字段归一化的有效 Cookie 列表。
/// </param>
/// <param name="Errors">
/// 被跳过的无效条目脱敏错误列表。
/// </param>
public sealed record CookieImportParseResult(
    IReadOnlyList<BrowserCookie> Cookies,
    IReadOnlyList<CookieImportError> Errors);
