namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 一次待用户确认的危险操作（例如删除模型、Skill 或定时任务）。
/// </summary>
/// <param name="Title">确认框标题。</param>
/// <param name="Body">确认框正文，说明会发生什么。</param>
/// <param name="ConfirmText">确认按钮文本。</param>
/// <param name="OnConfirm">用户确认后执行的操作。</param>
/// <param name="OnClosed">确认框关闭后（无论是否确认）执行的可选操作，例如重新打开原来的弹窗。</param>
internal sealed record ConfirmRequest(
    string Title,
    string Body,
    string ConfirmText,
    Action OnConfirm,
    Action? OnClosed = null);
