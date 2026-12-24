namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 表示窗口在屏幕工作区中的像素矩形区域。
/// </summary>
/// <param name="X">左上角 X 坐标（像素）。</param>
/// <param name="Y">左上角 Y 坐标（像素）。</param>
/// <param name="Width">窗口宽度（像素）。</param>
/// <param name="Height">窗口高度（像素）。</param>
public sealed record WindowRect(int X, int Y, int Width, int Height);
