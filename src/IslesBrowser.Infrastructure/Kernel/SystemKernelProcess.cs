using System.Diagnostics;

namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 基于 <see cref="Process"/> 的真实操作系统内核进程包装实现。
/// </summary>
internal sealed class SystemKernelProcess : IKernelProcess
{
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
    public bool CloseMainWindow() => _process.CloseMainWindow();

    /// <inheritdoc />
    public Task WaitForExitAsync(CancellationToken cancellationToken = default) =>
        _process.WaitForExitAsync(cancellationToken);

    /// <inheritdoc />
    public bool WaitForExit(TimeSpan timeout) =>
        _process.WaitForExit((int)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue));

    /// <inheritdoc />
    public void Kill(bool entireProcessTree) => _process.Kill(entireProcessTree);

    /// <inheritdoc />
    public void Dispose() => _process.Dispose();
}
