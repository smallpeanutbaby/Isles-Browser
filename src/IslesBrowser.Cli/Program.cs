using System.Runtime.InteropServices;
using System.Text;

namespace IslesBrowser.Cli;

/// <summary>
/// Isles Browser 命令行工具入口点。
/// </summary>
public static class Program
{
    /// <summary>
    /// 挂载 <c>Ctrl+C</c> 与终止信号的优雅取消处理并运行 CLI 主路由器。
    /// </summary>
    /// <param name="args">
    /// 进程启动参数。
    /// </param>
    /// <returns>
    /// 进程退出码。
    /// </returns>
    public static async Task<int> Main(string[] args)
    {
        try
        {
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            Console.InputEncoding = utf8NoBom;
            Console.OutputEncoding = utf8NoBom;
        }
        catch (IOException)
        {
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        // 服务管理器与 kill 默认发送 SIGTERM，同样要先关闭浏览器并释放宿主锁再退出。
        using var terminateSignal = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            cts.Cancel();
        });

        return await CliApplication.RunAsync(args, Console.In, Console.Out, Console.Error, cts.Token).ConfigureAwait(false);
    }
}
