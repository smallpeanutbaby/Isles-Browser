using System.Text.Json;
using IslesBrowser.Cli;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Storage;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IslesBrowser.Tests.CommandLine;

/// <summary>
/// 验证 <see cref="CliApplication"/> 的选项校验、帮助、退出码、宿主互斥与 Agent 模型选择行为。
/// </summary>
public sealed class CliCommandLineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-cmd-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证拼错的选项、漏写的选项值与缺失的数据目录都直接报错，且不会打开（创建）工作区。
    /// </summary>
    /// <param name="commandLine">以空格分隔的命令行（不含数据目录）。</param>
    /// <param name="expectedError">错误输出中应出现的内容。</param>
    /// <returns>异步测试任务。</returns>
    [Theory]
    [InlineData("profiles create Typo --gruop Work", "--gruop")]
    [InlineData("profiles create NoValue --group", "requires a value")]
    [InlineData("launch Any --url --headless", "--url")]
    [InlineData("agent providers add --name", "requires a value")]
    [InlineData("diagnose --verbose", "--verbose")]
    public async Task InvalidOptions_AreRejectedBeforeOpeningWorkspace(string commandLine, string expectedError)
    {
        var (code, _, stderr) = await RunAsync(["--data-dir", _tempDir, .. commandLine.Split(' ')]);

        Assert.Equal(1, code);
        Assert.Contains(expectedError, stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_tempDir));
    }

    /// <summary>
    /// 验证漏写 <c>--data-dir</c> 的路径时报错，而不是悄悄改用默认工作区。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task MissingDataDirValue_IsRejected()
    {
        string[] args = ["profiles", "list", "--data-dir"];
        var (code, _, stderr) = await RunAsync(args, _ => throw new InvalidOperationException("Workspace must not be opened."));

        Assert.Equal(1, code);
        Assert.Contains("--data-dir", stderr, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证 <c>isles &lt;command&gt; --help</c> 只显示帮助，不执行命令。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task HelpAfterCommand_ShowsUsageWithoutRunning()
    {
        var (code, stdout, _) = await RunAsync(["--data-dir", _tempDir, "profiles", "create", "Not-Created", "--help"]);

        Assert.Equal(0, code);
        Assert.Contains("Isles Browser CLI", stdout, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_tempDir));
    }

    /// <summary>
    /// 验证工作区初始化失败时给出错误与退出码 1；被中断时普通命令返回 130，常驻服务仍视为正常停止。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task InitializationFailureAndInterruption_MapToExitCodes()
    {
        string[] list = ["profiles", "list"];
        string[] mcp = ["mcp"];
        var (failed, _, stderr) = await RunAsync(
            list,
            _ => BuildInitializerOnlyServices(_ => throw new InvalidOperationException("database is damaged")));
        Assert.Equal(1, failed);
        Assert.Contains("database is damaged", stderr, StringComparison.Ordinal);

        using var interrupted = new CancellationTokenSource();
        await interrupted.CancelAsync();
        Func<string?, ServiceProvider> cancelling = _ => BuildInitializerOnlyServices(token => token.ThrowIfCancellationRequested());
        Assert.Equal(130, (await RunAsync(list, cancelling, interrupted)).ExitCode);
        Assert.Equal(0, (await RunAsync(mcp, cancelling, interrupted)).ExitCode);
    }

    /// <summary>
    /// 验证其他宿主已管理工作区时，<c>launch --wait</c> 拒绝作为第二个宿主启动浏览器。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task LaunchWait_WhenAnotherHostOwnsWorkspace_IsRefused()
    {
        Assert.Equal(0, (await RunAsync(["--data-dir", _tempDir, "profiles", "create", "Locked"])).ExitCode);

        using var otherHost = WorkspaceHostLockManager.TryAcquire(
            new AppPaths(_tempDir).LocksDirectory,
            WorkspaceHostMode.ExplicitStandalone,
            ownerId: "other-host",
            publishesDiscovery: false);
        Assert.NotNull(otherHost);

        var (code, _, stderr) = await RunAsync(["--data-dir", _tempDir, "launch", "Locked", "--wait"]);
        Assert.Equal(1, code);
        Assert.Contains("workspace-host.lock", stderr, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证本地克隆与服务端规则一致：默认名称不超过长度上限。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ProfilesClone_WithLongName_StaysWithinNameLimit()
    {
        var longName = new string('n', ProfileDraft.MaxNameLength);
        Assert.Equal(0, (await RunAsync(["--data-dir", _tempDir, "profiles", "create", longName])).ExitCode);

        var (code, stdout, stderr) = await RunAsync(["--data-dir", _tempDir, "--json", "profiles", "clone", longName]);
        Assert.True(code == 0, stderr);
        using var doc = JsonDocument.Parse(stdout);
        var cloneName = doc.RootElement.GetProperty("Name").GetString();
        Assert.NotNull(cloneName);
        Assert.Equal(ProfileDraft.MaxNameLength, cloneName.Length);
        Assert.EndsWith(" (Copy)", cloneName, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证密钥可经标准输入提供且不出现在输出中；指定的环境变量为空时报错，不会存成无密钥的模型；其余参数无效时不保存密钥。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentProvidersAdd_ReadsKeyFromStdin_AndRejectsEmptyEnvironmentVariable()
    {
        const string syntheticKey = "sk-synthetic-stdin-0000000000";
        string[] add = ["--data-dir", _tempDir, "--json", "agent", "providers", "add", "--name", "Vendor", "--base-url", "https://api.example/v1", "--model", "m1"];

        var (missing, _, missingError) = await RunAsync([.. add, "--api-key-env", $"ISLES_TEST_UNSET_{Guid.NewGuid():N}"]);
        Assert.Equal(1, missing);
        Assert.Contains("not set or empty", missingError, StringComparison.Ordinal);
        Assert.DoesNotContain("Vendor", (await RunAsync(["--data-dir", _tempDir, "--json", "agent", "providers", "list"])).StdOut, StringComparison.Ordinal);

        // 其余参数无效时不能先把密钥存下来。
        Assert.Equal(1, (await RunAsync([.. add, "--max-steps", "0", "--api-key-stdin"], input: syntheticKey + "\n")).ExitCode);
        Assert.False(File.Exists(Path.Combine(_tempDir, "secrets", "agent-secrets.bin")));

        var (added, stdout, stderr) = await RunAsync([.. add, "--api-key-stdin"], input: syntheticKey + "\n");
        Assert.True(added == 0, stderr);
        Assert.DoesNotContain(syntheticKey, stdout, StringComparison.Ordinal);
        Assert.Contains("agsec_", stdout, StringComparison.Ordinal);
        Assert.Empty(stderr);
    }

    /// <summary>
    /// 验证同一供应商下有多个模型时，<c>--provider</c> 只给名称会列出候选并报错；加上 <c>--model</c> 后可唯一确定。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentRun_WithAmbiguousProviderName_ListsCandidates()
    {
        Assert.Equal(0, (await RunAsync(["--data-dir", _tempDir, "profiles", "create", "Agent-Target"])).ExitCode);
        foreach (var model in new[] { "model-a", "model-b" })
        {
            var (added, _, addError) = await RunAsync(["--data-dir", _tempDir, "agent", "providers", "add", "--name", "Vendor", "--base-url", "https://api.example/v1", "--model", model]);
            Assert.True(added == 0, addError);
        }

        string[] run = ["--data-dir", _tempDir, "agent", "run", "--profile", "Agent-Target", "--provider", "Vendor", "--goal", "Look around"];
        var (ambiguous, _, ambiguousError) = await RunAsync(run);
        Assert.Equal(1, ambiguous);
        Assert.Contains("model-a", ambiguousError, StringComparison.Ordinal);
        Assert.Contains("model-b", ambiguousError, StringComparison.Ordinal);

        // 模型已唯一确定，因此继续执行到“没有运行中的宿主”这一步。
        var (selected, _, selectedError) = await RunAsync([.. run, "--model", "model-b"]);
        Assert.Equal(1, selected);
        Assert.Contains("no live Isles Browser host", selectedError, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证 <c>agent audit</c> 能读到其他进程写入的审计记录，<c>--limit</c> 只保留最新的几条且不接受无效数值。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task AgentAudit_ShowsNewestRecordsWrittenByAnotherProcess()
    {
        var sink = new FileAgentAuditSink(new AppPaths(_tempDir));
        foreach (var toolName in new[] { "older_tool", "newer_tool" })
        {
            sink.Record(new AgentAuditRecord(
                DateTimeOffset.UtcNow,
                Guid.Empty,
                0,
                null,
                AgentCapabilityAudience.Mcp,
                "other-host",
                toolName,
                AgentToolTier.Tier1Interaction,
                "denied",
                "policy_denied",
                [],
                "synthetic record"));
        }

        var (code, stdout, stderr) = await RunAsync(["--data-dir", _tempDir, "agent", "audit", "--limit", "1"]);
        Assert.True(code == 0, stderr);
        Assert.Contains("newer_tool", stdout, StringComparison.Ordinal);
        Assert.Contains("denied:policy_denied", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("older_tool", stdout, StringComparison.Ordinal);

        Assert.Equal(1, (await RunAsync(["--data-dir", _tempDir, "agent", "audit", "--limit", "0"])).ExitCode);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>执行单次 CLI 命令并捕获输出。</summary>
    /// <param name="args">命令行参数。</param>
    /// <param name="factory">可选服务工厂。</param>
    /// <param name="interruption">可选中断来源；未提供时使用当前测试的取消令牌。</param>
    /// <param name="input">标准输入内容。</param>
    /// <returns>退出码、标准输出与标准错误。</returns>
    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(
        string[] args,
        Func<string?, ServiceProvider>? factory = null,
        CancellationTokenSource? interruption = null,
        string input = "")
    {
        using var stdin = new StringReader(input);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var token = interruption?.Token ?? TestContext.Current.CancellationToken;
        var code = await CliApplication.RunAsync(args, stdin, stdout, stderr, factory, token);
        return (code, stdout.ToString(), stderr.ToString());
    }

    /// <summary>构建只含工作区初始化器的服务容器。</summary>
    /// <param name="initialize">初始化时执行的动作。</param>
    /// <returns>服务容器。</returns>
    private static ServiceProvider BuildInitializerOnlyServices(Action<CancellationToken> initialize) =>
        new ServiceCollection()
            .AddSingleton<IWorkspaceInitializer>(new DelegateInitializer(initialize))
            .BuildServiceProvider();

    /// <summary>以委托代替真实建库的初始化器。</summary>
    /// <param name="initialize">初始化时执行的动作。</param>
    private sealed class DelegateInitializer(Action<CancellationToken> initialize) : IWorkspaceInitializer
    {
        /// <inheritdoc />
        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            initialize(cancellationToken);
            return Task.CompletedTask;
        }
    }
}
