using System.Diagnostics;
using IslesBrowser.Infrastructure.Kernel;
using Xunit;

namespace IslesBrowser.Tests.Kernel;

/// <summary>
/// 验证 <see cref="SystemKernelProcess"/> 对真实操作系统进程的正常退出请求。
/// </summary>
public sealed class SystemKernelProcessTests
{
    /// <summary>
    /// 验证 POSIX 平台上的关闭请求以 <c>SIGTERM</c> 送达，使浏览器无需强杀即可退出。
    /// </summary>
    [Fact]
    public void CloseMainWindow_OnPosix_TerminatesProcessBySignal()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("SIGTERM based shutdown only applies to POSIX platforms.");
        }

        using var process = new SystemKernelProcess(Process.Start("/bin/sleep", "30"));

        Assert.True(process.CloseMainWindow());
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(10)));
        Assert.True(process.HasExited);
        Assert.False(process.CloseMainWindow());
    }
}
