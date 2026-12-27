using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using Xunit;

namespace IslesBrowser.Tests.Agent;

/// <summary>
/// 模型接口客户端的回归测试：各家接口的写法差异、中途断开、错误帧与重试。
/// </summary>
public sealed class OpenAiCompatibleLlmClientTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-llm-{Guid.NewGuid():N}");

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// 回归测试：回复没说完就断开时标记为被截断，不会把半句话当成完整结果。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Stream_CutOffMidReply_IsMarkedTruncated()
    {
        var reply = await AskAsync(Sse("{\"choices\":[{\"delta\":{\"content\":\"The total is\"}}]}"));

        Assert.Equal("The total is", reply.AssistantText);
        Assert.Equal(OpenAiCompatibleLlmClient.TruncatedFinishReason, reply.FinishReason);
    }

    /// <summary>
    /// 回归测试：接口用一帧 <c>error</c> 报告失败时要说明原因，不能当成空回复。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Stream_ErrorFrame_ReportsProviderMessage()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AskAsync(Sse("{\"error\":{\"message\":\"Insufficient balance\"}}", "[DONE]")));

        Assert.Contains("Insufficient balance", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：没有 <c>index</c>、每段都重复编号与名称的接口，两个工具调用也能分开，名称不会重复拼接。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Stream_ToolCallsWithoutIndex_AreKeptApart()
    {
        var reply = await AskAsync(Sse(
            "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"id\":\"a\",\"function\":{\"name\":\"click\",\"arguments\":\"{\\\"ref\\\":\"}}]}}]}",
            "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"id\":\"a\",\"function\":{\"name\":\"click\",\"arguments\":\"\\\"g1:e1\\\"}\"}}]}}]}",
            "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"id\":\"b\",\"function\":{\"name\":\"scroll\",\"arguments\":\"{}\"}}]},\"finish_reason\":\"tool_calls\"}]}",
            "[DONE]"));

        Assert.Equal(
            [("a", "click", "{\"ref\":\"g1:e1\"}"), ("b", "scroll", "{}")],
            reply.ToolCalls.Select(static c => (c.Id, c.Name, c.ArgumentsJson)));
        Assert.Equal("tool_calls", reply.FinishReason);
    }

    /// <summary>
    /// 回归测试：被内容审核拦下时要说明原因，不能当成任务完成。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Stream_ContentFilter_IsReported()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AskAsync(Sse("{\"choices\":[{\"delta\":{},\"finish_reason\":\"content_filter\"}]}", "[DONE]")));

        Assert.Contains("content filter", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：临时故障与断开的连接会自动重试；配置错误重试也没用，立即报告状态码与原因。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Request_RetriesTemporaryFailuresOnly()
    {
        var recovered = new StubHandler(
            static () => throw new HttpRequestException("Connection reset."),
            static () => Reply(HttpStatusCode.ServiceUnavailable, "busy", "text/plain"),
            Sse("{\"choices\":[{\"delta\":{\"content\":\"ok\"},\"finish_reason\":\"stop\"}]}", "[DONE]"));
        Assert.Equal("ok", (await AskAsync(recovered)).AssistantText);
        Assert.Equal(3, recovered.RequestCount);

        var rejected = new StubHandler(static () => Reply(HttpStatusCode.Unauthorized, "{\"error\":\"Account disabled\"}", "application/json"));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => AskAsync(rejected));
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
        Assert.Contains("Account disabled", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, rejected.RequestCount);
    }

    /// <summary>
    /// 回归测试：接口不支持流式、整包返回时照样能读；地址填错而返回网页时，说明应检查地址。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Request_NonStreamingReply_IsParsed_AndHtmlIsExplained()
    {
        var reply = await AskAsync(new StubHandler(static () => Reply(
            HttpStatusCode.OK,
            "{\"choices\":[{\"message\":{\"content\":\"Hi\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":7,\"completion_tokens\":2}}",
            "application/json")));
        Assert.Equal(("Hi", 7, 2), (reply.AssistantText, reply.PromptTokens, reply.CompletionTokens));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            AskAsync(new StubHandler(static () => Reply(HttpStatusCode.OK, "<html></html>", "text/html"))));
        Assert.Contains("base URL", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回归测试：发给模型的工具说明都带参数定义，元素引用类工具标明 <c>ref</c> 必填，模型才不会漏填。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task Request_DescribesToolParameters()
    {
        var handler = new StubHandler(Sse("[DONE]"));

        await AskAsync(handler);

        using var body = JsonDocument.Parse(handler.LastRequestBody);
        var tools = body.RootElement.GetProperty("tools").EnumerateArray().Select(static t => t.GetProperty("function")).ToArray();
        Assert.Equal(AgentToolManifest.AgentExposedTools.Count + 1, tools.Length);
        Assert.All(tools, static t => Assert.Equal("object", t.GetProperty("parameters").GetProperty("type").GetString()));
        var click = tools.Single(static t => t.GetProperty("name").GetString() == "click").GetProperty("parameters");
        Assert.Equal("ref", Assert.Single(click.GetProperty("required").EnumerateArray()).GetString());
    }

    /// <summary>构造一段事件流回复。</summary>
    /// <param name="frames">各帧内容。</param>
    /// <returns>生成回复的委托。</returns>
    private static Func<HttpResponseMessage> Sse(params string[] frames) =>
        () => Reply(HttpStatusCode.OK, string.Concat(frames.Select(static f => $"data: {f}\n\n")), "text/event-stream");

    /// <summary>构造一个回复。</summary>
    /// <param name="status">状态码。</param>
    /// <param name="body">正文。</param>
    /// <param name="mediaType">内容类型。</param>
    /// <returns>HTTP 回复。</returns>
    private static HttpResponseMessage Reply(HttpStatusCode status, string body, string mediaType) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue(mediaType)) };

    /// <summary>用固定回复询问一次模型。</summary>
    /// <param name="reply">生成回复的委托。</param>
    /// <returns>客户端汇总后的回复。</returns>
    private Task<AgentLlmResponse> AskAsync(Func<HttpResponseMessage> reply) => AskAsync(new StubHandler(reply));

    /// <summary>经指定处理器询问一次模型。</summary>
    /// <param name="handler">模拟网络的处理器。</param>
    /// <returns>客户端汇总后的回复。</returns>
    private Task<AgentLlmResponse> AskAsync(StubHandler handler)
    {
        var now = DateTimeOffset.UtcNow;
        var provider = new AgentProviderConfig(Guid.NewGuid(), "Mock", "openai-compatible", "https://api.example/v1", "m1", null, 5, 30, null, now, now);
        var paths = new AppPaths(_tempDir);
        var client = new OpenAiCompatibleLlmClient(new FileAgentSecretStore(paths, PlatformSecretProtectorFactory.Create(paths), memoryOnly: true), _ => handler);
        return client.CompleteStreamAsync(provider, [new AgentChatMessage("user", "Hello")], AgentToolManifest.AgentExposedTools, null, TestContext.Current.CancellationToken);
    }

    /// <summary>按顺序给出固定回复的处理器；最后一个回复会重复使用。</summary>
    /// <param name="replies">生成各次回复的委托。</param>
    private sealed class StubHandler(params Func<HttpResponseMessage>[] replies) : HttpMessageHandler
    {
        /// <summary>获取收到的请求数。</summary>
        public int RequestCount { get; private set; }

        /// <summary>获取最近一次请求的正文。</summary>
        public string LastRequestBody { get; private set; } = string.Empty;

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return replies[Math.Min(RequestCount++, replies.Length - 1)]();
        }
    }
}
