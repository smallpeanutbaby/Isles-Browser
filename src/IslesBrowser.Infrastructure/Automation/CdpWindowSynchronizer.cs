using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Infrastructure.Logging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 基于受控本地 CDP 的多窗口操作同步器实现：
/// 选定 1 个主控运行中环境 + N 个从属运行中环境后，后台轻量轮询主控页面捕获的归一化点击、输入、滚轮与 URL 导航事件，
/// 并通过本地回环 CDP 附带可配置拟人随机延迟抖动（<c>jitterMinMs..jitterMaxMs</c>）重放至全部活跃从属窗口；
/// 同时支持显式调用 <see cref="BroadcastAsync"/> 在主从窗口间同步执行导航、点击、输入、滚动或脚本求值。
/// </summary>
public sealed class CdpWindowSynchronizer : IWindowSynchronizer
{
    /// <summary>单条同步动作允许的最大 CSS 选择器字符长度。</summary>
    internal const int MaxSelectorLength = 512;

    /// <summary>单条输入同步动作允许的最大文本字符长度。</summary>
    internal const int MaxTypeTextLength = 4096;

    /// <summary>单条导航同步动作允许的最大 URL 字符长度。</summary>
    internal const int MaxUrlLength = 2048;

    /// <summary>单条显式脚本求值动作允许的最大表达式字符长度。</summary>
    internal const int MaxExpressionLength = 16384;

    /// <summary>单次轮询允许处理的事件条数上限。</summary>
    internal const int MaxDrainEventsPerPoll = 64;

    /// <summary>单次轮询全部事件合计允许的最大 UTF-8 字节预算（64 KB）。</summary>
    internal const int MaxDrainPayloadUtf8Bytes = 65536;

    private const int PollIntervalMs = 160;
    private const string InstallAndDrainMasterScript = """
        (() => {
          const MAX_EVENTS = 64;
          const MAX_SEL = 512;
          const MAX_TEXT = 4096;
          const MAX_URL = 2048;
          const MAX_QUEUE_CHARS = 32768;
          if (!window.__islesSyncInstalled) {
            window.__islesSyncInstalled = true;
            window.__islesSyncQueue = [];
            window.__islesSyncQueueChars = 0;
            const push = (evt, cost) => {
              if (window.__islesSyncQueue.length < MAX_EVENTS && (window.__islesSyncQueueChars + cost) <= MAX_QUEUE_CHARS) {
                window.__islesSyncQueue.push(evt);
                window.__islesSyncQueueChars += cost;
              }
            };
            document.addEventListener('click', (e) => {
              if (!e.isTrusted) return;
              const w = Math.max(1, window.innerWidth || 1);
              const h = Math.max(1, window.innerHeight || 1);
              push({ kind: 'clickRatio', rx: Math.min(1, Math.max(0, e.clientX / w)), ry: Math.min(1, Math.max(0, e.clientY / h)) }, 32);
            }, true);
            document.addEventListener('wheel', (e) => {
              if (!e.isTrusted) return;
              push({ kind: 'scroll', dx: Number(e.deltaX) || 0, dy: Number(e.deltaY) || 0 }, 32);
            }, { capture: true, passive: true });
            document.addEventListener('input', (e) => {
              if (!e.isTrusted) return;
              const t = e.target;
              if (!t || !('value' in t)) return;
              let sel = '';
              if (t.id) sel = '#' + CSS.escape(t.id);
              else if (t.name) sel = t.tagName.toLowerCase() + '[name="' + String(t.name).replace(/"/g, '\\"') + '"]';
              const text = String(t.value ?? '');
              if (sel && sel.length <= MAX_SEL && text.length <= MAX_TEXT) {
                push({ kind: 'type', selector: sel, text }, sel.length + text.length + 24);
              }
            }, true);
          }
          const drained = window.__islesSyncQueue.splice(0, window.__islesSyncQueue.length);
          window.__islesSyncQueueChars = 0;
          const rawUrl = String(location.href || '');
          return { url: rawUrl.length <= MAX_URL ? rawUrl : '', events: drained };
        })()
        """;

    private readonly IProfileLauncher _launcher;
    private readonly ILogger<CdpWindowSynchronizer> _logger;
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
    /// <param name="logger">可选诊断日志记录器。</param>
    public CdpWindowSynchronizer(
        IProfileLauncher launcher,
        ILogger<CdpWindowSynchronizer>? logger = null)
        : this(launcher, customPollLoop: null, logger)
    {
    }

