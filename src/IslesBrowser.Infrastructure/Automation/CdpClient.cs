using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 零第三方依赖、NativeAOT 兼容的本地回环 Chromium DevTools Protocol（CDP）客户端。
/// 仅允许连接 <c>127.0.0.1</c> / <c>localhost</c> 端点（彻底杜绝 SSRF），支持标签发现、Cookie 导入导出、
/// 页面导航、JS 表达式求值、截图以及结构化页面观测。
/// </summary>
public static class CdpClient
{
    private const int MaxWebSocketMessageBytes = 16 * 1024 * 1024;

    /// <summary>
    /// 等待元素出现的最长毫秒数。
    /// </summary>
    internal const int MaxSelectorWaitMilliseconds = 60_000;

    private const int CookieImportBatchSize = 200;

    // Chromium 对“执行上下文已销毁”“页面已跳转”等情况返回的通用服务端错误码。
    private const int CdpServerErrorCode = -32000;

    // 正在显示的标签页返回 true；曾经显示过的返回 null；在后台打开、从没显示过的返回 false。
    private const string PageViewedExpression =
        "document.visibilityState === 'visible' ? true : " +
        "performance.getEntriesByType('visibility-state').some(e => e.name === 'visible') ? null : false";

    private const string SidePanelUrlPrefix = $"chrome-extension://{SidePanelExtensionConstants.FixedExtensionId}/";
    private static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PageProbeTimeout = TimeSpan.FromSeconds(1);

