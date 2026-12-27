using System.Diagnostics;
using System.Net.Sockets;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Storage;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 面向桌面端「自动化任务中心」与本地定时任务调度器的跨平台受控脚本执行器：
/// 自动定位同级或构建输出目录中的 <c>isles</c> CLI（无原生宿主时回退 <c>dotnet isles.dll</c>），
/// 以严格子进程树清理守卫执行 <c>isles run</c> / <c>isles batch run</c>，并将定时任务结果原子回写至 SQLite。
/// </summary>
public sealed class LocalAutomationTaskRunner : IAutomationTaskRunner
{
    private static readonly TimeSpan DefaultRunTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DefaultBatchRunTimeout = TimeSpan.FromHours(1);

    private readonly IAppStoragePaths _paths;
    private readonly IAutomationScheduleRepository _schedules;
    private readonly TimeSpan _runTimeout;
    private readonly TimeSpan _batchRunTimeout;
    private readonly Func<CancellationToken, Task<AutomationTaskHost>>? _taskHostFactory;

    /// <summary>初始化本地自动化任务执行器。</summary>
    /// <param name="paths">本机存储路径接口。</param>
    /// <param name="schedules">定时自动化任务仓储。</param>
    /// <param name="runTimeout">单次执行超时上限，防止挂起任务阻塞后台调度器（默认单个环境 10 分钟，按分组或全部环境批量运行 1 小时）。</param>
    /// <param name="taskHostFactory">
    /// 可选单次任务宿主工厂。桌面端全程独占 <c>workspace-host.lock</c>，子进程 CLI 无法自建宿主，
    /// 因此须由桌面端为每次任务临时提供宿主；宿主关闭时也会关掉该任务启动的浏览器。
    /// </param>
    public LocalAutomationTaskRunner(
        IAppStoragePaths paths,
        IAutomationScheduleRepository schedules,
        TimeSpan? runTimeout = null,
        Func<CancellationToken, Task<AutomationTaskHost>>? taskHostFactory = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _schedules = schedules ?? throw new ArgumentNullException(nameof(schedules));
        var timeout = runTimeout ?? DefaultRunTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(runTimeout), timeout, "Run timeout must be positive.");
        }

        _runTimeout = timeout;
        _batchRunTimeout = runTimeout ?? DefaultBatchRunTimeout;
        _taskHostFactory = taskHostFactory;
    }

    /// <summary>
    /// 校验脚本路径为不含引号/控制字符的绝对 <c>.mjs</c> / <c>.js</c> 路径（杜绝从篡改回执或外部输入注入 CLI 参数开关）。
    /// </summary>
    /// <param name="rawScriptPath">原始脚本路径。</param>
    /// <returns>规范化的绝对脚本路径。</returns>
    internal static string ValidateScriptPath(string rawScriptPath)
    {
        var trimmed = (rawScriptPath ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Length > AutomationScheduleDraft.MaxScriptPathLength)
        {
            throw new ArgumentException($"Script path must be between 1 and {AutomationScheduleDraft.MaxScriptPathLength} characters.", nameof(rawScriptPath));
        }

        if (trimmed.StartsWith('-'))
        {
            throw new ArgumentException("Script path must not start with '-'.", nameof(rawScriptPath));
        }

        if (trimmed.Any(ch => char.IsControl(ch) || ch is '"' or '\''))
        {
            throw new ArgumentException("Script path must not contain quotes or control characters.", nameof(rawScriptPath));
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            throw new ArgumentException("Script path must be an absolute path.", nameof(rawScriptPath));
        }

        var full = Path.GetFullPath(trimmed);
        var ext = Path.GetExtension(full);
        if (!string.Equals(ext, ".mjs", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".js", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Automation script must use the .mjs or .js extension.", nameof(rawScriptPath));
        }

        return full;
    }

    /// <inheritdoc />
    public async Task<(bool Succeeded, int ExitCode, string Summary)> RunScriptForProfileAsync(
        string scriptPath,
        Guid profileId,
        bool headless = true,
        CancellationToken cancellationToken = default)
    {
        if (profileId == Guid.Empty)
        {
            throw new ArgumentException("Profile ID cannot be empty.", nameof(profileId));
        }

        var validatedScript = ValidateScriptPath(scriptPath);
        if (!File.Exists(validatedScript))
        {
            return (false, 1, $"Automation script not found: '{validatedScript}'.");
        }

        var args = new List<string>
        {
            "--data-dir", _paths.DataDirectory,
            "--json",
            "run", validatedScript,
            "--profile", profileId.ToString("D"),
        };
        if (headless)
        {
            args.Add("--headless");
        }

        return await RunCliAsync(args, _runTimeout, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<(bool Succeeded, int ExitCode, string Summary)> RunScheduleAsync(
        AutomationSchedule schedule,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        if (schedule.TargetDeleted)
        {
            const string orphanMsg = "Target profile was deleted; the schedule was not run. Delete it or assign a new target.";
            await _schedules.RecordRunResultAsync(schedule.Id, DateTimeOffset.UtcNow, false, orphanMsg, CancellationToken.None).ConfigureAwait(false);
            return (false, 1, orphanMsg);
        }

        string validatedScript;
        try
        {
            validatedScript = ValidateScriptPath(schedule.ScriptPath);
        }
        catch (ArgumentException ex)
        {
            await _schedules.RecordRunResultAsync(schedule.Id, DateTimeOffset.UtcNow, false, ex.Message, CancellationToken.None).ConfigureAwait(false);
            return (false, 1, ex.Message);
        }

        if (!File.Exists(validatedScript))
        {
            var missingMsg = $"Automation script not found: '{validatedScript}'.";
            await _schedules.RecordRunResultAsync(schedule.Id, DateTimeOffset.UtcNow, false, missingMsg, CancellationToken.None).ConfigureAwait(false);
            return (false, 1, missingMsg);
        }

        List<string> args;
        if (schedule.TargetProfileId is Guid targetId)
        {
            args =
            [
                "--data-dir", _paths.DataDirectory,
                "--json",
                "run", validatedScript,
                "--profile", targetId.ToString("D"),
            ];
        }
        else
        {
            var batchDir = Path.Combine(
                _paths.DataDirectory,
                "artifacts",
                $"sched-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..28]);
            Directory.CreateDirectory(batchDir);
            args =
            [
                "--data-dir", _paths.DataDirectory,
                "--json",
                "batch", "run", validatedScript,
                "--artifacts", batchDir,
                "--report-out", Path.Combine(batchDir, "batch-report.json"),
                "--markdown-out", Path.Combine(batchDir, "batch-report.md"),
            ];
            if (!string.IsNullOrWhiteSpace(schedule.TargetGroupName))
            {
                args.Add("--group");
                args.Add(schedule.TargetGroupName);
            }
            else
            {
                args.Add("--all");
            }
        }

        if (schedule.Headless)
        {
            args.Add("--headless");
        }

        var timeout = schedule.TargetProfileId is null ? _batchRunTimeout : _runTimeout;
        var result = await RunCliAsync(args, timeout, cancellationToken).ConfigureAwait(false);
        await _schedules.RecordRunResultAsync(
            schedule.Id,
            DateTimeOffset.UtcNow,
            result.Succeeded,
            result.Succeeded ? null : result.Summary,
            CancellationToken.None).ConfigureAwait(false);
        return result;
    }

    /// <summary>按当前平台解析 <c>isles</c> 可执行程序或 <c>dotnet isles.dll</c> 启动参数。</summary>
    /// <param name="args">命令行参数列表。</param>
    /// <returns>解析成功返回进程启动配置，找不到 CLI 返回 <see langword="null"/>。</returns>
    internal static ProcessStartInfo? TryCreateCliStartInfo(IReadOnlyList<string> args)
    {
        var exeName = OperatingSystem.IsWindows() ? "isles.exe" : "isles";
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, exeName),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "IslesBrowser.Cli", "bin", "Release", "net10.0", exeName)),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "IslesBrowser.Cli", "bin", "Debug", "net10.0", exeName)),
        };

        string? fileName = null;
        string? dllPrefix = null;
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                fileName = candidate;
                break;
            }
        }

        if (fileName is null)
        {
            var dllCandidates = new[]
            {
                Path.Combine(baseDir, "isles.dll"),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "IslesBrowser.Cli", "bin", "Release", "net10.0", "isles.dll")),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "IslesBrowser.Cli", "bin", "Debug", "net10.0", "isles.dll")),
            };
            foreach (var dll in dllCandidates)
            {
                if (File.Exists(dll))
                {
                    fileName = "dotnet";
                    dllPrefix = dll;
                    break;
                }
            }
        }

        if (fileName is null)
        {
            return null;
        }

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (dllPrefix is not null)
        {
            psi.ArgumentList.Add(dllPrefix);
        }

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        return psi;
    }

    /// <summary>
    /// 执行 CLI；能提供任务宿主时一律经它运行，即使本地自动化 API 已开启：CLI 超时或被取消时来不及自己关闭浏览器，由任务宿主负责收尾。
    /// </summary>
    /// <param name="args">命令行参数。</param>
    /// <param name="timeout">单次执行超时上限。</param>
    /// <param name="ct">调用方取消令牌。</param>
    /// <returns>结果元组。</returns>
    private async Task<(bool Succeeded, int ExitCode, string Summary)> RunCliAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var psi = TryCreateCliStartInfo(args);
        if (psi is null)
        {
            return (false, 1, "Unable to locate 'isles' CLI executable next to IslesBrowser.Desktop.");
        }

        if (_taskHostFactory is null)
        {
            return await InvokeCliAsync(psi, timeout, ct).ConfigureAwait(false);
        }

        AutomationTaskHost taskHost;
        try
        {
            taskHost = await _taskHostFactory(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or SocketException)
        {
            return (false, 1, $"Unable to start the local automation task host: {ex.Message}");
        }

        await using (taskHost.ConfigureAwait(false))
        {
            AutomationTaskHostHandoff.Apply(psi.Environment, taskHost.Endpoint);
            return await InvokeCliAsync(psi, timeout, ct).ConfigureAwait(false);
        }
    }

    /// <summary>执行 CLI 进程并在超时、取消或异常退出时强杀整个子进程树防止残留。</summary>
    /// <param name="psi">CLI 进程启动配置。</param>
    /// <param name="timeout">单次执行超时上限。</param>
    /// <param name="ct">调用方取消令牌。</param>
    /// <returns>结果元组。</returns>
    private static async Task<(bool Succeeded, int ExitCode, string Summary)> InvokeCliAsync(
        ProcessStartInfo psi,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(timeout);
        var effectiveCt = linkedCts.Token;

        Process? proc = null;
        Task<string>? outTask = null;
        Task<string>? errTask = null;
        try
        {
            effectiveCt.ThrowIfCancellationRequested();
            proc = Process.Start(psi);
            if (proc is null)
            {
                return (false, 1, "Failed to start 'isles' CLI process.");
            }

            outTask = proc.StandardOutput.ReadToEndAsync(effectiveCt);
            errTask = proc.StandardError.ReadToEndAsync(effectiveCt);
            await proc.WaitForExitAsync(effectiveCt).ConfigureAwait(false);
            var stdOut = await outTask.ConfigureAwait(false);
            var stdErr = await errTask.ConfigureAwait(false);
            var ok = proc.ExitCode == 0;
            var summary = ok
                ? "Completed successfully."
                : FirstLine(stdErr) ?? FirstLine(stdOut) ?? $"CLI exited with code {proc.ExitCode}.";
            return (ok, proc.ExitCode, summary);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, 124, $"Automation script timed out after {(int)timeout.TotalSeconds}s.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            return (false, 1, $"Failed to start 'isles' CLI process: {ex.Message}");
        }
        finally
        {
            if (proc is not null)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        try
                        {
                            proc.Kill(entireProcessTree: true);
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                        {
                        }

                        try
                        {
                            using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                            await proc.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
                        {
                        }
                    }
                }
                finally
                {
                    proc.Dispose();
                }
            }

            foreach (var t in new[] { outTask, errTask })
            {
                if (t is null)
                {
                    continue;
                }

                try
                {
                    await t.WaitAsync(TimeSpan.FromMilliseconds(300), CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }
        }
    }

    /// <summary>提取首条非空文本行作为状态摘要。</summary>
    /// <param name="text">原始输出文本。</param>
    /// <returns>首条非空行或 <see langword="null"/>。</returns>
    private static string? FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Length > 0)
            {
                return line.Length > 240 ? line[..240] : line;
            }
        }

        return null;
    }
}
