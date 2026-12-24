using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Runtime;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 基于受控本地 CDP 的多窗口操作同步器实现：
/// 选定 1 个主控运行中环境 + N 个从属运行中环境后，后台轻量轮询主控页面捕获的归一化点击、输入、滚轮与 URL 导航事件，
/// 并通过本地回环 CDP 附带可配置拟人随机延迟抖动（<c>jitterMinMs..jitterMaxMs</c>）重放至全部活跃从属窗口；
/// 同时支持显式调用 <see cref="BroadcastAsync"/> 在主从窗口间同步执行导航、点击、输入、滚动或脚本求值。
/// </summary>
public sealed class CdpWindowSynchronizer : IWindowSynchronizer
{
    private const int PollIntervalMs = 160;
    private const string InstallAndDrainMasterScript = """
        (() => {
          if (!window.__islesSyncInstalled) {
            window.__islesSyncInstalled = true;
            window.__islesSyncQueue = [];
            const push = (evt) => {
              if (window.__islesSyncQueue.length < 64) {
                window.__islesSyncQueue.push(evt);
              }
            };
            document.addEventListener('click', (e) => {
              if (!e.isTrusted) return;
              const w = Math.max(1, window.innerWidth || 1);
              const h = Math.max(1, window.innerHeight || 1);
              push({ kind: 'clickRatio', rx: Math.min(1, Math.max(0, e.clientX / w)), ry: Math.min(1, Math.max(0, e.clientY / h)) });
            }, true);
            document.addEventListener('wheel', (e) => {
              if (!e.isTrusted) return;
              push({ kind: 'scroll', dx: Number(e.deltaX) || 0, dy: Number(e.deltaY) || 0 });
            }, { capture: true, passive: true });
            document.addEventListener('input', (e) => {
              if (!e.isTrusted) return;
              const t = e.target;
              if (!t || !('value' in t)) return;
              let sel = '';
              if (t.id) sel = '#' + CSS.escape(t.id);
              else if (t.name) sel = t.tagName.toLowerCase() + '[name="' + String(t.name).replace(/"/g, '\\"') + '"]';
              if (sel) push({ kind: 'type', selector: sel, text: String(t.value ?? '') });
            }, true);
          }
          const drained = window.__islesSyncQueue.splice(0, window.__islesSyncQueue.length);
          return { url: String(location.href || ''), events: drained };
        })()
        """;

    private readonly IProfileLauncher _launcher;
    private readonly Func<Guid, CancellationToken, Task>? _customPollLoop;
    private readonly Lock _gate = new();
    private Task _lifecycleTail = Task.CompletedTask;
    private CancellationTokenSource? _loopCts;
    private Task? _pollTask;
    private Guid? _masterId;
    private Guid[] _followerIds = [];
    private int _jitterMinMs = 20;
    private int _jitterMaxMs = 120;
    private DateTimeOffset? _startedAtUtc;
    private long _syncedCount;
    private bool _disposed;

    /// <summary>
    /// 初始化受控 CDP 多窗口同步器。
    /// </summary>
    /// <param name="launcher">受管会话启动器（用于实时解析主从会话本地 CDP 端口）。</param>
    public CdpWindowSynchronizer(IProfileLauncher launcher)
        : this(launcher, customPollLoop: null)
    {
    }

    /// <summary>
    /// 供单元测试注入受控轮询循环的内部构造函数，用于确定性验证并发启停与慢退出收尾。
    /// </summary>
    /// <param name="launcher">受管会话启动器。</param>
    /// <param name="customPollLoop">可选自定义后台轮询循环委托。</param>
    internal CdpWindowSynchronizer(
        IProfileLauncher launcher,
        Func<Guid, CancellationToken, Task>? customPollLoop)
    {
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _customPollLoop = customPollLoop;
    }

    /// <inheritdoc />
    public WindowSyncStatus GetStatus()
    {
        lock (_gate)
        {
            return new WindowSyncStatus(
                Active: _masterId.HasValue,
                MasterProfileId: _masterId,
                FollowerProfileIds: _followerIds.ToArray(),
                SyncedActionsCount: Volatile.Read(ref _syncedCount),
                JitterMinMs: _jitterMinMs,
                JitterMaxMs: _jitterMaxMs,
                StartedAtUtc: _startedAtUtc);
        }
    }