    private static readonly HttpClient LoopbackHttpClient = new(
        new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(3),
        })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    /// <summary>
    /// 用于通过 CDP <c>Runtime.evaluate</c> 采集页面结构化观测快照的只读脚本。
    /// </summary>
    private const string ObservePageExpression = """
        (() => {
          const maxElements = 80;
          const selector = 'a[href],button,input,textarea,select,[role="button"],[role="link"],[role="textbox"],[contenteditable="true"]';
          const rawNodes = Array.from(document.querySelectorAll(selector));
          const elements = [];
          for (let i = 0; i < rawNodes.length && elements.length < maxElements; i++) {
            const el = rawNodes[i];
            const rect = el.getBoundingClientRect();
            const style = window.getComputedStyle(el);
            const visible = rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';
            const textSource = (el.innerText || el.textContent || el.getAttribute('aria-label') || el.getAttribute('value') || '').replace(/\s+/g, ' ').trim();
            elements.push({
              index: elements.length,
              tag: el.tagName.toLowerCase(),
              role: el.getAttribute('role') || null,
              type: el.getAttribute('type') || null,
              text: textSource.slice(0, 120),
              id: el.id || null,
              name: el.getAttribute('name') || null,
              href: el.tagName === 'A' ? (el.getAttribute('href') || null) : null,
              placeholder: el.getAttribute('placeholder') || null,
              visible
            });
          }
          const bodyText = (document.body && document.body.innerText ? document.body.innerText : '').replace(/\s+/g, ' ').trim().slice(0, 2000);
          return {
            url: String(window.location.href || ''),
            title: String(document.title || ''),
            readyState: String(document.readyState || ''),
            viewportWidth: Number(window.innerWidth || 0),
            viewportHeight: Number(window.innerHeight || 0),
            textSnippet: bodyText,
            elements
          };
        })()
        """;

    /// <summary>
    /// 列出指定本地回环 CDP 端口上全部可调试目标（标签页、Worker 等）。
    /// </summary>
    /// <param name="cdpPort">
    /// 本地回环 CDP 监听端口（<c>1..65535</c>）。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 目标元数据只读列表。
    /// </returns>
    public static async Task<IReadOnlyList<CdpTargetInfo>> ListTargetsAsync(int cdpPort, CancellationToken cancellationToken = default)
    {
        ValidateLoopbackPort(cdpPort);
        var url = $"http://127.0.0.1:{cdpPort.ToString(CultureInfo.InvariantCulture)}/json/list";
        using var response = await LoopbackHttpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var targets = await JsonSerializer.DeserializeAsync(
            stream,
            AutomationCoreJsonContext.Default.IReadOnlyListCdpTargetInfo,
            cancellationToken).ConfigureAwait(false);

        return targets ?? [];
    }

    /// <summary>
    /// 解析目标页面标签的本地回环 CDP WebSocket 调试地址；若未指定 <paramref name="targetId"/> 则选取用户正在看的普通页面标签（不会选中 Agent 侧边栏），若无页面标签则自动新建空白页。
    /// </summary>
    /// <param name="cdpPort">
    /// 本地回环 CDP 监听端口。
    /// </param>
    /// <param name="targetId">
    /// 可选目标 ID；为空时自动选取用户正在看的页面。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 命中的页面目标信息（保证包含已校验的回环 <see cref="CdpTargetInfo.WebSocketDebuggerUrl"/>）。
    /// </returns>
    public static async Task<CdpTargetInfo> ResolvePageTargetAsync(
        int cdpPort,
        string? targetId = null,
        CancellationToken cancellationToken = default)
    {
        var targets = await ListTargetsAsync(cdpPort, cancellationToken).ConfigureAwait(false);
        CdpTargetInfo? selected = null;

        if (!string.IsNullOrWhiteSpace(targetId))
        {
            var wanted = targetId.Trim();
            selected = targets.FirstOrDefault(t => string.Equals(t.Id, wanted, StringComparison.Ordinal));
            if (selected is null)
            {
                throw new InvalidOperationException($"CDP target '{wanted}' was not found.");
            }
        }
        else
        {
            var pages = targets.Where(t =>
                string.Equals(t.Type, "page", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(t.WebSocketDebuggerUrl) &&
                !t.Url.StartsWith("devtools://", StringComparison.OrdinalIgnoreCase) &&
                !t.Url.StartsWith(SidePanelUrlPrefix, StringComparison.OrdinalIgnoreCase)).ToList();
            var webPages = pages.Where(t => !t.Url.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase)).ToList();
            selected = await SelectViewedPageAsync(webPages.Count > 0 ? webPages : pages, cancellationToken).ConfigureAwait(false);

            if (selected is null)
            {
                var createdUrl = $"http://127.0.0.1:{cdpPort.ToString(CultureInfo.InvariantCulture)}/json/new?about:blank";
                using var putReq = new HttpRequestMessage(HttpMethod.Put, createdUrl);
                using var putResp = await LoopbackHttpClient.SendAsync(putReq, cancellationToken).ConfigureAwait(false);
                putResp.EnsureSuccessStatusCode();
                await using var stream = await putResp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                selected = await JsonSerializer.DeserializeAsync(
                    stream,
                    AutomationCoreJsonContext.Default.CdpTargetInfo,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        if (selected is null || string.IsNullOrWhiteSpace(selected.WebSocketDebuggerUrl))
        {
            throw new InvalidOperationException("No debuggable page target is available for this CDP session.");
        }

        ValidateLoopbackWebSocketUri(selected.WebSocketDebuggerUrl);
        return selected;
    }

    /// <summary>
    /// 从候选标签页中选出用户正在看的一个；都不可见时选最近看过的。<c>/json/list</c> 按最近活跃排序，
    /// 但刚在后台打开、用户还没看过的标签页也会排在最前，因此不能直接取第一个。
    /// </summary>
    /// <param name="pages">按最近活跃先后排列的候选标签页。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>选中的标签页；没有候选时返回 <see langword="null"/>。</returns>
    private static async Task<CdpTargetInfo?> SelectViewedPageAsync(List<CdpTargetInfo> pages, CancellationToken cancellationToken)
    {
        if (pages.Count <= 1)
        {
            return pages.Count == 1 ? pages[0] : null;
        }

        // 同时询问全部标签页，共用一个时限：休眠或被弹窗挡住的标签页不会回应，不能逐个等。
        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        probeCts.CancelAfter(PageProbeTimeout);
        var probes = pages.Select(page => ProbePageViewedAsync(page, probeCts.Token)).ToArray();
        CdpTargetInfo? lastViewed = null;
        for (var i = 0; i < probes.Length; i++)
        {
            var viewed = await probes[i].ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (viewed == true)
            {
                await probeCts.CancelAsync().ConfigureAwait(false);
                return pages[i];
            }

            // 没有回应的标签页可能正被弹窗挡住，按看过处理。
            if (viewed is null)
            {
                lastViewed ??= pages[i];
            }
        }

        return lastViewed ?? pages[0];
    }

    /// <summary>
    /// 询问标签页是否正在显示。
    /// </summary>
    /// <param name="page">目标标签页。</param>
    /// <param name="cancellationToken">探测时限令牌。</param>
    /// <returns>正在显示返回 <see langword="true"/>；从没显示过返回 <see langword="false"/>；曾经显示过或没有回应返回 <see langword="null"/>。</returns>
    private static async Task<bool?> ProbePageViewedAsync(CdpTargetInfo page, CancellationToken cancellationToken)
    {
        try
        {
            using var doc = JsonDocument.Parse(BuildEvaluateParams(PageViewedExpression, awaitPromise: false));
            var result = await SendCommandAsync(page.WebSocketDebuggerUrl!, "Runtime.evaluate", doc.RootElement, cancellationToken)
                .ConfigureAwait(false);
            if (result.TryGetProperty("result", out var remote) &&
                remote.ValueKind == JsonValueKind.Object &&
                remote.TryGetProperty("value", out var value))
            {
                return value.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => null,
                };
            }

            return null;
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// 向已校验的本地回环 CDP WebSocket 端点发送单条命令并等待其 JSON-RPC 结果。
    /// </summary>
    /// <param name="webSocketUrl">
    /// 本地回环 CDP WebSocket 地址（<c>ws://127.0.0.1:&lt;port&gt;/devtools/...</c>）。
    /// </param>
    /// <param name="method">
    /// CDP 方法名（如 <c>Storage.getCookies</c>、<c>Page.navigate</c>）。
    /// </param>
    /// <param name="parameters">
    /// 可选参数 JSON 对象；为空时省略参数或传空对象。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 命令返回的克隆后 <see cref="JsonElement"/> 结果节点。
    /// </returns>
    public static async Task<JsonElement> SendCommandAsync(
        string webSocketUrl,
        string method,
        JsonElement? parameters = null,
        CancellationToken cancellationToken = default)
    {
        var uri = ValidateLoopbackWebSocketUri(webSocketUrl);
        ValidateCdpMethodName(method);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DefaultCommandTimeout);
        var ct = timeoutCts.Token;

        using var ws = new ClientWebSocket();
        ws.Options.Proxy = null;
        await ws.ConnectAsync(uri, ct).ConfigureAwait(false);

        const int commandId = 1;
        var payload = BuildCommandPayload(commandId, method, parameters);
        await ws.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);

        try
        {
            while (true)
            {
                var rawMessage = await ReceiveTextMessageAsync(ws, ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(rawMessage);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (!root.TryGetProperty("id", out var idEl) ||
                    idEl.ValueKind != JsonValueKind.Number ||
                    !idEl.TryGetInt32(out var responseId) ||
                    responseId != commandId)
                {
                    continue;
                }

                if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.Object)
                {
                    var errMsg = errEl.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
                        ? msgEl.GetString() ?? "Unknown CDP error"
                        : "Unknown CDP error";
                    int? errCode = errEl.TryGetProperty("code", out var codeEl) && codeEl.TryGetInt32(out var parsedCode)
                        ? parsedCode
                        : null;
                    throw new CdpCommandException(method, errMsg, errCode);
                }

                if (root.TryGetProperty("result", out var resultEl))
                {
                    return resultEl.Clone();
                }

                using var emptyDoc = JsonDocument.Parse("{}");
                return emptyDoc.RootElement.Clone();
            }
        }
        finally
        {
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", closeCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
                {
                }
            }
        }
    }

    /// <summary>
    /// 通过浏览器级 CDP <c>Storage.getCookies</c> 导出指定隔离环境当前全部 Cookie。
    /// </summary>
    /// <param name="browserWebSocketUrl">
    /// 浏览器级本地回环 CDP WebSocket 地址。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 导出的标准 Cookie 只读列表。
    /// </returns>
    public static async Task<IReadOnlyList<BrowserCookie>> ExportCookiesAsync(
        string browserWebSocketUrl,
        CancellationToken cancellationToken = default)
    {
        var result = await SendCommandAsync(browserWebSocketUrl, "Storage.getCookies", null, cancellationToken)
            .ConfigureAwait(false);

        if (result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("cookies", out var cookiesEl) ||
            cookiesEl.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<BrowserCookie>();
        foreach (var item in cookiesEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = GetString(item, "name");
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            var session = GetBool(item, "session");
            double? expires = null;
            if (!session &&
                item.TryGetProperty("expires", out var expEl) &&
                expEl.ValueKind == JsonValueKind.Number &&
                expEl.TryGetDouble(out var expVal) &&
                double.IsFinite(expVal) &&
                expVal > 0)
            {
                expires = expVal;
            }

            list.Add(new BrowserCookie
            {
                Name = name,
                Value = GetString(item, "value") ?? string.Empty,
                Domain = GetString(item, "domain"),
                Path = GetString(item, "path") ?? "/",
                Expires = expires,
                HttpOnly = GetBool(item, "httpOnly"),
                Secure = GetBool(item, "secure"),
                SameSite = BrowserCookieParser.NormalizeSameSite(GetString(item, "sameSite")),
                Session = session || !expires.HasValue,
            });
        }

        return list;
    }

    /// <summary>
    /// 通过浏览器级 CDP <c>Storage.setCookies</c> 分批导入 Cookie 到运行中的隔离环境。
    /// </summary>
    /// <param name="browserWebSocketUrl">
    /// 浏览器级本地回环 CDP WebSocket 地址。
    /// </param>
    /// <param name="cookies">
    /// 已通过 <see cref="BrowserCookieParser"/> 校验归一化的 Cookie 列表。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 实际提交导入的 Cookie 数量。
    /// </returns>
    public static async Task<int> ImportCookiesAsync(
        string browserWebSocketUrl,
        IReadOnlyList<BrowserCookie> cookies,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cookies);
        if (cookies.Count == 0)
        {
            return 0;
        }

        var imported = 0;
        for (var offset = 0; offset < cookies.Count; offset += CookieImportBatchSize)
        {
            var count = Math.Min(CookieImportBatchSize, cookies.Count - offset);
            var paramsBytes = BuildSetCookiesParams(cookies, offset, count);
            using var doc = JsonDocument.Parse(paramsBytes);
            await SendCommandAsync(browserWebSocketUrl, "Storage.setCookies", doc.RootElement, cancellationToken)
                .ConfigureAwait(false);
            imported += count;
        }

        return imported;
    }

    /// <summary>
    /// 导航目标页面到指定 HTTP/HTTPS/about:blank 地址。
    /// </summary>
    /// <param name="cdpPort">
    /// 本地回环 CDP 端口。
    /// </param>
    /// <param name="url">
    /// 目标页面地址（仅允许 <c>http://</c>、<c>https://</c> 与 <c>about:blank</c>）。
    /// </param>
    /// <param name="targetId">
    /// 可选目标 ID。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 导航命中的目标与帧标识信息元组。
    /// </returns>
    public static async Task<(string TargetId, string FrameId, string? ErrorText)> NavigateAsync(
        int cdpPort,
        string url,
        string? targetId = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedUrl = ValidateNavigableUrl(url);
        var target = await ResolvePageTargetAsync(cdpPort, targetId, cancellationToken).ConfigureAwait(false);
        var paramBytes = BuildSingleStringParam("url", normalizedUrl);
        using var doc = JsonDocument.Parse(paramBytes);
        var result = await SendCommandAsync(target.WebSocketDebuggerUrl!, "Page.navigate", doc.RootElement, cancellationToken)
            .ConfigureAwait(false);

        var frameId = GetString(result, "frameId") ?? string.Empty;
        var errorText = GetString(result, "errorText");
        return (target.Id, frameId, errorText);
    }

    /// <summary>
    /// 在目标页面上下文执行 JavaScript 表达式并按值返回序列化结果。
    /// </summary>
    /// <param name="cdpPort">
    /// 本地回环 CDP 端口。
    /// </param>
    /// <param name="expression">
    /// 待求值的 JavaScript 表达式。
    /// </param>
    /// <param name="targetId">
    /// 可选目标 ID。
    /// </param>
    /// <param name="awaitPromise">
    /// 是否等待 Promise 解析完成。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 目标标识与返回结果 JSON 节点。
    /// </returns>
    public static async Task<(string TargetId, JsonElement Value)> EvaluateAsync(
        int cdpPort,
        string expression,
        string? targetId = null,
        bool awaitPromise = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        var target = await ResolvePageTargetAsync(cdpPort, targetId, cancellationToken).ConfigureAwait(false);
        return (target.Id, await EvaluateOnPageAsync(target.WebSocketDebuggerUrl!, expression, awaitPromise, contextId: null, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// 读取页面当前主文档的标识；跨文档跳转后 <c>LoaderId</c> 会变化。
    /// </summary>
    /// <param name="webSocketUrl">页面的本地回环调试地址。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>主框架标识与文档标识。</returns>
    internal static async Task<(string FrameId, string LoaderId)> GetMainDocumentAsync(string webSocketUrl, CancellationToken cancellationToken)
    {
        var result = await SendCommandAsync(webSocketUrl, "Page.getFrameTree", null, cancellationToken).ConfigureAwait(false);
        if (result.TryGetProperty("frameTree", out var tree) &&
            tree.ValueKind == JsonValueKind.Object &&
            tree.TryGetProperty("frame", out var frame) &&
            frame.ValueKind == JsonValueKind.Object &&
            GetString(frame, "id") is { Length: > 0 } frameId)
        {
            return (frameId, GetString(frame, "loaderId") ?? string.Empty);
        }

        throw new CdpCommandException("Page.getFrameTree", "The page did not report its main document.");
    }

    /// <summary>
    /// 为指定框架建立隔离的脚本环境：能读写页面内容，但其中的变量和函数对网页自身脚本不可见。
    /// </summary>
    /// <param name="webSocketUrl">页面的本地回环调试地址。</param>
    /// <param name="frameId">目标框架标识。</param>
    /// <param name="worldName">隔离环境名称。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>隔离环境的执行上下文编号，文档销毁后失效。</returns>
    internal static async Task<int> CreateIsolatedWorldAsync(string webSocketUrl, string frameId, string worldName, CancellationToken cancellationToken)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("frameId", frameId);
            writer.WriteString("worldName", worldName);
            writer.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        var result = await SendCommandAsync(webSocketUrl, "Page.createIsolatedWorld", doc.RootElement, cancellationToken).ConfigureAwait(false);
        return result.TryGetProperty("executionContextId", out var idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out var contextId)
            ? contextId
            : throw new CdpCommandException("Page.createIsolatedWorld", "The page did not return an execution context.");
    }

    /// <summary>
    /// 在指定页面上求值并取出按值返回的结果。
    /// </summary>
    /// <param name="webSocketUrl">页面的本地回环调试地址。</param>
    /// <param name="expression">待求值的 JavaScript 表达式。</param>
    /// <param name="awaitPromise">是否等待 Promise 解析完成。</param>
    /// <param name="contextId">执行上下文编号；为空时在网页自身环境中执行。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果 JSON 节点；没有返回值时为 JSON <c>null</c>。</returns>
    internal static async Task<JsonElement> EvaluateOnPageAsync(
        string webSocketUrl,
        string expression,
        bool awaitPromise,
        int? contextId,
        CancellationToken cancellationToken)
    {
        using var doc = JsonDocument.Parse(BuildEvaluateParams(expression, awaitPromise, contextId));
        var result = await SendCommandAsync(webSocketUrl, "Runtime.evaluate", doc.RootElement, cancellationToken)
            .ConfigureAwait(false);

        if (result.TryGetProperty("exceptionDetails", out var exDetails) && exDetails.ValueKind == JsonValueKind.Object)
        {
            var errText = GetString(exDetails, "text") ?? "JavaScript evaluation threw an exception.";
            if (exDetails.TryGetProperty("exception", out var exObj) && exObj.ValueKind == JsonValueKind.Object)
            {
                var desc = GetString(exObj, "description");
                if (!string.IsNullOrWhiteSpace(desc))
                {
                    errText = desc;
                }
            }

            throw new CdpCommandException("Runtime.evaluate", errText);
        }

        if (result.TryGetProperty("result", out var remoteObj) && remoteObj.ValueKind == JsonValueKind.Object)
        {
            if (remoteObj.TryGetProperty("value", out var valueEl))
            {
                return valueEl.Clone();
            }

            if (remoteObj.TryGetProperty("unserializableValue", out var unserializable))
            {
                return unserializable.Clone();
            }
        }

        using var nullDoc = JsonDocument.Parse("null");
        return nullDoc.RootElement.Clone();
    }

    /// <summary>
    /// 捕获目标页面的 PNG 截图（Base64 编码）。
    /// </summary>
    /// <param name="cdpPort">
    /// 本地回环 CDP 端口。
    /// </param>
    /// <param name="targetId">
    /// 可选目标 ID。
    /// </param>
    /// <param name="fullPage">
    /// 是否捕获超出视口的整页内容。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 目标标识与 Base64 PNG 字符串。
    /// </returns>
    public static async Task<(string TargetId, string Base64Png)> CaptureScreenshotAsync(
        int cdpPort,
        string? targetId = null,
        bool fullPage = false,
        CancellationToken cancellationToken = default)
    {
        var target = await ResolvePageTargetAsync(cdpPort, targetId, cancellationToken).ConfigureAwait(false);
        var paramBytes = BuildScreenshotParams(fullPage);
        using var doc = JsonDocument.Parse(paramBytes);
        var result = await SendCommandAsync(target.WebSocketDebuggerUrl!, "Page.captureScreenshot", doc.RootElement, cancellationToken)
            .ConfigureAwait(false);

        var data = GetString(result, "data");
        if (string.IsNullOrEmpty(data))
        {
            throw new CdpCommandException("Page.captureScreenshot", "Browser returned empty screenshot data.");
        }

        return (target.Id, data);
    }

    /// <summary>
    /// 在目标页面按 CSS 选择器定位元素（自动滚动至视口并计算中心坐标）并经真实 CDP 鼠标事件执行点击。
    /// </summary>
    /// <param name="cdpPort">本地回环 CDP 端口。</param>
    /// <param name="selector">CSS 选择器。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>命中的目标标识与实际点击的视口坐标元组。</returns>
    public static async Task<(string TargetId, double X, double Y)> ClickAsync(
        int cdpPort,
        string selector,
        string? targetId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selector);
        var target = await ResolvePageTargetAsync(cdpPort, targetId, cancellationToken).ConfigureAwait(false);
        var (x, y) = await ResolveElementCenterAsync(cdpPort, target.Id, selector, cancellationToken).ConfigureAwait(false);
        await DispatchMouseClickAsync(target.WebSocketDebuggerUrl!, x, y, cancellationToken).ConfigureAwait(false);
        return (target.Id, x, y);
    }

    /// <summary>
    /// 直接在目标页面视口的绝对坐标 <c>(x, y)</c> 派发真实 CDP 鼠标移动、按下与释放事件。
    /// </summary>
    /// <param name="cdpPort">本地回环 CDP 端口。</param>
    /// <param name="x">视口 X 坐标（CSS 像素）。</param>
    /// <param name="y">视口 Y 坐标（CSS 像素）。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>命中的目标标识。</returns>
    public static async Task<string> ClickPointAsync(
        int cdpPort,
        double x,
        double y,
        string? targetId = null,
        CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || x < 0 || y < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(x), "Click coordinates must be finite non-negative numbers.");
        }

        var target = await ResolvePageTargetAsync(cdpPort, targetId, cancellationToken).ConfigureAwait(false);
        await DispatchMouseClickAsync(target.WebSocketDebuggerUrl!, x, y, cancellationToken).ConfigureAwait(false);
        return target.Id;
    }

    /// <summary>
    /// 在目标页面向指定 CSS 选择器（或当前已聚焦元素）输入文本，可选先清空既有内容及输入后发送回车键。
    /// </summary>
    /// <param name="cdpPort">本地回环 CDP 端口。</param>
    /// <param name="selector">可选 CSS 选择器（为空时直接向当前焦点输入）。</param>
    /// <param name="text">待输入文本内容。</param>
    /// <param name="clearFirst">是否在输入前清空输入框原有内容。</param>
    /// <param name="pressEnter">是否在输入结束后派发 Enter 键。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>命中的目标标识。</returns>
    public static async Task<string> TypeAsync(
        int cdpPort,
        string? selector,
        string text,
        bool clearFirst = false,
        bool pressEnter = false,
        string? targetId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var target = await ResolvePageTargetAsync(cdpPort, targetId, cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(selector))
        {
            var (x, y) = await ResolveElementCenterAsync(cdpPort, target.Id, selector, cancellationToken).ConfigureAwait(false);
            await DispatchMouseClickAsync(target.WebSocketDebuggerUrl!, x, y, cancellationToken).ConfigureAwait(false);

            var focusJs = BuildFocusAndOptionalClearScript(selector, clearFirst);
            _ = await EvaluateAsync(cdpPort, focusJs, target.Id, awaitPromise: false, cancellationToken).ConfigureAwait(false);
        }
        else if (clearFirst)
        {
            const string clearActiveJs = """
                (() => {
                  const el = document.activeElement;
                  if (!el) return false;
                  if ('value' in el) { el.value = ''; el.dispatchEvent(new Event('input', { bubbles: true })); }
                  else if (el.isContentEditable) { el.textContent = ''; el.dispatchEvent(new Event('input', { bubbles: true })); }
                  return true;
                })()
                """;
            _ = await EvaluateAsync(cdpPort, clearActiveJs, target.Id, awaitPromise: false, cancellationToken).ConfigureAwait(false);
        }

        if (text.Length > 0)
        {
            var textParams = BuildSingleStringParam("text", text);
            using var textDoc = JsonDocument.Parse(textParams);
            _ = await SendCommandAsync(target.WebSocketDebuggerUrl!, "Input.insertText", textDoc.RootElement, cancellationToken)
                .ConfigureAwait(false);
        }

        if (pressEnter)
        {
            await DispatchEnterKeyAsync(target.WebSocketDebuggerUrl!, cancellationToken).ConfigureAwait(false);
        }

        return target.Id;
    }

    /// <summary>
    /// 轮询等待目标页面中匹配 CSS 选择器的元素出现（可选要求非零尺寸且可见）。
    /// </summary>
    /// <param name="cdpPort">本地回环 CDP 端口。</param>
    /// <param name="selector">CSS 选择器。</param>
    /// <param name="timeoutMs">超时毫秒数（范围 <c>100..60000</c>，默认 10000）。</param>
    /// <param name="requireVisible">是否要求元素当前可见（宽/高大于 0 且非 <c>display:none</c>/<c>visibility:hidden</c>）。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>命中状态、目标标识与实际等待毫秒数元组。</returns>
    public static async Task<(bool Found, string TargetId, int ElapsedMs)> WaitForSelectorAsync(
        int cdpPort,
        string selector,
        int timeoutMs = 10000,
        bool requireVisible = true,
        string? targetId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selector);
        var clampedTimeout = Math.Clamp(timeoutMs, 100, MaxSelectorWaitMilliseconds);
        var target = await ResolvePageTargetAsync(cdpPort, targetId, cancellationToken).ConfigureAwait(false);
        var checkScript = BuildSelectorExistsScript(selector, requireVisible);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var (_, val) = await EvaluateAsync(cdpPort, checkScript, target.Id, awaitPromise: false, cancellationToken)
                    .ConfigureAwait(false);
                if (val.ValueKind == JsonValueKind.True)
                {
                    return (true, target.Id, (int)sw.ElapsedMilliseconds);
                }
            }
            catch (CdpCommandException ex) when (ex.ErrorCode == CdpServerErrorCode)
            {
                // 页面正在跳转，旧文档已销毁；元素可能出现在新页面里，继续等到时限。
            }

            if (sw.ElapsedMilliseconds >= clampedTimeout)
            {
                return (false, target.Id, (int)sw.ElapsedMilliseconds);
            }

            var remaining = Math.Max(20, (int)Math.Min(150, clampedTimeout - sw.ElapsedMilliseconds));
            await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 通过真实 CDP <c>Input.dispatchMouseEvent(mouseWheel)</c> 在目标页面或指定元素中心派发滚轮滚动事件。
    /// </summary>
    /// <param name="cdpPort">本地回环 CDP 端口。</param>
    /// <param name="deltaX">水平滚动像素增量。</param>
    /// <param name="deltaY">垂直滚动像素增量（正数向下滚动，负数向上滚动）。</param>
    /// <param name="selector">可选滚动目标元素 CSS 选择器（为空时在视口中心滚动）。</param>
    /// <param name="targetId">可选目标 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>命中的目标标识。</returns>
    public static async Task<string> ScrollAsync(
        int cdpPort,
        double deltaX,
        double deltaY,
        string? selector = null,
        string? targetId = null,
        CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(deltaX) || !double.IsFinite(deltaY))
        {
            throw new ArgumentException("Scroll deltas must be finite numbers.");
        }

        var target = await ResolvePageTargetAsync(cdpPort, targetId, cancellationToken).ConfigureAwait(false);
        double x = 200;
        double y = 200;
        if (!string.IsNullOrWhiteSpace(selector))
        {
            (x, y) = await ResolveElementCenterAsync(cdpPort, target.Id, selector, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var (_, vp) = await EvaluateAsync(
                cdpPort,
                "({ x: Math.max(10, Math.round((window.innerWidth || 800) / 2)), y: Math.max(10, Math.round((window.innerHeight || 600) / 2)) })",
                target.Id,
                awaitPromise: false,
                cancellationToken).ConfigureAwait(false);
            if (vp.ValueKind == JsonValueKind.Object)
            {
                if (vp.TryGetProperty("x", out var xEl) && xEl.TryGetDouble(out var vx) && double.IsFinite(vx))
                {
                    x = vx;
                }

                if (vp.TryGetProperty("y", out var yEl) && yEl.TryGetDouble(out var vy) && double.IsFinite(vy))
                {
                    y = vy;
                }
            }
        }

        var wheelParams = BuildMouseWheelParams(x, y, deltaX, deltaY);
        using var doc = JsonDocument.Parse(wheelParams);
        _ = await SendCommandAsync(target.WebSocketDebuggerUrl!, "Input.dispatchMouseEvent", doc.RootElement, cancellationToken)
            .ConfigureAwait(false);
        return target.Id;
    }

    /// <summary>在页面中查找选择器对应的可见元素并将其滚动进视口后返回中心点坐标。</summary>
    /// <param name="cdpPort">本地回环 CDP 端口。</param>
    /// <param name="targetId">已解析目标 ID。</param>
    /// <param name="selector">CSS 选择器。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>中心点坐标元组。</returns>
    private static async Task<(double X, double Y)> ResolveElementCenterAsync(
        int cdpPort,
        string targetId,
        string selector,
        CancellationToken ct)
    {
        var selectorJson = JsonSerializer.Serialize(selector, Core.Environments.ProfileExtrasJsonContext.Default.String);
        var script = $$"""
            (() => {
              const el = document.querySelector({{selectorJson}});
              if (!el) return { found: false };
              if (typeof el.scrollIntoView === 'function') {
                el.scrollIntoView({ block: 'center', inline: 'center', behavior: 'instant' });
              }
              const r = el.getBoundingClientRect();
              return { found: true, x: r.left + r.width / 2, y: r.top + r.height / 2, w: r.width, h: r.height };
            })()
            """;
        var (_, res) = await EvaluateAsync(cdpPort, script, targetId, awaitPromise: false, ct).ConfigureAwait(false);
        if (res.ValueKind != JsonValueKind.Object || !GetBool(res, "found"))
        {
            throw new CdpCommandException("DOM.querySelector", $"No element matched selector '{selector}'.");
        }

        var x = res.TryGetProperty("x", out var xEl) && xEl.TryGetDouble(out var px) && double.IsFinite(px) ? Math.Max(0, px) : 0;
        var y = res.TryGetProperty("y", out var yEl) && yEl.TryGetDouble(out var py) && double.IsFinite(py) ? Math.Max(0, py) : 0;
        return (x, y);
    }

    /// <summary>依次派发 <c>mouseMoved</c>、<c>mousePressed</c> 与 <c>mouseReleased</c> 完成左键单击。</summary>
    /// <param name="wsUrl">页面级 CDP WebSocket 地址。</param>
    /// <param name="x">X 坐标。</param>
    /// <param name="y">Y 坐标。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private static async Task DispatchMouseClickAsync(string wsUrl, double x, double y, CancellationToken ct)
    {
        foreach (var (evtType, clickCount) in new (string, int)[] { ("mouseMoved", 0), ("mousePressed", 1), ("mouseReleased", 1) })
        {
            var payload = BuildMouseEventParams(evtType, x, y, clickCount);
            using var doc = JsonDocument.Parse(payload);
            _ = await SendCommandAsync(wsUrl, "Input.dispatchMouseEvent", doc.RootElement, ct).ConfigureAwait(false);
        }
    }

    /// <summary>派发 Enter 键按下与释放事件。</summary>
    /// <param name="wsUrl">页面级 CDP WebSocket 地址。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private static async Task DispatchEnterKeyAsync(string wsUrl, CancellationToken ct)
    {
        foreach (var evtType in new[] { "rawKeyDown", "keyUp" })
        {
            var payload = BuildEnterKeyParams(evtType);
            using var doc = JsonDocument.Parse(payload);
            _ = await SendCommandAsync(wsUrl, "Input.dispatchKeyEvent", doc.RootElement, ct).ConfigureAwait(false);
        }
    }

    /// <summary>构造聚焦并可选清空指定元素值的无外部依赖脚本。</summary>
    /// <param name="selector">CSS 选择器。</param>
    /// <param name="clearFirst">是否清空原有内容。</param>
    /// <returns>JavaScript 表达式。</returns>
    private static string BuildFocusAndOptionalClearScript(string selector, bool clearFirst)
    {
        var selectorJson = JsonSerializer.Serialize(selector, Core.Environments.ProfileExtrasJsonContext.Default.String);
        var clearFlag = clearFirst ? "true" : "false";
        return $$"""
            (() => {
              const el = document.querySelector({{selectorJson}});
              if (!el) return false;
              if (typeof el.focus === 'function') el.focus();
              if ({{clearFlag}}) {
                if ('value' in el) { el.value = ''; el.dispatchEvent(new Event('input', { bubbles: true })); }
                else if (el.isContentEditable) { el.textContent = ''; el.dispatchEvent(new Event('input', { bubbles: true })); }
              }
              return true;
            })()
            """;
    }

    /// <summary>构造判断选择器匹配元素是否存在（及可选可见）的表达式。</summary>
    /// <param name="selector">CSS 选择器。</param>
    /// <param name="requireVisible">是否要求可见。</param>
    /// <returns>JavaScript 表达式。</returns>
    private static string BuildSelectorExistsScript(string selector, bool requireVisible)
    {
        var selectorJson = JsonSerializer.Serialize(selector, Core.Environments.ProfileExtrasJsonContext.Default.String);
        var visFlag = requireVisible ? "true" : "false";
        return $$"""
            (() => {
              const el = document.querySelector({{selectorJson}});
              if (!el) return false;
              if (!{{visFlag}}) return true;
              const style = window.getComputedStyle(el);
              if (style.display === 'none' || style.visibility === 'hidden' || style.opacity === '0') return false;
              const r = el.getBoundingClientRect();
              return r.width > 0 && r.height > 0;
            })()
            """;
    }

    /// <summary>构造鼠标事件 JSON 参数。</summary>
    /// <param name="type">事件类型。</param>
    /// <param name="x">X 坐标。</param>
    /// <param name="y">Y 坐标。</param>
    /// <param name="clickCount">点击次数。</param>
    /// <returns>UTF-8 JSON 字节数组。</returns>
    private static byte[] BuildMouseEventParams(string type, double x, double y, int clickCount)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", type);
            writer.WriteNumber("x", x);
            writer.WriteNumber("y", y);
            if (clickCount > 0)
            {
                writer.WriteString("button", "left");
                writer.WriteNumber("clickCount", clickCount);
            }

            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>构造滚轮滚动事件 JSON 参数。</summary>
    /// <param name="x">X 坐标。</param>
    /// <param name="y">Y 坐标。</param>
    /// <param name="deltaX">水平滚动增量。</param>
    /// <param name="deltaY">垂直滚动增量。</param>
    /// <returns>UTF-8 JSON 字节数组。</returns>
    private static byte[] BuildMouseWheelParams(double x, double y, double deltaX, double deltaY)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "mouseWheel");
            writer.WriteNumber("x", x);
            writer.WriteNumber("y", y);
            writer.WriteNumber("deltaX", deltaX);
            writer.WriteNumber("deltaY", deltaY);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>构造回车键事件 JSON 参数。</summary>
    /// <param name="type">事件类型（<c>rawKeyDown</c> 或 <c>keyUp</c>）。</param>
    /// <returns>UTF-8 JSON 字节数组。</returns>
    private static byte[] BuildEnterKeyParams(string type)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", type);
            writer.WriteString("key", "Enter");
            writer.WriteString("code", "Enter");
            writer.WriteNumber("windowsVirtualKeyCode", 13);
            writer.WriteNumber("nativeVirtualKeyCode", 13);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// 对目标页面执行结构化观测（提取 URL、标题、视口、正文摘要、可交互 DOM 元素与可选截图）。
    /// </summary>
    /// <param name="cdpPort">
    /// 本地回环 CDP 端口。
    /// </param>
    /// <param name="targetId">
    /// 可选目标 ID。
    /// </param>
    /// <param name="includeScreenshot">
    /// 是否附带 Base64 PNG 截图。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 结构化页面观测快照。
    /// </returns>
    public static async Task<PageObservation> ObservePageAsync(
        int cdpPort,
        string? targetId = null,
        bool includeScreenshot = false,
        CancellationToken cancellationToken = default)
    {
        var (resolvedTargetId, value) = await EvaluateAsync(
            cdpPort,
            ObservePageExpression,
            targetId,
            awaitPromise: false,
            cancellationToken).ConfigureAwait(false);

        var elements = new List<PageInteractiveElement>();
        if (value.ValueKind == JsonValueKind.Object &&
            value.TryGetProperty("elements", out var elArray) &&
            elArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in elArray.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                elements.Add(new PageInteractiveElement
                {
                    Index = GetInt(item, "index"),
                    Tag = GetString(item, "tag") ?? string.Empty,
                    Role = GetString(item, "role"),
                    Type = GetString(item, "type"),
                    Text = GetString(item, "text") ?? string.Empty,
                    Id = GetString(item, "id"),
                    Name = GetString(item, "name"),
                    Href = GetString(item, "href"),
                    Placeholder = GetString(item, "placeholder"),
                    Visible = GetBool(item, "visible"),
                });
            }
        }

        string? screenshot = null;
        if (includeScreenshot)
        {
            (_, screenshot) = await CaptureScreenshotAsync(cdpPort, resolvedTargetId, fullPage: false, cancellationToken)
                .ConfigureAwait(false);
        }

        return new PageObservation
        {
            TargetId = resolvedTargetId,
            Url = GetString(value, "url") ?? string.Empty,
            Title = GetString(value, "title") ?? string.Empty,
            ReadyState = GetString(value, "readyState") ?? string.Empty,
            ViewportWidth = GetInt(value, "viewportWidth"),
            ViewportHeight = GetInt(value, "viewportHeight"),
            TextSnippet = GetString(value, "textSnippet") ?? string.Empty,
            Elements = elements,
            ScreenshotBase64 = screenshot,
        };
    }

    /// <summary>
    /// 校验 WebSocket 地址严格指向本机回环地址，防止向非本机主机发起 SSRF 连接。
    /// </summary>
    /// <param name="webSocketUrl">
    /// 待验证的 WebSocket 地址。
    /// </param>
    /// <returns>
    /// 已校验的 <see cref="Uri"/> 对象。
    /// </returns>
    public static Uri ValidateLoopbackWebSocketUri(string webSocketUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(webSocketUrl);
        if (!Uri.TryCreate(webSocketUrl.Trim(), UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, "ws", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("CDP WebSocket URL must use the ws:// scheme.", nameof(webSocketUrl));
        }

        var isLoopback = string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal) ||
            string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            (IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip));

        if (!isLoopback || uri.Port is < 1 or > 65535)
        {
            throw new ArgumentException("CDP WebSocket URL must target a loopback host and valid port.", nameof(webSocketUrl));
        }

        return uri;
    }

    /// <summary>
    /// 校验导航目标 URL 仅允许 <c>http://</c>、<c>https://</c> 或 <c>about:blank</c>。
    /// </summary>
    /// <param name="url">原始 URL。</param>
    /// <returns>归一化后的安全 URL。</returns>
    private static string ValidateNavigableUrl(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var trimmed = url.Trim();
        if (string.Equals(trimmed, "about:blank", StringComparison.OrdinalIgnoreCase))
        {
            return "about:blank";
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Navigation URL must be an absolute HTTP/HTTPS URI or about:blank.", nameof(url));
        }

        return parsed.AbsoluteUri;
    }

    /// <summary>
    /// 校验本地回环 CDP 端口范围。
    /// </summary>
    /// <param name="port">待检端口。</param>
    private static void ValidateLoopbackPort(int port)
    {
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "CDP port must be between 1 and 65535.");
        }
    }

    /// <summary>
    /// 校验 CDP 方法名格式为合法的 <c>Domain.Method</c> ASCII 标识符。
    /// </summary>
    /// <param name="method">CDP 方法名。</param>
    private static void ValidateCdpMethodName(string method)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        var dot = method.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot >= method.Length - 1)
        {
            throw new ArgumentException("CDP method must be in 'Domain.method' format.", nameof(method));
        }

        foreach (var ch in method)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not '.' and not '_' and not '-')
            {
                throw new ArgumentException("CDP method contains invalid characters.", nameof(method));
            }
        }
    }

    /// <summary>
    /// 序列化单条 CDP JSON-RPC 请求载荷。
    /// </summary>
    /// <param name="id">请求序号。</param>
    /// <param name="method">CDP 方法名。</param>
    /// <param name="parameters">可选参数对象。</param>
    /// <returns>UTF-8 编码的 JSON 字节数组。</returns>
    private static byte[] BuildCommandPayload(int id, string method, JsonElement? parameters)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteNumber("id", id);
        writer.WriteString("method", method);
        if (parameters.HasValue && parameters.Value.ValueKind == JsonValueKind.Object)
        {
            writer.WritePropertyName("params");
            parameters.Value.WriteTo(writer);
        }

        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// 构造 <c>Storage.setCookies</c> 参数载荷。
    /// </summary>
    /// <param name="cookies">全量 Cookie 列表。</param>
    /// <param name="offset">批次起始偏移。</param>
    /// <param name="count">当前批次条数。</param>
    /// <returns>UTF-8 JSON 参数字节数组。</returns>
    private static byte[] BuildSetCookiesParams(IReadOnlyList<BrowserCookie> cookies, int offset, int count)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WritePropertyName("cookies");
        writer.WriteStartArray();

        for (var i = 0; i < count; i++)
        {
            var c = cookies[offset + i];
            writer.WriteStartObject();
            writer.WriteString("name", c.Name);
            writer.WriteString("value", c.Value);
            if (!string.IsNullOrEmpty(c.Url))
            {
                writer.WriteString("url", c.Url);
            }

            if (!string.IsNullOrEmpty(c.Domain))
            {
                writer.WriteString("domain", c.Domain);
            }

            writer.WriteString("path", string.IsNullOrEmpty(c.Path) ? "/" : c.Path);
            writer.WriteBoolean("secure", c.Secure);
            writer.WriteBoolean("httpOnly", c.HttpOnly);

            if (!string.IsNullOrEmpty(c.SameSite))
            {
                writer.WriteString("sameSite", c.SameSite);
            }

            if (!c.Session && c.Expires.HasValue && c.Expires.Value > 0)
            {
                writer.WriteNumber("expires", c.Expires.Value);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// 构造包含单个字符串字段的 JSON 参数对象。
    /// </summary>
    /// <param name="propertyName">字段名。</param>
    /// <param name="value">字段值。</param>
    /// <returns>UTF-8 JSON 字节数组。</returns>
    private static byte[] BuildSingleStringParam(string propertyName, string value)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteString(propertyName, value);
        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// 构造 <c>Runtime.evaluate</c> 参数对象。
    /// </summary>
    /// <param name="expression">JS 表达式。</param>
    /// <param name="awaitPromise">是否等待 Promise。</param>
    /// <param name="contextId">可选执行上下文编号；为空时使用网页自身环境。</param>
    /// <returns>UTF-8 JSON 字节数组。</returns>
    private static byte[] BuildEvaluateParams(string expression, bool awaitPromise, int? contextId = null)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteString("expression", expression);
        writer.WriteBoolean("returnByValue", true);
        writer.WriteBoolean("awaitPromise", awaitPromise);
        if (contextId is int id)
        {
            writer.WriteNumber("contextId", id);
        }

        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// 构造 <c>Page.captureScreenshot</c> 参数对象。
    /// </summary>
    /// <param name="fullPage">是否整页截图。</param>
    /// <returns>UTF-8 JSON 字节数组。</returns>
    private static byte[] BuildScreenshotParams(bool fullPage)
    {
        var buffer = new ArrayBufferWriter<byte>(96);
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteString("format", "png");
        if (fullPage)
        {
            writer.WriteBoolean("captureBeyondViewport", true);
        }

        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// 读取完整的一帧或多帧拼接 WebSocket 文本消息（带 16 MiB 防 OOM 上限）。
    /// </summary>
    /// <param name="ws">已连接的 WebSocket 实例。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完整消息文本。</returns>
    private static async Task<string> ReceiveTextMessageAsync(ClientWebSocket ws, CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream(4096);
        var chunk = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            while (true)
            {
                var result = await ws.ReceiveAsync(chunk, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    throw new IOException("CDP WebSocket closed before command response arrived.");
                }

                if (result.Count > 0)
                {
                    if (ms.Length + result.Count > MaxWebSocketMessageBytes)
                    {
                        throw new InvalidOperationException($"CDP response exceeded maximum allowed size ({MaxWebSocketMessageBytes} bytes).");
                    }

                    ms.Write(chunk, 0, result.Count);
                }

                if (result.EndOfMessage)
                {
                    return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    /// <summary>
    /// 读取可选字符串字段。
    /// </summary>
    /// <param name="el">JSON 对象。</param>
    /// <param name="name">字段名。</param>
    /// <returns>字符串或 <see langword="null"/>。</returns>
    private static string? GetString(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object &&
        el.TryGetProperty(name, out var prop) &&
        prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    /// <summary>
    /// 读取可选布尔字段。
    /// </summary>
    /// <param name="el">JSON 对象。</param>
    /// <param name="name">字段名。</param>
    /// <returns>布尔值。</returns>
    private static bool GetBool(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object &&
        el.TryGetProperty(name, out var prop) &&
        prop.ValueKind == JsonValueKind.True;

    /// <summary>
    /// 读取可选整型字段。
    /// </summary>
    /// <param name="el">JSON 对象。</param>
    /// <param name="name">字段名。</param>
    /// <returns>整数值。</returns>
    private static int GetInt(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object &&
        el.TryGetProperty(name, out var prop) &&
        prop.ValueKind == JsonValueKind.Number &&
        prop.TryGetInt32(out var val)
            ? val
            : 0;
}
