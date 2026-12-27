using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;
using IslesBrowser.Infrastructure.Automation;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 零第三方依赖、NativeAOT 兼容的浏览器级长连接 CDP 会话中枢实现。
/// 负责单 WebSocket 多路复用（<c>Target.setAutoAttach(flatten:true)</c>）、按 Target 有界串行命令队列、
/// 断线重连网络闸门（立即撤销 <see cref="AgentRelayKillSwitch"/> 并取消所有未完成命令）、域能力探测降级、
/// 原生 JS 弹窗非阻塞捕获以及基于代次引用（<c>g{epoch}:e{n}</c>）的语义快照与真实输入原语。
/// </summary>
public sealed class CdpSessionHub : ICdpSessionHub
{
    private const int MaxWebSocketMessageBytes = 16 * 1024 * 1024;
    private const int MaxElementsPerSnapshot = 120;
    private const int MaxElementNameLength = 120;
    private const int MaxExcerptChars = 4000;
    private const int MaxQueuedCommandsPerTarget = 32;
    private const int MaxDialogMessageLength = 500;
    private const int MaxSnapshotAttempts = 3;
    private const string SnapshotObjectGroup = "snapshot";
    private const string HandleDialogMethod = "Page.handleJavaScriptDialog";
    private const string ExtensionScheme = "chrome-extension://";

    // 正在显示为 true，打开后从未显示过为 false，曾经显示过为 null。
    private const string TabVisibleExpression =
        "document.visibilityState === 'visible' ? true : performance.getEntriesByType('visibility-state').some(e => e.name === 'visible') ? null : false";

    private static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan TabProbeTimeout = TimeSpan.FromSeconds(1);

