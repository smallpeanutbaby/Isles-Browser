using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IslesBrowser.Core.Runtime;

namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 基于 Win32 <c>EnumWindows</c> + <c>SystemParametersInfo(SPI_GETWORKAREA)</c> + <c>SetWindowPos</c>
/// 的多浏览器窗口一键平铺/网格排布实现；全部 P/Invoke 均采用 NativeAOT 兼容的 <see cref="LibraryImportAttribute"/> 与
/// <see cref="UnmanagedCallersOnlyAttribute"/>，在非 Windows 平台上安全返回空排布结果。
/// </summary>
public sealed partial class Win32WindowLayoutService : IWindowLayoutService
{
    private const uint SpiGetWorkArea = 0x0030;
    private const uint GwOwner = 4;
    private const int SwRestore = 9;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    private readonly IProfileLauncher _launcher;

    /// <summary>
    /// 初始化 Win32 窗口排布服务。
    /// </summary>
    /// <param name="launcher">受管会话启动器（用于获取当前运行中浏览器 PID 列表）。</param>
    public Win32WindowLayoutService(IProfileLauncher launcher)
    {
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
    }

    /// <inheritdoc />
    public WindowArrangeResult ArrangeRunningWindows(
        WindowLayoutMode mode = WindowLayoutMode.Grid,
        int? preferredColumns = null,
        IReadOnlyCollection<Guid>? profileIds = null)
    {
        var running = _launcher.GetRunningSessions();
        IEnumerable<ProfileSessionInfo> sessions = running.Values.OrderBy(s => s.StartedAt);
        if (profileIds is { Count: > 0 })
        {
            var filter = profileIds.ToHashSet();
            sessions = sessions.Where(s => filter.Contains(s.ProfileId));
        }

        var targetSessions = sessions.ToList();
        if (!OperatingSystem.IsWindows())
        {
            return new WindowArrangeResult(0, targetSessions.Count, mode, 0, 0);
        }

        var workArea = GetPrimaryWorkArea();
        if (targetSessions.Count == 0)
        {
            return new WindowArrangeResult(0, 0, mode, workArea.Width, workArea.Height);
        }

        var pidToOrder = new Dictionary<uint, int>();
        for (var i = 0; i < targetSessions.Count; i++)
        {
            if (targetSessions[i].ProcessId > 0)
            {
                pidToOrder[(uint)targetSessions[i].ProcessId] = i;
            }
        }

        var state = new EnumState(pidToOrder);
        var gcHandle = GCHandle.Alloc(state);
        try
        {
            unsafe
            {
                _ = EnumWindows(&OnEnumWindow, GCHandle.ToIntPtr(gcHandle));
            }
        }
        finally
        {
            gcHandle.Free();
        }

        var handles = state.Matched.Values.ToList();
        var rects = WindowLayoutCalculator.ComputeRects(handles.Count, workArea, mode, preferredColumns);
        var arranged = 0;

        for (var i = 0; i < handles.Count; i++)
        {
            var hwnd = handles[i];
            var rect = rects[i];
            _ = ShowWindow(hwnd, SwRestore);
            if (SetWindowPos(hwnd, nint.Zero, rect.X, rect.Y, rect.Width, rect.Height, SwpNoActivate | SwpShowWindow))
            {
                arranged++;
            }
        }

        var skipped = Math.Max(0, targetSessions.Count - arranged);
        return new WindowArrangeResult(arranged, skipped, mode, workArea.Width, workArea.Height);
    }

    /// <summary>查询主显示器可用工作区（自动排除任务栏占用区域）。</summary>
    /// <returns>工作区矩形。</returns>
    private static WindowRect GetPrimaryWorkArea()
    {
        if (SystemParametersInfo(SpiGetWorkArea, 0, out var rc, 0) &&
            rc.Right > rc.Left &&
            rc.Bottom > rc.Top)
        {
            return new WindowRect(rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top);
        }

        return new WindowRect(0, 0, 1920, 1040);
    }

