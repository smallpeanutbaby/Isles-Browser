using System.IO.Pipes;
using System.Text.Json;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Storage;

namespace IslesBrowser.Cli;

/// <summary>
/// 浏览器内零侵入 Side Panel 扩展（形态 2）的 Chromium Native Messaging 本地宿主桥接器（<c>isles --sidepanel-native-host</c>）：
/// 从标准输入/输出读写 4 字节小端长度前缀 UTF-8 JSON 帧，并转发至当前活动宿主的 OS ACL 命名管道；
/// 当活动宿主离线或命名管道不可达时严格 Fail-Closed 返回结构化错误帧并退出，绝不私自拉起本地 <c>ProfileSessionManager</c>。
/// </summary>
public static class CliSidePanelNativeHost
{
    private const int PipeConnectTimeoutMs = 3000;

    /// <summary>
    /// 运行 Native Messaging 双向桥接循环。
    /// </summary>
    /// <param name="paths">应用存储路径。</param>
    /// <param name="inputStream">输入二进制流（生产为 <c>Console.OpenStandardInput()</c>）。</param>
    /// <param name="outputStream">输出二进制流（生产为 <c>Console.OpenStandardOutput()</c>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>进程退出码（0 表示优雅结束，1 表示宿主离线或握手失败）。</returns>
    public static async Task<int> RunAsync(
        AppPaths paths,
        Stream inputStream,
        Stream outputStream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(inputStream);
        ArgumentNullException.ThrowIfNull(outputStream);

        string? firstFrame;
        try
        {
            firstFrame = await SidePanelPipeBridge.ReadFramedJsonAsync(inputStream, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException)
        {
            return 1;
        }

        if (string.IsNullOrWhiteSpace(firstFrame))
        {
            return 0;
        }

        string? pipeName;
        string? handshakeDataDir = null;
        try
        {
            using var doc = JsonDocument.Parse(firstFrame);
            pipeName = doc.RootElement.TryGetProperty("pipeName", out var pEl) ? pEl.GetString() : null;
            if (doc.RootElement.TryGetProperty("dataDirectory", out var dEl) && dEl.ValueKind == JsonValueKind.String)
            {
                handshakeDataDir = dEl.GetString();
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            await SidePanelPipeBridge.WriteFramedJsonAsync(
                outputStream,
                SidePanelPipeBridge.BuildErrorJson("invalid_json", "Native Messaging handshake frame is not a valid JSON object."),
                cancellationToken).ConfigureAwait(false);
            return 1;
        }

        if (string.IsNullOrWhiteSpace(pipeName) || !pipeName.StartsWith("isles-sidepanel-", StringComparison.Ordinal))
        {
            await SidePanelPipeBridge.WriteFramedJsonAsync(
                outputStream,
                SidePanelPipeBridge.BuildErrorJson("invalid_pipe_name", "Side Panel handshake must specify a valid 'isles-sidepanel-*' pipeName."),
                cancellationToken).ConfigureAwait(false);
            return 1;
        }

        var effectivePaths = !string.IsNullOrWhiteSpace(handshakeDataDir)
            ? new AppPaths(handshakeDataDir)
            : paths;

        // Fail-Closed 检查：若工作区无活动宿主锁且管道不可连，绝不回退启动本地 ProfileSessionManager。
        var activeLock = WorkspaceHostLockManager.TryReadActiveRecord(effectivePaths.LocksDirectory);
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(PipeConnectTimeoutMs, cancellationToken).ConfigureAwait(false);

            // 先把首帧 hello 原样送往宿主机服务端（宿主机将通过 GetNamedPipeClientProcessId 核验本进程父谱系）。
            await SidePanelPipeBridge.WriteFramedJsonAsync(pipe, firstFrame, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            var reason = activeLock is null
                ? "No active Isles Browser desktop/daemon host is running for this workspace (fail-closed)."
                : $"Active Isles Browser host (PID {activeLock.ProcessId}) Side Panel pipe is unreachable.";
            await SidePanelPipeBridge.WriteFramedJsonAsync(
                outputStream,
                SidePanelPipeBridge.BuildErrorJson("host_offline", reason),
                cancellationToken).ConfigureAwait(false);
            return 1;
        }

        using var bridgeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var inboundTask = PumpFramesAsync(inputStream, pipe, bridgeCts);
        var outboundTask = PumpFramesAsync(pipe, outputStream, bridgeCts);

        // 桌面端断开后，对浏览器标准输入的读取仍会一直阻塞；任一方向结束就返回，让进程退出。
        await Task.WhenAny(inboundTask, outboundTask).ConfigureAwait(false);
        await bridgeCts.CancelAsync().ConfigureAwait(false);
        return 0;
    }

    /// <summary>单向转发 Native Messaging 帧直至流关闭或任一方向取消。</summary>
    /// <param name="source">源流。</param>
    /// <param name="destination">目标流。</param>
    /// <param name="cts">共享取消令牌源。</param>
    /// <returns>异步转发任务。</returns>
    private static async Task PumpFramesAsync(Stream source, Stream destination, CancellationTokenSource cts)
    {
        try
        {
            while (!cts.IsCancellationRequested)
            {
                var frame = await SidePanelPipeBridge.ReadFramedJsonAsync(source, cts.Token).ConfigureAwait(false);
                if (frame is null)
                {
                    break;
                }

                await SidePanelPipeBridge.WriteFramedJsonAsync(destination, frame, cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or InvalidDataException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            try
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
