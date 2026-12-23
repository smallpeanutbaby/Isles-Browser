namespace IslesBrowser.Core.Automation;

/// <summary>
/// 表示单条 Cookie 导入解析失败时的脱敏错误报告（严禁包含原始 Cookie 值）。
/// </summary>
/// <param name="Index">
/// 失败条目在输入数组或文本中的 1-based 序号/行号。
/// </param>
/// <param name="Message">
/// 脱敏后的错误原因描述。
/// </param>
public sealed record CookieImportError(int Index, string Message);
