using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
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
/// 同时支持显式调用 <see cref="BroadcastAsync(WindowSyncAction, bool, CancellationToken)"/> 在主从窗口间同步执行导航、点击、输入、滚动或脚本求值。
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

    /// <summary>检查无响应的从属窗口是否已恢复的间隔。</summary>
    private const int RecoveryProbeIntervalMs = 1500;

    /// <summary>恢复后补上错过的页面跳转时，窗口被占用等原因未能执行的最多尝试次数。</summary>
    private const int MaxCatchUpAttempts = 10;

    /// <summary>从属窗口刚重放过点击或输入时，视其可能正在自行跳转的时间范围。</summary>
    private const int RecentInteractionMs = 5000;

    /// <summary>上述情况下，镜像导航前最多等待从属窗口自行到达目标地址的时长。</summary>
    private const int ArrivalWaitMs = 1500;

    /// <summary>读取窗口当前地址。</summary>
    private const string CurrentUrlScript = "String(location.href || '')";

    /// <summary>广播动作在主控执行完后继续忽略采集的时长：滚轮事件可能晚一帧才派发。</summary>
    private const int CaptureMuteTailMs = 120;

    /// <summary>最多保留的忽略区间数；页面队列里的操作最多积压几次轮询，更早的区间不再需要。</summary>
    private const int MaxCaptureMutes = 64;

    /// <summary>采集脚本所在隔离环境的名称；网页自身脚本看不到其中的变量，既无法察觉也无法伪造用户操作。</summary>
    private const string CaptureWorldName = "isles-sync";

    /// <summary>
    /// 安装采集并取出用户操作，参数依次为：本次同步标识、最近一次收到的批次号、本批次号、是否允许安装。
    /// 页面卡住时被放弃的取数仍会在恢复后执行，因此未确认收到的一批会先重发；换了同步标识时丢弃此前残留的操作。
    /// 不允许安装而采集又不存在时返回空：上下文编号可能已指向别的页面，不能在那里留下痕迹。
    /// </summary>
    private const string InstallAndDrainMasterScript = """
        ((session, received, batch, install) => {
          const MAX_EVENTS = 64;
          const MAX_SEL = 512;
          const MAX_TEXT = 4096;
          const MAX_URL = 2048;
          const MAX_QUEUE_CHARS = 32768;
          if (!window.__islesSyncInstalled) {
            if (!install) return null;
            window.__islesSyncInstalled = true;
            window.__islesSyncQueue = [];
            window.__islesSyncQueueChars = 0;
            const push = (evt, cost) => {
              evt.at = Date.now();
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
          if (window.__islesSyncSession !== session) {
            window.__islesSyncSession = session;
            window.__islesSyncSent = null;
            window.__islesSyncQueue = [];
            window.__islesSyncQueueChars = 0;
          }
          const sent = window.__islesSyncSent;
          let events = sent && sent.batch > received ? sent.events : [];
          if (events.length === 0) {
            events = window.__islesSyncQueue.splice(0, window.__islesSyncQueue.length);
            window.__islesSyncQueueChars = 0;
          }
          window.__islesSyncSent = { batch, events };
          const rawUrl = String(location.href || '');
          const focused = document.visibilityState === 'visible' && document.hasFocus();
          return { url: rawUrl.length <= MAX_URL ? rawUrl : '', focused, events };
        })
        """;

    /// <summary>一次显式广播的总时长上限；须短于本地 API 的 25 秒请求上限，才能返回逐窗口结果。</summary>
    private static readonly TimeSpan BroadcastBudget = TimeSpan.FromSeconds(22);

    private readonly IProfileLauncher _launcher;
    private readonly ILogger<CdpWindowSynchronizer> _logger;
    private readonly Func<Guid, CancellationToken, Task>? _customPollLoop;
    private readonly Lock _gate = new();

    /// <summary>已暂停镜像的无响应从属窗口；值为还可尝试补跳转的次数，0 表示没有错过页面跳转。</summary>
    private readonly Dictionary<Guid, int> _unresponsiveFollowers = [];

    /// <summary>显式广播在主控上执行的时间段；其间采集到的操作由广播造成，不再镜像。</summary>
    private readonly List<CaptureMute> _captureMutes = [];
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

    /// <summary>主控窗口最近一次已处理的地址；为空时下一次轮询只记录、不镜像。</summary>
    private string? _lastMasterUrl;

    /// <summary>正在进行的、包含主控的显式广播数量；大于 0 时暂停轮询主控页面。</summary>
    private int _activeBroadcasts;

    /// <summary>每次包含主控的显式广播开始时递增，用于识别与广播重叠的轮询结果。</summary>
    private int _broadcastVersion;

    /// <summary>从属窗口最近一次重放点击、输入等动作的时刻。</summary>
    private long _lastInteractionTick;

    /// <summary>主控页面最近一次取数是否超时未响应。</summary>
    private bool _masterUnresponsive;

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

    /// <summary>镜像点击、输入、滚动时单个从属窗口的最长执行时间，超时即视为无响应。</summary>
    internal TimeSpan MirrorInteractionTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>镜像页面跳转时单个从属窗口的最长执行时间；超时后跳转仍会在浏览器中继续。</summary>
    internal TimeSpan MirrorNavigationTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>显式广播时单个窗口的最长执行时间，以及单次读取主控页面的最长等待时间。</summary>
    internal TimeSpan WindowTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <inheritdoc />
    public WindowSyncStatus GetStatus()
    {
        lock (_gate)
        {
            List<Guid> unresponsive = [];
            if (_masterId is Guid masterId)
            {
                if (_masterUnresponsive)
                {
                    unresponsive.Add(masterId);
                }

                unresponsive.AddRange(_unresponsiveFollowers.Keys);
            }

            return new WindowSyncStatus(
                Active: _masterId.HasValue,
                MasterProfileId: _masterId,
                FollowerProfileIds: _followerIds.ToArray(),
                SyncedActionsCount: Volatile.Read(ref _syncedCount),
                JitterMinMs: _jitterMinMs,
                JitterMaxMs: _jitterMaxMs,
                StartedAtUtc: _startedAtUtc,
                UnresponsiveProfileIds: unresponsive);
        }
    }

    /// <inheritdoc />
    public Task<WindowSyncStatus> StartAsync(
        Guid masterProfileId,
        IReadOnlyList<Guid> followerProfileIds,
        int jitterMinMs = 20,
        int jitterMaxMs = 120,
        CancellationToken cancellationToken = default) =>
        StartCoreAsync(masterProfileId, followerProfileIds, jitterMinMs, jitterMaxMs, windowGate: null, cancellationToken);

    /// <inheritdoc />
    public Task<WindowSyncStatus> StartAsync(
        Guid masterProfileId,
        IReadOnlyList<Guid> followerProfileIds,
        int jitterMinMs,
        int jitterMaxMs,
        WindowSyncGate windowGate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(windowGate);
        return StartCoreAsync(masterProfileId, followerProfileIds, jitterMinMs, jitterMaxMs, windowGate, cancellationToken);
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
    public Task<WindowSyncBroadcastResult> BroadcastAsync(
        WindowSyncAction action,
        bool includeMaster = true,
        CancellationToken cancellationToken = default) =>
        BroadcastExplicitAsync(action, includeMaster, windowGate: null, cancellationToken);

    /// <inheritdoc />
    public Task<WindowSyncBroadcastResult> BroadcastAsync(
        WindowSyncAction action,
        bool includeMaster,
        WindowSyncGate windowGate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(windowGate);
        return BroadcastExplicitAsync(action, includeMaster, windowGate, cancellationToken);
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

    /// <summary>校验参数并启动新的镜像循环。</summary>
    /// <param name="masterProfileId">主控环境标识。</param>
    /// <param name="followerProfileIds">从属环境标识列表。</param>
    /// <param name="jitterMinMs">拟人随机延迟下限（毫秒）。</param>
    /// <param name="jitterMaxMs">拟人随机延迟上限（毫秒）。</param>
    /// <param name="windowGate">可选逐窗口闸门；为空时直接执行（仅限进程内可信调用）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>启动后的同步状态快照。</returns>
    private Task<WindowSyncStatus> StartCoreAsync(
        Guid masterProfileId,
        IReadOnlyList<Guid> followerProfileIds,
        int jitterMinMs,
        int jitterMaxMs,
        WindowSyncGate? windowGate,
        CancellationToken cancellationToken)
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
                    _lastMasterUrl = null;
                    _masterUnresponsive = false;
                    _unresponsiveFollowers.Clear();
                    _captureMutes.Clear();
                    _loopCts = cts;
                    _pollTask = Task.Run(() => RunLoopSafeAsync(masterProfileId, windowGate, cts), CancellationToken.None);
                }

                return GetStatus();
            },
            cancellationToken);
    }

    /// <summary>执行一次显式广播；包含主控时，期间暂停轮询主控页面，避免广播动作又被当作用户操作镜像一遍。</summary>
    /// <param name="action">待广播的动作描述。</param>
    /// <param name="includeMaster">是否同时在主控窗口执行该动作。</param>
    /// <param name="windowGate">可选逐窗口闸门；为空时直接执行（仅限进程内可信调用）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>主控与从属窗口执行结果统计。</returns>
    private async Task<WindowSyncBroadcastResult> BroadcastExplicitAsync(
        WindowSyncAction action,
        bool includeMaster,
        WindowSyncGate? windowGate,
        CancellationToken cancellationToken)
    {
        if (!includeMaster)
        {
            return await BroadcastCoreAsync(action, includeMaster: false, isMirrored: false, windowGate, cancellationToken).ConfigureAwait(false);
        }

        lock (_gate)
        {
            _activeBroadcasts++;
            _broadcastVersion++;
        }

        try
        {
            return await BroadcastCoreAsync(action, includeMaster: true, isMirrored: false, windowGate, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _activeBroadcasts--;
            }
        }
    }

    /// <summary>向主控与全部从属窗口派发一条动作，并统计每个窗口的执行结果。</summary>
    /// <param name="action">待广播的动作描述。</param>
    /// <param name="includeMaster">是否同时在主控窗口执行该动作。</param>
    /// <param name="isMirrored">动作是否来自主控页面的实时镜像。</param>
    /// <param name="windowGate">可选逐窗口闸门；为空时直接执行（仅限进程内可信调用）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>主控与从属窗口执行结果统计。</returns>
    private async Task<WindowSyncBroadcastResult> BroadcastCoreAsync(
        WindowSyncAction action,
        bool includeMaster,
        bool isMirrored,
        WindowSyncGate? windowGate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ValidateActionBounds(action);
        var startedAt = Stopwatch.GetTimestamp();

        Guid masterId;
        Guid[] followers;
        int minJitter;
        int maxJitter;
        CancellationTokenSource? syncSession;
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
            syncSession = _loopCts;
        }

        var running = _launcher.GetRunningSessions();
        var masterOk = true;
        if (includeMaster)
        {
            if (!running.TryGetValue(masterId, out var masterSession) || masterSession.CdpPort is not int masterPort)
            {
                masterOk = false;
            }
            else
            {
                try
                {
                    await ExecuteOnWindowAsync(
                        masterSession,
                        action,
                        windowGate,
                        innerCt => RunWithTimeoutAsync(
                            token => ExecuteOnMasterAsync(masterPort, action, syncSession, token),
                            WindowTimeout,
                            innerCt),
                        cancellationToken).ConfigureAwait(false);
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
            if (!running.TryGetValue(followerId, out var session) || session.CdpPort is not int followerPort)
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
                if (isMirrored)
                {
                    if (IsMirroringPaused(followerId, action.Kind))
                    {
                        skipped.Add(followerId);
                        return;
                    }

                    await ExecuteOnFollowerAsync(
                        session,
                        action,
                        token => ExecuteMirroredActionAsync(followerPort, action, token),
                        action.Kind == WindowSyncActionKind.Navigate ? MirrorNavigationTimeout : MirrorInteractionTimeout,
                        followsMaster: true,
                        windowGate,
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    var remaining = BroadcastBudget - Stopwatch.GetElapsedTime(startedAt);
                    await ExecuteOnFollowerAsync(
                        session,
                        action,
                        token => ExecuteActionOnPortAsync(followerPort, action, token),
                        remaining < WindowTimeout ? remaining : WindowTimeout,
                        followsMaster: includeMaster,
                        windowGate,
                        cancellationToken).ConfigureAwait(false);
                    if (action.Kind == WindowSyncActionKind.Navigate)
                    {
                        SetCatchUpAttempts(followerId, 0);
                    }
                }

                succeeded.Add(followerId);
            }
            catch (Exception ex) when (IsRecoverableCdpError(ex))
            {
                failed[followerId.ToString("D")] = ex.Message;
            }
        }).ToArray();

        await Task.WhenAll(tasks).ConfigureAwait(false);
        if (action.Kind != WindowSyncActionKind.Scroll)
        {
            Volatile.Write(ref _lastInteractionTick, Environment.TickCount64);
        }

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
    /// <param name="windowGate">可选逐窗口闸门。</param>
    /// <param name="cts">本次会话专属取消源。</param>
    /// <returns>异步任务。</returns>
    private async Task RunLoopSafeAsync(Guid masterProfileId, WindowSyncGate? windowGate, CancellationTokenSource cts)
    {
        try
        {
            if (_customPollLoop is not null)
            {
                await _customPollLoop(masterProfileId, cts.Token).ConfigureAwait(false);
            }
            else
            {
                await RunMasterMirrorLoopAsync(masterProfileId, windowGate, cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (UnauthorizedAccessException)
        {
            // 闸门已撤销本次同步的授权：结束循环，由下方清理活跃状态。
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

    /// <summary>运行主控镜像循环，并同时检查无响应的从属窗口是否已恢复。</summary>
    /// <param name="masterProfileId">主控环境标识。</param>
    /// <param name="windowGate">可选逐窗口闸门。</param>
    /// <param name="ct">停止令牌。</param>
    /// <returns>后台循环任务。</returns>
    private async Task RunMasterMirrorLoopAsync(Guid masterProfileId, WindowSyncGate? windowGate, CancellationToken ct)
    {
        using var recoveryCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var recovery = RecoverFollowersAsync(windowGate, recoveryCts.Token);
        try
        {
            await MirrorMasterActionsAsync(masterProfileId, windowGate, ct).ConfigureAwait(false);
        }
        finally
        {
            await recoveryCts.CancelAsync().ConfigureAwait(false);
            await recovery.ConfigureAwait(false);
        }
    }

    /// <summary>后台轮询主控窗口 DOM 事件队列与 URL 变化，并将捕获事件广播至所有活跃从属窗口。</summary>
    /// <param name="masterProfileId">主控环境标识。</param>
    /// <param name="windowGate">可选逐窗口闸门。</param>
    /// <param name="ct">停止令牌。</param>
    /// <returns>后台循环任务。</returns>
    private async Task MirrorMasterActionsAsync(Guid masterProfileId, WindowSyncGate? windowGate, CancellationToken ct)
    {
        var capture = new MasterCapture();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var running = _launcher.GetRunningSessions();
                if (!running.TryGetValue(masterProfileId, out var masterSession) || !masterSession.CdpPort.HasValue)
                {
                    break;
                }

                foreach (var action in await DrainMasterActionsAsync(masterSession.CdpPort.Value, capture, ct).ConfigureAwait(false))
                {
                    await BroadcastCoreAsync(action, includeMaster: false, isMirrored: true, windowGate, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (TimeoutException)
            {
                // 主控页面弹窗未关或脚本卡住：保持同步，等页面恢复后继续。
                SetMasterUnresponsive(masterProfileId);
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

    /// <summary>记录主控页面超时未响应；同一次卡住只写一条日志。</summary>
    /// <param name="masterProfileId">主控环境标识。</param>
    private void SetMasterUnresponsive(Guid masterProfileId)
    {
        lock (_gate)
        {
            if (_masterUnresponsive)
            {
                return;
            }

            _masterUnresponsive = true;
        }

        InfrastructureLog.WindowSyncWindowUnresponsive(_logger, masterProfileId);
    }

    /// <summary>取出主控页面自上次轮询以来的用户操作与地址变化；显式广播进行中时不取，留待下一轮。</summary>
    /// <param name="cdpPort">主控窗口的本地回环 CDP 端口。</param>
    /// <param name="capture">本次同步的取数进度。</param>
    /// <param name="ct">停止令牌。</param>
    /// <returns>需要镜像到从属窗口的动作列表。</returns>
    private async Task<IReadOnlyList<WindowSyncAction>> DrainMasterActionsAsync(int cdpPort, MasterCapture capture, CancellationToken ct)
    {
        int version;
        string? previousUrl;
        lock (_gate)
        {
            if (_activeBroadcasts > 0)
            {
                return [];
            }

            version = _broadcastVersion;
            previousUrl = _lastMasterUrl;
        }

        var batch = ++capture.LastBatch;
        JsonElement snapshot = default;
        await RunWithTimeoutAsync(
            async token =>
            {
                snapshot = await ReadMasterPageAsync(cdpPort, capture, batch, token).ConfigureAwait(false);
            },
            WindowTimeout,
            ct).ConfigureAwait(false);
        if (snapshot.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        capture.ReceivedBatch = batch;
        var (nextUrl, actions, _) = ParseBoundedMirrorSnapshot(snapshot, previousUrl, _logger, IsCaptureMuted);
        lock (_gate)
        {
            _masterUnresponsive = false;
            if (_broadcastVersion == version)
            {
                _lastMasterUrl = nextUrl ?? previousUrl;
                return actions;
            }
        }

        // 取数期间开始了显式广播：读到的地址可能已过时或正是广播造成的，只保留用户操作。
        return actions.Where(a => a.Kind != WindowSyncActionKind.Navigate).ToList();
    }

    /// <summary>在主控当前标签页的隔离环境中取出用户操作；页面跳转或换了标签页时重新安装采集。</summary>
    /// <param name="cdpPort">主控窗口的本地回环 CDP 端口。</param>
    /// <param name="capture">本次同步的取数进度。</param>
    /// <param name="batch">本批次号。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>页面返回的取数结果；采集需要重装时为 JSON <c>null</c>。</returns>
    private static async Task<JsonElement> ReadMasterPageAsync(int cdpPort, MasterCapture capture, int batch, CancellationToken ct)
    {
        var page = capture.FocusedPage ?? await CdpClient.ResolvePageTargetAsync(cdpPort, targetId: null, ct).ConfigureAwait(false);

        // 只有确认用户仍在操作这个标签页，下次才直接沿用；其余情况重新查找，以便跟随切换标签页。
        capture.FocusedPage = null;
        var pageUrl = page.WebSocketDebuggerUrl!;
        var document = await CdpClient.GetMainDocumentAsync(pageUrl, ct).ConfigureAwait(false);
        var install = capture.World is not { } known || known.Document != document;
        if (install)
        {
            var newContextId = await CdpClient.CreateIsolatedWorldAsync(pageUrl, document.FrameId, CaptureWorldName, ct).ConfigureAwait(false);
            capture.World = (document, newContextId);
        }

        var script = string.Create(
            CultureInfo.InvariantCulture,
            $"{InstallAndDrainMasterScript}('{capture.SessionId}', {capture.ReceivedBatch}, {batch}, {(install ? "true" : "false")})");
        JsonElement snapshot;
        try
        {
            snapshot = await CdpClient.EvaluateOnPageAsync(pageUrl, script, awaitPromise: false, capture.World?.ContextId, ct).ConfigureAwait(false);
        }
        catch (CdpCommandException)
        {
            // 页面刚好跳转，旧环境已销毁。
            capture.World = null;
            throw;
        }

        if (snapshot.ValueKind != JsonValueKind.Object)
        {
            capture.World = null;
        }
        else if (snapshot.TryGetProperty("focused", out var focused) && focused.ValueKind == JsonValueKind.True)
        {
            capture.FocusedPage = page;
        }

        return snapshot;
    }

    /// <summary>判断采集到的操作是否发生在显式广播执行期间。</summary>
    /// <param name="atMs">操作发生时刻（Unix 毫秒）。</param>
    /// <returns>由广播造成、不应再镜像时返回 <see langword="true"/>。</returns>
    private bool IsCaptureMuted(long atMs)
    {
        lock (_gate)
        {
            return _captureMutes.Exists(mute => atMs >= mute.FromMs && atMs <= mute.UntilMs);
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
    /// <param name="isMuted">可选判断：给定操作发生时刻（Unix 毫秒），返回是否应忽略该操作。</param>
    /// <returns>更新后的 URL、受控动作列表及丢弃事件计数。</returns>
    internal static (string? NextUrl, IReadOnlyList<WindowSyncAction> Actions, int DroppedCount) ParseBoundedMirrorSnapshot(
        JsonElement snapshot,
        string? previousUrl,
        ILogger? logger = null,
        Func<long, bool>? isMuted = null)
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
                        IsWebUrl(currentUrl))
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

            if (isMuted is not null &&
                evt.TryGetProperty("at", out var atEl) &&
                atEl.ValueKind == JsonValueKind.Number &&
                atEl.TryGetInt64(out var atMs) &&
                isMuted(atMs))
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

    /// <summary>在单个窗口上执行一条同步动作；提供闸门时由闸门核验后再执行。</summary>
    /// <param name="session">目标窗口会话。</param>
    /// <param name="action">同步动作对象。</param>
    /// <param name="windowGate">可选逐窗口闸门。</param>
    /// <param name="execute">真正执行动作的委托。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private static Task ExecuteOnWindowAsync(
        ProfileSessionInfo session,
        WindowSyncAction action,
        WindowSyncGate? windowGate,
        Func<CancellationToken, Task> execute,
        CancellationToken ct) =>
        windowGate is null ? execute(ct) : windowGate(session, action, execute, ct);

    /// <summary>限时执行单个窗口的操作；超时抛出 <see cref="TimeoutException"/>，与用户停止同步的取消区分开。</summary>
    /// <param name="operation">待执行的操作。</param>
    /// <param name="timeout">最长执行时间。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private static async Task RunWithTimeoutAsync(Func<CancellationToken, Task> operation, TimeSpan timeout, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await operation(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The browser window did not respond in time.", ex);
        }
    }

    /// <summary>判断是否已暂停向该从属窗口镜像；暂停期间遇到页面跳转时记下，待恢复后补上。</summary>
    /// <param name="followerId">从属环境标识。</param>
    /// <param name="kind">待镜像的动作类型。</param>
    /// <returns>已暂停返回 <see langword="true"/>。</returns>
    private bool IsMirroringPaused(Guid followerId, WindowSyncActionKind kind)
    {
        lock (_gate)
        {
            if (!_unresponsiveFollowers.ContainsKey(followerId))
            {
                return false;
            }

            if (kind == WindowSyncActionKind.Navigate)
            {
                _unresponsiveFollowers[followerId] = MaxCatchUpAttempts;
            }

            return true;
        }
    }

    /// <summary>设置已暂停的从属窗口还可尝试补跳转的次数；未暂停的窗口不受影响。</summary>
    /// <param name="followerId">从属环境标识。</param>
    /// <param name="attempts">剩余尝试次数。</param>
    private void SetCatchUpAttempts(Guid followerId, int attempts)
    {
        lock (_gate)
        {
            if (_unresponsiveFollowers.ContainsKey(followerId))
            {
                _unresponsiveFollowers[followerId] = attempts;
            }
        }
    }

    /// <summary>在单个从属窗口限时执行动作；超时未响应时暂停向它镜像，避免之后每个动作都拖慢其他窗口。</summary>
    /// <param name="session">从属窗口会话。</param>
    /// <param name="action">同步动作对象。</param>
    /// <param name="execute">真正执行动作的委托。</param>
    /// <param name="timeout">最长执行时间。</param>
    /// <param name="followsMaster">主控是否也执行了该动作；超时的是页面跳转时，据此决定恢复后要不要补跳到主控当前地址。</param>
    /// <param name="windowGate">可选逐窗口闸门。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task ExecuteOnFollowerAsync(
        ProfileSessionInfo session,
        WindowSyncAction action,
        Func<CancellationToken, Task> execute,
        TimeSpan timeout,
        bool followsMaster,
        WindowSyncGate? windowGate,
        CancellationToken ct)
    {
        var timedOut = false;
        try
        {
            await ExecuteOnWindowAsync(
                session,
                action,
                windowGate,
                async innerCt =>
                {
                    try
                    {
                        await RunWithTimeoutAsync(execute, timeout, innerCt).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        timedOut = true;
                        throw;
                    }
                },
                ct).ConfigureAwait(false);
        }
        finally
        {
            if (timedOut)
            {
                lock (_gate)
                {
                    var missedNavigation = followsMaster && action.Kind == WindowSyncActionKind.Navigate;
                    _unresponsiveFollowers[session.ProfileId] = missedNavigation
                        ? MaxCatchUpAttempts
                        : _unresponsiveFollowers.GetValueOrDefault(session.ProfileId);
                }

                InfrastructureLog.WindowSyncWindowUnresponsive(_logger, session.ProfileId);
            }
        }
    }

    /// <summary>定期检查无响应的从属窗口，恢复响应后重新加入镜像。</summary>
    /// <param name="windowGate">可选逐窗口闸门。</param>
    /// <param name="ct">停止令牌。</param>
    /// <returns>后台检查任务。</returns>
    private async Task RecoverFollowersAsync(WindowSyncGate? windowGate, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(RecoveryProbeIntervalMs, ct).ConfigureAwait(false);
                Guid[] followerIds;
                lock (_gate)
                {
                    followerIds = [.. _unresponsiveFollowers.Keys];
                }

                await Task.WhenAll(followerIds.Select(id => TryRecoverFollowerAsync(id, windowGate, ct))).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>从属窗口已恢复响应时解除暂停；期间错过页面跳转的，先跳到主控当前地址，下次检查再解除，避免在旧页面上误点。</summary>
    /// <param name="followerId">从属环境标识。</param>
    /// <param name="windowGate">可选逐窗口闸门。</param>
    /// <param name="ct">停止令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task TryRecoverFollowerAsync(Guid followerId, WindowSyncGate? windowGate, CancellationToken ct)
    {
        if (!_launcher.GetRunningSessions().TryGetValue(followerId, out var session) || session.CdpPort is not int cdpPort)
        {
            // 窗口已关闭：解除暂停，由正常流程计入已跳过。
            lock (_gate)
            {
                _unresponsiveFollowers.Remove(followerId);
            }

            return;
        }

        try
        {
            string? currentUrl = null;
            await RunWithTimeoutAsync(
                async token =>
                {
                    currentUrl = await TryEvaluateStringAsync(cdpPort, CurrentUrlScript, token).ConfigureAwait(false);
                },
                MirrorInteractionTimeout,
                ct).ConfigureAwait(false);
            if (currentUrl is null)
            {
                return;
            }

            var hasRecovered = false;
            string? catchUpUrl;
            lock (_gate)
            {
                catchUpUrl = _lastMasterUrl;
                var attempts = _unresponsiveFollowers.GetValueOrDefault(followerId);
                if (attempts == 0 ||
                    (catchUpUrl is not null && (!IsWebUrl(catchUpUrl) || string.Equals(catchUpUrl, currentUrl, StringComparison.Ordinal))))
                {
                    _unresponsiveFollowers.Remove(followerId);
                    hasRecovered = true;
                }
                else
                {
                    _unresponsiveFollowers[followerId] = attempts - 1;
                }
            }

            if (hasRecovered)
            {
                InfrastructureLog.WindowSyncWindowRecovered(_logger, followerId);
                return;
            }

            if (catchUpUrl is null)
            {
                // 主控当前地址暂未确定，下次检查再补。
                return;
            }

            var navigation = new WindowSyncAction { Kind = WindowSyncActionKind.Navigate, Url = catchUpUrl };
            await ExecuteOnWindowAsync(
                session,
                navigation,
                windowGate,
                async innerCt =>
                {
                    lock (_gate)
                    {
                        if (!string.Equals(_lastMasterUrl, catchUpUrl, StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException("The master window has moved on to another page.");
                        }

                        // 已获准执行：跳转只发送一次，超时也不反复重新加载。
                        SetCatchUpAttempts(followerId, 0);
                    }

                    await RunWithTimeoutAsync(token => ExecuteActionOnPortAsync(cdpPort, navigation, token), MirrorNavigationTimeout, innerCt).ConfigureAwait(false);
                },
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsRecoverableCdpError(ex) || ex is UnauthorizedAccessException)
        {
            // 仍无响应则保持暂停，下次再查；授权已撤销时，由恢复后的下一个镜像动作结束同步。
        }
    }

    /// <summary>在主控窗口执行显式广播的动作；执行期间采集到的操作不再镜像，由此产生的新地址记为已处理。</summary>
    /// <param name="cdpPort">主控窗口的本地回环 CDP 端口。</param>
    /// <param name="action">同步动作对象。</param>
    /// <param name="syncSession">广播开始时的同步会话标识，会话已更换时不再写入地址。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task ExecuteOnMasterAsync(int cdpPort, WindowSyncAction action, CancellationTokenSource? syncSession, CancellationToken ct)
    {
        var mute = new CaptureMute { FromMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        lock (_gate)
        {
            if (_captureMutes.Count >= MaxCaptureMutes)
            {
                _captureMutes.RemoveAt(0);
            }

            _captureMutes.Add(mute);
        }

        try
        {
            await ExecuteActionOnPortAsync(cdpPort, action, ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                mute.UntilMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + CaptureMuteTailMs;
            }

            var currentUrl = await TryEvaluateStringAsync(cdpPort, CurrentUrlScript, ct).ConfigureAwait(false);
            lock (_gate)
            {
                if (ReferenceEquals(_loopCts, syncSession))
                {
                    _lastMasterUrl = currentUrl is { Length: > 0 and <= MaxUrlLength } ? currentUrl : null;
                }
            }
        }
    }

    /// <summary>在从属窗口重放一条镜像动作；从属窗口已自行到达同一地址时不再重新加载。</summary>
    /// <param name="cdpPort">从属窗口的本地回环 CDP 端口。</param>
    /// <param name="action">同步动作对象。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task ExecuteMirroredActionAsync(int cdpPort, WindowSyncAction action, CancellationToken ct)
    {
        if (action.Kind == WindowSyncActionKind.Navigate && await HasArrivedAsync(cdpPort, action.Url, ct).ConfigureAwait(false))
        {
            return;
        }

        await ExecuteActionOnPortAsync(cdpPort, action, ct).ConfigureAwait(false);
    }

    /// <summary>判断从属窗口是否已在目标地址；刚重放过点击或输入时，短暂等待其自行跳转完成。</summary>
    /// <param name="cdpPort">从属窗口的本地回环 CDP 端口。</param>
    /// <param name="url">目标地址。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>已到达返回 <see langword="true"/>。</returns>
    private async Task<bool> HasArrivedAsync(int cdpPort, string? url, CancellationToken ct)
    {
        var now = Environment.TickCount64;
        var deadline = now - Volatile.Read(ref _lastInteractionTick) < RecentInteractionMs ? now + ArrivalWaitMs : now;
        while (true)
        {
            if (string.Equals(await TryEvaluateStringAsync(cdpPort, CurrentUrlScript, ct).ConfigureAwait(false), url, StringComparison.Ordinal))
            {
                return true;
            }

            if (Environment.TickCount64 >= deadline)
            {
                return false;
            }

            await Task.Delay(100, ct).ConfigureAwait(false);
        }
    }

    /// <summary>执行一段辅助脚本并返回字符串结果；页面正在跳转等可恢复错误返回空，不影响动作本身。</summary>
    /// <param name="cdpPort">目标窗口的本地回环 CDP 端口。</param>
    /// <param name="script">辅助脚本。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>字符串结果或 <see langword="null"/>。</returns>
    private static async Task<string?> TryEvaluateStringAsync(int cdpPort, string script, CancellationToken ct)
    {
        try
        {
            var (_, value) = await CdpClient.EvaluateAsync(cdpPort, script, targetId: null, awaitPromise: false, ct).ConfigureAwait(false);
            return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (Exception ex) when (IsRecoverableCdpError(ex))
        {
            return null;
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
        ex is CdpCommandException or HttpRequestException or System.Net.WebSockets.WebSocketException or IOException or ArgumentException or InvalidOperationException or TimeoutException or JsonException;

    /// <summary>判断地址是否为可镜像的网页地址。</summary>
    /// <param name="url">页面地址。</param>
    /// <returns><c>http</c> / <c>https</c> 地址返回 <see langword="true"/>。</returns>
    private static bool IsWebUrl(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>单次同步会话读取主控页面操作的进度。</summary>
    private sealed class MasterCapture
    {
        /// <summary>获取本次同步的标识，页面据此识别并丢弃此前会话残留的操作。</summary>
        public string SessionId { get; } = Guid.NewGuid().ToString("N");

        /// <summary>获取或设置最近一次发出的批次号。</summary>
        public int LastBatch { get; set; }

        /// <summary>获取或设置最近一次收到结果的批次号。</summary>
        public int ReceivedBatch { get; set; }

        /// <summary>获取或设置用户正在操作的标签页；为空时下次重新查找。</summary>
        public CdpTargetInfo? FocusedPage { get; set; }

        /// <summary>获取或设置已安装采集的文档及其隔离环境；为空时下次重新安装。</summary>
        public ((string FrameId, string LoaderId) Document, int ContextId)? World { get; set; }
    }

    /// <summary>一次显式广播在主控上执行的时间段（Unix 毫秒）。</summary>
    private sealed class CaptureMute
    {
        /// <summary>获取开始时刻。</summary>
        public required long FromMs { get; init; }

        /// <summary>获取或设置结束时刻；仍在执行时为最大值。</summary>
        public long UntilMs { get; set; } = long.MaxValue;
    }
}
