using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 零反射、NativeAOT 兼容的 OpenAI 兼容协议流式客户端（覆盖 OpenAI / DeepSeek / Kimi / Qwen / OpenRouter / 本地 Ollama）。
/// 通过独立 <see cref="AgentProviderConfig.LlmProxyUrl"/> 或宿主机直连发起请求（与浏览器环境业务代理物理隔离），
/// 支持 SSE（<c>data: {...}</c>）增量文本与分片 <c>tool_calls</c> 汇聚，以及限流与临时故障时的退避重试。
/// </summary>
public sealed class OpenAiCompatibleLlmClient : ILlmProvider
{
    /// <summary>回复没有说完就中断时使用的停止原因，与接口达到长度上限时的取值相同。</summary>
    internal const string TruncatedFinishReason = "length";

    private const int MaxRetries = 3;
    private const int MaxErrorLength = 400;
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    private readonly IAgentSecretStore _secretStore;
    private readonly Func<string?, HttpMessageHandler>? _handlerFactory;

    /// <summary>
    /// 初始化 OpenAI 兼容协议流式客户端。
    /// </summary>
    /// <param name="secretStore">独立 Agent 密钥仓（按 <c>SecretRef</c> 瞬时读取鉴权密钥）。</param>
    /// <param name="handlerFactory">可选测试用 <see cref="HttpMessageHandler"/> 工厂。</param>
    public OpenAiCompatibleLlmClient(
        IAgentSecretStore secretStore,
        Func<string?, HttpMessageHandler>? handlerFactory = null)
    {
        _secretStore = secretStore ?? throw new ArgumentNullException(nameof(secretStore));
        _handlerFactory = handlerFactory;
    }

