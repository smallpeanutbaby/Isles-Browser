namespace IslesBrowser.Desktop.Localization;

/// <summary>
/// 描述桌面端内置支持的界面语言元数据。
/// </summary>
/// <param name="Code">
/// BCP-47 规范语言代码（如 <c>zh-CN</c>、<c>zh-TW</c>、<c>en-US</c>、<c>ja-JP</c>）。
/// </param>
/// <param name="NativeName">
/// 该语言在其自身文字下的展示名称（用于设置下拉框）。
/// </param>
/// <param name="ShortLabel">
/// 侧边栏紧凑切换按钮使用的短标识（如 <c>简中</c>、<c>EN</c>、<c>JP</c>）。
/// </param>
public sealed record LocaleDescriptor(string Code, string NativeName, string ShortLabel);
