using System.Runtime.InteropServices;

namespace IslesBrowser.Infrastructure.Interop;

/// <summary>
/// 在主窗口尚未创建（或无法创建）时向用户弹出系统原生提示框的最小封装。
/// 主要用于 <c>WinExe</c> 桌面端在启动早期失败时给出可见反馈：此类进程没有控制台，写入标准错误流用户完全看不到。
/// </summary>
public static partial class NativeMessageBox
{
    private const uint MbOk = 0x00000000;
    private const uint MbIconWarning = 0x00000030;
    private const uint MbSetForeground = 0x00010000;
    private const uint MbTopMost = 0x00040000;

    /// <summary>
    /// 尝试弹出一个仅含“确定”按钮的警告提示框，并阻塞到用户关闭为止。
    /// </summary>
    /// <param name="title">提示框标题。</param>
    /// <param name="message">提示框正文。</param>
    /// <returns>已在当前平台成功弹出返回 <see langword="true"/>；当前平台不支持（非 Windows）或调用失败返回 <see langword="false"/>。</returns>
    public static bool TryShowWarning(string title, string message)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return MessageBoxW(0, message, title, MbOk | MbIconWarning | MbSetForeground | MbTopMost) != 0;
    }

    /// <summary>
    /// 调用 Win32 <c>MessageBoxW</c> 显示模态提示框。
    /// </summary>
    /// <param name="ownerWindow">所有者窗口句柄（无主窗口时为 0）。</param>
    /// <param name="text">正文文本。</param>
    /// <param name="caption">标题文本。</param>
    /// <param name="type">按钮、图标与行为标志位组合。</param>
    /// <returns>用户点击的按钮 ID；失败时返回 0。</returns>
    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial int MessageBoxW(nint ownerWindow, string text, string caption, uint type);
}