    /// <inheritdoc />
    public Task<WindowSyncStatus> StartAsync(
        Guid masterProfileId,
        IReadOnlyList<Guid> followerProfileIds,
        int jitterMinMs = 20,
        int jitterMaxMs = 120,
        CancellationToken cancellationToken = default)
    {
        if (masterProfileId == Guid.Empty)
        {
            throw new ArgumentException("Master profile ID cannot be empty.", nameof(masterProfileId));
        }

        ArgumentNullException.ThrowIfNull(followerProfileIds);
        var distinctFollowers = followerProfileIds
            .Where(id => id != Guid.Empty && id != masterProfileId)
            .Distinct()
            .ToArray();
        if (distinctFollowers.Length == 0)
        {
            throw new ArgumentException("At least one follower profile ID (distinct from master) is required.", nameof(followerProfileIds));
        }

        if (jitterMinMs < 0 || jitterMinMs > 5000 || jitterMaxMs < jitterMinMs || jitterMaxMs > 5000)
        {
            throw new ArgumentOutOfRangeException(nameof(jitterMinMs), "Jitter range must satisfy 0 <= jitterMinMs <= jitterMaxMs <= 5000.");
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        return RunSerializedAsync(
            async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                }

                var running = _launcher.GetRunningSessions();
                if (!running.TryGetValue(masterProfileId, out var masterSession) || !masterSession.CdpPort.HasValue)
                {
                    throw new InvalidOperationException($"Master profile '{masterProfileId}' must be running with local CDP enabled.");
                }

                // 严格等待旧轮询循环彻底退出后，才允许发布新循环，避免孤儿任务并发运行。
                await StopCoreAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

                lock (_gate)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                }

                running = _launcher.GetRunningSessions();
                if (!running.TryGetValue(masterProfileId, out masterSession) || !masterSession.CdpPort.HasValue)
                {
                    throw new InvalidOperationException($"Master profile '{masterProfileId}' must be running with local CDP enabled.");
                }

                var cts = new CancellationTokenSource();
                lock (_gate)
                {
                    if (_disposed)
                    {
                        cts.Dispose();
                        throw new ObjectDisposedException(nameof(CdpWindowSynchronizer));
                    }

                    _masterId = masterProfileId;
                    _followerIds = distinctFollowers;
                    _jitterMinMs = jitterMinMs;
                    _jitterMaxMs = jitterMaxMs;
                    _startedAtUtc = DateTimeOffset.UtcNow;
                    Volatile.Write(ref _syncedCount, 0);
                    _loopCts = cts;
                    _pollTask = Task.Run(() => RunLoopSafeAsync(masterProfileId, cts), CancellationToken.None);
                }

                return GetStatus();
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task StopAsync() =>
        RunSerializedAsync(
            async () =>
            {
                await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
                return true;
            },
            CancellationToken.None);

    /// <inheritdoc />
    public async Task<WindowSyncBroadcastResult> BroadcastAsync(
        WindowSyncAction action,
        bool includeMaster = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        Guid masterId;
        Guid[] followers;
        int minJitter;
        int maxJitter;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_masterId.HasValue)
            {
                throw new InvalidOperationException("Window synchronizer is not active. Start a sync group first.");
            }

            masterId = _masterId.Value;
            followers = _followerIds.ToArray();
            minJitter = _jitterMinMs;
            maxJitter = _jitterMaxMs;
        }

