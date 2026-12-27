using System.Text.Json;
using IslesBrowser.Core.Automation;

namespace IslesBrowser.Core.Agent;

/// <summary>
/// 长连接浏览器级 CDP 会话中枢契约：提供单连接多路复用（<c>Target.setAutoAttach</c>）、按 Target 有界串行队列、
/// 断线重连网络闸门（立即吊销 Relay Heartbeat 并取消未完成命令）、域能力探测降级以及基于代次引用（<c>g{epoch}:e{n}</c>）的语义快照与真实输入原语。
/// </summary>
public interface ICdpSessionHub : IAsyncDisposable
{
    /// <summary>
    /// 获取当前连接与网络闸门状态。
    /// </summary>
    CdpHubConnectionState State { get; }

    /// <summary>
    /// 获取当前单调递增页面快照代次（任何主框导航、Target 切换或断线重连后递增）。
    /// </summary>
    long DocumentEpoch { get; }

    /// <summary>
    /// 获取最近一次连接或重连后探测到的内核 CDP 域能力快照。
    /// </summary>
    CdpCapabilitiesSnapshot? Capabilities { get; }

    /// <summary>
    /// 获取正挡住当前标签页的原生 JS 弹窗（若无则为 <see langword="null"/>）。
    /// </summary>
    PendingJsDialog? PendingDialog { get; }

    /// <summary>
    /// 建立浏览器级回环 CDP 长连接、启用 <c>Target.setAutoAttach(flatten:true)</c> 并完成域能力探测。
    /// </summary>
    /// <param name="browserWebSocketUrl">已校验为本机回环的浏览器级 CDP WebSocket 地址。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>连接并探测完成后的异步任务。</returns>
    Task ConnectAsync(string browserWebSocketUrl, CancellationToken cancellationToken = default);

