using System.Collections.Concurrent;
using System.Diagnostics;
using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 独立于 CDP 的硬性出网安全事实源（Kill Switch）：
/// 默认拒绝全部新连接，仅当活跃 <c>CdpSessionHub</c> 与有效租约持续续期短 TTL Capability Heartbeat 时放行；
/// 一旦 Heartbeat 过期、Hub 进入 <c>Reconnecting</c>、Target/浏览器退出或主动撤销，立即切断并销毁所有既有活动 TCP 隧道。
/// </summary>
public sealed class AgentRelayKillSwitch : IDisposable
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly Timer _watchdogTimer;
    private readonly TimeSpan _watchdogPeriod;
    private readonly ConcurrentDictionary<long, TunnelEntry> _activeTunnels = new();
    private readonly Lock _stateGate = new();
    private volatile AllowedDomainSet _allowedDomains = AllowedDomainSet.DenyAll;
    private long _nextTunnelId;
    private long _heartbeatExpiresTicks;
    private long _renewalCount;
    private long _lastTrafficTimestamp;
    private bool _explicitlyRevoked = true;
    private string _lastRevokeReason = "initial_default_deny";
    private int _disposed;

    /// <summary>
    /// 初始化面向指定环境与中继身份的出网 Kill Switch（默认处于拒绝状态，必须先调用 <see cref="RenewHeartbeat"/> 才放行）。
    /// </summary>
    /// <param name="relayIdentity">唯一中继身份标识（绑定至 Capability Token）。</param>
    /// <param name="profileId">绑定的隔离环境标识。</param>
    /// <param name="watchdogInterval">后台心跳超时巡检间隔（默认 250ms）。</param>
    /// <param name="clock">可选测试时钟注入委托（默认 <see cref="DateTimeOffset.UtcNow"/>）。</param>
    public AgentRelayKillSwitch(
        string relayIdentity,
        Guid profileId,
        TimeSpan? watchdogInterval = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relayIdentity);
        if (profileId == Guid.Empty)
        {
            throw new ArgumentException("ProfileId must not be empty.", nameof(profileId));
        }

        RelayIdentity = relayIdentity.Trim();
        ProfileId = profileId;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        _watchdogPeriod = watchdogInterval is { } w && w > TimeSpan.Zero ? w : TimeSpan.FromMilliseconds(250);

        // 只在闸门打开期间巡检：关闭后没有要等的过期时间，一直计时会让每个用过的会话都留下一个定时器。
        _watchdogTimer = new Timer(static state => ((AgentRelayKillSwitch)state!).CheckHeartbeatExpiry(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// 获取绑定的中继身份标识。
    /// </summary>
    public string RelayIdentity { get; }

    /// <summary>
    /// 获取绑定的隔离环境标识。
    /// </summary>
    public Guid ProfileId { get; }

    /// <summary>
    /// 获取这个浏览器此刻生效的允许域名集合：启动时由中继写入，之后每次开始任务都换成该任务的（见 <see cref="BeginTask"/>）；默认全部拒绝。
    /// </summary>
    public AllowedDomainSet AllowedDomains
    {
        get => _allowedDomains;
        internal set => _allowedDomains = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// 获取当前在途活动隧道数量。
    /// </summary>
    public int ActiveTunnelCount => _activeTunnels.Count;

    /// <summary>
    /// 获取最近一次撤销或阻断原因。
    /// </summary>
    public string LastRevokeReason
    {
        get
        {
            lock (_stateGate)
            {
                return _lastRevokeReason;
            }
        }
    }

    /// <summary>
    /// 获取 <see cref="RenewHeartbeat"/> 打开闸门的累计次数，供 <see cref="RevokeUnlessRenewed"/> 判断期间是否又被打开过。
    /// </summary>
    public long RenewalCount
    {
        get
        {
            lock (_stateGate)
            {
                return _renewalCount;
            }
        }
    }

    /// <summary>
    /// 获取距最近一次隧道数据往来已过去多久。
    /// </summary>
    public TimeSpan TrafficIdleTime => Stopwatch.GetElapsedTime(Volatile.Read(ref _lastTrafficTimestamp));

    /// <summary>
    /// 记录隧道刚有数据往来。
    /// </summary>
    public void RecordTraffic() => Volatile.Write(ref _lastTrafficTimestamp, Stopwatch.GetTimestamp());

    /// <summary>
    /// 判断当前时刻 Kill Switch 是否处于有效放行状态（未释放、未被撤销且 Heartbeat 未过期）。
    /// </summary>
    /// <returns>允许出网返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    public bool IsAllowedNow()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        var nowTicks = _clock().UtcTicks;
        lock (_stateGate)
        {
            return !_explicitlyRevoked && nowTicks <= _heartbeatExpiresTicks;
        }
    }

    /// <summary>
    /// 开始新任务：换上该任务自己的允许域名，并关闭闸门、切断上一个任务留下的隧道，等新任务续期 Heartbeat 后再放行。
    /// 同一浏览器会话可以先后运行多个任务，域名范围必须随任务更换，不能一直沿用启动时的。
    /// </summary>
    /// <param name="allowedDomains">新任务的允许域名集合。</param>
    public void BeginTask(AllowedDomainSet allowedDomains)
    {
        ArgumentNullException.ThrowIfNull(allowedDomains);

        // 先换域名再切断：此后登记的旧连接会因域名集合已更换而被中继拒绝，不会漏网。
        _allowedDomains = allowedDomains;
        Revoke("new_task");
    }

    /// <summary>
    /// 续期短 TTL Capability Heartbeat 以打开出网闸门（仅在持有有效 <c>ProfileActionLease</c> 与活跃长连接时调用）。
    /// </summary>
    /// <param name="ttl">本次续期有效时长（建议 3–5 秒，上限 30 秒）。</param>
    public void RenewHeartbeat(TimeSpan ttl)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ThrowIfInvalidTtl(ttl);

        var expiryTicks = _clock().Add(ttl).UtcTicks;
        lock (_stateGate)
        {
            _explicitlyRevoked = false;
            _renewalCount++;
            _heartbeatExpiresTicks = expiryTicks;
            _lastRevokeReason = string.Empty;
            SetWatchdog(running: true);
        }
    }

    /// <summary>
    /// 仅当闸门此刻仍放行时延长 Heartbeat；已撤销、已过期或已释放时不做任何改动。
    /// 与 <see cref="RenewHeartbeat"/> 不同，它绝不会重新打开因审批、暂停或断线而关闭的闸门，可安全用于后台定时续期。
    /// </summary>
    /// <param name="ttl">自当前时刻起的有效时长（上限 30 秒）。</param>
    /// <returns>已延长返回 <see langword="true"/>；闸门已关闭返回 <see langword="false"/>。</returns>
    public bool TryExtendHeartbeat(TimeSpan ttl)
    {
        ThrowIfInvalidTtl(ttl);
        lock (_stateGate)
        {
            var now = _clock();
            if (_explicitlyRevoked || now.UtcTicks > _heartbeatExpiresTicks)
            {
                return false;
            }

            _heartbeatExpiresTicks = now.Add(ttl).UtcTicks;
            return true;
        }
    }

    /// <summary>
    /// 尝试为一条新建立的 TCP 隧道登记生命周期句柄；若登记瞬间 Kill Switch 已失效则立刻拒绝并取消该隧道。
    /// </summary>
    /// <param name="tunnelCts">隧道取消令牌源。</param>
    /// <param name="abortAction">立即强制关闭底层套接字的回调。</param>
    /// <param name="tunnelId">登记成功时输出的隧道追踪序号。</param>
    /// <returns>允许登记并保持打开返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    public bool TryRegisterTunnel(CancellationTokenSource tunnelCts, Action abortAction, out long tunnelId)
    {
        ArgumentNullException.ThrowIfNull(tunnelCts);
        ArgumentNullException.ThrowIfNull(abortAction);

        tunnelId = 0;
        if (!IsAllowedNow())
        {
            return false;
        }

        var id = Interlocked.Increment(ref _nextTunnelId);
        var entry = new TunnelEntry(tunnelCts, abortAction);
        _activeTunnels[id] = entry;

        // 登记后二次复检，消除 IsAllowedNow 与 Revoke 之间的 TOCTOU 竞争。
        if (!IsAllowedNow())
        {
            if (_activeTunnels.TryRemove(id, out var removed))
            {
                removed.AbortSafely();
            }

            return false;
        }

        tunnelId = id;
        return true;
    }

    /// <summary>
    /// 注销已正常结束的隧道句柄。
    /// </summary>
    /// <param name="tunnelId">隧道追踪序号。</param>
    public void UnregisterTunnel(long tunnelId)
    {
        if (tunnelId > 0)
        {
            _activeTunnels.TryRemove(tunnelId, out _);
        }
    }

    /// <summary>
    /// 立即撤销出网授权并强制切断所有既有活动 TCP 隧道（Hub Reconnecting、Heartbeat 过期、Target/浏览器退出或任务暂停时调用）。
    /// </summary>
    /// <param name="reason">撤销原因。</param>
    /// <returns>被强制切断的活动隧道数量。</returns>
    public int Revoke(string reason)
    {
        lock (_stateGate)
        {
            _explicitlyRevoked = true;
            _heartbeatExpiresTicks = 0;
            _lastRevokeReason = string.IsNullOrWhiteSpace(reason) ? "revoked" : reason.Trim();
            SetWatchdog(running: false);
        }

        return AbortAllActiveTunnels();
    }

    /// <summary>
    /// 延后执行的撤销：仅当闸门在此期间没有被重新打开时才撤销并切断隧道，不会误关用户刚批准或恢复后打开的网络。
    /// </summary>
    /// <param name="renewalCount">决定撤销时读到的 <see cref="RenewalCount"/>。</param>
    /// <param name="reason">撤销原因。</param>
    /// <returns>本次执行了撤销返回 <see langword="true"/>；闸门已被重新打开或早已关闭返回 <see langword="false"/>。</returns>
    public bool RevokeUnlessRenewed(long renewalCount, string reason)
    {
        lock (_stateGate)
        {
            if (_explicitlyRevoked || _renewalCount != renewalCount)
            {
                return false;
            }

            _explicitlyRevoked = true;
            _heartbeatExpiresTicks = 0;
            _lastRevokeReason = reason;
            SetWatchdog(running: false);

            // 在锁内切断：若放到锁外，用户恰好此时批准并重新打开网络，刚放行的请求会被一并切断。
            AbortAllActiveTunnels();
            return true;
        }
    }

    /// <summary>
    /// 立即检测 Heartbeat 是否已过期；若过期则触发撤销并切断全部既有隧道（供后台定时器与测试确定性触发）。
    /// </summary>
    /// <returns>本次检测是否触发了超时断流。</returns>
    public bool CheckHeartbeatExpiry()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        var expired = false;
        var nowTicks = _clock().UtcTicks;
        lock (_stateGate)
        {
            if (!_explicitlyRevoked && nowTicks > _heartbeatExpiresTicks)
            {
                _explicitlyRevoked = true;
                _heartbeatExpiresTicks = 0;
                _lastRevokeReason = "heartbeat_expired";
                SetWatchdog(running: false);
                expired = true;
            }
        }

        if (expired)
        {
            AbortAllActiveTunnels();
        }

        return expired;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _watchdogTimer.Dispose();
        Revoke("disposed");
    }

    /// <summary>
    /// 校验 Heartbeat 有效时长处于允许范围。
    /// </summary>
    /// <param name="ttl">有效时长。</param>
    private static void ThrowIfInvalidTtl(TimeSpan ttl)
    {
        if (ttl <= TimeSpan.Zero || ttl > TimeSpan.FromSeconds(30))
        {
            throw new ArgumentOutOfRangeException(nameof(ttl), ttl, "Capability heartbeat TTL must be between 1ms and 30s.");
        }
    }

    /// <summary>
    /// 启动或停止 Heartbeat 超时巡检；须在 <see cref="_stateGate"/> 内调用。
    /// </summary>
    /// <param name="running">是否巡检。</param>
    private void SetWatchdog(bool running)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var period = running ? _watchdogPeriod : Timeout.InfiniteTimeSpan;
        try
        {
            _watchdogTimer.Change(period, period);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// 强制取消并关闭字典内全部在途隧道，防止长连接与 Service Worker 绕过 Kill Switch。
    /// </summary>
    /// <returns>被切断的隧道数量。</returns>
    private int AbortAllActiveTunnels()
    {
        var aborted = 0;
        foreach (var key in _activeTunnels.Keys)
        {
            if (_activeTunnels.TryRemove(key, out var entry))
            {
                entry.AbortSafely();
                aborted++;
            }
        }

        return aborted;
    }

    /// <summary>
    /// 封装单条活动隧道的取消与套接字强制关闭回调。
    /// </summary>
    private sealed class TunnelEntry(CancellationTokenSource cts, Action abortAction)
    {
        /// <summary>
        /// 静默取消隧道令牌并强制关闭底层套接字。
        /// </summary>
        public void AbortSafely()
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                abortAction();
            }
            catch (Exception ex) when (ex is ObjectDisposedException or System.Net.Sockets.SocketException or IOException)
            {
            }
        }
    }
}