    /// <summary>原生 Win32 <c>EnumWindows</c> 回调函数（无反射，NativeAOT 安全）。</summary>
    /// <param name="hwnd">当前枚举到的顶层窗口句柄。</param>
    /// <param name="lParam">指向 <see cref="EnumState"/> 的 <see cref="GCHandle"/> 指针。</param>
    /// <returns>返回 1 继续枚举。</returns>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnEnumWindow(nint hwnd, nint lParam)
    {
        if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != nint.Zero)
        {
            return 1;
        }

        if (GCHandle.FromIntPtr(lParam).Target is not EnumState state)
        {
            return 0;
        }

        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (state.PidToOrder.TryGetValue(pid, out var order) && !state.Matched.ContainsKey(order))
        {
            state.Matched[order] = hwnd;
        }

        return 1;
    }

    /// <summary>Win32 <c>EnumWindows</c> 枚举顶层窗口。</summary>
    /// <param name="lpEnumFunc">原生回调函数指针。</param>
    /// <param name="lParam">上下文参数。</param>
    /// <returns>成功返回 <see langword="true"/>。</returns>
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumWindows(delegate* unmanaged[Stdcall]<nint, nint, int> lpEnumFunc, nint lParam);

    /// <summary>Win32 <c>IsWindowVisible</c> 判断窗口是否可见。</summary>
    /// <param name="hWnd">窗口句柄。</param>
    /// <returns>可见返回 <see langword="true"/>。</returns>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hWnd);

    /// <summary>Win32 <c>GetWindow</c> 查询关联窗口。</summary>
    /// <param name="hWnd">窗口句柄。</param>
    /// <param name="uCmd">关系常量。</param>
    /// <returns>关联窗口句柄。</returns>
    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint hWnd, uint uCmd);

    /// <summary>Win32 <c>GetWindowThreadProcessId</c> 读取窗口所属进程 PID。</summary>
    /// <param name="hWnd">窗口句柄。</param>
    /// <param name="lpdwProcessId">输出进程 ID。</param>
    /// <returns>线程 ID。</returns>
    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    /// <summary>Win32 <c>ShowWindow</c> 还原或改变窗口显示状态。</summary>
    /// <param name="hWnd">窗口句柄。</param>
    /// <param name="nCmdShow">显示命令。</param>
    /// <returns>此前可见返回 <see langword="true"/>。</returns>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hWnd, int nCmdShow);

    /// <summary>Win32 <c>SetWindowPos</c> 移动并调整窗口位置与尺寸。</summary>
    /// <param name="hWnd">窗口句柄。</param>
    /// <param name="hWndInsertAfter">Z 序插入目标。</param>
    /// <param name="x">X 坐标。</param>
    /// <param name="y">Y 坐标。</param>
    /// <param name="cx">宽度。</param>
    /// <param name="cy">高度。</param>
    /// <param name="uFlags">标志位。</param>
    /// <returns>成功返回 <see langword="true"/>。</returns>
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(
        nint hWnd,
        nint hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    /// <summary>Win32 <c>SystemParametersInfoW</c> 查询系统工作区矩形。</summary>
    /// <param name="uiAction">查询动作编号。</param>
    /// <param name="uiParam">保留参数。</param>
    /// <param name="pvParam">输出矩形。</param>
    /// <param name="fWinIni">通知标志。</param>
    /// <returns>成功返回 <see langword="true"/>。</returns>
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint uiAction, uint uiParam, out NativeRect pvParam, uint fWinIni);

    /// <summary>封装单次窗口枚举上下文，按会话启动顺序收集目标主窗口句柄。</summary>
    /// <param name="pidToOrder">进程 PID 到排序序号的映射表。</param>
    private sealed class EnumState(Dictionary<uint, int> pidToOrder)
    {
        /// <summary>获取目标 PID 映射表。</summary>
        public Dictionary<uint, int> PidToOrder { get; } = pidToOrder;

        /// <summary>获取按顺序收集到的窗口句柄字典。</summary>
        public SortedDictionary<int, nint> Matched { get; } = new();
    }

    /// <summary>对应 Win32 <c>RECT</c> 结构体。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        /// <summary>左边界。</summary>
        public int Left;

        /// <summary>上边界。</summary>
        public int Top;

        /// <summary>右边界。</summary>
        public int Right;

        /// <summary>下边界。</summary>
        public int Bottom;
    }
}
