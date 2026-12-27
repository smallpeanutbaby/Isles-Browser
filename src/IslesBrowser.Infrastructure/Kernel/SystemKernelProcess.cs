using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 基于 <see cref="Process"/> 的真实操作系统内核进程包装实现。
/// </summary>
internal sealed partial class SystemKernelProcess : IKernelProcess
{
    private const uint WmClose = 0x0010;
    private const uint GwOwner = 4;
    private const int SigTerm = 15;

    private readonly Process _process;

    /// <summary>
    /// 包装已启动的操作系统进程对象并启用退出事件通知。
    /// </summary>
    /// <param name="process">
    /// 已启动的托管 <see cref="Process"/> 实例。
    /// </param>
    public SystemKernelProcess(Process process)
    {
        _process = process ?? throw new ArgumentNullException(nameof(process));
        _process.EnableRaisingEvents = true;
    }

    /// <inheritdoc />
    public event EventHandler? Exited
    {
        add => _process.Exited += value;
        remove => _process.Exited -= value;
    }

    /// <inheritdoc />
    public int ProcessId => _process.Id;

    /// <inheritdoc />
    public bool HasExited => _process.HasExited;

    /// <inheritdoc />
    public int ExitCode => _process.ExitCode;

    /// <inheritdoc />
    public bool CloseMainWindow()
    {
        if (_process.HasExited)
        {
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            // Chromium 把 SIGTERM 当作正常退出请求，会先落盘 Cookie 与会话再关闭全部窗口。
            return SendSignal(_process.Id, SigTerm) == 0;
        }

        var request = new CloseRequest((uint)_process.Id);
        var gcHandle = GCHandle.Alloc(request);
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

        return request.Posted;
    }

    /// <inheritdoc />
    public Task WaitForExitAsync(CancellationToken cancellationToken = default) =>
        _process.WaitForExitAsync(cancellationToken);

    /// <inheritdoc />
    public bool WaitForExit(TimeSpan timeout) =>
        _process.WaitForExit((int)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue));

    /// <inheritdoc />
    public void Kill(bool entireProcessTree)
    {
        try
        {
            _process.Kill(entireProcessTree);
        }
        catch (AggregateException ex)
        {
            throw new InvalidOperationException("Part of the browser process tree could not be terminated.", ex);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _process.Dispose();

    /// <summary>原生 <c>EnumWindows</c> 回调：向目标进程的每个可见无主顶层窗口投递关闭消息。</summary>
    /// <param name="hwnd">当前枚举到的顶层窗口句柄。</param>
    /// <param name="lParam">指向 <see cref="CloseRequest"/> 的 <see cref="GCHandle"/> 指针。</param>
    /// <returns>返回 1 继续枚举。</returns>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnEnumWindow(nint hwnd, nint lParam)
    {
        if (GCHandle.FromIntPtr(lParam).Target is not CloseRequest request)
        {
            return 0;
        }

        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == request.ProcessId &&
            IsWindowVisible(hwnd) &&
            GetWindow(hwnd, GwOwner) == nint.Zero &&
            PostMessage(hwnd, WmClose, nint.Zero, nint.Zero))
        {
            request.Posted = true;
        }

        return 1;
    }

    /// <summary>Win32 <c>EnumWindows</c> 枚举顶层窗口。</summary>
    /// <param name="lpEnumFunc">原生回调函数指针。</param>
    /// <param name="lParam">上下文参数。</param>
    /// <returns>成功返回 <see langword="true"/>。</returns>
    [LibraryImport("user32.dll")]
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

    /// <summary>Win32 <c>PostMessageW</c> 异步投递窗口消息。</summary>
    /// <param name="hWnd">目标窗口句柄。</param>
    /// <param name="msg">消息编号。</param>
    /// <param name="wParam">附加参数。</param>
    /// <param name="lParam">附加参数。</param>
    /// <returns>成功返回 <see langword="true"/>。</returns>
    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    /// <summary>POSIX <c>kill</c> 向指定进程发送信号。</summary>
    /// <param name="pid">目标进程 ID。</param>
    /// <param name="signal">信号编号。</param>
    /// <returns>成功返回 0。</returns>
    [LibraryImport("libc", EntryPoint = "kill")]
    private static partial int SendSignal(int pid, int signal);

    /// <summary>封装单次关闭请求的目标进程与投递结果。</summary>
    /// <param name="processId">目标进程 ID。</param>
    private sealed class CloseRequest(uint processId)
    {
        /// <summary>获取目标进程 ID。</summary>
        public uint ProcessId { get; } = processId;

        /// <summary>获取或设置是否至少投递了一条关闭消息。</summary>
        public bool Posted { get; set; }
    }
}