    /// <summary>
    /// 供单元测试注入受控轮询循环的内部构造函数，用于确定性验证并发启停与慢退出收尾。
    /// </summary>
    /// <param name="launcher">受管会话启动器。</param>
    /// <param name="customPollLoop">可选自定义后台轮询循环委托。</param>
    /// <param name="logger">可选诊断日志记录器。</param>
    internal CdpWindowSynchronizer(
        IProfileLauncher launcher,
        Func<Guid, CancellationToken, Task>? customPollLoop,
        ILogger<CdpWindowSynchronizer>? logger = null)
    {
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _customPollLoop = customPollLoop;
        _logger = logger ?? NullLogger<CdpWindowSynchronizer>.Instance;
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
        ValidateActionBounds(action);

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
                    var (nextUrl, actions, droppedCount) = ParseBoundedMirrorSnapshot(snapshot, lastUrl, _logger);
                    if (nextUrl is not null)
                    {
                        lastUrl = nextUrl;
                    }

                    _ = droppedCount;
                    foreach (var action in actions)
                    {
                        await BroadcastAsync(action, includeMaster: false, ct).ConfigureAwait(false);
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

    /// <summary>
    /// 校验单条显式同步动作的字段长度与 UTF-8 字节上限，防止超大载荷通过多窗口同步放大。
    /// </summary>
    /// <param name="action">待广播同步动作。</param>
    internal static void ValidateActionBounds(WindowSyncAction action)
    {
        if (action.Selector is { Length: > MaxSelectorLength })
        {
            throw new ArgumentException($"Sync action selector exceeds maximum length ({MaxSelectorLength} chars).", nameof(action));
        }

        if (action.Text is { Length: > MaxTypeTextLength })
        {
            throw new ArgumentException($"Sync action text exceeds maximum length ({MaxTypeTextLength} chars).", nameof(action));
        }

        if (action.Url is { Length: > MaxUrlLength })
        {
            throw new ArgumentException($"Sync action URL exceeds maximum length ({MaxUrlLength} chars).", nameof(action));
        }

        if (action.Expression is { Length: > MaxExpressionLength })
        {
            throw new ArgumentException($"Sync action expression exceeds maximum length ({MaxExpressionLength} chars).", nameof(action));
        }

        var estimatedBytes = EstimateActionUtf8Bytes(action);
        if (estimatedBytes > MaxDrainPayloadUtf8Bytes)
        {
            throw new ArgumentException($"Sync action UTF-8 payload ({estimatedBytes} bytes) exceeds limit ({MaxDrainPayloadUtf8Bytes} bytes).", nameof(action));
        }
    }

    /// <summary>
    /// 解析主控页面单轮回传快照并严格执行单字段长度、事件数量（64）及累计 UTF-8 字节预算（64 KB）上限；
    /// 超限事件将被静默丢弃并记录不含敏感内容的受控告警。
    /// </summary>
    /// <param name="snapshot">主控页面返回的 JSON 对象。</param>
    /// <param name="previousUrl">上一轮记录的主控 URL。</param>
    /// <param name="logger">可选诊断日志记录器。</param>
    /// <returns>更新后的 URL、受控动作列表及丢弃事件计数。</returns>
    internal static (string? NextUrl, IReadOnlyList<WindowSyncAction> Actions, int DroppedCount) ParseBoundedMirrorSnapshot(
        JsonElement snapshot,
        string? previousUrl,
        ILogger? logger = null)
    {
        var actions = new List<WindowSyncAction>();
        var droppedCount = 0;
        var totalUtf8Bytes = 0;
        string? nextUrl = null;

        if (snapshot.TryGetProperty("url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String)
        {
            var currentUrl = urlEl.GetString();
            if (!string.IsNullOrWhiteSpace(currentUrl))
            {
                var urlBytes = Encoding.UTF8.GetByteCount(currentUrl);
                if (currentUrl.Length > MaxUrlLength || urlBytes > MaxDrainPayloadUtf8Bytes)
                {
                    droppedCount++;
                    if (logger is not null)
                    {
                        InfrastructureLog.WindowSyncEventDropped(logger, "url-too-large", urlBytes);
                    }
                }
                else
                {
                    nextUrl = currentUrl;
                    if (previousUrl is not null &&
                        !string.Equals(currentUrl, previousUrl, StringComparison.Ordinal) &&
                        (currentUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         currentUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                    {
                        var navAction = new WindowSyncAction { Kind = WindowSyncActionKind.Navigate, Url = currentUrl };
                        totalUtf8Bytes += EstimateActionUtf8Bytes(navAction);
                        actions.Add(navAction);
                    }
                }
            }
        }

        if (!snapshot.TryGetProperty("events", out var eventsEl) || eventsEl.ValueKind != JsonValueKind.Array)
        {
            return (nextUrl, actions, droppedCount);
        }

        var processedEvents = 0;
        foreach (var evt in eventsEl.EnumerateArray())
        {
            if (processedEvents >= MaxDrainEventsPerPoll)
            {
                droppedCount++;
                if (logger is not null)
                {
                    InfrastructureLog.WindowSyncEventDropped(logger, "event-count-limit", totalUtf8Bytes);
                }

                break;
            }

            processedEvents++;
            if (evt.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var kind = evt.TryGetProperty("kind", out var kEl) && kEl.ValueKind == JsonValueKind.String
                ? kEl.GetString()
                : null;
            WindowSyncAction? action = null;
            if (string.Equals(kind, "clickRatio", StringComparison.Ordinal))
            {
                if (evt.TryGetProperty("rx", out var rxEl) && evt.TryGetProperty("ry", out var ryEl) &&
                    rxEl.TryGetDouble(out var rx) && ryEl.TryGetDouble(out var ry) &&
                    double.IsFinite(rx) && double.IsFinite(ry))
                {
                    action = new WindowSyncAction { Kind = WindowSyncActionKind.ClickRatio, RatioX = rx, RatioY = ry };
                }
            }
            else if (string.Equals(kind, "scroll", StringComparison.Ordinal))
            {
                if (evt.TryGetProperty("dx", out var dxEl) && evt.TryGetProperty("dy", out var dyEl) &&
                    dxEl.TryGetDouble(out var dx) && dyEl.TryGetDouble(out var dy) &&
                    double.IsFinite(dx) && double.IsFinite(dy))
                {
                    action = new WindowSyncAction { Kind = WindowSyncActionKind.Scroll, DeltaX = dx, DeltaY = dy };
                }
            }
            else if (string.Equals(kind, "type", StringComparison.Ordinal))
            {
                if (evt.TryGetProperty("selector", out var sEl) && sEl.ValueKind == JsonValueKind.String &&
                    evt.TryGetProperty("text", out var tEl) && tEl.ValueKind == JsonValueKind.String)
                {
                    var selector = sEl.GetString() ?? string.Empty;
                    var text = tEl.GetString() ?? string.Empty;
                    if (selector.Length == 0 || selector.Length > MaxSelectorLength || text.Length > MaxTypeTextLength)
                    {
                        droppedCount++;
                        if (logger is not null)
                        {
                            InfrastructureLog.WindowSyncEventDropped(
                                logger,
                                selector.Length > MaxSelectorLength ? "selector-too-large" : "text-too-large",
                                Encoding.UTF8.GetByteCount(selector) + Encoding.UTF8.GetByteCount(text));
                        }

                        continue;
                    }

                    action = new WindowSyncAction
                    {
                        Kind = WindowSyncActionKind.Type,
                        Selector = selector,
                        Text = text,
                        ClearFirst = true,
                    };
                }
            }

            if (action is null)
            {
                continue;
            }

            var actionBytes = EstimateActionUtf8Bytes(action);
            if (totalUtf8Bytes + actionBytes > MaxDrainPayloadUtf8Bytes)
            {
                droppedCount++;
                if (logger is not null)
                {
                    InfrastructureLog.WindowSyncEventDropped(logger, "drain-byte-budget-exceeded", totalUtf8Bytes + actionBytes);
                }

                break;
            }

            totalUtf8Bytes += actionBytes;
            actions.Add(action);
        }

        return (nextUrl, actions, droppedCount);
    }

    /// <summary>估算单条同步动作的 UTF-8 载荷字节数。</summary>
    /// <param name="action">同步动作对象。</param>
    /// <returns>估算 UTF-8 字节数。</returns>
    private static int EstimateActionUtf8Bytes(WindowSyncAction action)
    {
        var bytes = 24;
        if (action.Selector is not null)
        {
            bytes += Encoding.UTF8.GetByteCount(action.Selector);
        }

        if (action.Text is not null)
        {
            bytes += Encoding.UTF8.GetByteCount(action.Text);
        }

        if (action.Url is not null)
        {
            bytes += Encoding.UTF8.GetByteCount(action.Url);
        }

        if (action.Expression is not null)
        {
            bytes += Encoding.UTF8.GetByteCount(action.Expression);
        }

        return bytes;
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