    /// <inheritdoc />
    public async Task<AgentLlmResponse> CompleteStreamAsync(
        AgentProviderConfig provider,
        IReadOnlyList<AgentChatMessage> messages,
        IReadOnlyList<AgentToolDefinition> exposedTools,
        Action<string>? onTextDelta = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(exposedTools);

        var apiKey = !string.IsNullOrWhiteSpace(provider.SecretRef)
            ? await _secretStore.ReadAsync(provider.SecretRef, cancellationToken).ConfigureAwait(false)
            : null;

        var endpoint = $"{provider.BaseUrl.TrimEnd('/')}/chat/completions";
        var requestBody = BuildChatCompletionsRequestJson(provider.Model, messages, exposedTools, stream: true);

        using var http = CreateHttpClient(provider);
        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(requestBody, Encoding.UTF8, "application/json"),
            };
            if (!string.IsNullOrEmpty(apiKey))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }

            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            HttpResponseMessage resp;
            try
            {
                resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (attempt < MaxRetries)
            {
                // 模型只生成文字，不会改动任何数据，没收到回应就可以重发。
                await Task.Delay(ResolveRetryDelay(null, attempt), cancellationToken).ConfigureAwait(false);
                continue;
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"The model did not reply within {http.Timeout.TotalSeconds:0} s.", ex);
            }

            using (resp)
            {
                if (IsTransient(resp.StatusCode) && attempt < MaxRetries)
                {
                    await Task.Delay(ResolveRetryDelay(resp.Headers.RetryAfter, attempt), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
                if (resp.IsSuccessStatusCode && mediaType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
                {
                    return await ReadSseStreamAsync(resp, onTextDelta, http.Timeout, cancellationToken).ConfigureAwait(false);
                }

                var body = await ReadBodyAsync(resp, http.Timeout, cancellationToken).ConfigureAwait(false);
                return resp.IsSuccessStatusCode
                    ? ParseNonStreamingJson(body, onTextDelta)
                    : throw new HttpRequestException($"LLM endpoint returned HTTP {(int)resp.StatusCode}: {TruncateError(body)}", null, resp.StatusCode);
            }
        }
    }

    /// <inheritdoc />
    public async Task<(bool Ok, string Message)> TestConnectionAsync(
        AgentProviderConfig provider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        try
        {
            var apiKey = !string.IsNullOrWhiteSpace(provider.SecretRef)
                ? await _secretStore.ReadAsync(provider.SecretRef, cancellationToken).ConfigureAwait(false)
                : null;

            using var http = CreateHttpClient(provider);
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{provider.BaseUrl.TrimEnd('/')}/models");
            if (!string.IsNullOrEmpty(apiKey))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }

            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                return (true, $"Connected to {provider.BaseUrl} (HTTP {(int)resp.StatusCode}).");
            }

            return (false, $"Endpoint returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return (false, AgentObservationSanitizer.RedactSecrets(ex.Message));
        }
    }

    /// <summary>
    /// 读取整包回复；迟迟读不完时以超时结束。
    /// </summary>
    /// <param name="resp">HTTP 响应。</param>
    /// <param name="timeout">最长等待时间。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>回复正文。</returns>
    private static async Task<string> ReadBodyAsync(HttpResponseMessage resp, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            return await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The model did not finish its reply within {timeout.TotalSeconds:0} s.", ex);
        }
    }

    /// <summary>
    /// 按独立 <see cref="AgentProviderConfig.LlmProxyUrl"/> 构造隔离于浏览器业务代理的 <see cref="HttpClient"/>。
    /// </summary>
    /// <param name="provider">模型预设配置。</param>
    /// <returns>配置好超时的 <see cref="HttpClient"/>。</returns>
    private HttpClient CreateHttpClient(AgentProviderConfig provider)
    {
        HttpMessageHandler handler;
        if (_handlerFactory is not null)
        {
            handler = _handlerFactory(provider.LlmProxyUrl);
        }
        else
        {
            var sockets = new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(10),
                AllowAutoRedirect = false,
            };
            if (!string.IsNullOrWhiteSpace(provider.LlmProxyUrl))
            {
                sockets.UseProxy = true;
                sockets.Proxy = new WebProxy(provider.LlmProxyUrl);
            }
            else
            {
                sockets.UseProxy = false;
            }

            handler = sockets;
        }

        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(provider.TimeoutSeconds, 5, 300)),
        };
    }

    /// <summary>
    /// 使用 <see cref="Utf8JsonWriter"/> 零反射序列化 OpenAI Chat Completions 请求体（仅暴露安全 Tier 0–2 工具与 <c>finish</c>）。
    /// </summary>
    /// <param name="model">模型名。</param>
    /// <param name="messages">消息列表。</param>
    /// <param name="exposedTools">允许模型使用的工具定义。</param>
    /// <param name="stream">是否请求 SSE 流式返回。</param>
    /// <returns>UTF-8 JSON 字符串。</returns>
    private static string BuildChatCompletionsRequestJson(
        string model,
        IReadOnlyList<AgentChatMessage> messages,
        IReadOnlyList<AgentToolDefinition> exposedTools,
        bool stream)
    {
        var buffer = new ArrayBufferWriter<byte>(2048);
        using var w = new Utf8JsonWriter(buffer);
        w.WriteStartObject();
        w.WriteString("model", model);
        w.WriteBoolean("stream", stream);
        if (stream)
        {
            w.WritePropertyName("stream_options");
            w.WriteStartObject();
            w.WriteBoolean("include_usage", true);
            w.WriteEndObject();
        }

        w.WritePropertyName("messages");
        w.WriteStartArray();
        for (var i = 0; i < messages.Count; i++)
        {
            var msg = messages[i];
            w.WriteStartObject();
            w.WriteString("role", msg.Role);
            if (msg.Content is not null)
            {
                w.WriteString("content", msg.Content);
            }

            if (!string.IsNullOrEmpty(msg.ToolCallId))
            {
                w.WriteString("tool_call_id", msg.ToolCallId);
            }

            if (msg.ToolCalls is { Count: > 0 })
            {
                w.WritePropertyName("tool_calls");
                w.WriteStartArray();
                foreach (var tc in msg.ToolCalls)
                {
                    w.WriteStartObject();
                    w.WriteString("id", tc.Id);
                    w.WriteString("type", "function");
                    w.WritePropertyName("function");
                    w.WriteStartObject();
                    w.WriteString("name", tc.Name);
                    w.WriteString("arguments", tc.ArgumentsJson);
                    w.WriteEndObject();
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();

        // 仅序列化允许暴露的 Tier 0–2 工具 + finish 终结工具，物理杜绝 Tier 3 进入模型 Schema。
        w.WritePropertyName("tools");
        w.WriteStartArray();
        foreach (var tool in exposedTools)
        {
            if (!tool.IsAgentExposed || tool.Tier >= AgentToolTier.Tier3AdminOnly)
            {
                continue;
            }

            WriteFunctionToolSchema(w, tool.Name, tool.Description);
        }

        WriteFunctionToolSchema(w, "finish", "Complete the task and provide a concise final summary.");
        w.WriteEndArray();
        w.WriteString("tool_choice", "auto");
        w.WriteEndObject();
        w.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>写入单个 OpenAI Function Tool JSON Schema 定义。</summary>
    /// <param name="w">JSON 写入器。</param>
    /// <param name="name">工具名。</param>
    /// <param name="description">描述。</param>
    private static void WriteFunctionToolSchema(Utf8JsonWriter w, string name, string description)
    {
        w.WriteStartObject();
        w.WriteString("type", "function");
        w.WritePropertyName("function");
        w.WriteStartObject();
        w.WriteString("name", name);
        w.WriteString("description", description);
        w.WritePropertyName("parameters");
        w.WriteRawValue(AgentToolParameterSchemas.Get(name));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    /// <summary>
    /// 逐行解析 OpenAI SSE 响应流，实时触发增量文本回调并按索引拼接分片 <c>tool_calls</c>。
    /// 中途断开或长时间没有新内容时按“回复被截断”返回，由调用方重新询问，不会把半句话当成完整结果。
    /// </summary>
    /// <param name="resp">HTTP 响应。</param>
    /// <param name="onTextDelta">可选文本增量回调。</param>
    /// <param name="idleTimeout">连续多久没有新内容就视为中断。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>汇聚结果。</returns>
    private static async Task<AgentLlmResponse> ReadSseStreamAsync(
        HttpResponseMessage resp,
        Action<string>? onTextDelta,
        TimeSpan idleTimeout,
        CancellationToken cancellationToken)
    {
        using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var textBuilder = new StringBuilder();
        var calls = new List<ToolCallParts>();
        var usage = (Prompt: 0, Completion: 0);
        string? finishReason = null;
        var completed = false;

        try
        {
            await using var stream = await resp.Content.ReadAsStreamAsync(idleCts.Token).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (!completed)
            {
                idleCts.CancelAfter(idleTimeout);
                var line = await reader.ReadLineAsync(idleCts.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                var payload = line.StartsWith("data:", StringComparison.Ordinal) ? line[5..].Trim() : string.Empty;
                if (payload.Length == 0)
                {
                    continue;
                }

                if (string.Equals(payload, "[DONE]", StringComparison.Ordinal))
                {
                    completed = true;
                    continue;
                }

                using var doc = JsonDocument.Parse(payload);
                var root = doc.RootElement;
                ThrowIfErrorFrame(root);
                usage = ReadUsage(root) ?? usage;
                if (TryGetFirstChoice(root) is not { } choice)
                {
                    continue;
                }

                finishReason = ReadString(choice, "finish_reason") ?? finishReason;
                if (!choice.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var chunk = ReadString(delta, "content") ?? ReadString(delta, "refusal");
                if (!string.IsNullOrEmpty(chunk))
                {
                    textBuilder.Append(chunk);
                    onTextDelta?.Invoke(AgentObservationSanitizer.RedactSecrets(chunk));
                }

                if (delta.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
                {
                    foreach (var toolCall in toolCalls.EnumerateArray())
                    {
                        AppendToolCallParts(calls, toolCall);
                    }
                }
            }
        }
        catch (Exception ex) when (
            ex is IOException or HttpRequestException or JsonException ||
            (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            if (textBuilder.Length == 0 && calls.Count == 0)
            {
                throw new HttpRequestException($"The connection to the model was interrupted before it replied: {AgentObservationSanitizer.RedactSecrets(ex.Message)}", ex);
            }
        }

        if (!completed && finishReason is null)
        {
            finishReason = TruncatedFinishReason;
        }

        return CreateResponse(textBuilder.ToString(), calls, usage, finishReason);
    }

    /// <summary>
    /// 解析非流式标准 JSON 响应（当服务端忽略 <c>stream:true</c> 返回整包 JSON 时兼容）。
    /// </summary>
    /// <param name="json">完整 JSON 响应。</param>
    /// <param name="onTextDelta">可选文本增量回调。</param>
    /// <returns>汇聚结果。</returns>
    private static AgentLlmResponse ParseNonStreamingJson(string json, Action<string>? onTextDelta)
    {
        using var doc = ParseReply(json);
        var root = doc.RootElement;
        ThrowIfErrorFrame(root);
        var text = string.Empty;
        string? finishReason = null;
        var calls = new List<ToolCallParts>();

        if (TryGetFirstChoice(root) is { } choice)
        {
            finishReason = ReadString(choice, "finish_reason");
            if (choice.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
            {
                text = ReadString(message, "content") ?? ReadString(message, "refusal") ?? string.Empty;
                if (text.Length > 0)
                {
                    onTextDelta?.Invoke(AgentObservationSanitizer.RedactSecrets(text));
                }

                if (message.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
                {
                    foreach (var toolCall in toolCalls.EnumerateArray())
                    {
                        var parts = new ToolCallParts(calls.Count);
                        calls.Add(parts);
                        FillToolCallParts(parts, toolCall);
                    }
                }
            }
        }

        return CreateResponse(text, calls, ReadUsage(root) ?? default, finishReason);
    }

    /// <summary>把整包回复解析成 JSON；接口地址填错时常返回网页，此时给出能看懂的说明。</summary>
    /// <param name="json">回复正文。</param>
    /// <returns>已解析的文档，由调用方释放。</returns>
    private static JsonDocument ParseReply(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new HttpRequestException("The model endpoint did not return JSON; check that its base URL is correct.", ex);
        }
    }

    /// <summary>接口用一帧 <c>error</c> 报告失败时抛出，否则会被当成一条空回复。</summary>
    /// <param name="root">回复 JSON 根对象。</param>
    private static void ThrowIfErrorFrame(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("error", out var error) ||
            error.ValueKind is JsonValueKind.Null or JsonValueKind.False)
        {
            return;
        }

        var message = (error.ValueKind == JsonValueKind.Object ? ReadString(error, "message") : null) ?? error.ToString();
        throw new InvalidOperationException($"The model provider reported an error: {TruncateError(message)}");
    }

    /// <summary>取第一个候选回复。</summary>
    /// <param name="root">回复 JSON 根对象。</param>
    /// <returns>候选对象；没有时返回 <see langword="null"/>。</returns>
    private static JsonElement? TryGetFirstChoice(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty("choices", out var choices) &&
        choices.ValueKind == JsonValueKind.Array &&
        choices.GetArrayLength() > 0 &&
        choices[0].ValueKind == JsonValueKind.Object
            ? choices[0]
            : null;

    /// <summary>读取 Token 用量。</summary>
    /// <param name="root">回复 JSON 根对象。</param>
    /// <returns>输入与输出 Token 数；本帧没有用量时返回 <see langword="null"/>。</returns>
    private static (int Prompt, int Completion)? ReadUsage(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("usage", out var usage) ||
            usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return (ReadCount("prompt_tokens"), ReadCount("completion_tokens"));

        int ReadCount(string name) =>
            usage.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var count) ? count : 0;
    }

    /// <summary>读取字符串属性。</summary>
    /// <param name="element">JSON 对象。</param>
    /// <param name="name">属性名。</param>
    /// <returns>字符串；不存在或不是字符串时返回 <see langword="null"/>。</returns>
    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    /// <summary>
    /// 把一段工具调用拼进结果。多数接口用 <c>index</c> 标明属于哪个调用；没有 <c>index</c> 时，出现新的编号就是新的调用。
    /// </summary>
    /// <param name="calls">已收到的调用。</param>
    /// <param name="fragment">本次收到的片段。</param>
    private static void AppendToolCallParts(List<ToolCallParts> calls, JsonElement fragment)
    {
        if (fragment.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var id = ReadString(fragment, "id");
        var last = calls.Count > 0 ? calls[^1] : null;
        ToolCallParts? parts;
        if (fragment.TryGetProperty("index", out var indexEl) && indexEl.ValueKind == JsonValueKind.Number && indexEl.TryGetInt32(out var index))
        {
            parts = calls.Find(c => c.Index == index);
        }
        else
        {
            index = calls.Count;
            var startsNewCall = !string.IsNullOrEmpty(id) && last?.Id is { } lastId && !string.Equals(lastId, id, StringComparison.Ordinal);
            parts = startsNewCall ? null : last;
        }

        if (parts is null)
        {
            parts = new ToolCallParts(index);
            calls.Add(parts);
        }

        FillToolCallParts(parts, fragment);
    }

    /// <summary>把片段里的编号、名称与参数写入对应的工具调用。</summary>
    /// <param name="parts">正在拼接的调用。</param>
    /// <param name="fragment">本次收到的片段。</param>
    private static void FillToolCallParts(ToolCallParts parts, JsonElement fragment)
    {
        if (fragment.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        // 有的接口在每一段里都重复编号与名称，只取第一次。
        if (ReadString(fragment, "id") is { Length: > 0 } id)
        {
            parts.Id ??= id;
        }

        if (!fragment.TryGetProperty("function", out var function) || function.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (ReadString(function, "name") is { Length: > 0 } name && !string.Equals(parts.Name, name, StringComparison.Ordinal))
        {
            parts.Name += name;
        }

        if (function.TryGetProperty("arguments", out var arguments))
        {
            parts.Arguments.Append(arguments.ValueKind switch
            {
                JsonValueKind.String => arguments.GetString(),
                JsonValueKind.Object => arguments.GetRawText(),
                _ => null,
            });
        }
    }

    /// <summary>汇总成一次完整回复；被内容审核拦下时抛出，说明不是网络或配置问题。</summary>
    /// <param name="text">回复文本。</param>
    /// <param name="calls">工具调用。</param>
    /// <param name="usage">Token 用量。</param>
    /// <param name="finishReason">停止原因。</param>
    /// <returns>结构化回复。</returns>
    private static AgentLlmResponse CreateResponse(string text, List<ToolCallParts> calls, (int Prompt, int Completion) usage, string? finishReason)
    {
        if (string.Equals(finishReason, "content_filter", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The model provider blocked this reply with its content filter.");
        }

        return new AgentLlmResponse(
            AgentObservationSanitizer.RedactSecrets(text),
            [
                .. calls
                    .Where(static c => !string.IsNullOrWhiteSpace(c.Name))
                    .OrderBy(static c => c.Index)
                    .Select(static c => new AgentToolCall(
                        c.Id ?? $"call_{c.Index}",
                        c.Name.Trim(),
                        c.Arguments.Length > 0 ? c.Arguments.ToString() : "{}")),
            ],
            usage.Prompt,
            usage.Completion,
            finishReason);
    }

    /// <summary>脱敏并截短接口返回的错误文字。</summary>
    /// <param name="message">原文。</param>
    /// <returns>可以显示的错误说明。</returns>
    private static string TruncateError(string message)
    {
        var safe = AgentObservationSanitizer.RedactSecrets(message);
        return safe.Length > MaxErrorLength ? safe[..MaxErrorLength] + "..." : safe;
    }

    /// <summary>判断响应状态是否属于稍后重试就可能恢复的临时故障。</summary>
    /// <param name="status">HTTP 状态码。</param>
    /// <returns>可以重试时返回 <see langword="true"/>。</returns>
    private static bool IsTransient(HttpStatusCode status) =>
        (int)status is 408 or 429 or 500 or 502 or 503 or 504 or 529;

    /// <summary>计算重试前的等待时间：优先采用接口给出的 <c>Retry-After</c>（封顶 30 秒），否则逐次加倍。</summary>
    /// <param name="retryAfter">接口给出的等待要求；没有时为 <see langword="null"/>。</param>
    /// <param name="attempt">当前重试序号。</param>
    /// <returns>等待时长。</returns>
    private static TimeSpan ResolveRetryDelay(RetryConditionHeaderValue? retryAfter, int attempt)
    {
        var requested = retryAfter?.Delta ?? (retryAfter?.Date - DateTimeOffset.UtcNow);
        if (requested is { } delay && delay > TimeSpan.Zero)
        {
            return delay > MaxRetryDelay ? MaxRetryDelay : delay;
        }

        return TimeSpan.FromMilliseconds(500 * (1 << attempt));
    }

    /// <summary>正在拼接的一个工具调用。</summary>
    /// <param name="index">调用序号。</param>
    private sealed class ToolCallParts(int index)
    {
        /// <summary>获取调用序号。</summary>
        public int Index { get; } = index;

        /// <summary>获取或设置调用编号。</summary>
        public string? Id { get; set; }

        /// <summary>获取或设置工具名。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>获取已收到的参数文本。</summary>
        public StringBuilder Arguments { get; } = new();
    }
}
