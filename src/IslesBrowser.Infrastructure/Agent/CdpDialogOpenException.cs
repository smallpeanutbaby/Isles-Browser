using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 当页面被原生 JavaScript 弹窗挡住、CDP 命令得不到回应时抛出，使调用方立即得知原因，而不必等到命令超时。
/// </summary>
public sealed class CdpDialogOpenException : InvalidOperationException
{
    /// <summary>
    /// 初始化弹窗阻塞异常。
    /// </summary>
    /// <param name="dialog">挡住页面的弹窗。</param>
    /// <param name="method">受影响的 CDP 方法名。</param>
    /// <param name="commandSent">命令是否已发往页面（弹窗在执行途中打开，动作可能已经生效）。</param>
    public CdpDialogOpenException(PendingJsDialog dialog, string method, bool commandSent)
        : base(commandSent
            ? $"The page opened a JavaScript {dialog.DialogType} dialog while handling '{method}'; the action may already have taken effect. Read the dialog in the next page snapshot, then answer it with handle_dialog."
            : $"A JavaScript {dialog.DialogType} dialog is blocking the page, so '{method}' was not sent. Read the dialog in the next page snapshot, then answer it with handle_dialog.")
    {
        Dialog = dialog;
        CommandSent = commandSent;
    }

    /// <summary>
    /// 获取挡住页面的弹窗。
    /// </summary>
    public PendingJsDialog Dialog { get; }

    /// <summary>
    /// 获取命令是否已发往页面。
    /// </summary>
    public bool CommandSent { get; }
}
