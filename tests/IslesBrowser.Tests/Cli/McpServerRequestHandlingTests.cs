using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using IslesBrowser.Cli;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Infrastructure.Agent;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IslesBrowser.Tests.CommandLine;

/// <summary>
/// 验证 <see cref="McpServer"/> 在长调用期间仍能应答与取消请求、停止信号能立即结束会话，以及默认安全模式对高影响改动的限制与审计。
/// </summary>
public sealed class McpServerRequestHandlingTests : IDisposable
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(20);

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-mcp-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证工具调用尚未返回时 <c>ping</c> 立即得到应答，<c>notifications/cancelled</c> 能中断该调用且不再为其写出响应，后续排队请求照常执行。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LongToolCall_AnswersPingAndHonorsCancellation()
    {
        var ct = TestContext.Current.CancellationToken;
        using var services = CliServices.Build(_tempDir);
        var blockingSettings = new BlockingSettingsStore();
        var overridden = new OverridingServiceProvider(services, blockingSettings);
        using var input = new ChannelTextReader();
        using var output = new ChannelTextWriter();
        using var server = new McpServer(overridden, input, output);
        var run = server.RunAsync(ct);

        input.Send("""{"jsonrpc":"2.0","id":"slow","method":"tools/call","params":{"name":"isles_diagnose","arguments":{}}}""");
        await blockingSettings.Entered.Task.WaitAsync(HangGuard, ct);

        input.Send("""{"jsonrpc":"2.0","id":2,"method":"ping"}""");
        Assert.Equal("2", await ReadResponseIdAsync(output, ct));

        input.Send("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}""");
        input.Send("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"slow","reason":"no longer needed"}}""");
        Assert.Equal("3", await ReadResponseIdAsync(output, ct));

        input.Complete();
        await run.WaitAsync(HangGuard, ct);
        Assert.False(output.Lines.TryRead(out _), "A cancelled request must not receive a response.");
    }

    /// <summary>
    /// 验证输入读取一直占住线程时（控制台管道即如此），停止信号仍能立即结束会话。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task RunAsync_WhenInputReadBlocks_StopsOnCancellation()
    {
        var ct = TestContext.Current.CancellationToken;
        using var services = CliServices.Build(_tempDir);
        using var release = new ManualResetEventSlim();
        using var input = new BlockingTextReader(release);
        using var output = new StringWriter();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var server = new McpServer(services, input, output);
        try
        {
            var run = server.RunAsync(stop.Token);
            await input.Entered.Task.WaitAsync(HangGuard, ct);
            await stop.CancelAsync();
            await run.WaitAsync(HangGuard, ct);
        }
        finally
        {
            release.Set();
            await input.Left.Task.WaitAsync(HangGuard, ct);
        }
    }

    /// <summary>
    /// 回归测试：客户端不再接收输出时会话立即结束，而不是继续接收永远得不到应答的请求。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task RunAsync_WhenOutputIsBroken_Ends()
    {
        var ct = TestContext.Current.CancellationToken;
        using var services = CliServices.Build(_tempDir);
        using var input = new ChannelTextReader();
        using var output = new BrokenTextWriter();
        using var server = new McpServer(services, input, output);
        var run = server.RunAsync(ct);

        input.Send("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");

        await Assert.ThrowsAsync<IOException>(() => run.WaitAsync(HangGuard, ct));
    }

    /// <summary>
    /// 验证默认安全模式拒绝删除环境、改动扩展路径与代理，普通字段仍可修改，且放行与拒绝都写入审计。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task SafeMode_RefusesDeletionExtensionAndProxyChanges_AndAuditsEveryChange()
    {
        var ct = TestContext.Current.CancellationToken;
        using var services = CliServices.Build(_tempDir);
        await services.GetRequiredService<IWorkspaceInitializer>().InitializeAsync(ct);
        var profiles = services.GetRequiredService<IProfileRepository>();
        var profile = await profiles.CreateAsync(new ProfileDraft("Mcp-Guarded"), ct);
        var id = profile.Id.ToString("D");
        var audit = new InMemoryAgentAuditSink();

        var requests = string.Join(
            '\n',
            ToolCall(1, "isles_delete_profile", $"{{\"profile\":\"{id}\"}}"),
            ToolCall(2, "isles_update_profile", $"{{\"profile\":\"{id}\",\"extensionPaths\":null}}"),
            ToolCall(3, "isles_update_profile", $"{{\"profile\":\"{id}\",\"proxyId\":null}}"),
            ToolCall(4, "isles_update_profile", $"{{\"profile\":\"{id}\",\"notes\":\"allowed\"}}"));
        using var input = new StringReader(requests);
        using var output = new StringWriter();
        using var server = new McpServer(services, input, output, new McpServerOptions(AuditSink: audit));
        await server.RunAsync(ct);

        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(4, lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            using var doc = JsonDocument.Parse(lines[i]);
            var result = doc.RootElement.GetProperty("result");
            var refused = i < 3;
            Assert.Equal(refused, result.GetProperty("isError").GetBoolean());
            if (refused)
            {
                Assert.Contains("--allow-admin-tools", result.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
            }
        }

        Assert.Equal("allowed", (await profiles.GetByIdAsync(profile.Id, ct))?.Notes);

        var records = audit.GetRecent();
        Assert.Equal(3, records.Count(r => r.Outcome == "denied" && r.ErrorCode == "admin_mode_required" && r.ProfileId == profile.Id));
        Assert.Single(records, r => r.Outcome == "allowed" && r.ToolName == "isles_update_profile" && r.ProfileId == profile.Id);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>拼出单行 <c>tools/call</c> 请求。</summary>
    /// <param name="id">请求 ID。</param>
    /// <param name="tool">工具名。</param>
    /// <param name="arguments">参数对象 JSON。</param>
    /// <returns>JSON-RPC 请求文本。</returns>
    private static string ToolCall(int id, string tool, string arguments) =>
        $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"method\":\"tools/call\",\"params\":{{\"name\":\"{tool}\",\"arguments\":{arguments}}}}}";

    /// <summary>等待下一条响应并返回其请求 ID。</summary>
    /// <param name="output">服务器输出。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>请求 ID 的原始 JSON 文本。</returns>
    private static async Task<string> ReadResponseIdAsync(ChannelTextWriter output, CancellationToken ct)
    {
        var line = await output.Lines.ReadAsync(ct).AsTask().WaitAsync(HangGuard, ct);
        using var doc = JsonDocument.Parse(line);
        return doc.RootElement.GetProperty("id").GetRawText();
    }

    /// <summary>仅替换设置存储、其余服务沿用真实容器的服务提供器。</summary>
    /// <param name="inner">真实服务容器。</param>
    /// <param name="settings">替换用设置存储。</param>
    private sealed class OverridingServiceProvider(IServiceProvider inner, ISettingsStore settings) : IServiceProvider
    {
        /// <inheritdoc />
        public object? GetService(Type serviceType) =>
            serviceType == typeof(ISettingsStore) ? settings : inner.GetService(serviceType);
    }

    /// <summary>读取设置时一直等到被取消的设置存储桩。</summary>
    private sealed class BlockingSettingsStore : ISettingsStore
    {
        /// <summary>开始读取设置时完成。</summary>
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new AppSettings();
        }

        /// <inheritdoc />
        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> updater, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>由测试逐行投递内容的输入流。</summary>
    private sealed class ChannelTextReader : TextReader
    {
        private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();

        /// <summary>投递一行输入。</summary>
        /// <param name="line">行内容。</param>
        public void Send(string line) => Assert.True(_lines.Writer.TryWrite(line));

        /// <summary>结束输入流。</summary>
        public void Complete() => _lines.Writer.Complete();

        /// <inheritdoc />
        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) =>
            await _lines.Reader.WaitToReadAsync(cancellationToken) && _lines.Reader.TryRead(out var line) ? line : null;
    }

    /// <summary>把每一整行输出投递到通道的输出流。</summary>
    private sealed class ChannelTextWriter : TextWriter
    {
        private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();

        /// <inheritdoc />
        public override Encoding Encoding => Encoding.UTF8;

        /// <summary>已写出的行。</summary>
        public ChannelReader<string> Lines => _lines.Reader;

        /// <inheritdoc />
        public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            Assert.True(_lines.Writer.TryWrite(buffer.ToString()));
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>对端已关闭、一写就报错的输出流。</summary>
    private sealed class BrokenTextWriter : TextWriter
    {
        /// <inheritdoc />
        public override Encoding Encoding => Encoding.UTF8;

        /// <inheritdoc />
        public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default) =>
            Task.FromException(new IOException("The pipe has been ended."));
    }

    /// <summary>像控制台管道一样在读取时占住调用线程的输入流。</summary>
    /// <param name="release">放行读取的信号。</param>
    private sealed class BlockingTextReader(ManualResetEventSlim release) : TextReader
    {
        /// <summary>开始读取时完成。</summary>
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>读取线程离开时完成。</summary>
        public TaskCompletionSource Left { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            release.Wait(CancellationToken.None);
            Left.TrySetResult();
            return ValueTask.FromResult<string?>(null);
        }
    }
}