    /// <summary>
    /// 在断线后受控重连：先触发网络闸门（撤销 Relay Heartbeat、取消未完成飞行中命令、递增 <see cref="DocumentEpoch"/>），
    /// 校验浏览器存活后重连并重新探测域能力。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>重连成功返回 <see langword="true"/>，浏览器已退出或重连失败返回 <see langword="false"/>。</returns>
    Task<bool> ReconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 通过按 Target 串行有界队列发送单条 CDP JSON-RPC 命令（递增命令 ID，<c>Reconnecting</c> 状态下 fail-closed 拒绝）。
    /// </summary>
    /// <param name="targetSessionId">可选 flattened Target 会话 ID（为空时发往浏览器根会话）。</param>
    /// <param name="method">CDP 方法名。</param>
    /// <param name="parameters">可选 JSON 参数对象。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>CDP 返回的 <c>result</c> 元素。</returns>
    Task<JsonElement> SendCommandAsync(
        string? targetSessionId,
        string method,
        JsonElement? parameters = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 采集指定页面 Target 的结构化语义快照（含 open Shadow DOM、跨 iframe 坐标变换、显式降级标记与代次短引用 <c>g{epoch}:e{n}</c>）。
    /// </summary>
    /// <param name="targetId">可选目标页 ID（为空时使用当前活跃页面标签）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结构化语义快照。</returns>
    Task<SemanticPageSnapshot> CaptureSemanticSnapshotAsync(string? targetId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 基于新鲜代次引用执行真实鼠标左键点击（校验 <see cref="DocumentEpoch"/>，过期抛出 <see cref="StaleRefException"/>）。
    /// 元素在屏幕外或被遮住时先滚动到可视区域；仍被其他可点击元素遮住时抛出异常，不会误点上层元素。
    /// </summary>
    /// <param name="refId">元素短引用（如 <c>g3:e12</c>）。</param>
    /// <param name="doubleClick">是否为双击。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>实际点击的视口坐标与目标元素快照。</returns>
    Task<SemanticSnapshotElement> ClickRefAsync(string refId, bool doubleClick = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// 基于新鲜代次引用将鼠标悬停到元素中心。
    /// </summary>
    /// <param name="refId">元素短引用。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>悬停的元素快照。</returns>
    Task<SemanticSnapshotElement> HoverRefAsync(string refId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 基于新鲜代次引用聚焦元素并经真实 CDP 键盘事件输入文本。
    /// </summary>
    /// <param name="refId">元素短引用。</param>
    /// <param name="text">待输入文本。</param>
    /// <param name="clearFirst">输入前是否全选清空原内容。</param>
    /// <param name="pressEnter">输入后是否按回车键。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>输入的元素快照。</returns>
    Task<SemanticSnapshotElement> TypeRefAsync(
        string refId,
        string text,
        bool clearFirst = false,
        bool pressEnter = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 基于新鲜代次引用为下拉选择框选定指定值。
    /// </summary>
    /// <param name="refId">元素短引用。</param>
    /// <param name="value">目标选项值或文本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>选定的元素快照。</returns>
    Task<SemanticSnapshotElement> SelectOptionRefAsync(string refId, string value, CancellationToken cancellationToken = default);

    /// <summary>
    /// 向当前聚焦元素发送真实键盘按键事件（如 <c>Enter</c>、<c>Tab</c>、<c>Escape</c>）。
    /// </summary>
    /// <param name="key">逻辑按键名。</param>
    /// <param name="targetId">可选目标页 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task PressKeyAsync(string key, string? targetId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 在指定标签页派发鼠标滚轮滚动事件。
    /// </summary>
    /// <param name="deltaX">水平滚动像素。</param>
    /// <param name="deltaY">垂直滚动像素。</param>
    /// <param name="targetId">可选目标页 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task ScrollAsync(double deltaX, double deltaY, string? targetId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 导航当前或指定标签页至已通过出网策略校验的 URL，并立即递增 <see cref="DocumentEpoch"/> 使旧引用失效。
    /// </summary>
    /// <param name="url">目标 URL。</param>
    /// <param name="targetId">可选目标页 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>导航帧标识。</returns>
    Task<string> NavigateAsync(string url, string? targetId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 后退或刷新当前标签页。
    /// </summary>
    /// <param name="reload">为 <see langword="true"/> 执行刷新，否则执行后退。</param>
    /// <param name="targetId">可选目标页 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task NavigateHistoryAsync(bool reload, string? targetId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 指定任务从哪个浏览器窗口发起；之后需要自动选择标签页时，优先选这个窗口里用户正在看的那个。
    /// </summary>
    /// <param name="windowId">浏览器窗口编号（CDP 与扩展 <c>chrome.windows</c> 使用同一套编号）。</param>
    void PreferWindow(int windowId)
    {
    }

    /// <summary>
    /// 列出当前浏览器实例中全部页面标签目标；不含扩展页面（如侧边栏）与开发者工具。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面目标列表。</returns>
    Task<IReadOnlyList<CdpTargetInfo>> ListTabsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 新建标签页并自动切换为活跃目标。
    /// </summary>
    /// <param name="url">初始 URL（默认 <c>about:blank</c>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>新建标签页 ID。</returns>
    Task<string> NewTabAsync(string url = "about:blank", CancellationToken cancellationToken = default);

    /// <summary>
    /// 激活切换至指定标签页并递增 <see cref="DocumentEpoch"/>。
    /// </summary>
    /// <param name="targetId">目标标签页 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task SwitchTabAsync(string targetId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 关闭指定标签页并清理其关联队列与缓存引用。
    /// </summary>
    /// <param name="targetId">目标标签页 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>关闭成功返回 <see langword="true"/>。</returns>
    Task<bool> CloseTabAsync(string targetId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 显式处置当前阻塞页面的原生 JavaScript 弹窗并清除 <see cref="PendingDialog"/> 状态。
    /// </summary>
    /// <param name="accept">是否点击确定/接受。</param>
    /// <param name="promptText">可选 <c>prompt</c> 输入文本；接受但不提供时使用弹窗自带的默认文字。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    Task HandleDialogAsync(bool accept, string? promptText = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 捕获指定标签页的 PNG 截图字节数据。
    /// </summary>
    /// <param name="fullPage">是否整页截图。</param>
    /// <param name="targetId">可选目标页 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>PNG 原始字节数组。</returns>
    Task<byte[]> CaptureScreenshotBytesAsync(bool fullPage = false, string? targetId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 在 Agent 受控目标上启用 CDP <c>Fetch.enable</c> 并注册阶段 B 后置网络复核拦截器
    /// （处理全部 <c>Fetch.requestPaused</c> 导航、重定向、跨域 POST 与下载事件；启用失败按 Fail-Closed 抛出）。
    /// </summary>
    /// <param name="allowedDomains">当前任务绑定的允许域名集合。</param>
    /// <param name="interceptor">网络暂停裁决委托（经 <see cref="IBrowserToolRuntime.EvaluatePostNavigationRecheck"/> 评估）。</param>
    /// <param name="targetId">可选目标页 ID（为空时启用在当前活跃页面目标）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>启用完成异步任务。</returns>
    Task EnableNetworkInterceptionAsync(
        AllowedDomainSet allowedDomains,
        Func<PostNavigationCheckRequest, CancellationToken, Task<CdpNetworkInterceptionDecision>> interceptor,
        string? targetId = null,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// 等待当前已到达但仍在审理中的 <c>Fetch.requestPaused</c> 阶段 B 网络裁决全部收口，防止动作在网络阻断/拒批前误报成功。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>等待完成异步任务。</returns>
    Task WaitForPendingNetworkChecksAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