    // 网页为显示自身而加载的资源；脚本主动发出的数据请求属于 XHR 或 Fetch，不在其中。
    private static readonly FrozenSet<string> PageAssetTypes =
        FrozenSet.ToFrozenSet(["Stylesheet", "Script", "Image", "Media", "Font", "Manifest"], StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan WorkerInterceptionWait = TimeSpan.FromSeconds(2);

    private readonly AgentRelayKillSwitch? _killSwitch;
    private readonly Func<bool> _isBrowserAlive;
    private readonly TimeSpan _commandTimeout;
    private readonly Lock _stateGate = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly ConcurrentDictionary<long, PendingCommand> _pendingCommands = new();
    private readonly ConcurrentDictionary<string, TargetSessionSlot> _targetSessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _sessionToTarget = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (SemanticSnapshotElement Element, int ProbeIndex)> _activeRefs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task> _pendingFetchChecks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _serviceWorkerInterception = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _uninterceptedWorkers = new(StringComparer.Ordinal);

    private ClientWebSocket? _socket;
    private CancellationTokenSource? _receiveCts;
    private Task? _receiveTask;
    private string? _browserWsUrl;
    private string? _activeTargetId;
    private volatile string? _closedActiveTargetId;
    private int? _preferredWindowId;
    private volatile string? _lastObservedOrigin;
    private volatile string? _snapshotObjectId;
    private volatile AllowedDomainSet? _networkAllowedDomains;
    private volatile Func<PostNavigationCheckRequest, CancellationToken, Task<CdpNetworkInterceptionDecision>>? _networkInterceptor;
    private int _state = (int)CdpHubConnectionState.Disconnected;
    private long _nextCommandId;
    private long _documentEpoch;
    private CdpCapabilitiesSnapshot? _capabilities;

    /// <summary>
    /// 初始化浏览器级长连接 CDP 会话中枢。
    /// </summary>
    /// <param name="killSwitch">可选绑定的独立 Relay Kill Switch（断线进入 <c>Reconnecting</c> 或释放时立即撤销断流）。</param>
    /// <param name="isBrowserAlive">可选浏览器进程存活探针（重连前核验目标进程仍存活，避免重连到无关进程）。</param>
    /// <param name="commandTimeout">可选单条 CDP 命令超时时长（默认 15 秒）。</param>
    public CdpSessionHub(
        AgentRelayKillSwitch? killSwitch = null,
        Func<bool>? isBrowserAlive = null,
        TimeSpan? commandTimeout = null)
    {
        _killSwitch = killSwitch;
        _isBrowserAlive = isBrowserAlive ?? (() => true);
        _commandTimeout = commandTimeout is { } t && t > TimeSpan.Zero ? t : DefaultCommandTimeout;
    }

    /// <inheritdoc />
    public CdpHubConnectionState State => (CdpHubConnectionState)Volatile.Read(ref _state);

    /// <inheritdoc />
    public long DocumentEpoch => Volatile.Read(ref _documentEpoch);

    /// <inheritdoc />
    public CdpCapabilitiesSnapshot? Capabilities
    {
        get
        {
            lock (_stateGate)
            {
                return _capabilities;
            }
        }
    }

    /// <inheritdoc />
    public PendingJsDialog? PendingDialog => FindPageSlot(sessionId: null)?.Dialog;

    /// <summary>
    /// 获取当前已附加并追踪的 Target 数量（供生命周期清理测试验证）。
    /// </summary>
    public int AttachedTargetCount => _targetSessions.Count;

    /// <summary>
    /// 获取当前挂起中的飞行命令数量（供断线取消测试验证）。
    /// </summary>
    public int PendingCommandCount => _pendingCommands.Count;

    /// <inheritdoc />
    public async Task ConnectAsync(string browserWebSocketUrl, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(State == CdpHubConnectionState.Disposed, this);
        ValidateLoopbackWsUrl(browserWebSocketUrl);

        _browserWsUrl = browserWebSocketUrl.Trim();
        try
        {
            await OpenSocketAndInitializeAsync(_browserWsUrl, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            throw new WebSocketException("The browser closed the CDP connection while it was being initialized.", ex);
        }
    }

    /// <inheritdoc />
    public async Task<bool> ReconnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(State == CdpHubConnectionState.Disposed, this);

        var url = _browserWsUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        // 重连前立即触发网络闸门：吊销 Relay Heartbeat、取消未完成命令、失效全部旧引用并递增代次。
        EnterReconnectingNetworkGate("explicit_reconnect");

        if (!_isBrowserAlive())
        {
            return false;
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_isBrowserAlive())
            {
                return false;
            }

            try
            {
                await OpenSocketAndInitializeAsync(url, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or TimeoutException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                if (attempt < 2)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(100 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        return false;
    }

    /// <inheritdoc />
    public async Task<JsonElement> SendCommandAsync(
        string? targetSessionId,
        string method,
        JsonElement? parameters = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        EnsureConnectedForCommands();

        var slot = string.IsNullOrWhiteSpace(targetSessionId)
            ? null
            : _targetSessions.Values.FirstOrDefault(s => string.Equals(s.SessionId, targetSessionId, StringComparison.Ordinal));
        if (slot is null)
        {
            return await SendCommandRawAsync(targetSessionId, method, parameters, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            if (Interlocked.Increment(ref slot.QueuedCount) > MaxQueuedCommandsPerTarget)
            {
                throw new InvalidOperationException($"CDP target command queue saturated (limit={MaxQueuedCommandsPerTarget}).");
            }

            await WaitForTurnAsync(slot, method, cancellationToken).ConfigureAwait(false);
            try
            {
                slot.ThrowIfClosed(method);

                // 弹窗打开时页面只回应“处理弹窗”这一条命令，其余命令都要等弹窗关闭才有结果。
                var blockedByDialogOn = string.Equals(method, HandleDialogMethod, StringComparison.Ordinal) ? null : slot;
                return await SendCommandCoreAsync(targetSessionId, method, parameters, blockedByDialogOn, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                slot.SerialGate.Release();
            }
        }
        finally
        {
            Interlocked.Decrement(ref slot.QueuedCount);
        }
    }

    /// <inheritdoc />
    public async Task<SemanticPageSnapshot> CaptureSemanticSnapshotAsync(
        string? targetId = null,
        CancellationToken cancellationToken = default)
    {
        EnsureConnectedForCommands();

        // 当前标签页已关闭时，只有重新观测才允许改用其他标签页：点击、按键等动作仍会报错，不会落到没有观测过的页面上。
        if (string.IsNullOrWhiteSpace(targetId) &&
            _activeTargetId is not null &&
            string.Equals(_activeTargetId, _closedActiveTargetId, StringComparison.Ordinal))
        {
            _activeTargetId = null;
        }

        var (resolvedTargetId, sessionId) = await EnsureTargetAttachedAsync(targetId, cancellationToken).ConfigureAwait(false);
        for (var attempt = 1; ; attempt++)
        {
            SemanticPageSnapshot snapshot;
            try
            {
                snapshot = await CapturePageAsync(resolvedTargetId, sessionId, cancellationToken).ConfigureAwait(false);
            }
            catch (CdpDialogOpenException ex)
            {
                return await CaptureDialogSnapshotAsync(resolvedTargetId, ex.Dialog, cancellationToken).ConfigureAwait(false);
            }

            // 采集途中页面跳转时，刚取得的引用已全部失效：重新采集跳转后的页面。
            if (snapshot.DocumentEpoch == DocumentEpoch || attempt >= MaxSnapshotAttempts)
            {
                return snapshot;
            }
        }
    }

    /// <summary>
    /// 采集一次页面语义快照。
    /// </summary>
    /// <param name="resolvedTargetId">目标页 ID。</param>
    /// <param name="sessionId">已附着的 flattened 会话 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面语义快照；采集途中页面跳转时其代次会落后于 <see cref="DocumentEpoch"/>。</returns>
    private async Task<SemanticPageSnapshot> CapturePageAsync(
        string resolvedTargetId,
        string sessionId,
        CancellationToken cancellationToken)
    {
        var epoch = Interlocked.Increment(ref _documentEpoch);
        _activeRefs.Clear();

        // 1. 探测多帧结构（Page.getFrameTree）与跨 iframe 坐标映射
        var frameOrigins = new Dictionary<string, (double OffsetX, double OffsetY)>(StringComparer.Ordinal);
        var frameCoordinateFallback = false;
        string rootFrameId = string.Empty;
        try
        {
            var treeResult = await SendCommandAsync(sessionId, "Page.getFrameTree", null, cancellationToken).ConfigureAwait(false);
            if (treeResult.TryGetProperty("frameTree", out var frameTree))
            {
                rootFrameId = ReadStringProp(frameTree, "frame", "id") ?? string.Empty;
                frameOrigins[rootFrameId] = (0, 0);
                await CollectChildFrameOffsetsAsync(sessionId, frameTree, 0, 0, frameOrigins, () => frameCoordinateFallback = true, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (CdpCommandException)
        {
            frameCoordinateFallback = true;
        }

        // 2. 在页面上下文采集受控页面元数据、正文摘要与可见可交互元素几何信息（穿透 open Shadow DOM）
        var (url, title, readyState, vw, vh, excerpt, rawElements, truncated, closedShadowSuspected, focusLabel, pageAmounts) =
            await EvaluateSemanticProbeAsync(sessionId, cancellationToken).ConfigureAwait(false);
        var capturedAtUtc = DateTimeOffset.UtcNow;

        var riskPolicy = RiskPolicyTable.CreateDefault();
        var elements = new List<SemanticSnapshotElement>(Math.Min(rawElements.Count, MaxElementsPerSnapshot));

        for (var i = 0; i < rawElements.Count && elements.Count < MaxElementsPerSnapshot; i++)
        {
            var raw = rawElements[i];
            var refId = $"g{epoch.ToString(CultureInfo.InvariantCulture)}:e{(elements.Count + 1).ToString(CultureInfo.InvariantCulture)}";

            var safeName = TruncateAndRedact(raw.Name, MaxElementNameLength);
            var isPassword = string.Equals(raw.InputType, "password", StringComparison.OrdinalIgnoreCase);
            var safeValue = isPassword
                ? AgentObservationSanitizer.SanitizePasswordFieldValue(raw.Value)
                : TruncateAndRedact(raw.Value, MaxElementNameLength);

            var frameOffset = !string.IsNullOrEmpty(raw.FrameId) && frameOrigins.TryGetValue(raw.FrameId, out var off)
                ? off
                : (0d, 0d);

            var riskEval = riskPolicy.EvaluatePreAction(
                AgentToolManifest.TryGet("click", out var clickDef) && clickDef is not null
                    ? clickDef
                    : new AgentToolDefinition("click", AgentToolTier.Tier1Interaction, string.Empty, true, true, true),
                url,
                safeName,
                raw.Role,
                raw.FormAction);

            var elem = new SemanticSnapshotElement(
                RefId: refId,
                FrameId: string.IsNullOrEmpty(raw.FrameId) ? rootFrameId : raw.FrameId,
                BackendNodeId: raw.BackendNodeId,
                Role: string.IsNullOrWhiteSpace(raw.Role) ? raw.Tag : raw.Role,
                Tag: raw.Tag,
                Name: safeName,
                InputType: raw.InputType,
                Value: safeValue,
                Placeholder: TruncateAndRedact(raw.Placeholder, 80),
                Disabled: raw.Disabled,
                InShadowDom: raw.InShadowDom,
                X: raw.X + frameOffset.Item1,
                Y: raw.Y + frameOffset.Item2,
                Width: raw.Width,
                Height: raw.Height,
                FormAction: raw.FormAction,
                HighRiskHint: riskEval.RequiresPreActionApproval)
            {
                ContextText = raw.ContextText,
                StableContextText = raw.StableContextText,
                ClockReadings = raw.ClockReadings,
                SubmitLabel = raw.SubmitLabel is null ? null : TruncateAndRedact(raw.SubmitLabel, MaxElementNameLength),
                IsFocused = raw.Focused,
                Options = raw.Options,
            };

            elements.Add(elem);
            _activeRefs[refId] = (elem, i);
        }

        if (rawElements.Count > MaxElementsPerSnapshot)
        {
            truncated = true;
        }

        var safeExcerpt = TruncateAndRedact(excerpt, MaxExcerptChars);
        if (excerpt.Length > MaxExcerptChars)
        {
            truncated = true;
        }

        RememberObservedOrigin(url);
        return new SemanticPageSnapshot(
            TargetId: resolvedTargetId,
            DocumentEpoch: epoch,
            Url: url,
            Title: TruncateAndRedact(title, 200),
            ReadyState: readyState,
            ViewportWidth: vw,
            ViewportHeight: vh,
            ClosedShadowSuspected: closedShadowSuspected,
            FrameCoordinateFallback: frameCoordinateFallback,
            SnapshotTruncated: truncated,
            PendingDialog: PendingDialog,
            Elements: elements,
            TextExcerpt: safeExcerpt)
        {
            UnlistedFocus = focusLabel is null || elements.Any(static e => e.IsFocused)
                ? null
                : TruncateAndRedact(focusLabel, MaxElementNameLength),
            PageAmounts = pageAmounts,
            CapturedAtUtc = capturedAtUtc,
        };
    }

    /// <summary>
    /// 页面被原生弹窗挡住时生成只含弹窗的快照：此时页面不回应任何读取命令，地址与标题改从浏览器的标签页列表取得。
    /// </summary>
    /// <param name="targetId">目标页 ID。</param>
    /// <param name="dialog">挡住页面的弹窗。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>不含任何可交互元素的快照。</returns>
    private async Task<SemanticPageSnapshot> CaptureDialogSnapshotAsync(
        string targetId,
        PendingJsDialog dialog,
        CancellationToken cancellationToken)
    {
        var tabs = await ListTabsAsync(cancellationToken).ConfigureAwait(false);
        var tab = tabs.FirstOrDefault(t => string.Equals(t.Id, targetId, StringComparison.Ordinal));
        var url = string.IsNullOrWhiteSpace(tab?.Url) ? dialog.Url : tab.Url;
        RememberObservedOrigin(url);
        InvalidateDocumentEpoch();
        return new SemanticPageSnapshot(
            TargetId: targetId,
            DocumentEpoch: DocumentEpoch,
            Url: url,
            Title: TruncateAndRedact(tab?.Title, 200),
            ReadyState: "blocked_by_dialog",
            ViewportWidth: 0,
            ViewportHeight: 0,
            ClosedShadowSuspected: false,
            FrameCoordinateFallback: false,
            SnapshotTruncated: false,
            PendingDialog: dialog,
            Elements: [],
            TextExcerpt: string.Empty)
        {
            CapturedAtUtc = DateTimeOffset.UtcNow,
        };
    }

    /// <summary>
    /// 记下当前页面的来源，供后置网络复核判断请求是否跨域。
    /// </summary>
    /// <param name="url">当前页面地址。</param>
    private void RememberObservedOrigin(string url)
    {
        if (!string.IsNullOrWhiteSpace(url) &&
            Uri.TryCreate(url, UriKind.Absolute, out var parsedPageUri) &&
            (parsedPageUri.Scheme == Uri.UriSchemeHttp || parsedPageUri.Scheme == Uri.UriSchemeHttps))
        {
            _lastObservedOrigin = RiskPolicyTable.FormatCanonicalOrigin(parsedPageUri);
        }
    }

    /// <inheritdoc />
    public async Task<SemanticSnapshotElement> ClickRefAsync(
        string refId,
        bool doubleClick = false,
        CancellationToken cancellationToken = default)
    {
        EnsureConnectedForCommands();
        var (elem, probeIndex, sessionId) = await ResolveAndVerifyFreshRefAsync(refId, cancellationToken).ConfigureAwait(false);
        var (x, y) = await ScrollToLivePointAsync(sessionId, elem.RefId, probeIndex, cancellationToken).ConfigureAwait(false);

        var clicks = doubleClick ? 2 : 1;
        for (var i = 1; i <= clicks; i++)
        {
            await DispatchMouseEventAsync(sessionId, "mouseMoved", x, y, "none", 0, cancellationToken).ConfigureAwait(false);
            await DispatchMouseEventAsync(sessionId, "mousePressed", x, y, "left", i, cancellationToken).ConfigureAwait(false);
            if (!await ReleaseMouseAsync(sessionId, x, y, i, cancellationToken).ConfigureAwait(false))
            {
                break;
            }
        }

        return elem with { X = x, Y = y };
    }

    /// <inheritdoc />
    public async Task<SemanticSnapshotElement> HoverRefAsync(string refId, CancellationToken cancellationToken = default)
    {
        EnsureConnectedForCommands();
        var (elem, probeIndex, sessionId) = await ResolveAndVerifyFreshRefAsync(refId, cancellationToken).ConfigureAwait(false);
        var (x, y) = await ScrollToLivePointAsync(sessionId, elem.RefId, probeIndex, cancellationToken).ConfigureAwait(false);
        await DispatchMouseEventAsync(sessionId, "mouseMoved", x, y, "none", 0, cancellationToken).ConfigureAwait(false);
        return elem with { X = x, Y = y };
    }

    /// <inheritdoc />
    public async Task<SemanticSnapshotElement> TypeRefAsync(
        string refId,
        string text,
        bool clearFirst = false,
        bool pressEnter = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        EnsureConnectedForCommands();
        var (elem, probeIndex, sessionId) = await ResolveAndVerifyFreshRefAsync(refId, cancellationToken).ConfigureAwait(false);
        var (x, y) = await ScrollToLivePointAsync(sessionId, elem.RefId, probeIndex, cancellationToken).ConfigureAwait(false);

        await DispatchMouseEventAsync(sessionId, "mousePressed", x, y, "left", 1, cancellationToken).ConfigureAwait(false);
        await ReleaseMouseAsync(sessionId, x, y, 1, cancellationToken).ConfigureAwait(false);

        if (clearFirst)
        {
            await DispatchSelectAllAsync(sessionId, cancellationToken).ConfigureAwait(false);
            await DispatchKeyAsync(sessionId, CdpKeyDefinition.Resolve("Backspace"), cancellationToken).ConfigureAwait(false);
        }

        if (text.Length > 0)
        {
            var payload = $"{{\"text\":{SerializeJsonString(text)}}}";
            using var doc = JsonDocument.Parse(payload);
            try
            {
                await SendCommandAsync(sessionId, "Input.insertText", doc.RootElement, cancellationToken).ConfigureAwait(false);
            }
            catch (CdpDialogOpenException ex) when (ex.CommandSent && !pressEnter)
            {
                // 文字已写入并触发了弹窗：输入已完成，由下一次观测读取弹窗。
            }
        }

        if (pressEnter)
        {
            await DispatchKeyAsync(sessionId, CdpKeyDefinition.Resolve("Enter"), cancellationToken).ConfigureAwait(false);
        }

        return elem with { X = x, Y = y };
    }

    /// <inheritdoc />
    public async Task<SemanticSnapshotElement> SelectOptionRefAsync(
        string refId,
        string value,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        EnsureConnectedForCommands();
        var (elem, probeIndex, sessionId) = await ResolveAndVerifyFreshRefAsync(refId, cancellationToken).ConfigureAwait(false);

        const string selectFunction = """
            function(index, value) {
              const el = this.members[index];
              if (!el || !el.isConnected) return 'gone';
              if (el.tagName !== 'SELECT') return 'not_select';
              const wanted = value.trim();
              const option = Array.from(el.options).find((o) => o.value.trim() === wanted || o.text.trim() === wanted);
              if (!option) return 'missing';
              if (el.matches(':disabled') || option.matches(':disabled')) return 'disabled';
              if (!option.selected) {
                el.selectedIndex = option.index;
                el.dispatchEvent(new Event('input', { bubbles: true, composed: true }));
                el.dispatchEvent(new Event('change', { bubbles: true }));
              }
              return 'ok';
            }
            """;
        JsonElement status;
        try
        {
            status = await CallOnRefAsync(
                sessionId,
                elem.RefId,
                selectFunction,
                $"[{{\"value\":{probeIndex.ToString(CultureInfo.InvariantCulture)}}},{{\"value\":{SerializeJsonString(value)}}}]",
                cancellationToken).ConfigureAwait(false);
        }
        catch (CdpDialogOpenException ex) when (ex.CommandSent)
        {
            // 弹窗由选中后派发的 input/change 事件触发：选项已经选上，由下一次观测读取弹窗。
            return elem;
        }

        switch (status.ValueKind == JsonValueKind.String ? status.GetString() : null)
        {
            case "ok":
                break;
            case "gone":
                throw CreateElementGoneException(elem.RefId);
            case "not_select":
                throw new InvalidOperationException($"Element '{elem.RefId}' is not a native dropdown; click it to open the list, then click the wanted option.");
            case "disabled":
                throw new InvalidOperationException($"Option '{value}' on '{elem.RefId}' is disabled and cannot be selected.");
            default:
                throw new InvalidOperationException($"Option '{value}' was not found on select element '{elem.RefId}'.");
        }

        return elem;
    }

    /// <inheritdoc />
    public async Task PressKeyAsync(string key, string? targetId = null, CancellationToken cancellationToken = default)
    {
        var definition = CdpKeyDefinition.Resolve(key);
        EnsureConnectedForCommands();
        var (_, sessionId) = await EnsureTargetAttachedAsync(targetId, cancellationToken).ConfigureAwait(false);
        await DispatchKeyAsync(sessionId, definition, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ScrollAsync(double deltaX, double deltaY, string? targetId = null, CancellationToken cancellationToken = default)
    {
        EnsureConnectedForCommands();
        var (_, sessionId) = await EnsureTargetAttachedAsync(targetId, cancellationToken).ConfigureAwait(false);
        var (x, y) = await ReadViewportCenterAsync(sessionId, cancellationToken).ConfigureAwait(false);
        var json = string.Create(
            CultureInfo.InvariantCulture,
            $"{{\"type\":\"mouseWheel\",\"x\":{x},\"y\":{y},\"deltaX\":{deltaX},\"deltaY\":{deltaY}}}");
        using var doc = JsonDocument.Parse(json);
        await SendCommandAsync(sessionId, "Input.dispatchMouseEvent", doc.RootElement, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 读取可视区域的中心点。滚轮只滚动指针下方的内容：固定在左上角滚动时，常常滚动的是侧边菜单而不是正文。
    /// </summary>
    /// <param name="sessionId">Target 会话 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>中心点坐标；读不到窗口大小时使用靠近左上角的固定位置。</returns>
    private async Task<(double X, double Y)> ReadViewportCenterAsync(string sessionId, CancellationToken cancellationToken)
    {
        var metrics = await SendCommandAsync(sessionId, "Page.getLayoutMetrics", null, cancellationToken).ConfigureAwait(false);
        return metrics.TryGetProperty("cssLayoutViewport", out var viewport) &&
               viewport.TryGetProperty("clientWidth", out var width) && width.TryGetDouble(out var w) && w > 0 &&
               viewport.TryGetProperty("clientHeight", out var height) && height.TryGetDouble(out var h) && h > 0
            ? (w / 2, h / 2)
            : (200, 200);
    }

    /// <inheritdoc />
    public async Task<string> NavigateAsync(string url, string? targetId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        EnsureConnectedForCommands();
        var (_, sessionId) = await EnsureTargetAttachedAsync(targetId, cancellationToken).ConfigureAwait(false);

        InvalidateDocumentEpoch();
        using var doc = JsonDocument.Parse($"{{\"url\":{SerializeJsonString(url)}}}");
        var res = await SendCommandAsync(sessionId, "Page.navigate", doc.RootElement, cancellationToken).ConfigureAwait(false);
        if (res.TryGetProperty("errorText", out var errEl) && errEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(errEl.GetString()))
        {
            throw new CdpCommandException("Page.navigate", errEl.GetString()!);
        }

        return res.TryGetProperty("frameId", out var fEl) && fEl.ValueKind == JsonValueKind.String ? fEl.GetString()! : string.Empty;
    }

    /// <inheritdoc />
    public async Task NavigateHistoryAsync(bool reload, string? targetId = null, CancellationToken cancellationToken = default)
    {
        EnsureConnectedForCommands();
        var (_, sessionId) = await EnsureTargetAttachedAsync(targetId, cancellationToken).ConfigureAwait(false);
        InvalidateDocumentEpoch();

        if (reload)
        {
            await SendCommandAsync(sessionId, "Page.reload", null, cancellationToken).ConfigureAwait(false);
            return;
        }

        var hist = await SendCommandAsync(sessionId, "Page.getNavigationHistory", null, cancellationToken).ConfigureAwait(false);
        if (hist.TryGetProperty("currentIndex", out var idxEl) &&
            idxEl.ValueKind == JsonValueKind.Number &&
            hist.TryGetProperty("entries", out var entriesEl) &&
            entriesEl.ValueKind == JsonValueKind.Array)
        {
            var prevIndex = idxEl.GetInt32() - 1;
            if (prevIndex >= 0 && prevIndex < entriesEl.GetArrayLength())
            {
                var entryId = entriesEl[prevIndex].GetProperty("id").GetInt32();
                using var goDoc = JsonDocument.Parse($"{{\"entryId\":{entryId.ToString(CultureInfo.InvariantCulture)}}}");
                await SendCommandAsync(sessionId, "Page.navigateToHistoryEntry", goDoc.RootElement, cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        throw new InvalidOperationException("This tab has no earlier page to go back to.");
    }

    /// <inheritdoc />
    public void PreferWindow(int windowId) => _preferredWindowId = windowId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<CdpTargetInfo>> ListTabsAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnectedForCommands();
        var res = await SendCommandAsync(null, "Target.getTargets", null, cancellationToken).ConfigureAwait(false);
        var list = new List<CdpTargetInfo>();
        if (res.TryGetProperty("targetInfos", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                var type = ReadDirectString(item, "type") ?? string.Empty;
                var url = ReadDirectString(item, "url") ?? string.Empty;

                // 打开的侧边栏在浏览器里也算页面，还常常排在第一个：必须排除，否则 Agent 会去操作侧边栏本身，甚至点到里面的批准按钮。
                if (!string.Equals(type, "page", StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith(ExtensionScheme, StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith("devtools://", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                list.Add(new CdpTargetInfo
                {
                    Id = ReadDirectString(item, "targetId") ?? string.Empty,
                    Type = type,
                    Title = ReadDirectString(item, "title") ?? string.Empty,
                    Url = url,
                });
            }
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<string> NewTabAsync(string url = "about:blank", CancellationToken cancellationToken = default)
    {
        EnsureConnectedForCommands();
        using var doc = JsonDocument.Parse($"{{\"url\":{SerializeJsonString(url)}}}");
        var res = await SendCommandAsync(null, "Target.createTarget", doc.RootElement, cancellationToken).ConfigureAwait(false);
        var targetId = ReadDirectString(res, "targetId")
            ?? throw new CdpCommandException("Target.createTarget", "Missing targetId in response.");
        _activeTargetId = targetId;
        InvalidateDocumentEpoch();
        return targetId;
    }

    /// <inheritdoc />
    public async Task SwitchTabAsync(string targetId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        EnsureConnectedForCommands();
        using var doc = JsonDocument.Parse($"{{\"targetId\":{SerializeJsonString(targetId.Trim())}}}");
        await SendCommandAsync(null, "Target.activateTarget", doc.RootElement, cancellationToken).ConfigureAwait(false);
        _activeTargetId = targetId.Trim();
        InvalidateDocumentEpoch();
    }

    /// <inheritdoc />
    public async Task<bool> CloseTabAsync(string targetId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        EnsureConnectedForCommands();
        var trimmed = targetId.Trim();
        using var doc = JsonDocument.Parse($"{{\"targetId\":{SerializeJsonString(trimmed)}}}");
        var res = await SendCommandAsync(null, "Target.closeTarget", doc.RootElement, cancellationToken).ConfigureAwait(false);
        CleanupTargetSlot(trimmed, "tab_closed");
        if (string.Equals(_activeTargetId, trimmed, StringComparison.Ordinal))
        {
            _activeTargetId = null;
        }

        return res.TryGetProperty("success", out var okEl) && okEl.ValueKind == JsonValueKind.True;
    }

    /// <inheritdoc />
    public async Task HandleDialogAsync(bool accept, string? promptText = null, CancellationToken cancellationToken = default)
    {
        EnsureConnectedForCommands();
        var slot = FindPageSlot(sessionId: null);
        if (slot?.Dialog is not { } dialog)
        {
            throw new InvalidOperationException("No JavaScript dialog is open in the current tab.");
        }

        // 真人直接点“确定”会提交输入框里的默认文字；不附文字发给浏览器则会变成空字符串。
        var reply = accept ? promptText ?? dialog.DefaultPrompt : null;
        var json = reply is not null
            ? $"{{\"accept\":true,\"promptText\":{SerializeJsonString(reply)}}}"
            : $"{{\"accept\":{(accept ? "true" : "false")}}}";
        using var doc = JsonDocument.Parse(json);
        try
        {
            await SendCommandAsync(slot.SessionId, HandleDialogMethod, doc.RootElement, cancellationToken).ConfigureAwait(false);
        }
        catch (CdpCommandException)
        {
            // 浏览器表示弹窗已不存在（用户刚好自己点掉了）。
            slot.CloseDialog(dialog);
            throw;
        }

        // 只清除刚处理的这一个：页面可能紧接着又弹出了下一个。
        slot.CloseDialog(dialog);
    }

    /// <inheritdoc />
    public async Task<byte[]> CaptureScreenshotBytesAsync(
        bool fullPage = false,
        string? targetId = null,
        CancellationToken cancellationToken = default)
    {
        EnsureConnectedForCommands();
        var (_, sessionId) = await EnsureTargetAttachedAsync(targetId, cancellationToken).ConfigureAwait(false);
        var json = fullPage
            ? "{\"format\":\"png\",\"captureBeyondViewport\":true}"
            : "{\"format\":\"png\"}";
        using var doc = JsonDocument.Parse(json);
        var res = await SendCommandAsync(sessionId, "Page.captureScreenshot", doc.RootElement, cancellationToken).ConfigureAwait(false);
        var b64 = ReadDirectString(res, "data") ?? throw new CdpCommandException("Page.captureScreenshot", "Missing screenshot data.");
        return Convert.FromBase64String(b64);
    }

    /// <inheritdoc />
    public async Task EnableNetworkInterceptionAsync(
        AllowedDomainSet allowedDomains,
        Func<PostNavigationCheckRequest, CancellationToken, Task<CdpNetworkInterceptionDecision>> interceptor,
        string? targetId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(allowedDomains);
        ArgumentNullException.ThrowIfNull(interceptor);
        EnsureConnectedForCommands();

        _networkAllowedDomains = allowedDomains;
        _networkInterceptor = interceptor;

        // 严格启用 waitForDebuggerOnStart=true，确保任何新弹出的 popup、OOPIF 或 Service Worker 在启动前即被浏览器暂停，
        // 直到我们完成 Fetch.enable 后才通过 Runtime.runIfWaitingForDebugger 放行，彻底消除新目标首包逃逸竞态！
        await ConfigureAutoAttachFailClosedAsync(null, waitForDebuggerOnStart: true, cancellationToken).ConfigureAwait(false);

        // 开启拦截之前就在运行的后台脚本不会再次触发附着事件，必须在这里补上，否则它们发出的提交不经复核。
        foreach (var (workerTargetId, workerSessionId) in _uninterceptedWorkers)
        {
            await IgnoreIfTargetGoneAsync(() => EnableFetchOnSessionFailClosedAsync(workerSessionId, cancellationToken)).ConfigureAwait(false);
            _uninterceptedWorkers.TryRemove(workerTargetId, out _);
            GetServiceWorkerInterception(workerTargetId).TrySetResult();
        }

        var (_, sessionId) = await EnsureTargetAttachedAsync(targetId, cancellationToken).ConfigureAwait(false);
        await EnableFetchOnSessionFailClosedAsync(sessionId, cancellationToken).ConfigureAwait(false);
        await ConfigureChildAutoAttachBestEffortAsync(sessionId, cancellationToken).ConfigureAwait(false);

        foreach (var (_, slot) in _targetSessions)
        {
            if (!string.Equals(slot.SessionId, sessionId, StringComparison.Ordinal))
            {
                await IgnoreIfTargetGoneAsync(async () =>
                {
                    await EnableFetchOnSessionFailClosedAsync(slot.SessionId, cancellationToken).ConfigureAwait(false);
                    await ConfigureChildAutoAttachBestEffortAsync(slot.SessionId, cancellationToken).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
        }
    }

    /// <summary>执行针对某个目标的操作；目标恰好在此时关闭时忽略，它已经不会再发出请求。</summary>
    /// <param name="action">针对目标的操作。</param>
    /// <returns>操作完成异步任务。</returns>
    private static async Task IgnoreIfTargetGoneAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTargetGone(ex))
        {
        }
    }

    /// <summary>判断命令失败是否只因为目标已经关闭。</summary>
    /// <param name="ex">命令抛出的异常，或以它为内层的包装异常。</param>
    /// <returns>目标已关闭时返回 <see langword="true"/>。</returns>
    private static bool IsTargetGone(Exception ex) =>
        ex is CdpTargetClosedException ||
        (ex is CdpCommandException && ex.Message.Contains("Session with given id not found", StringComparison.Ordinal)) ||
        (ex.InnerException is { } inner && IsTargetGone(inner));

    /// <summary>取得 Service Worker 的拦截就绪信号，由浏览器根会话在开启拦截后置位。</summary>
    /// <param name="targetId">Service Worker 目标 ID。</param>
    /// <returns>就绪信号。</returns>
    private TaskCompletionSource GetServiceWorkerInterception(string targetId) =>
        _serviceWorkerInterception.GetOrAdd(targetId, static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

    /// <inheritdoc />
    public async Task WaitForPendingNetworkChecksAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = _pendingFetchChecks.Values.ToArray();
        if (snapshot.Length == 0)
        {
            return;
        }

        await Task.WhenAll(snapshot).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _state, (int)CdpHubConnectionState.Disposed) == (int)CdpHubConnectionState.Disposed)
        {
            return;
        }

        // 只有持有环境的任务才会开启拦截；没拿到环境就结束的任务不能切断正在运行的那个任务的网络。
        if (_networkInterceptor is not null)
        {
            _killSwitch?.Revoke("cdp_hub_disposed");
        }

        CancelAllPendingCommands("CDP session hub disposed.");
        CleanupAllTargetSlots("hub_disposed");
        await CloseSocketQuietlyAsync().ConfigureAwait(false);
        _sendGate.Dispose();
    }

    /// <summary>
    /// 建立浏览器级 WebSocket 长连接、启动后台事件读循环、启用 <c>Target.setAutoAttach</c> 并执行域能力探测。
    /// </summary>
    /// <param name="url">已校验的回环 WebSocket 地址。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>初始化完成任务。</returns>
    private async Task OpenSocketAndInitializeAsync(string url, CancellationToken cancellationToken)
    {
        await CloseSocketQuietlyAsync().ConfigureAwait(false);

        var ws = new ClientWebSocket();
        ws.Options.Proxy = null;
        try
        {
            await ws.ConnectAsync(new Uri(url, UriKind.Absolute), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            ws.Dispose();
            throw;
        }

        var receiveCts = new CancellationTokenSource();
        lock (_stateGate)
        {
            _socket = ws;
            _receiveCts = receiveCts;
        }

        Interlocked.Exchange(ref _state, (int)CdpHubConnectionState.Connected);
        _receiveTask = Task.Run(() => ReceiveLoopAsync(ws, receiveCts.Token), CancellationToken.None);

        var degraded = new List<string>();
        var product = "unknown";
        try
        {
            var ver = await SendCommandRawAsync(null, "Browser.getVersion", null, cancellationToken).ConfigureAwait(false);
            product = ReadDirectString(ver, "product") ?? "unknown";
        }
        catch (CdpCommandException)
        {
            degraded.Add("Browser.getVersion");
        }

        var supportsAutoAttach = true;
        try
        {
            var waitOnStart = _networkInterceptor is not null;
            using var attachArgs = JsonDocument.Parse(
                waitOnStart
                    ? "{\"autoAttach\":true,\"waitForDebuggerOnStart\":true,\"flatten\":true}"
                    : "{\"autoAttach\":true,\"waitForDebuggerOnStart\":false,\"flatten\":true}");
            await SendCommandRawAsync(null, "Target.setAutoAttach", attachArgs.RootElement, cancellationToken).ConfigureAwait(false);
        }
        catch (CdpCommandException)
        {
            supportsAutoAttach = false;
            degraded.Add("Target.setAutoAttach");
            if (_networkInterceptor is not null)
            {
                _killSwitch?.Revoke("reconnect_auto_attach_failed");
            }
        }

        var supportsFetch = await ProbeDomainAvailabilityAsync("Fetch.disable", cancellationToken).ConfigureAwait(false);
        if (!supportsFetch)
        {
            degraded.Add("Fetch.enable");
        }

        lock (_stateGate)
        {
            _capabilities = new CdpCapabilitiesSnapshot(
                BrowserProduct: product,
                SupportsAutoAttach: supportsAutoAttach,
                SupportsFetchInterception: supportsFetch,
                SupportsDownloadBehavior: true,
                DegradedDomains: degraded);
        }

        InvalidateDocumentEpoch();
    }

    /// <summary>
    /// 探测单个 CDP 域是否在当前目标内核中可用（失败仅记录降级标记而不抛出）。
    /// </summary>
    /// <param name="method">探测用无副作用命令名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可用返回 <see langword="true"/>。</returns>
    private async Task<bool> ProbeDomainAvailabilityAsync(string method, CancellationToken cancellationToken)
    {
        try
        {
            await SendCommandRawAsync(null, method, null, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (CdpCommandException)
        {
            return false;
        }
    }

    /// <summary>
    /// 后台持续消费浏览器长连接上的 JSON-RPC 响应与事件帧；连接意外中断时立即触发重连网络闸门。
    /// </summary>
    /// <param name="ws">当前活动套接字。</param>
    /// <param name="cancellationToken">接收循环取消令牌。</param>
    /// <returns>后台循环退出任务。</returns>
    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        using var messageStream = new MemoryStream();
        try
        {
            while (!cancellationToken.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                messageStream.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        if (State == CdpHubConnectionState.Connected)
                        {
                            EnterReconnectingNetworkGate("cdp_ws_closed_by_peer");
                        }

                        return;
                    }

                    if (messageStream.Length + result.Count > MaxWebSocketMessageBytes)
                    {
                        EnterReconnectingNetworkGate("cdp_message_oversize");
                        return;
                    }

                    messageStream.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Text && messageStream.Length > 0)
                {
                    ProcessIncomingFrame(messageStream.GetBuffer().AsSpan(0, (int)messageStream.Length));
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException)
        {
            if (State == CdpHubConnectionState.Connected)
            {
                EnterReconnectingNetworkGate($"cdp_ws_error:{ex.GetType().Name}");
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// 解析并分发单条 CDP JSON 帧（带 <c>id</c> 路由至挂起命令，带 <c>method</c> 路由至生命周期/导航/弹窗事件处理器）。
    /// </summary>
    /// <param name="utf8Payload">UTF-8 编码 JSON 帧字节。</param>
    private void ProcessIncomingFrame(ReadOnlySpan<byte> utf8Payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(utf8Payload.ToArray());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number)
            {
                var id = idEl.GetInt64();
                if (_pendingCommands.TryRemove(id, out var pending))
                {
                    if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.Object)
                    {
                        var msg = ReadDirectString(errEl, "message") ?? "Unknown CDP error.";
                        pending.Tcs.TrySetException(new CdpCommandException(pending.Method, msg));
                    }
                    else if (root.TryGetProperty("result", out var resEl))
                    {
                        pending.Tcs.TrySetResult(resEl.Clone());
                    }
                    else
                    {
                        using var empty = JsonDocument.Parse("{}");
                        pending.Tcs.TrySetResult(empty.RootElement.Clone());
                    }
                }

                return;
            }

            var method = ReadDirectString(root, "method");
            if (string.IsNullOrEmpty(method))
            {
                return;
            }

            var sessionId = ReadDirectString(root, "sessionId");
            root.TryGetProperty("params", out var paramsEl);
            HandleCdpEvent(method, sessionId, paramsEl);
        }
        catch (JsonException)
        {
        }
    }

    /// <summary>
    /// 处理关键 CDP 异步事件：目标附着/分离/销毁、主框架导航代次失效以及原生 JS 弹窗非阻塞捕获。
    /// </summary>
    /// <param name="method">CDP 事件名。</param>
    /// <param name="sessionId">所属 flattened 会话 ID。</param>
    /// <param name="paramsEl">事件参数对象。</param>
    private void HandleCdpEvent(string method, string? sessionId, JsonElement paramsEl)
    {
        switch (method)
        {
            case "Target.attachedToTarget":
                {
                    var attachedSession = ReadDirectString(paramsEl, "sessionId");
                    var targetId = ReadStringProp(paramsEl, "targetInfo", "targetId");
                    var type = ReadStringProp(paramsEl, "targetInfo", "type");
                    var waitingForDebugger = paramsEl.ValueKind == JsonValueKind.Object &&
                                             paramsEl.TryGetProperty("waitingForDebugger", out var waitEl) &&
                                             waitEl.ValueKind == JsonValueKind.True;
                    if (!string.IsNullOrWhiteSpace(attachedSession) && !string.IsNullOrWhiteSpace(targetId))
                    {
                        TargetSessionSlot? gatingSlot = null;
                        if (string.Equals(type, "page", StringComparison.OrdinalIgnoreCase))
                        {
                            var newSlot = new TargetSessionSlot(targetId, attachedSession);
                            if (_networkInterceptor is not null && newSlot.SerialGate.Wait(0))
                            {
                                // 在新目标完成 Fetch.enable + Runtime.runIfWaitingForDebugger 前阻塞任何上层页面动作发往该会话。
                                gatingSlot = newSlot;
                            }

                            _targetSessions[targetId] = newSlot;
                            _sessionToTarget[attachedSession] = targetId;

                            // 必须在页面脚本运行前开启：否则收不到弹窗与跳转通知，弹窗会一直挡住页面却无从处理。
                            _ = EnablePageEventsBestEffortAsync(attachedSession);
                        }

                        // 同一个 Service Worker 会由根会话和它的网页各附着一次。只由根会话拦截（网页关闭后它仍在运行），否则同一次提交要审批两次。
                        var isRootSession = string.IsNullOrWhiteSpace(sessionId);
                        var isServiceWorker = string.Equals(type, "service_worker", StringComparison.OrdinalIgnoreCase);
                        if (_networkInterceptor is null &&
                            isRootSession &&
                            (isServiceWorker || string.Equals(type, "shared_worker", StringComparison.OrdinalIgnoreCase)))
                        {
                            _uninterceptedWorkers[targetId] = attachedSession;
                        }

                        // 若已启用阶段 B 网络拦截，新目标因 waitForDebuggerOnStart=true 在首包发出前已暂停；
                        // 必须先完成 Fetch.enable（并对嵌套 page/iframe 递归设置 autoAttach），仅在全部成功后才调用 Runtime.runIfWaitingForDebugger 放行！
                        // 若任一步失败，绝不放行新目标并立即撤销 Kill Switch（Fail-Closed）。
                        if (_networkInterceptor is not null)
                        {
                            var attachKey = $"auto-fetch:{attachedSession}";
                            var doneTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            _pendingFetchChecks[attachKey] = doneTcs.Task;
                            var targetType = type ?? string.Empty;
                            var capturedTargetId = targetId;
                            _ = Task.Run(
                                async () =>
                                {
                                    try
                                    {
                                        var ct = _receiveCts?.Token ?? CancellationToken.None;
                                        if (isRootSession || !isServiceWorker || !await IsInterceptedByRootSessionAsync(capturedTargetId, ct).ConfigureAwait(false))
                                        {
                                            await EnableFetchOnSessionFailClosedAsync(attachedSession, ct, targetType).ConfigureAwait(false);
                                        }

                                        if (isRootSession && isServiceWorker)
                                        {
                                            GetServiceWorkerInterception(capturedTargetId).TrySetResult();
                                        }

                                        if (string.Equals(targetType, "page", StringComparison.OrdinalIgnoreCase) ||
                                            string.Equals(targetType, "iframe", StringComparison.OrdinalIgnoreCase) ||
                                            string.Equals(targetType, "worker", StringComparison.OrdinalIgnoreCase))
                                        {
                                            await ConfigureChildAutoAttachBestEffortAsync(attachedSession, ct).ConfigureAwait(false);
                                        }

                                        if (waitingForDebugger)
                                        {
                                            await SendCommandRawAsync(attachedSession, "Runtime.runIfWaitingForDebugger", null, ct).ConfigureAwait(false);
                                        }
                                    }
                                    catch (Exception ex) when (IsTargetGone(ex))
                                    {
                                        // 短命的后台脚本或子帧已经自行结束，不会再发出请求。
                                    }
                                    catch (Exception ex) when (ex is not OutOfMemoryException)
                                    {
                                        _killSwitch?.Revoke("auto_attach_fetch_enable_failed");
                                        CleanupTargetSlot(capturedTargetId, "auto_attach_fetch_enable_failed");
                                        try
                                        {
                                            using var closeArgs = JsonDocument.Parse($"{{\"targetId\":{SerializeJsonString(capturedTargetId)}}}");
                                            await SendCommandRawAsync(null, "Target.closeTarget", closeArgs.RootElement, CancellationToken.None).ConfigureAwait(false);
                                        }
                                        catch (Exception closeEx) when (closeEx is not OutOfMemoryException)
                                        {
                                        }
                                    }
                                    finally
                                    {
                                        gatingSlot?.SerialGate.Release();
                                        _pendingFetchChecks.TryRemove(attachKey, out _);
                                        doneTcs.TrySetResult();
                                    }
                                },
                                CancellationToken.None);
                        }
                        else if (waitingForDebugger)
                        {
                            _ = Task.Run(
                                async () =>
                                {
                                    try
                                    {
                                        var ct = _receiveCts?.Token ?? CancellationToken.None;
                                        await SendCommandRawAsync(attachedSession, "Runtime.runIfWaitingForDebugger", null, ct).ConfigureAwait(false);
                                    }
                                    catch (Exception ex) when (ex is not OutOfMemoryException)
                                    {
                                    }
                                },
                                CancellationToken.None);
                        }
                    }

                    break;
                }

            case "Target.detachedFromTarget":
                {
                    var detachedSession = ReadDirectString(paramsEl, "sessionId");
                    var targetId = ReadDirectString(paramsEl, "targetId");
                    if (string.IsNullOrWhiteSpace(targetId) &&
                        !string.IsNullOrWhiteSpace(detachedSession) &&
                        _sessionToTarget.TryGetValue(detachedSession, out var mappedTarget))
                    {
                        targetId = mappedTarget;
                    }

                    if (!string.IsNullOrWhiteSpace(detachedSession))
                    {
                        FailPendingCommands(detachedSession, new CdpTargetClosedException($"CDP session '{detachedSession}' was detached."));
                    }

                    if (!string.IsNullOrWhiteSpace(targetId))
                    {
                        if (string.IsNullOrWhiteSpace(sessionId))
                        {
                            ForgetWorker(targetId);
                        }

                        MarkTargetClosed(targetId, "target_detached");
                    }

                    break;
                }

            case "Target.targetDestroyed":
                {
                    var targetId = ReadDirectString(paramsEl, "targetId");
                    if (!string.IsNullOrWhiteSpace(targetId))
                    {
                        ForgetWorker(targetId);
                        MarkTargetClosed(targetId, "target_destroyed");
                    }

                    break;
                }

            case "Page.frameNavigated":
                {
                    // 仅当主框架（无 parentId）发生导航时强制推进 DocumentEpoch，使旧页面引用立即失效。
                    var hasParent = paramsEl.ValueKind == JsonValueKind.Object &&
                                    paramsEl.TryGetProperty("frame", out var frameEl) &&
                                    frameEl.ValueKind == JsonValueKind.Object &&
                                    frameEl.TryGetProperty("parentId", out var parentEl) &&
                                    parentEl.ValueKind == JsonValueKind.String &&
                                    !string.IsNullOrWhiteSpace(parentEl.GetString());
                    // 其他标签页的跳转不影响当前页面的引用。
                    var navigatedPage = FindPageSlot(sessionId);
                    if (!hasParent &&
                        (navigatedPage is null || string.Equals(navigatedPage.TargetId, _activeTargetId, StringComparison.Ordinal)))
                    {
                        InvalidateDocumentEpoch();
                    }

                    break;
                }

            case "Page.javascriptDialogOpening":
                {
                    var slot = FindPageSlot(sessionId);
                    if (slot is null)
                    {
                        break;
                    }

                    var dialog = new PendingJsDialog(
                        TargetId: slot.TargetId,
                        DialogType: ReadDirectString(paramsEl, "type") ?? "alert",
                        Message: TruncateAndRedact(ReadDirectString(paramsEl, "message"), MaxDialogMessageLength),
                        Url: ReadDirectString(paramsEl, "url") ?? string.Empty,
                        DefaultPrompt: ReadDirectString(paramsEl, "defaultPrompt"),
                        OpenedAtUtc: DateTimeOffset.UtcNow);

                    // 先记下弹窗再让飞行命令失败：之后登记的命令会自行发现弹窗，不会有命令被漏掉而一直等到超时。
                    slot.OpenDialog(dialog);
                    foreach (var pair in _pendingCommands)
                    {
                        if (pair.Value.FailsOnDialog &&
                            string.Equals(pair.Value.SessionId, slot.SessionId, StringComparison.Ordinal) &&
                            _pendingCommands.TryRemove(pair.Key, out var pending))
                        {
                            pending.Tcs.TrySetException(new CdpDialogOpenException(dialog, pending.Method, commandSent: true));
                        }
                    }

                    break;
                }

            case "Page.javascriptDialogClosed":
                FindPageSlot(sessionId)?.CloseDialog();
                break;

            case "Fetch.requestPaused":
                HandleFetchRequestPausedEvent(sessionId, paramsEl);
                break;
        }
    }

    /// <summary>按会话查找页面槽位；事件未带会话时取当前标签页。</summary>
    /// <param name="sessionId">flattened 会话 ID，为空表示当前标签页。</param>
    /// <returns>页面槽位；会话不属于已附着的页面时返回 <see langword="null"/>。</returns>
    private TargetSessionSlot? FindPageSlot(string? sessionId)
    {
        var targetId = _activeTargetId;
        if (!string.IsNullOrWhiteSpace(sessionId) && !_sessionToTarget.TryGetValue(sessionId, out targetId))
        {
            return null;
        }

        return targetId is not null && _targetSessions.TryGetValue(targetId, out var slot) ? slot : null;
    }

    /// <summary>等待根会话对 Service Worker 开启拦截，不必由网页的会话重复拦截。</summary>
    /// <param name="targetId">Service Worker 目标 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>根会话已开启拦截时返回 <see langword="true"/>；根会话没有附着它时返回 <see langword="false"/>，须由当前会话自行拦截。</returns>
    private async Task<bool> IsInterceptedByRootSessionAsync(string targetId, CancellationToken cancellationToken)
    {
        try
        {
            await GetServiceWorkerInterception(targetId).Task.WaitAsync(WorkerInterceptionWait, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>后台脚本已结束，清除为它保存的拦截状态。</summary>
    /// <param name="targetId">目标 ID。</param>
    private void ForgetWorker(string targetId)
    {
        _serviceWorkerInterception.TryRemove(targetId, out _);
        _uninterceptedWorkers.TryRemove(targetId, out _);
    }

    /// <summary>为自动附着的页面开启 <c>Page</c> 域事件（弹窗、跳转）；页面已卡住或已关闭时忽略失败，由后续观测按超时处理。</summary>
    /// <param name="sessionId">页面 flattened 会话 ID。</param>
    /// <returns>开启完成异步任务。</returns>
    private async Task EnablePageEventsBestEffortAsync(string sessionId)
    {
        try
        {
            await SendCommandRawAsync(sessionId, "Page.enable", null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }
    }

    /// <summary>在指定会话上配置 <c>Target.setAutoAttach</c>（阶段 B 启用时要求 <c>waitForDebuggerOnStart=true</c>，失败按 Fail-Closed 撤销 Kill Switch 并抛出）。</summary>
    /// <param name="sessionId">目标会话 ID（浏览器根会话传 <see langword="null"/>）。</param>
    /// <param name="waitForDebuggerOnStart">是否在子目标启动前暂停直至 <c>Fetch.enable</c> 就绪。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>配置完成异步任务。</returns>
    private async Task ConfigureAutoAttachFailClosedAsync(string? sessionId, bool waitForDebuggerOnStart, CancellationToken cancellationToken)
    {
        try
        {
            using var args = JsonDocument.Parse(
                waitForDebuggerOnStart
                    ? "{\"autoAttach\":true,\"waitForDebuggerOnStart\":true,\"flatten\":true}"
                    : "{\"autoAttach\":true,\"waitForDebuggerOnStart\":false,\"flatten\":true}");
            await SendCommandRawAsync(sessionId, "Target.setAutoAttach", args.RootElement, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is CdpCommandException or IOException or InvalidOperationException or TimeoutException)
        {
            if (sessionId is null)
            {
                _killSwitch?.Revoke("auto_attach_enable_failed");
            }

            throw new InvalidOperationException(
                $"Fail-closed: failed to configure Target.setAutoAttach(waitForDebuggerOnStart={waitForDebuggerOnStart}) ({ex.Message}).",
                ex);
        }
    }

    /// <summary>在已附着的页面/子帧会话上尽力开启递归 <c>Target.setAutoAttach(waitForDebuggerOnStart=true)</c>，覆盖嵌套 OOPIF 与专用 Worker。</summary>
    /// <param name="sessionId">目标 flattened 会话 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>配置完成异步任务。</returns>
    private async Task ConfigureChildAutoAttachBestEffortAsync(string sessionId, CancellationToken cancellationToken)
    {
        try
        {
            await ConfigureAutoAttachFailClosedAsync(sessionId, waitForDebuggerOnStart: true, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex) when (ex.InnerException is CdpCommandException or TimeoutException)
        {
            // 部分非顶层子目标会话不支持递归 Target.setAutoAttach 时保持当前会话 Fetch.enable 生效即可。
            // 超时说明网页卡住了：命令已在浏览器里排队，会先于网页新建的子帧与后台脚本生效，不会漏拦。
            // 断线则不知道是否生效，仍按失败抛出。
        }
    }

    /// <summary>在指定 Target 会话上严格启用 <c>Fetch.enable</c>（请求+响应双阶段），失败则撤销 Kill Switch 并按 Fail-Closed 抛出。</summary>
    /// <param name="sessionId">目标 flattened 会话 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="targetType">目标类型；网页自己的后台脚本不提供 <c>Fetch</c> 域，它们的请求由所属网页的会话一并拦截。</param>
    /// <returns>启用异步任务。</returns>
    private async Task EnableFetchOnSessionFailClosedAsync(string sessionId, CancellationToken cancellationToken, string targetType = "page")
    {
        try
        {
            using var args = JsonDocument.Parse(
                "{\"patterns\":[{\"urlPattern\":\"*\",\"requestStage\":\"Request\"},{\"urlPattern\":\"*\",\"requestStage\":\"Response\"}]}");
            await SendCommandRawAsync(sessionId, "Fetch.enable", args.RootElement, cancellationToken).ConfigureAwait(false);
        }
        catch (CdpCommandException ex) when (
            targetType is "worker" or "worklet" &&
            ex.Message.Contains("'Fetch.enable' wasn't found", StringComparison.Ordinal))
        {
        }
        catch (Exception ex) when (ex is (CdpCommandException or IOException or InvalidOperationException or TimeoutException) && !IsTargetGone(ex))
        {
            _killSwitch?.Revoke("fetch_enable_failed");
            throw new InvalidOperationException(
                $"Fail-closed: failed to enable CDP Fetch interception on Agent-controlled target ({ex.Message}).",
                ex);
        }
    }

    /// <summary>处理浏览器上报的 <c>Fetch.requestPaused</c> 事件并异步派发至阶段 B 策略裁决（Fail-Closed）。</summary>
    /// <param name="sessionId">所属 flattened 会话 ID。</param>
    /// <param name="paramsEl">事件参数。</param>
    private void HandleFetchRequestPausedEvent(string? sessionId, JsonElement paramsEl)
    {
        var requestId = ReadDirectString(paramsEl, "requestId");
        if (string.IsNullOrWhiteSpace(requestId))
        {
            return;
        }

        var reqUrl = ReadStringProp(paramsEl, "request", "url") ?? string.Empty;
        var method = ReadStringProp(paramsEl, "request", "method") ?? "GET";
        var resourceType = ReadDirectString(paramsEl, "resourceType") ?? string.Empty;
        var redirectedRequestId = ReadDirectString(paramsEl, "redirectedRequestId");
        int? statusCode = paramsEl.TryGetProperty("responseStatusCode", out var scEl) && scEl.ValueKind == JsonValueKind.Number
            ? scEl.GetInt32()
            : null;

        string? locationHeader = null;
        string? contentDisposition = null;
        var hasResponseHeaders = false;
        if (paramsEl.TryGetProperty("responseHeaders", out var headersEl) && headersEl.ValueKind == JsonValueKind.Array)
        {
            hasResponseHeaders = true;
            foreach (var h in headersEl.EnumerateArray())
            {
                var hName = ReadDirectString(h, "name");
                var hVal = ReadDirectString(h, "value");
                if (string.Equals(hName, "location", StringComparison.OrdinalIgnoreCase))
                {
                    locationHeader = hVal;
                }
                else if (string.Equals(hName, "content-disposition", StringComparison.OrdinalIgnoreCase))
                {
                    contentDisposition = hVal;
                }
            }
        }

        // 连接出错的回应没有状态码，只有 responseErrorReason；漏掉它会把已发出的请求当成新请求再审批一次。
        var isResponseStage = statusCode.HasValue || hasResponseHeaders || paramsEl.TryGetProperty("responseErrorReason", out _);
        var isRedirect = !string.IsNullOrWhiteSpace(redirectedRequestId) || statusCode is >= 300 and <= 399;
        var stage = NetworkCheckStage.Request;
        if (isResponseStage)
        {
            stage = statusCode is >= 300 and <= 399 && !string.IsNullOrWhiteSpace(locationHeader)
                ? NetworkCheckStage.Redirect
                : NetworkCheckStage.Response;
        }

        var destinationUrl = reqUrl;
        if (isRedirect &&
            !string.IsNullOrWhiteSpace(locationHeader) &&
            Uri.TryCreate(reqUrl, UriKind.Absolute, out var baseUri) &&
            Uri.TryCreate(baseUri, locationHeader, out var resolvedRedirect))
        {
            destinationUrl = resolvedRedirect.AbsoluteUri;
        }

        var isDownload = !string.IsNullOrWhiteSpace(contentDisposition) &&
                         contentDisposition.Contains("attachment", StringComparison.OrdinalIgnoreCase);

        // 页面主框架的编号与标签页编号相同；内嵌广告等子帧的跳转不算。
        var isMainFrameNav = string.Equals(resourceType, "Document", StringComparison.OrdinalIgnoreCase) &&
                             ReadDirectString(paramsEl, "frameId") is { } frameId &&
                             _targetSessions.ContainsKey(frameId);
        var initialOrigin = _lastObservedOrigin ?? (Uri.TryCreate(reqUrl, UriKind.Absolute, out var p)
            ? RiskPolicyTable.FormatCanonicalOrigin(p)
            : string.Empty);

        var allowedDomains = _networkAllowedDomains ?? AllowedDomainSet.DenyAll;
        var navReq = new PostNavigationCheckRequest(
            InitialCanonicalOrigin: initialOrigin,
            DestinationUrl: destinationUrl,
            HttpMethod: method,
            IsMainFrameNavigation: isMainFrameNav,
            IsDownload: isDownload,
            AllowedDomains: allowedDomains)
        {
            // 浏览器在每个请求（含跳转后的新请求）发出前都会先暂停一次，提交与跳转目标在那时复核。
            RequestCheckedSeparately = isResponseStage || IsCorsPreflight(method, paramsEl),
            IsPageAsset = string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) && PageAssetTypes.Contains(resourceType),
            Stage = stage,
            RequestId = $"{sessionId}|{requestId}",
            RedirectedFromRequestId = string.IsNullOrWhiteSpace(redirectedRequestId) ? null : $"{sessionId}|{redirectedRequestId}",
        };

        // 扩展自带的脚本与样式是本机文件，不经过网络：直接放行，否则任务途中打开侧边栏会因脚本被挡而失效，还会把当前步骤误记为失败。
        var isExtensionFile = reqUrl.StartsWith(ExtensionScheme, StringComparison.OrdinalIgnoreCase) &&
                              !string.Equals(resourceType, "Document", StringComparison.OrdinalIgnoreCase);

        // 先登记完成信号再启动后台裁决，彻底消除同步结束与字典写入之间的竞态窗口；任何 Fetch 指令失败一律撤销 Kill Switch（Fail-Closed）。
        // 请求与回应两个阶段共用同一个 requestId，不同标签页的编号也会重复，必须分开登记，否则会互相覆盖而漏等审批。
        var doneTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkKey = $"{sessionId}|{requestId}|{(isResponseStage ? "response" : "request")}";
        _pendingFetchChecks[checkKey] = doneTcs.Task;
        _ = Task.Run(
            async () =>
            {
                try
                {
                    var interceptor = _networkInterceptor;
                    CdpNetworkInterceptionDecision decision;
                    if (isExtensionFile)
                    {
                        decision = new CdpNetworkInterceptionDecision(CdpNetworkInterceptionAction.Continue);
                    }
                    else if (interceptor is null)
                    {
                        decision = new CdpNetworkInterceptionDecision(CdpNetworkInterceptionAction.FailBlocked, "BlockedByClient");
                    }
                    else
                    {
                        try
                        {
                            var ct = _receiveCts?.Token ?? CancellationToken.None;
                            decision = await interceptor(navReq, ct).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            decision = new CdpNetworkInterceptionDecision(CdpNetworkInterceptionAction.FailAborted, "Aborted");
                        }
                    }

                    if (decision.Action == CdpNetworkInterceptionAction.Continue)
                    {
                        var continueMethod = isResponseStage ? "Fetch.continueResponse" : "Fetch.continueRequest";
                        using var contArgs = JsonDocument.Parse($"{{\"requestId\":{SerializeJsonString(requestId)}}}");
                        await SendCommandRawAsync(sessionId, continueMethod, contArgs.RootElement, CancellationToken.None).ConfigureAwait(false);
                    }
                    else
                    {
                        var reason = string.IsNullOrWhiteSpace(decision.ErrorReason)
                            ? (decision.Action == CdpNetworkInterceptionAction.FailBlocked ? "BlockedByClient" : "Aborted")
                            : decision.ErrorReason;
                        using var failArgs = JsonDocument.Parse(
                            $"{{\"requestId\":{SerializeJsonString(requestId)},\"errorReason\":{SerializeJsonString(reason)}}}");
                        await SendCommandRawAsync(sessionId, "Fetch.failRequest", failArgs.RootElement, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (IsTargetGone(ex) || (ex is CdpCommandException && ex.Message.Contains("Invalid InterceptionId", StringComparison.Ordinal)))
                {
                    // 网页自己取消了这个请求，或标签页已关闭：请求已不存在，没有内容漏过复核。
                }
                catch (Exception ex) when (ex is CdpCommandException or IOException or InvalidOperationException or OperationCanceledException or ObjectDisposedException or TimeoutException)
                {
                    _killSwitch?.Revoke("fetch_interception_command_failed");
                }
                finally
                {
                    _pendingFetchChecks.TryRemove(checkKey, out _);
                    doneTcs.TrySetResult();
                }
            },
            CancellationToken.None);
    }

    /// <summary>
    /// 判断被暂停的请求是否为浏览器自动发出的 CORS 预检：不带登录信息，也不提交数据。
    /// 网页脚本无法设置 <c>Access-Control-Request-Method</c>，因此自行发出的 <c>OPTIONS</c> 请求不会被当成预检。
    /// </summary>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="paramsEl"><c>Fetch.requestPaused</c> 事件参数。</param>
    /// <returns>是预检请求时返回 <see langword="true"/>。</returns>
    private static bool IsCorsPreflight(string method, JsonElement paramsEl) =>
        string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase) &&
        paramsEl.TryGetProperty("request", out var requestEl) &&
        requestEl.ValueKind == JsonValueKind.Object &&
        requestEl.TryGetProperty("headers", out var headersEl) &&
        headersEl.ValueKind == JsonValueKind.Object &&
        headersEl.EnumerateObject().Any(static h => string.Equals(h.Name, "Access-Control-Request-Method", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 进入 <c>Reconnecting</c> 网络闸门状态：立即吊销 Relay Heartbeat（切断活动隧道）、取消全部未完成飞行命令并失效旧引用。
    /// </summary>
    /// <param name="reason">触发重连闸门的原因。</param>
    private void EnterReconnectingNetworkGate(string reason)
    {
        if (State == CdpHubConnectionState.Disposed)
        {
            return;
        }

        Interlocked.Exchange(ref _state, (int)CdpHubConnectionState.Reconnecting);
        _killSwitch?.Revoke($"cdp_hub_reconnecting:{reason}");
        InvalidateDocumentEpoch();
        CancelAllPendingCommands($"CDP hub entered Reconnecting state ({reason}); in-flight commands cancelled fail-closed.");
        CleanupAllTargetSlots(reason);
    }

    /// <summary>
    /// 确保指定（或用户正在看的）页面目标已完成 <c>Target.attachToTarget(flatten:true)</c>；附加失败时立即回收半初始化状态。
    /// </summary>
    /// <param name="targetId">可选目标页 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>目标页 ID 与对应 flattened 会话 ID。</returns>
    private async Task<(string TargetId, string SessionId)> EnsureTargetAttachedAsync(
        string? targetId,
        CancellationToken cancellationToken)
    {
        var resolvedTargetId = string.IsNullOrWhiteSpace(targetId) ? _activeTargetId : targetId.Trim();
        if (string.IsNullOrWhiteSpace(resolvedTargetId))
        {
            var tabs = await ListTabsAsync(cancellationToken).ConfigureAwait(false);
            if (tabs.Count == 0)
            {
                resolvedTargetId = await NewTabAsync("about:blank", cancellationToken).ConfigureAwait(false);
            }
            else
            {
                resolvedTargetId = await SelectViewedTabAsync(tabs, cancellationToken).ConfigureAwait(false);
            }
        }

        _activeTargetId = resolvedTargetId;
        if (_targetSessions.TryGetValue(resolvedTargetId, out var existing))
        {
            return (resolvedTargetId, existing.SessionId);
        }

        string? attachedSessionId = null;
        try
        {
            using var args = JsonDocument.Parse($"{{\"targetId\":{SerializeJsonString(resolvedTargetId)},\"flatten\":true}}");
            var res = await SendCommandRawAsync(null, "Target.attachToTarget", args.RootElement, cancellationToken).ConfigureAwait(false);
            attachedSessionId = ReadDirectString(res, "sessionId");
            if (string.IsNullOrWhiteSpace(attachedSessionId))
            {
                throw new CdpCommandException("Target.attachToTarget", "Missing sessionId in attach response.");
            }

            var slot = new TargetSessionSlot(resolvedTargetId, attachedSessionId);
            _targetSessions[resolvedTargetId] = slot;
            _sessionToTarget[attachedSessionId] = resolvedTargetId;

            // 启用页面与 DOM 事件监听以便实时接收导航失效与原生 JS 弹窗事件。
            try
            {
                await SendCommandRawAsync(attachedSessionId, "Page.enable", null, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is CdpCommandException or TimeoutException)
            {
                // 网页卡住时不会回应，但恢复后会生效；是否还能操作由后续观测判断。
            }

            // 若当前已注册阶段 B 后置网络复核拦截器，对每个新附着的 Agent-owned 目标强制启用 Fetch.enable（失败即 Fail-Closed）。
            if (_networkInterceptor is not null)
            {
                await EnableFetchOnSessionFailClosedAsync(attachedSessionId, cancellationToken).ConfigureAwait(false);
                await ConfigureChildAutoAttachBestEffortAsync(attachedSessionId, cancellationToken).ConfigureAwait(false);
            }

            return (resolvedTargetId, attachedSessionId);
        }
        catch
        {
            // Target attach 失败立即回收任何半初始化状态，防止残留孤儿槽位。
            CleanupTargetSlot(resolvedTargetId, "attach_failed");
            if (!string.IsNullOrWhiteSpace(attachedSessionId))
            {
                _sessionToTarget.TryRemove(attachedSessionId, out _);
            }

            throw;
        }
    }

    /// <summary>
    /// 选出用户正在看的标签页：按最近活跃的先后，取第一个正在显示的；窗口最小化或被挡住时没有标签在显示，取最近看过的那个。
    /// </summary>
    /// <param name="tabs">全部候选标签页（至少一个）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>选中的目标页 ID。</returns>
    private async Task<string> SelectViewedTabAsync(IReadOnlyList<CdpTargetInfo> tabs, CancellationToken cancellationToken)
    {
        if (tabs.Count == 1)
        {
            return tabs[0].Id;
        }

        var candidates = await KeepTabsInPreferredWindowAsync(
            await SortByLastActiveAsync(tabs, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

        // 同时询问全部标签页，共用一个时限：休眠或被弹窗挡住的标签页不会回应，不能逐个等。
        var probes = candidates.Select(tab => ProbeTabVisibleAsync(tab.Id, cancellationToken)).ToArray();
        var deadline = Task.Delay(TabProbeTimeout, cancellationToken);
        string? lastViewed = null;
        for (var i = 0; i < probes.Length; i++)
        {
            await Task.WhenAny(probes[i], deadline).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            bool? visible = probes[i].IsCompletedSuccessfully ? await probes[i].ConfigureAwait(false) : null;
            if (visible == true)
            {
                return candidates[i].Id;
            }

            // 在后台打开、从没看过的标签页也算“最近活跃”，不能当成用户看过的；没有回应的可能正被弹窗挡住，仍算看过。
            if (visible is null)
            {
                lastViewed ??= candidates[i].Id;
            }
        }

        return lastViewed ?? candidates[0].Id;
    }

    /// <summary>按最近活跃的先后排列标签页；<c>Target.getTargets</c> 的顺序与此无关，只有 <c>/json/list</c> 按它排序。取不到时保持原顺序。</summary>
    /// <param name="tabs">待排列的标签页。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>排列后的标签页。</returns>
    private async Task<IReadOnlyList<CdpTargetInfo>> SortByLastActiveAsync(IReadOnlyList<CdpTargetInfo> tabs, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(_browserWsUrl, UriKind.Absolute, out var endpoint))
        {
            return tabs;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TabProbeTimeout);
        try
        {
            var targets = await CdpClient.ListTargetsAsync(endpoint.Port, timeoutCts.Token).ConfigureAwait(false);
            var recentIds = targets.Select(static t => t.Id).ToList();
            return [.. tabs.OrderBy(tab => recentIds.IndexOf(tab.Id) is var index && index >= 0 ? index : int.MaxValue)];
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException ||
                                   (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return tabs;
        }
    }

    /// <summary>任务指定了发起窗口时，只保留该窗口里的标签页；窗口已关闭或没有指定时原样返回。</summary>
    /// <param name="tabs">候选标签页。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>保留下来的标签页。</returns>
    private async Task<IReadOnlyList<CdpTargetInfo>> KeepTabsInPreferredWindowAsync(IReadOnlyList<CdpTargetInfo> tabs, CancellationToken cancellationToken)
    {
        if (_preferredWindowId is not { } windowId)
        {
            return tabs;
        }

        var inWindow = new List<CdpTargetInfo>();
        foreach (var tab in tabs)
        {
            try
            {
                using var args = JsonDocument.Parse($"{{\"targetId\":{SerializeJsonString(tab.Id)}}}");
                var res = await SendCommandRawAsync(null, "Browser.getWindowForTarget", args.RootElement, cancellationToken).ConfigureAwait(false);
                if (res.TryGetProperty("windowId", out var idEl) &&
                    idEl.ValueKind == JsonValueKind.Number &&
                    idEl.TryGetInt32(out var id) &&
                    id == windowId)
                {
                    inWindow.Add(tab);
                }
            }
            catch (CdpCommandException)
            {
                // 标签页刚好关闭。
            }
        }

        return inWindow.Count > 0 ? inWindow : tabs;
    }

    /// <summary>
    /// 询问标签页是否正在显示。在隔离环境中执行，网页改写 <c>document.visibilityState</c> 也骗不到 Agent。
    /// </summary>
    /// <param name="targetId">目标页 ID（同时是其主框架 ID）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>正在显示返回 <see langword="true"/>，打开后从未显示过返回 <see langword="false"/>；曾经显示过或问不到时返回 <see langword="null"/>。</returns>
    private async Task<bool?> ProbeTabVisibleAsync(string targetId, CancellationToken cancellationToken)
    {
        // 连接时浏览器已自动附着全部标签页；没有附着上的不在这里补，以免附着失败连带断网。
        if (!_targetSessions.TryGetValue(targetId, out var slot))
        {
            return null;
        }

        try
        {
            using var worldArgs = JsonDocument.Parse($"{{\"frameId\":{SerializeJsonString(targetId)}}}");
            var world = await SendCommandRawAsync(slot.SessionId, "Page.createIsolatedWorld", worldArgs.RootElement, cancellationToken).ConfigureAwait(false);
            using var evalArgs = JsonDocument.Parse(
                $"{{\"contextId\":{world.GetProperty("executionContextId").GetRawText()},\"expression\":{SerializeJsonString(TabVisibleExpression)},\"returnByValue\":true}}");
            var res = await SendCommandRawAsync(slot.SessionId, "Runtime.evaluate", evalArgs.RootElement, cancellationToken).ConfigureAwait(false);
            return res.GetProperty("result").GetProperty("value").ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// 发送原始 JSON-RPC 命令并等待对应递增 <c>id</c> 响应。
    /// 超时抛出 <see cref="TimeoutException"/>，断线或标签页关闭抛出 <see cref="IOException"/>；
    /// 只有 <paramref name="cancellationToken"/> 被取消时才抛出 <see cref="OperationCanceledException"/>，调用方据此区分“这一条命令失败”与“整个任务被取消”。
    /// </summary>
    /// <param name="sessionId">可选 flattened Target 会话 ID。</param>
    /// <param name="method">CDP 方法名。</param>
    /// <param name="parameters">可选参数对象。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果 JSON 元素。</returns>
    private Task<JsonElement> SendCommandRawAsync(
        string? sessionId,
        string method,
        JsonElement? parameters,
        CancellationToken cancellationToken) =>
        SendCommandCoreAsync(sessionId, method, parameters, blockedByDialogOn: null, cancellationToken);

    /// <summary>
    /// 发送命令并等待响应，可选在页面弹窗打开时立即以 <see cref="CdpDialogOpenException"/> 失败。
    /// </summary>
    /// <param name="sessionId">可选 flattened Target 会话 ID。</param>
    /// <param name="method">CDP 方法名。</param>
    /// <param name="parameters">可选参数对象。</param>
    /// <param name="blockedByDialogOn">命令会被哪个页面的弹窗挡住；弹窗打开时仍能得到回应的命令传 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果 JSON 元素。</returns>
    private async Task<JsonElement> SendCommandCoreAsync(
        string? sessionId,
        string method,
        JsonElement? parameters,
        TargetSessionSlot? blockedByDialogOn,
        CancellationToken cancellationToken)
    {
        EnsureConnectedForCommands();
        ClientWebSocket? ws;
        lock (_stateGate)
        {
            ws = _socket;
        }

        if (ws is null || ws.State != WebSocketState.Open)
        {
            EnterReconnectingNetworkGate("socket_not_open");
            throw new InvalidOperationException("CDP WebSocket is not open; entered Reconnecting state.");
        }

        var id = Interlocked.Increment(ref _nextCommandId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new PendingCommand(id, method, sessionId, tcs, FailsOnDialog: blockedByDialogOn is not null);
        _pendingCommands[id] = pending;
        if (blockedByDialogOn?.Dialog is { } openDialog)
        {
            _pendingCommands.TryRemove(id, out _);
            throw new CdpDialogOpenException(openDialog, method, commandSent: false);
        }

        var frame = BuildCommandFrame(id, sessionId, method, parameters);

        try
        {
            await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                EnsureConnectedForCommands();
                await ws.SendAsync(frame, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _sendGate.Release();
            }
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException ||
                                   (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            _pendingCommands.TryRemove(id, out _);
            if (State == CdpHubConnectionState.Connected)
            {
                EnterReconnectingNetworkGate($"send_failed:{ex.GetType().Name}");
            }

            // 连接在发送途中中断时，套接字会抛出“已取消”；调用方并没有取消，必须如实报告为断线。
            if (ex is OperationCanceledException)
            {
                throw new IOException($"The CDP connection was aborted while sending '{method}'.", ex);
            }

            throw;
        }
        catch
        {
            _pendingCommands.TryRemove(id, out _);
            throw;
        }

        try
        {
            return await tcs.Task.WaitAsync(_commandTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw CreateCommandTimeoutException(method);
        }
        finally
        {
            _pendingCommands.TryRemove(id, out _);
        }
    }

    /// <summary>
    /// 等待轮到自己使用该 Target 的串行命令队列；等待超时或标签页已关闭时立即报错，不会一直等到任务总时限。
    /// </summary>
    /// <param name="slot">Target 会话槽位。</param>
    /// <param name="method">CDP 方法名（仅用于错误说明）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>取得队列使用权后的异步任务。</returns>
    private async Task WaitForTurnAsync(TargetSessionSlot slot, string method, CancellationToken cancellationToken)
    {
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, slot.Closed.Token);
        waitCts.CancelAfter(_commandTimeout);
        try
        {
            await slot.SerialGate.WaitAsync(waitCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            slot.ThrowIfClosed(method);
            throw CreateCommandTimeoutException(method);
        }
    }

    /// <summary>构造单条命令超时的异常。</summary>
    /// <param name="method">CDP 方法名。</param>
    /// <returns>超时异常。</returns>
    private TimeoutException CreateCommandTimeoutException(string method) =>
        new(string.Create(
            CultureInfo.InvariantCulture,
            $"The browser did not answer '{method}' within {_commandTimeout.TotalSeconds:0.#} s; the page may be frozen, still loading, or showing a dialog."));

    /// <summary>
    /// 校验当前处于 <see cref="CdpHubConnectionState.Connected"/> 状态（<c>Reconnecting</c> 或已释放一律 fail-closed）。
    /// </summary>
    private void EnsureConnectedForCommands()
    {
        var current = State;
        ObjectDisposedException.ThrowIf(current == CdpHubConnectionState.Disposed, this);
        if (current != CdpHubConnectionState.Connected)
        {
            throw new InvalidOperationException($"CDP session hub is not connected (state={current}); commands are blocked fail-closed.");
        }
    }

    /// <summary>
    /// 解析并校验代次短引用（<c>g{epoch}:e{n}</c>），确保其属于当前 <see cref="DocumentEpoch"/> 并返回关联元素与 Target 会话 ID。
    /// </summary>
    /// <param name="refId">元素引用。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>元素快照、其在采集结果中的序号与已附着 Target 会话 ID。</returns>
    private async Task<(SemanticSnapshotElement Element, int ProbeIndex, string SessionId)> ResolveAndVerifyFreshRefAsync(
        string refId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refId))
        {
            throw new ArgumentException("Element refId must not be empty.", nameof(refId));
        }

        var trimmed = refId.Trim();
        var currentEpoch = DocumentEpoch;
        var parsedEpoch = TryParseRefEpoch(trimmed);
        if (parsedEpoch != currentEpoch || !_activeRefs.TryGetValue(trimmed, out var active))
        {
            throw new StaleRefException(
                trimmed,
                parsedEpoch,
                currentEpoch,
                $"Element ref '{trimmed}' is stale (current documentEpoch=g{currentEpoch}); invoke observe_page first.");
        }

        var (_, sessionId) = await EnsureTargetAttachedAsync(_activeTargetId, cancellationToken).ConfigureAwait(false);
        return (active.Element, active.ProbeIndex, sessionId);
    }

    /// <summary>
    /// 取得元素当前可点击的视口坐标：已在屏幕内且未被遮住时原地返回，否则先滚动到视口中央并等待位置稳定。
    /// </summary>
    /// <param name="sessionId">Target 会话 ID。</param>
    /// <param name="refId">元素引用。</param>
    /// <param name="probeIndex">元素在采集结果中的序号。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>确认会落在该元素上的视口坐标。</returns>
    private async Task<(double X, double Y)> ScrollToLivePointAsync(
        string sessionId,
        string refId,
        int probeIndex,
        CancellationToken cancellationToken)
    {
        const string livePointFunction = """
            async function(index) {
              const el = this.members[index];
              if (!el || !el.isConnected) return { status: 'gone' };
              const clickable = 'a[href],button,input,textarea,select,summary,iframe,[onclick],[contenteditable="true"],[role="button"],[role="link"],[role="checkbox"],[role="radio"],[role="switch"],[role="tab"],[role="option"],[role^="menuitem"]';
              const parentOf = (n) => n.parentElement || (n.getRootNode && n.getRootNode().host) || null;
              const contains = (outer, inner) => {
                for (let n = inner; n; n = parentOf(n)) if (n === outer) return true;
                return false;
              };
              const hitAt = (x, y) => {
                let hit = document.elementFromPoint(x, y);
                while (hit && hit.shadowRoot) {
                  const inner = hit.shadowRoot.elementFromPoint(x, y);
                  if (!inner || inner === hit) break;
                  hit = inner;
                }
                return hit;
              };
              // 落点在目标内（或其 label 上）才算点得到；压在上面的若是另一个可点击元素，绝不能替它点下去。
              const locate = () => {
                let result = { status: 'offscreen' };
                const boxes = [el.getBoundingClientRect()].concat(Array.from(el.getClientRects())).filter((r) => r.width > 0 && r.height > 0);
                for (const r of boxes) {
                  const x = r.left + r.width / 2;
                  const y = r.top + r.height / 2;
                  const hit = x >= 0 && y >= 0 && x < window.innerWidth && y < window.innerHeight ? hitAt(x, y) : null;
                  if (!hit) continue;
                  if (contains(el, hit) || Array.from(el.labels || []).some((l) => contains(l, hit))) return { status: 'ok', x, y };
                  let other = hit;
                  while (other && !other.matches(clickable)) other = parentOf(other);
                  if (!other || contains(other, el)) result = { status: 'overlaid', x, y };
                  else if (result.status === 'offscreen') result = { status: 'covered', by: (other.tagName.toLowerCase() + ' ' + String(other.getAttribute('aria-label') || other.innerText || '').replace(/\s+/g, ' ').trim()).slice(0, 80) };
                }
                return result;
              };
              const nextFrame = () => Promise.race([
                new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(done))),
                new Promise((done) => setTimeout(done, 200))
              ]);
              const first = locate();
              if (first.status === 'ok') return first;
              el.scrollIntoView({ block: 'center', inline: 'center', behavior: 'instant' });
              for (let i = 0; i < 5; i++) {
                const before = el.getBoundingClientRect();
                await nextFrame();
                const after = el.getBoundingClientRect();
                if (Math.abs(before.left - after.left) < 1 && Math.abs(before.top - after.top) < 1) break;
              }
              return el.isConnected ? locate() : { status: 'gone' };
            }
            """;
        var point = await CallOnRefAsync(
            sessionId,
            refId,
            livePointFunction,
            $"[{{\"value\":{probeIndex.ToString(CultureInfo.InvariantCulture)}}}]",
            cancellationToken).ConfigureAwait(false);
        var status = point.ValueKind == JsonValueKind.Object ? ReadDirectString(point, "status") : null;
        switch (status)
        {
            // overlaid：上面只压着不可点击的装饰层（自绘复选框等），按原坐标点击即可。
            case "ok" or "overlaid" when
                point.TryGetProperty("x", out var xEl) && xEl.ValueKind == JsonValueKind.Number &&
                point.TryGetProperty("y", out var yEl) && yEl.ValueKind == JsonValueKind.Number:
                return (xEl.GetDouble(), yEl.GetDouble());
            case "gone":
                throw CreateElementGoneException(refId);
            case "covered":
                throw new InvalidOperationException(
                    $"Element '{refId}' is covered by another control ({ReadDirectString(point, "by")}); nothing was clicked. Close or handle the covering control first, then invoke observe_page.");
            default:
                throw new InvalidOperationException($"Element '{refId}' could not be scrolled into view; nothing was clicked. Invoke observe_page and check whether it is still visible.");
        }
    }

    /// <summary>
    /// 在当前快照的元素句柄上执行函数；页面已导航或句柄已失效时抛出 <see cref="StaleRefException"/>。
    /// </summary>
    /// <param name="sessionId">Target 会话 ID。</param>
    /// <param name="refId">元素引用（仅用于错误说明）。</param>
    /// <param name="functionDeclaration">函数声明，<c>this.members</c> 为采集到的元素数组。</param>
    /// <param name="argumentsJson">CDP 调用参数 JSON 数组。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>函数返回值；执行出错时为未定义元素。</returns>
    private async Task<JsonElement> CallOnRefAsync(
        string sessionId,
        string refId,
        string functionDeclaration,
        string argumentsJson,
        CancellationToken cancellationToken)
    {
        var snapshotObjectId = _snapshotObjectId;
        if (string.IsNullOrWhiteSpace(snapshotObjectId))
        {
            throw CreateElementGoneException(refId);
        }

        try
        {
            return await CallOnSnapshotAsync(sessionId, snapshotObjectId, functionDeclaration, argumentsJson, cancellationToken).ConfigureAwait(false);
        }
        catch (CdpCommandException ex) when (ex.Message.Contains("context", StringComparison.OrdinalIgnoreCase) ||
                                            ex.Message.Contains("object", StringComparison.OrdinalIgnoreCase) ||
                                            ex.Message.Contains("navigated", StringComparison.OrdinalIgnoreCase))
        {
            throw CreateElementGoneException(refId);
        }
    }

    /// <summary>
    /// 以快照句柄为 <c>this</c> 执行函数并按值取回结果。
    /// </summary>
    /// <param name="sessionId">Target 会话 ID。</param>
    /// <param name="snapshotObjectId">快照句柄。</param>
    /// <param name="functionDeclaration">函数声明。</param>
    /// <param name="argumentsJson">CDP 调用参数 JSON 数组。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>函数返回值；执行出错时为未定义元素。</returns>
    private async Task<JsonElement> CallOnSnapshotAsync(
        string sessionId,
        string snapshotObjectId,
        string functionDeclaration,
        string argumentsJson,
        CancellationToken cancellationToken)
    {
        using var args = JsonDocument.Parse(
            $"{{\"objectId\":{SerializeJsonString(snapshotObjectId)},\"functionDeclaration\":{SerializeJsonString(functionDeclaration)},\"arguments\":{argumentsJson},\"returnByValue\":true,\"awaitPromise\":true}}");
        var res = await SendCommandAsync(sessionId, "Runtime.callFunctionOn", args.RootElement, cancellationToken).ConfigureAwait(false);
        return res.TryGetProperty("result", out var result) && result.TryGetProperty("value", out var value) ? value : default;
    }

    /// <summary>构造元素已从页面消失的异常。</summary>
    /// <param name="refId">元素引用。</param>
    /// <returns>陈旧引用异常。</returns>
    private StaleRefException CreateElementGoneException(string refId) =>
        new(refId, DocumentEpoch, DocumentEpoch, $"Element '{refId}' disappeared before interaction; invoke observe_page first.");

    /// <summary>
    /// 递归遍历子帧树并累加父帧 <c>DOM.getFrameOwner</c> 与 <c>DOM.getBoxModel</c> 偏移量，实现跨 iframe 视口坐标变换。
    /// </summary>
    /// <param name="sessionId">Target 会话 ID。</param>
    /// <param name="frameTreeNode">当前帧树节点。</param>
    /// <param name="parentOffsetX">父帧累计横坐标偏移。</param>
    /// <param name="parentOffsetY">父帧累计纵坐标偏移。</param>
    /// <param name="offsets">输出帧偏移字典。</param>
    /// <param name="markFallback">发生坐标估算降级时的回调。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task CollectChildFrameOffsetsAsync(
        string sessionId,
        JsonElement frameTreeNode,
        double parentOffsetX,
        double parentOffsetY,
        Dictionary<string, (double OffsetX, double OffsetY)> offsets,
        Action markFallback,
        CancellationToken cancellationToken)
    {
        if (!frameTreeNode.TryGetProperty("childFrames", out var children) || children.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var child in children.EnumerateArray())
        {
            var childFrameId = ReadStringProp(child, "frame", "id");
            if (string.IsNullOrWhiteSpace(childFrameId))
            {
                continue;
            }

            var ox = parentOffsetX;
            var oy = parentOffsetY;
            try
            {
                using var ownerArgs = JsonDocument.Parse($"{{\"frameId\":{SerializeJsonString(childFrameId)}}}");
                var ownerRes = await SendCommandAsync(sessionId, "DOM.getFrameOwner", ownerArgs.RootElement, cancellationToken).ConfigureAwait(false);
                if (ownerRes.TryGetProperty("backendNodeId", out var bidEl) && bidEl.ValueKind == JsonValueKind.Number)
                {
                    using var boxArgs = JsonDocument.Parse($"{{\"backendNodeId\":{bidEl.GetInt64().ToString(CultureInfo.InvariantCulture)}}}");
                    var boxRes = await SendCommandAsync(sessionId, "DOM.getBoxModel", boxArgs.RootElement, cancellationToken).ConfigureAwait(false);
                    if (boxRes.TryGetProperty("model", out var model) &&
                        model.TryGetProperty("content", out var quad) &&
                        quad.ValueKind == JsonValueKind.Array &&
                        quad.GetArrayLength() >= 2)
                    {
                        ox += quad[0].GetDouble();
                        oy += quad[1].GetDouble();
                    }
                    else
                    {
                        markFallback();
                    }
                }
                else
                {
                    markFallback();
                }
            }
            catch (CdpCommandException)
            {
                markFallback();
            }

            offsets[childFrameId] = (ox, oy);
            await CollectChildFrameOffsetsAsync(sessionId, child, ox, oy, offsets, markFallback, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 通过只读受控表达式采集主文档与 open Shadow DOM 内的可见交互元素、视口尺寸与文本摘要。
    /// </summary>
    /// <param name="sessionId">Target 会话 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>采集到的原始页面结构元组。</returns>
    private async Task<(string Url, string Title, string ReadyState, int Vw, int Vh, string Excerpt, List<RawProbeElement> Elements, bool Truncated, bool ClosedShadowSuspected, string? FocusLabel, string? PageAmounts)> EvaluateSemanticProbeAsync(
        string sessionId,
        CancellationToken cancellationToken)
    {
        const string probeExpr = """
            (() => {
              const maxEl = 121;
              const selector = 'a[href],button,input,textarea,select,[role="button"],[role="link"],[role="textbox"],[role="combobox"],[contenteditable="true"]';
              const results = [];
              const members = [];
              let closedSuspected = false;
              const squash = (s) => String(s || '').replace(/\s+/g, ' ').trim();
              const parentOf = (n) => n.parentElement || (n.getRootNode && n.getRootNode().host) || null;
              const isTop = (n) => !n || n === document.body || n === document.documentElement;
              let focused = document.activeElement;
              while (focused && focused.shadowRoot && focused.shadowRoot.activeElement) focused = focused.shadowRoot.activeElement;
              const submitLabels = new Map();
              const submitLabelOf = (el) => {
                const isField = el.tagName === 'TEXTAREA' || (el.tagName === 'INPUT' && !/^(?:button|submit|reset|image|file)$/.test(el.type));
                if (!isField || !el.form) return null;
                if (!submitLabels.has(el.form)) {
                  const button = Array.from(el.getRootNode().querySelectorAll('button,input')).find((b) => b.form === el.form && (b.type === 'submit' || b.type === 'image'));
                  submitLabels.set(el.form, button ? squash((button.getAttribute('aria-label') || button.innerText || button.value || button.alt || 'submit') + ' ' + (button.getAttribute('formaction') || '')).slice(0, 160) : null);
                }
                return submitLabels.get(el.form);
              };
              const walk = (root, inShadow) => {
                if (!root || results.length >= maxEl) return;
                const nodes = root.querySelectorAll ? root.querySelectorAll('*') : [];
                for (let i = 0; i < nodes.length && results.length < maxEl; i++) {
                  const el = nodes[i];
                  if (el.shadowRoot) {
                    walk(el.shadowRoot, true);
                  } else if (el.tagName && el.tagName.includes('-') && el.childElementCount === 0 && !el.innerText) {
                    closedSuspected = true;
                  }
                  if (!el.matches || !el.matches(selector)) continue;
                  const rect = el.getBoundingClientRect();
                  const style = window.getComputedStyle(el);
                  if (rect.width <= 0 || rect.height <= 0 || style.visibility === 'hidden' || style.display === 'none') continue;
                  const text = (el.getAttribute('aria-label') || el.innerText || el.textContent || el.getAttribute('placeholder') || (el.type === 'password' ? '' : el.getAttribute('value')) || '').replace(/\s+/g, ' ').trim();
                  results.push({
                    tag: el.tagName.toLowerCase(),
                    role: el.getAttribute('role') || '',
                    name: text.slice(0, 120),
                    inputType: el.getAttribute('type') || null,
                    value: typeof el.value === 'string' ? el.value.slice(0, 120) : null,
                    placeholder: el.getAttribute('placeholder') || null,
                    disabled: Boolean(el.disabled || el.getAttribute('aria-disabled') === 'true'),
                    inShadowDom: inShadow,
                    x: rect.left + rect.width / 2,
                    y: rect.top + rect.height / 2,
                    width: rect.width,
                    height: rect.height,
                    formAction: el.form && el.form.action ? String(el.form.action) : null,
                    backendNodeId: 0,
                    frameId: '',
                    submitLabel: submitLabelOf(el),
                    options: el.tagName === 'SELECT' ? Array.from(el.options).slice(0, 1000).map((o) => [String(o.value).slice(0, 300), String(o.text).slice(0, 300)]) : [],
                    focused: el === focused
                  });
                  members.push(el);
                }
              };
              walk(document, false);
              const containerSelector = 'tr,li,article,section,fieldset,form,dialog,[role="row"],[role="listitem"],[role="dialog"]';
              const digest = (s) => {
                if (s.length <= 400) return s;
                let h = 5381;
                for (let i = 0; i < s.length; i++) h = ((h * 33) ^ s.charCodeAt(i)) >>> 0;
                return s.slice(0, 360) + '#' + s.length + ':' + h.toString(16);
              };
              // 时间读数：两段式「14:59」按「分:秒」折算；紧邻日期、上午/下午或起止范围的是钟点而非倒计时，保留原文参与比对。
              const timeText = /\d{1,3}\s*[:：]\s*[0-5]\d(?:\s*[:：]\s*[0-5]\d)?(?!\d)|(?:\d+\s*小?时\s*)?(?:\d+\s*分钟?\s*)?\d+\s*秒钟?|\d+\s*小?时\s*\d+\s*分钟?|\d+\s*分钟|\b(?:\d+\s*h(?:ours?|rs?)?\s*)?(?:\d+\s*m(?:in(?:ute)?s?)?\s*)?\d+(?:\s*sec(?:ond)?s?|s)\b|\b\d+\s*h(?:ours?|rs?)?\s*\d+\s*m(?:in(?:ute)?s?)?\b|\b\d+\s*min(?:ute)?s?\b/gi;
              const clockBefore = /(?:\d\s*[-\/.–—~至到月]\s*\d*\s*[日号]?|\d\s*[日号]|[上下中]午|早上|晚上|凌晨|(?:周|星期)[一二三四五六日天])\s*$/;
              const clockAfter = /^\s*(?:[ap]\.?m\b|[-–—~至到]\s*\d)/i;
              const readTime = (t) => {
                const n = t.match(/\d+/g).map(Number);
                const unit = (p) => Number((t.match(p) || [0, 0])[1]);
                const total = /[:：]/.test(t)
                  ? n.reduce((sum, part) => sum * 60 + part, 0)
                  : unit(/(\d+)\s*(?:小?时|h)/i) * 3600 + unit(/(\d+)\s*(?:分|m)/i) * 60 + unit(/(\d+)\s*(?:秒|s)/i);
                return [Math.min(total, 1e9), /[:：秒]|\d\s*s/i.test(t) ? 1 : 60];
              };
              const splitTimes = (s, clocks) => String(s || '').replace(timeText, (t, at, all) => {
                const isClock = /[:：]/.test(t)
                  ? clockBefore.test(all.slice(Math.max(0, at - 16), at)) || clockAfter.test(all.slice(at + t.length, at + t.length + 8))
                  : /\d\s*时/.test(t) && !t.includes('秒');
                if (isClock) return t;
                clocks.push(readTime(t));
                return '~';
              });
              const tooBig = (n) => (n.textContent || '').length > 4000;
              const describe = (n) => {
                let t = n.innerText || n.textContent || '';
                const fields = n.querySelectorAll ? n.querySelectorAll('input:not([type="password"]):not([type="hidden"]),textarea,select') : [];
                for (let i = 0; i < fields.length && i < 40; i++) {
                  const f = fields[i];
                  t += ' ' + (f.type === 'checkbox' || f.type === 'radio' ? (f.checked ? '[x]' : '[ ]') : String(f.value || '').slice(0, 200));
                }
                return squash(t);
              };
              const siblingText = (el) => {
                for (let s = el.previousSibling, n = 0; s && n < 6; s = s.previousSibling, n++) {
                  const t = squash(s.textContent);
                  if (t) return t.slice(-80);
                }
                return '';
              };
              const groups = new Map();
              results.forEach((r, i) => {
                const key = JSON.stringify([r.tag, r.role, r.name, r.formAction]);
                if (!groups.has(key)) groups.set(key, []);
                groups.get(key).push(i);
              });
              groups.forEach((indexes) => {
                const owned = new Map();
                if (indexes.length > 1) {
                  indexes.forEach((i) => {
                    for (let n = members[i]; n; n = parentOf(n)) owned.set(n, (owned.get(n) || 0) + 1);
                  });
                }
                indexes.forEach((i) => {
                  const el = members[i];
                  const own = describe(el);
                  let context = '';
                  if (indexes.length > 1) {
                    let top = el;
                    for (let n = parentOf(el); !isTop(n) && owned.get(n) === 1 && !tooBig(n); n = parentOf(n)) top = n;
                    if (top !== el) context = describe(top);
                  } else {
                    for (let n = parentOf(el); !isTop(n) && !tooBig(n); n = parentOf(n)) {
                      if (!n.matches || !n.matches(containerSelector)) continue;
                      context = describe(n);
                      if (context !== own) break;
                    }
                  }
                  if (!context || context === own) context = siblingText(el);
                  const attrs = [el.getAttribute('href'), el.getAttribute('formaction'), el.getAttribute('name'), el.tagName === 'BUTTON' ? el.getAttribute('value') : null];
                  const fixed = attrs.map((a) => digest(String(a || ''))).join('|') + '|';
                  results[i].contextText = fixed + digest(context);
                  const clocks = [];
                  results[i].stableContextText = splitTimes(results[i].name, clocks) + '|' + splitTimes(results[i].submitLabel, clocks) + '|' + fixed + digest(splitTimes(context, clocks));
                  results[i].clocks = clocks;
                });
              });
              // 整页金额：带货币符号/单位、两位小数，或紧跟「合计」「amount」等字样的数字；时间先抹掉，免得把倒计时当成金额。
              const amountText = /(?:[¥$€£₩₹₽฿₫₺₴₱₦]|\b(?:CNY|RMB|USDT|USDC|USD|EUR|GBP|HKD|TWD|NTD|JPY|KRW|SGD|AUD|CAD|BTC|ETH)\b|金额|合计|总计|总价|总额|小计|应付|实付|待付|支付|付款|转账|提现|充值|运费|税费|手续费|价格|单价|\b(?:total|subtotal|amount|price|balance|fees?|tax|shipping|pay|due)\b)[^\d~]{0,20}\d[\d,]*(?:\s*\.\s*\d+)?(?:\s*(?:[万千亿]|[km]\b))?|\d[\d,]*(?:\s*\.\s*\d+)?\s*(?:[万千亿]\s*)?(?:[元块円€₽₫฿]|(?:CNY|RMB|USDT|USDC|USD|EUR|GBP|HKD|TWD|NTD|JPY|KRW|SGD|AUD|CAD|BTC|ETH)\b)|\d[\d,]*\.\d{2}(?!\d)/gi;
              const amountHint = /amount|price|total|qty|quantity|金额|价格|单价|数量|份数/i;
              const amountsIn = (s) => (squash(String(s || '').normalize('NFKC')).replace(timeText, '~').match(amountText) || []).map((t) => t.replace(/[\s,]/g, ''));
              const fieldAmounts = (f) => {
                if (f.type === 'password') return [];
                const hint = squash([f.getAttribute('aria-label'), f.getAttribute('name'), f.id, f.getAttribute('placeholder')].concat(Array.from(f.labels || [], (l) => l.innerText)).join(' '));
                if (f.type === 'checkbox' || f.type === 'radio') return amountHint.test(hint) || amountsIn(hint + ' ' + f.value).length ? [f.checked ? '[x]' : '[ ]'] : [];
                const value = f.tagName === 'SELECT' ? Array.from(f.selectedOptions, (o) => o.text).join(' ') : f.value;
                const found = amountsIn(value);
                return found.length || !amountHint.test(hint) || !/\d/.test(value) ? found : [squash(value).slice(0, 60)];
              };
              const amounts = [];
              const collectAmounts = (root, tops) => {
                tops.forEach((n) => { if (!/^(?:STYLE|SCRIPT|TEMPLATE)$/i.test(n.tagName)) amounts.push(...amountsIn(n.innerText)); });
                root.querySelectorAll('*').forEach((n) => {
                  if (n.matches('input,textarea,select')) amounts.push(...fieldAmounts(n));
                  else if (n.matches('[aria-checked],[aria-selected],[aria-pressed]') && amountsIn(n.innerText).length) amounts.push(['aria-checked', 'aria-selected', 'aria-pressed'].map((a) => n.getAttribute(a) || '').join('/'));
                  if (n.shadowRoot) collectAmounts(n.shadowRoot, Array.from(n.shadowRoot.children));
                  if (n.tagName === 'IFRAME' && n.contentDocument && n.contentDocument.body) collectAmounts(n.contentDocument, [n.contentDocument.body]);
                });
              };
              if (document.body) collectAmounts(document, [document.body]);
              const focusLabel = isTop(focused) ? null : squash([focused.tagName.toLowerCase(), focused.getAttribute('aria-label') || focused.getAttribute('title') || String(focused.innerText || '').slice(0, 80), focused.getAttribute('src')].filter(Boolean).join(' ')).slice(0, 200);
              const excerpt = (document.body && document.body.innerText ? document.body.innerText : '').replace(/\s+/g, ' ').trim().slice(0, 4100);
              const page = {
                url: String(window.location.href || ''),
                title: String(document.title || ''),
                readyState: String(document.readyState || ''),
                vw: Number(window.innerWidth || 0),
                vh: Number(window.innerHeight || 0),
                excerpt,
                closedSuspected,
                focusLabel,
                pageAmounts: digest(amounts.join('|')),
                elements: results
              };
              return { page, members };
            })()
            """;

        // 释放上一份快照持有的元素句柄，避免页面长期运行时累积。
        try
        {
            using var releaseArgs = JsonDocument.Parse($"{{\"objectGroup\":\"{SnapshotObjectGroup}\"}}");
            await SendCommandAsync(sessionId, "Runtime.releaseObjectGroup", releaseArgs.RootElement, cancellationToken).ConfigureAwait(false);
        }
        catch (CdpCommandException)
        {
        }

        // 采集结果以句柄形式留在调试会话中（页面脚本不可见），后续操作凭句柄找回原元素，再单独取回可序列化的页面数据。
        using var evalArgs = JsonDocument.Parse($"{{\"expression\":{SerializeJsonString(probeExpr)},\"objectGroup\":\"{SnapshotObjectGroup}\",\"returnByValue\":false,\"awaitPromise\":false}}");
        var res = await SendCommandAsync(sessionId, "Runtime.evaluate", evalArgs.RootElement, cancellationToken).ConfigureAwait(false);
        var snapshotObjectId = ReadStringProp(res, "result", "objectId");
        var val = string.IsNullOrWhiteSpace(snapshotObjectId)
            ? default
            : await CallOnSnapshotAsync(sessionId, snapshotObjectId, "function() { return this.page; }", "[]", cancellationToken).ConfigureAwait(false);
        _snapshotObjectId = snapshotObjectId;
        if (val.ValueKind != JsonValueKind.Object)
        {
            return (string.Empty, string.Empty, string.Empty, 0, 0, string.Empty, [], false, false, null, null);
        }

        var elements = new List<RawProbeElement>();
        if (val.TryGetProperty("elements", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                elements.Add(new RawProbeElement(
                    Tag: ReadDirectString(item, "tag") ?? "div",
                    Role: ReadDirectString(item, "role") ?? string.Empty,
                    Name: ReadDirectString(item, "name") ?? string.Empty,
                    InputType: ReadDirectString(item, "inputType"),
                    Value: ReadDirectString(item, "value"),
                    Placeholder: ReadDirectString(item, "placeholder"),
                    Disabled: item.TryGetProperty("disabled", out var dEl) && dEl.ValueKind == JsonValueKind.True,
                    InShadowDom: item.TryGetProperty("inShadowDom", out var sEl) && sEl.ValueKind == JsonValueKind.True,
                    X: item.TryGetProperty("x", out var xEl) && xEl.ValueKind == JsonValueKind.Number ? xEl.GetDouble() : 0,
                    Y: item.TryGetProperty("y", out var yEl) && yEl.ValueKind == JsonValueKind.Number ? yEl.GetDouble() : 0,
                    Width: item.TryGetProperty("width", out var wEl) && wEl.ValueKind == JsonValueKind.Number ? wEl.GetDouble() : 0,
                    Height: item.TryGetProperty("height", out var hEl) && hEl.ValueKind == JsonValueKind.Number ? hEl.GetDouble() : 0,
                    FormAction: ReadDirectString(item, "formAction"),
                    BackendNodeId: item.TryGetProperty("backendNodeId", out var bEl) && bEl.ValueKind == JsonValueKind.Number ? bEl.GetInt64() : 0,
                    FrameId: ReadDirectString(item, "frameId") ?? string.Empty,
                    ContextText: ReadDirectString(item, "contextText"),
                    StableContextText: ReadDirectString(item, "stableContextText"),
                    ClockReadings: ReadClockReadings(item),
                    SubmitLabel: ReadDirectString(item, "submitLabel"),
                    Options: ReadSelectOptions(item),
                    Focused: item.TryGetProperty("focused", out var fEl) && fEl.ValueKind == JsonValueKind.True));
            }
        }

        return (
            ReadDirectString(val, "url") ?? string.Empty,
            ReadDirectString(val, "title") ?? string.Empty,
            ReadDirectString(val, "readyState") ?? string.Empty,
            val.TryGetProperty("vw", out var vwEl) && vwEl.ValueKind == JsonValueKind.Number ? vwEl.GetInt32() : 0,
            val.TryGetProperty("vh", out var vhEl) && vhEl.ValueKind == JsonValueKind.Number ? vhEl.GetInt32() : 0,
            ReadDirectString(val, "excerpt") ?? string.Empty,
            elements,
            elements.Count > MaxElementsPerSnapshot,
            val.TryGetProperty("closedSuspected", out var csEl) && csEl.ValueKind == JsonValueKind.True,
            ReadDirectString(val, "focusLabel"),
            ReadDirectString(val, "pageAmounts"));
    }

    /// <summary>
    /// 读取采集脚本为单个元素记录的时间读数（形如 <c>[[秒数, 精度], …]</c>）。
    /// </summary>
    /// <param name="item">元素 JSON 对象。</param>
    /// <returns>按出现次序排列的时间读数；没有时为空列表。</returns>
    private static List<SnapshotClockReading> ReadClockReadings(JsonElement item)
    {
        if (!item.TryGetProperty("clocks", out var clocks) || clocks.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var readings = new List<SnapshotClockReading>();
        foreach (var clock in clocks.EnumerateArray())
        {
            if (clock.ValueKind == JsonValueKind.Array &&
                clock.GetArrayLength() == 2 &&
                clock[0].ValueKind == JsonValueKind.Number &&
                clock[1].ValueKind == JsonValueKind.Number &&
                clock[0].TryGetInt32(out var seconds) &&
                clock[1].TryGetInt32(out var resolution))
            {
                readings.Add(new SnapshotClockReading(seconds, resolution));
            }
        }

        return readings;
    }

    /// <summary>
    /// 读取采集脚本为下拉框记录的选项（形如 <c>[[值, 文本], …]</c>）。
    /// </summary>
    /// <param name="item">元素 JSON 对象。</param>
    /// <returns>按显示次序排列的选项；没有时为空列表。</returns>
    private static List<SnapshotSelectOption> ReadSelectOptions(JsonElement item)
    {
        if (!item.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<SnapshotSelectOption>();
        foreach (var option in options.EnumerateArray())
        {
            if (option.ValueKind == JsonValueKind.Array &&
                option.GetArrayLength() == 2 &&
                option[0].ValueKind == JsonValueKind.String &&
                option[1].ValueKind == JsonValueKind.String)
            {
                result.Add(new SnapshotSelectOption(option[0].GetString() ?? string.Empty, option[1].GetString() ?? string.Empty));
            }
        }

        return result;
    }

    /// <summary>
    /// 派发单条 CDP 鼠标事件。
    /// </summary>
    /// <param name="sessionId">Target 会话 ID。</param>
    /// <param name="type">事件类型。</param>
    /// <param name="x">视口 X。</param>
    /// <param name="y">视口 Y。</param>
    /// <param name="button">按键名。</param>
    /// <param name="clickCount">点击计数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task DispatchMouseEventAsync(
        string sessionId,
        string type,
        double x,
        double y,
        string button,
        int clickCount,
        CancellationToken cancellationToken)
    {
        var json = string.Create(
            CultureInfo.InvariantCulture,
            $"{{\"type\":{SerializeJsonString(type)},\"x\":{x},\"y\":{y},\"button\":{SerializeJsonString(button)},\"clickCount\":{clickCount}}}");
        using var doc = JsonDocument.Parse(json);
        await SendCommandAsync(sessionId, "Input.dispatchMouseEvent", doc.RootElement, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 抬起鼠标左键，完成一次点击。
    /// </summary>
    /// <param name="sessionId">Target 会话 ID。</param>
    /// <param name="x">视口 X。</param>
    /// <param name="y">视口 Y。</param>
    /// <param name="clickCount">点击计数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面可继续操作时返回 <see langword="true"/>；点击已生效并弹出原生弹窗、页面被挡住时返回 <see langword="false"/>。</returns>
    private async Task<bool> ReleaseMouseAsync(string sessionId, double x, double y, int clickCount, CancellationToken cancellationToken)
    {
        try
        {
            await DispatchMouseEventAsync(sessionId, "mouseReleased", x, y, "left", clickCount, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (CdpDialogOpenException ex) when (ex.CommandSent)
        {
            return false;
        }
    }

    /// <summary>
    /// 派发真实 CDP 键盘按下与抬起事件对；按键已生效并弹出原生弹窗时直接返回，不再发送抬起事件。
    /// </summary>
    /// <param name="sessionId">Target 会话 ID。</param>
    /// <param name="key">按键数据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private Task DispatchKeyAsync(string sessionId, CdpKeyDefinition key, CancellationToken cancellationToken)
    {
        var keyDown = key.Text is null
            ? "\"type\":\"rawKeyDown\""
            : $"\"type\":\"keyDown\",\"text\":{SerializeJsonString(key.Text)},\"unmodifiedText\":{SerializeJsonString(key.Text)}";
        return DispatchKeyEventsAsync(sessionId, keyDown, key, modifiers: 0, cancellationToken);
    }

    /// <summary>
    /// 按 Ctrl+A（macOS 为 Cmd+A）全选当前输入框的内容。
    /// </summary>
    /// <param name="sessionId">Target 会话 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private Task DispatchSelectAllAsync(string sessionId, CancellationToken cancellationToken) =>
        DispatchKeyEventsAsync(
            sessionId,
            "\"type\":\"rawKeyDown\",\"commands\":[\"selectAll\"]",
            CdpKeyDefinition.Resolve("a"),
            modifiers: OperatingSystem.IsMacOS() ? 4 : 2,
            cancellationToken);

    /// <summary>
    /// 依次发送按下与抬起事件。
    /// </summary>
    /// <param name="sessionId">Target 会话 ID。</param>
    /// <param name="keyDownFields">按下事件独有的 JSON 字段。</param>
    /// <param name="key">按键数据。</param>
    /// <param name="modifiers">修饰键位掩码（Ctrl=2，Cmd=4）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task DispatchKeyEventsAsync(string sessionId, string keyDownFields, CdpKeyDefinition key, int modifiers, CancellationToken cancellationToken)
    {
        var common = string.Create(
            CultureInfo.InvariantCulture,
            $"\"key\":{SerializeJsonString(key.Key)},\"code\":{SerializeJsonString(key.Code)},\"windowsVirtualKeyCode\":{key.VirtualKeyCode},\"nativeVirtualKeyCode\":{key.VirtualKeyCode},\"modifiers\":{modifiers}");
        string[] events = [keyDownFields, "\"type\":\"keyUp\""];
        foreach (var fields in events)
        {
            using var doc = JsonDocument.Parse($"{{{fields},{common}}}");
            try
            {
                await SendCommandAsync(sessionId, "Input.dispatchKeyEvent", doc.RootElement, cancellationToken).ConfigureAwait(false);
            }
            catch (CdpDialogOpenException ex) when (ex.CommandSent)
            {
                return;
            }
        }
    }

    /// <summary>
    /// 递增 <see cref="DocumentEpoch"/> 并清空全部缓存引用。
    /// </summary>
    private void InvalidateDocumentEpoch()
    {
        Interlocked.Increment(ref _documentEpoch);
        _activeRefs.Clear();
        _snapshotObjectId = null;
    }

    /// <summary>
    /// 连接已断开：让全部挂起中的飞行命令立即失败。
    /// </summary>
    /// <param name="reason">失败原因。</param>
    private void CancelAllPendingCommands(string reason)
    {
        foreach (var key in _pendingCommands.Keys)
        {
            if (_pendingCommands.TryRemove(key, out var pending))
            {
                pending.Tcs.TrySetException(new IOException(reason));
            }
        }
    }

    /// <summary>
    /// 清理单个 Target 槽位，并让该 Target 上挂起或排队的全部命令立即失败。
    /// </summary>
    /// <param name="targetId">目标 ID。</param>
    /// <param name="reason">清理原因。</param>
    private void CleanupTargetSlot(string targetId, string reason)
    {
        if (_targetSessions.TryRemove(targetId, out var slot))
        {
            _sessionToTarget.TryRemove(slot.SessionId, out _);

            // 先标记关闭再让飞行命令失败，排队中的命令就不会接着往已关闭的会话发送。
            // 不能改用释放 SerialGate：释放不会唤醒正在排队的命令，它们会一直等下去。
            _ = slot.Closed.CancelAsync();
            FailPendingCommands(slot.SessionId, new CdpTargetClosedException($"CDP target '{targetId}' closed ({reason})."));
        }

        if (string.Equals(_activeTargetId, targetId, StringComparison.Ordinal))
        {
            InvalidateDocumentEpoch();
        }
    }

    /// <summary>
    /// 让某个会话上等待回应的全部命令立即失败。
    /// </summary>
    /// <param name="sessionId">已关闭的会话 ID。</param>
    /// <param name="error">失败原因。</param>
    private void FailPendingCommands(string sessionId, CdpTargetClosedException error)
    {
        foreach (var pair in _pendingCommands)
        {
            if (string.Equals(pair.Value.SessionId, sessionId, StringComparison.Ordinal) &&
                _pendingCommands.TryRemove(pair.Key, out var pending))
            {
                pending.Tcs.TrySetException(error);
            }
        }
    }

    /// <summary>
    /// 处理浏览器报告的标签页关闭：清理槽位；若关闭的正是当前标签页，记录下来供下一次观测改用其他标签页。
    /// </summary>
    /// <param name="targetId">已关闭的目标 ID。</param>
    /// <param name="reason">清理原因。</param>
    private void MarkTargetClosed(string targetId, string reason)
    {
        if (string.Equals(_activeTargetId, targetId, StringComparison.Ordinal))
        {
            _closedActiveTargetId = targetId;
        }

        CleanupTargetSlot(targetId, reason);
    }

    /// <summary>
    /// 清理全部已附着 Target 槽位。
    /// </summary>
    /// <param name="reason">清理原因。</param>
    private void CleanupAllTargetSlots(string reason)
    {
        foreach (var tid in _targetSessions.Keys)
        {
            CleanupTargetSlot(tid, reason);
        }

        _serviceWorkerInterception.Clear();
        _uninterceptedWorkers.Clear();
    }

    /// <summary>
    /// 安静关闭并释放现有 WebSocket 与接收循环。
    /// </summary>
    /// <returns>关闭完成异步任务。</returns>
    private async Task CloseSocketQuietlyAsync()
    {
        ClientWebSocket? ws;
        CancellationTokenSource? cts;
        Task? rx;
        lock (_stateGate)
        {
            ws = _socket;
            cts = _receiveCts;
            rx = _receiveTask;
            _socket = null;
            _receiveCts = null;
            _receiveTask = null;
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

        if (ws is not null)
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "shutdown", closeCts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
            {
            }
            finally
            {
                ws.Dispose();
            }
        }

        if (rx is not null)
        {
            try
            {
                await rx.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
            }
        }

        cts?.Dispose();
    }

    /// <summary>
    /// 校验 WebSocket 地址严格为本机回环 <c>ws://</c> 地址。
    /// </summary>
    /// <param name="wsUrl">候选地址。</param>
    private static void ValidateLoopbackWsUrl(string wsUrl)
    {
        if (string.IsNullOrWhiteSpace(wsUrl) || !Uri.TryCreate(wsUrl.Trim(), UriKind.Absolute, out var uri))
        {
            throw new ArgumentException("Invalid CDP WebSocket URL.", nameof(wsUrl));
        }

        if (!string.Equals(uri.Scheme, "ws", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("CDP WebSocket URL must use ws:// scheme.", nameof(wsUrl));
        }

        var isLoopback = string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                         (IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip));
        if (!isLoopback)
        {
            throw new ArgumentException("Refusing non-loopback CDP WebSocket endpoint.", nameof(wsUrl));
        }
    }

    /// <summary>
    /// 构建单条 UTF-8 编码的 CDP JSON-RPC 命令帧。
    /// </summary>
    /// <param name="id">递增命令 ID。</param>
    /// <param name="sessionId">可选 flattened 会话 ID。</param>
    /// <param name="method">CDP 方法名。</param>
    /// <param name="parameters">可选参数对象。</param>
    /// <returns>UTF-8 字节数组。</returns>
    private static byte[] BuildCommandFrame(long id, string? sessionId, string method, JsonElement? parameters)
    {
        var writerBuffer = new ArrayBufferWriter<byte>(256);
        using var writer = new Utf8JsonWriter(writerBuffer);
        writer.WriteStartObject();
        writer.WriteNumber("id", id);
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            writer.WriteString("sessionId", sessionId);
        }

        writer.WriteString("method", method);
        if (parameters.HasValue && parameters.Value.ValueKind == JsonValueKind.Object)
        {
            writer.WritePropertyName("params");
            parameters.Value.WriteTo(writer);
        }

        writer.WriteEndObject();
        writer.Flush();
        return writerBuffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// 解析短引用前缀 <c>g{epoch}:e{n}</c> 中的代次数字。
    /// </summary>
    /// <param name="refId">元素引用。</param>
    /// <returns>解析出的代次，格式非法返回 -1。</returns>
    private static long TryParseRefEpoch(string refId)
    {
        if (!refId.StartsWith('g'))
        {
            return -1;
        }

        var colon = refId.IndexOf(':');
        if (colon <= 1)
        {
            return -1;
        }

        return long.TryParse(refId.AsSpan(1, colon - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var epoch)
            ? epoch
            : -1;
    }

    /// <summary>
    /// 使用源生成上下文零反射序列化单个 JSON 字符串字面量（100% NativeAOT 兼容）。
    /// </summary>
    /// <param name="value">原始文本。</param>
    /// <returns>带双引号的 JSON 字符串文本。</returns>
    private static string SerializeJsonString(string value) =>
        JsonSerializer.Serialize(value, AgentCoreJsonContext.Default.String);

    /// <summary>
    /// 脱敏并限量截断字段文本。
    /// </summary>
    /// <param name="text">原始文本。</param>
    /// <param name="maxLen">最大长度。</param>
    /// <returns>净化后文本。</returns>
    private static string TruncateAndRedact(string? text, int maxLen)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var clean = AgentObservationSanitizer.RedactSecrets(text.Trim());
        return clean.Length > maxLen ? clean[..maxLen] : clean;
    }

    /// <summary>读取直接字符串属性。</summary>
    /// <param name="obj">JSON 对象。</param>
    /// <param name="prop">属性名。</param>
    /// <returns>字符串值或 <see langword="null"/>。</returns>
    private static string? ReadDirectString(JsonElement obj, string prop) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    /// <summary>读取两层嵌套字符串属性。</summary>
    /// <param name="obj">外层对象。</param>
    /// <param name="p1">一级属性名。</param>
    /// <param name="p2">二级属性名。</param>
    /// <returns>字符串值或 <see langword="null"/>。</returns>
    private static string? ReadStringProp(JsonElement obj, string p1, string p2) =>
        obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(p1, out var mid) &&
        mid.ValueKind == JsonValueKind.Object &&
        mid.TryGetProperty(p2, out var leaf) &&
        leaf.ValueKind == JsonValueKind.String
            ? leaf.GetString()
            : null;

    /// <summary>记录单条挂起飞行命令上下文。</summary>
    private sealed record PendingCommand(long Id, string Method, string? SessionId, TaskCompletionSource<JsonElement> Tcs, bool FailsOnDialog);

    /// <summary>维护单个已附着 Target 的串行命令闸门与背压计数。</summary>
    private sealed class TargetSessionSlot(string targetId, string sessionId)
    {
        private PendingJsDialog? _dialog;

        /// <summary>获取挂起命令计数。</summary>
        public int QueuedCount;

        /// <summary>获取目标页 ID。</summary>
        public string TargetId { get; } = targetId;

        /// <summary>获取 flattened 会话 ID。</summary>
        public string SessionId { get; } = sessionId;

        /// <summary>获取该 Target 的串行命令信号量。</summary>
        public SemaphoreSlim SerialGate { get; } = new(1, 1);

        /// <summary>获取 Target 关闭信号，用于让排队中的命令立即失败。</summary>
        public CancellationTokenSource Closed { get; } = new();

        /// <summary>获取正挡住该页面的原生弹窗；没有时为 <see langword="null"/>。</summary>
        public PendingJsDialog? Dialog => Volatile.Read(ref _dialog);

        /// <summary>记录该页面打开了原生弹窗。</summary>
        /// <param name="dialog">弹窗详情。</param>
        public void OpenDialog(PendingJsDialog dialog) => Interlocked.Exchange(ref _dialog, dialog);

        /// <summary>清除弹窗记录。</summary>
        /// <param name="handled">刚处理的弹窗；提供时仅当它仍是当前弹窗才清除，不影响紧接着弹出的下一个。</param>
        public void CloseDialog(PendingJsDialog? handled = null)
        {
            if (handled is null)
            {
                Interlocked.Exchange(ref _dialog, null);
            }
            else
            {
                Interlocked.CompareExchange(ref _dialog, null, handled);
            }
        }

        /// <summary>Target 已关闭时抛出 <see cref="CdpTargetClosedException"/>。</summary>
        /// <param name="method">准备发送的 CDP 方法名（仅用于错误说明）。</param>
        public void ThrowIfClosed(string method)
        {
            if (Closed.IsCancellationRequested)
            {
                throw new CdpTargetClosedException($"CDP target '{TargetId}' was closed before '{method}' could be sent.");
            }
        }
    }

    /// <summary>页面探针返回的原始元素结构。</summary>
    private sealed record RawProbeElement(
        string Tag,
        string Role,
        string Name,
        string? InputType,
        string? Value,
        string? Placeholder,
        bool Disabled,
        bool InShadowDom,
        double X,
        double Y,
        double Width,
        double Height,
        string? FormAction,
        long BackendNodeId,
        string FrameId,
        string? ContextText,
        string? StableContextText,
        IReadOnlyList<SnapshotClockReading> ClockReadings,
        string? SubmitLabel,
        IReadOnlyList<SnapshotSelectOption> Options,
        bool Focused);
}