        var running = _launcher.GetRunningSessions();
        var masterOk = true;
        if (includeMaster)
        {
            if (!running.TryGetValue(masterId, out var masterSession) || !masterSession.CdpPort.HasValue)
            {
                masterOk = false;
            }
            else
            {
                try
                {
                    await ExecuteActionOnPortAsync(masterSession.CdpPort.Value, action, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (IsRecoverableCdpError(ex))
                {
                    masterOk = false;
                }
            }
        }

        var succeeded = new ConcurrentBag<Guid>();
        var skipped = new ConcurrentBag<Guid>();
        var failed = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        var tasks = followers.Select(async followerId =>
        {
            if (!running.TryGetValue(followerId, out var session) || !session.CdpPort.HasValue)
            {
                skipped.Add(followerId);
                return;
            }

            var delayMs = maxJitter > minJitter
                ? RandomNumberGenerator.GetInt32(minJitter, maxJitter + 1)
                : minJitter;
            if (delayMs > 0)
            {
                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                await ExecuteActionOnPortAsync(session.CdpPort.Value, action, cancellationToken).ConfigureAwait(false);
                succeeded.Add(followerId);
            }
            catch (Exception ex) when (IsRecoverableCdpError(ex))
            {
                failed[followerId.ToString("D")] = ex.Message;
            }
        }).ToArray();

        await Task.WhenAll(tasks).ConfigureAwait(false);
        if (!succeeded.IsEmpty || (includeMaster && masterOk))
        {
            Interlocked.Increment(ref _syncedCount);
        }

        return new WindowSyncBroadcastResult(
            MasterSucceeded: masterOk,
            SucceededFollowers: succeeded.ToList(),
            FailedFollowers: new Dictionary<string, string>(failed, StringComparer.Ordinal),
            SkippedFollowers: skipped.ToList());
    }

    /// <inheritdoc />
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        CancellationTokenSource? immediateCts;
        lock (_gate)
        {
            _disposed = true;
            immediateCts = _loopCts;
            previous = _lifecycleTail;
            _lifecycleTail = tcs.Task;
        }

        if (immediateCts is not null)
        {
            try
            {
                await immediateCts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        try
        {
            await previous.ConfigureAwait(false);
            await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            tcs.TrySetResult();
        }
    }

    /// <summary>串行化启停与销毁等生命周期转换，避免并发 Start/Stop/Dispose 交叉发布孤儿后台循环。</summary>
    /// <typeparam name="T">操作返回值类型。</typeparam>
    /// <param name="operation">受保护的异步生命周期操作。</param>
    /// <param name="cancellationToken">等待排队阶段的取消令牌。</param>
    /// <returns>操作返回值。</returns>
    private async Task<T> RunSerializedAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (_gate)
        {
            previous = _lifecycleTail;
            _lifecycleTail = tcs.Task;
        }

        try
        {
            await previous.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _ = previous.ContinueWith(
                static (_, state) => ((TaskCompletionSource)state!).TrySetResult(),
                tcs,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }

        try
        {
            return await operation().ConfigureAwait(false);
        }
        finally
        {
            tcs.TrySetResult();
        }
    }

    /// <summary>在生命周期串行区内取消当前后台循环并等待其彻底退出后再清理引用与释放 CTS。</summary>
    /// <param name="waitCancellationToken">等待旧循环结束的可选取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task StopCoreAsync(CancellationToken waitCancellationToken)
    {
        CancellationTokenSource? cts;
        Task? poll;
        lock (_gate)
        {
            cts = _loopCts;
            poll = _pollTask;
            _masterId = null;
            _followerIds = [];
            _startedAtUtc = null;
        }

        if (cts is not null)
        {
            try
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (poll is not null)
        {
            try
            {
                await poll.WaitAsync(waitCancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!waitCancellationToken.IsCancellationRequested || poll.IsCompleted)
            {
            }
        }

        lock (_gate)
        {
            if (ReferenceEquals(_loopCts, cts))
            {
                _loopCts = null;
            }

            if (ReferenceEquals(_pollTask, poll))
            {
                _pollTask = null;
            }
        }

        cts?.Dispose();
    }

    /// <summary>安全包装后台轮询循环，确保未处理异常不逃逸且自然退出时按引用清理活跃状态。</summary>
    /// <param name="masterProfileId">主控环境标识。</param>
    /// <param name="cts">本次会话专属取消源。</param>
    /// <returns>异步任务。</returns>
    private async Task RunLoopSafeAsync(Guid masterProfileId, CancellationTokenSource cts)
    {
        try
        {
            if (_customPollLoop is not null)
            {
                await _customPollLoop(masterProfileId, cts.Token).ConfigureAwait(false);
            }
            else
            {
                await RunMasterMirrorLoopAsync(masterProfileId, cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableCdpError(ex))
        {
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_loopCts, cts))
                {
                    _masterId = null;
                    _followerIds = [];
                    _startedAtUtc = null;
                }
            }
        }
    }

    /// <summary>后台轮询主控窗口 DOM 事件队列与 URL 变化，并将捕获事件广播至所有活跃从属窗口。</summary>
    /// <param name="masterProfileId">主控环境标识。</param>
    /// <param name="ct">停止令牌。</param>
    /// <returns>后台循环任务。</returns>
    private async Task RunMasterMirrorLoopAsync(Guid masterProfileId, CancellationToken ct)
    {
        string? lastUrl = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var running = _launcher.GetRunningSessions();
                if (!running.TryGetValue(masterProfileId, out var masterSession) || !masterSession.CdpPort.HasValue)
                {
                    break;
                }

                var (_, snapshot) = await CdpClient.EvaluateAsync(
                    masterSession.CdpPort.Value,
                    InstallAndDrainMasterScript,
                    targetId: null,
                    awaitPromise: false,
                    ct).ConfigureAwait(false);

                if (snapshot.ValueKind == JsonValueKind.Object)
                {
                    var currentUrl = snapshot.TryGetProperty("url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String
                        ? urlEl.GetString()
                        : null;
                    if (!string.IsNullOrWhiteSpace(currentUrl) &&
                        lastUrl is not null &&
                        !string.Equals(currentUrl, lastUrl, StringComparison.Ordinal) &&
                        (currentUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         currentUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                    {
                        await BroadcastAsync(
                            new WindowSyncAction { Kind = WindowSyncActionKind.Navigate, Url = currentUrl },
                            includeMaster: false,
                            ct).ConfigureAwait(false);
                    }

                    lastUrl = currentUrl;

                    if (snapshot.TryGetProperty("events", out var eventsEl) && eventsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var evt in eventsEl.EnumerateArray())
                        {
                            if (evt.ValueKind != JsonValueKind.Object)
                            {
                                continue;
                            }

                            var kind = evt.TryGetProperty("kind", out var kEl) ? kEl.GetString() : null;
                            WindowSyncAction? action = kind switch
                            {
                                "clickRatio" when evt.TryGetProperty("rx", out var rxEl) && evt.TryGetProperty("ry", out var ryEl) &&
                                                  rxEl.TryGetDouble(out var rx) && ryEl.TryGetDouble(out var ry)
                                    => new WindowSyncAction { Kind = WindowSyncActionKind.ClickRatio, RatioX = rx, RatioY = ry },
                                "scroll" when evt.TryGetProperty("dx", out var dxEl) && evt.TryGetProperty("dy", out var dyEl) &&
                                              dxEl.TryGetDouble(out var dx) && dyEl.TryGetDouble(out var dy)
                                    => new WindowSyncAction { Kind = WindowSyncActionKind.Scroll, DeltaX = dx, DeltaY = dy },
                                "type" when evt.TryGetProperty("selector", out var sEl) && evt.TryGetProperty("text", out var tEl)
                                    => new WindowSyncAction
                                    {
                                        Kind = WindowSyncActionKind.Type,
                                        Selector = sEl.GetString(),
                                        Text = tEl.GetString() ?? string.Empty,
                                        ClearFirst = true,
                                    },
                                _ => null,
                            };

                            if (action is not null)
                            {
                                await BroadcastAsync(action, includeMaster: false, ct).ConfigureAwait(false);
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (IsRecoverableCdpError(ex))
            {
            }

            try
            {
                await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>在单个本地回环 CDP 端口上执行一条同步动作。</summary>
    /// <param name="cdpPort">目标窗口的本地回环 CDP 端口。</param>
    /// <param name="action">同步动作对象。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private static async Task ExecuteActionOnPortAsync(int cdpPort, WindowSyncAction action, CancellationToken ct)
    {
        switch (action.Kind)
        {
            case WindowSyncActionKind.Navigate:
                _ = await CdpClient.NavigateAsync(cdpPort, action.Url ?? string.Empty, null, ct).ConfigureAwait(false);
                break;

            case WindowSyncActionKind.ClickSelector:
                _ = await CdpClient.ClickAsync(cdpPort, action.Selector ?? string.Empty, null, ct).ConfigureAwait(false);
                break;

            case WindowSyncActionKind.ClickRatio:
                var rx = Math.Clamp(action.RatioX ?? 0.5, 0.0, 1.0);
                var ry = Math.Clamp(action.RatioY ?? 0.5, 0.0, 1.0);
                var (_, vp) = await CdpClient.EvaluateAsync(
                    cdpPort,
                    "({ w: window.innerWidth || 1280, h: window.innerHeight || 720 })",
                    null,
                    awaitPromise: false,
                    ct).ConfigureAwait(false);
                var width = vp.ValueKind == JsonValueKind.Object && vp.TryGetProperty("w", out var wEl) && wEl.TryGetDouble(out var vw) && vw > 0 ? vw : 1280.0;
                var height = vp.ValueKind == JsonValueKind.Object && vp.TryGetProperty("h", out var hEl) && hEl.TryGetDouble(out var vh) && vh > 0 ? vh : 720.0;
                _ = await CdpClient.ClickPointAsync(cdpPort, rx * width, ry * height, null, ct).ConfigureAwait(false);
                break;

            case WindowSyncActionKind.Type:
                _ = await CdpClient.TypeAsync(
                    cdpPort,
                    action.Selector,
                    action.Text ?? string.Empty,
                    action.ClearFirst,
                    action.PressEnter,
                    null,
                    ct).ConfigureAwait(false);
                break;

            case WindowSyncActionKind.Scroll:
                _ = await CdpClient.ScrollAsync(cdpPort, action.DeltaX, action.DeltaY, action.Selector, null, ct).ConfigureAwait(false);
                break;

            case WindowSyncActionKind.Evaluate:
                _ = await CdpClient.EvaluateAsync(cdpPort, action.Expression ?? string.Empty, null, awaitPromise: true, ct).ConfigureAwait(false);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(action), action.Kind, "Unsupported sync action kind.");
        }
    }

    /// <summary>判断异常是否属于单窗口可恢复的 CDP/网络/元素异常。</summary>
    /// <param name="ex">捕获的异常。</param>
    /// <returns>可恢复返回 <see langword="true"/>。</returns>
    private static bool IsRecoverableCdpError(Exception ex) =>
        ex is CdpCommandException or HttpRequestException or System.Net.WebSockets.WebSocketException or IOException or ArgumentException or InvalidOperationException;
}
