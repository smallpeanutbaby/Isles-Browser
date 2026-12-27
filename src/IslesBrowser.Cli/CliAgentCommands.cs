using System.Globalization;
using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Infrastructure.Agent;
using IslesBrowser.Infrastructure.Automation;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace IslesBrowser.Cli;

/// <summary>
/// 处理 <c>isles agent</c> 子命令族（模型预设、技能模板、运行历史查询及单环境内置 Agent CLI 执行）。
/// </summary>
internal static class CliAgentCommands
{
    /// <summary>
    /// 分发 <c>isles agent &lt;providers|skills|runs|audit|run|batch&gt;</c> 命令。
    /// </summary>
    /// <param name="services">已初始化的无头服务容器。</param>
    /// <param name="args">子命令参数列表。</param>
    /// <param name="jsonOutput">是否输出 JSON。</param>
    /// <param name="stdin">标准输入流（供 <c>--api-key-stdin</c> 读取密钥）。</param>
    /// <param name="stdout">标准输出流。</param>
    /// <param name="stderr">标准错误流。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>进程退出码（0 成功，非 0 失败）。</returns>
    public static async Task<int> HandleAsync(
        IServiceProvider services,
        IReadOnlyList<string> args,
        bool jsonOutput,
        TextReader stdin,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        if (args.Count == 0)
        {
            await stderr.WriteLineAsync("Usage: isles agent <providers|skills|runs|audit|run|batch> ...").ConfigureAwait(false);
            return 1;
        }

        var sub = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToList();
        return sub switch
        {
            "providers" => await HandleProvidersAsync(services, rest, jsonOutput, stdin, stdout, stderr, ct).ConfigureAwait(false),
            "skills" => await HandleSkillsAsync(services, rest, jsonOutput, stdout, stderr, ct).ConfigureAwait(false),
            "runs" => await HandleRunsAsync(services, rest, jsonOutput, stdout, stderr, ct).ConfigureAwait(false),
            "audit" => await HandleAuditAsync(services, rest, jsonOutput, stdout, stderr, ct).ConfigureAwait(false),
            "run" => await HandleRunAsync(services, rest, jsonOutput, stdout, stderr, ct).ConfigureAwait(false),
            "batch" => await HandleBatchAsync(services, rest, jsonOutput, stdout, stderr, ct).ConfigureAwait(false),
            _ => await FailAsync(stderr, $"Unknown agent subcommand '{sub}'. Expected providers, skills, runs, audit, run, or batch.").ConfigureAwait(false),
        };
    }

    /// <summary>处理 <c>isles agent providers &lt;list|add|delete|test&gt;</c>。</summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">参数列表。</param>
    /// <param name="jsonOutput">是否输出 JSON。</param>
    /// <param name="stdin">标准输入。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleProvidersAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextReader stdin,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var repo = services.GetRequiredService<IAgentRepository>();
        var secretStore = services.GetRequiredService<IAgentSecretStore>();
        var action = args.Count > 0 ? args[0].ToLowerInvariant() : "list";

        switch (action)
        {
            case "list":
                {
                    var items = await repo.ListProvidersAsync(ct).ConfigureAwait(false);
                    if (jsonOutput)
                    {
                        await stdout.WriteLineAsync(JsonSerializer.Serialize(items, AgentCoreJsonContext.Default.IReadOnlyListAgentProviderConfig)).ConfigureAwait(false);
                    }
                    else if (items.Count == 0)
                    {
                        await stdout.WriteLineAsync("No agent providers configured.").ConfigureAwait(false);
                    }
                    else
                    {
                        foreach (var p in items)
                        {
                            await stdout.WriteLineAsync($"{p.Id:D}  {p.Name}  [{p.Protocol}]  {p.Model}  {p.BaseUrl}  key={(string.IsNullOrEmpty(p.SecretRef) ? "none" : "stored")}").ConfigureAwait(false);
                        }
                    }

                    return 0;
                }

            case "add":
                {
                    var name = GetOptionValue(args, "--name") ?? (args.Count > 1 && !args[1].StartsWith("--", StringComparison.Ordinal) ? args[1] : null);
                    var baseUrl = GetOptionValue(args, "--base-url");
                    var model = GetOptionValue(args, "--model");
                    var proxyUrl = GetOptionValue(args, "--llm-proxy");
                    var maxSteps = CliApplication.ParseOptionalIntFlag(args, "--max-steps") ?? 25;

                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model))
                    {
                        return await FailAsync(stderr, "Usage: isles agent providers add --name <n> --base-url <url> --model <m> [--api-key-stdin | --api-key-env <VAR>] [--llm-proxy <url>] [--max-steps <n>]").ConfigureAwait(false);
                    }

                    var (apiKey, apiKeyError) = await ReadApiKeyAsync(args, stdin, stderr, ct).ConfigureAwait(false);
                    if (apiKeyError is not null)
                    {
                        return await FailAsync(stderr, apiKeyError).ConfigureAwait(false);
                    }

                    // 先校验其余参数再保存密钥；保存模型失败时收回密钥，不留下无人引用的密钥。
                    var draft = new AgentProviderDraft(name, "openai-compatible", baseUrl, model, null, maxSteps, 60, proxyUrl).NormalizeAndValidate();
                    var secretRef = apiKey is null ? null : await secretStore.StoreAsync(apiKey, ct).ConfigureAwait(false);

                    AgentProviderConfig created;
                    try
                    {
                        created = await repo.CreateProviderAsync(draft with { SecretRef = secretRef }, ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        if (secretRef is not null)
                        {
                            await secretStore.RevokeAsync(secretRef, CancellationToken.None).ConfigureAwait(false);
                        }

                        throw;
                    }

                    if (jsonOutput)
                    {
                        await stdout.WriteLineAsync(JsonSerializer.Serialize(created, AgentCoreJsonContext.Default.AgentProviderConfig)).ConfigureAwait(false);
                    }
                    else
                    {
                        await stdout.WriteLineAsync($"Created agent provider '{created.Name}' ({created.Id:D}).").ConfigureAwait(false);
                    }

                    return 0;
                }

            case "delete":
                {
                    if (args.Count < 2 || !Guid.TryParse(args[1], out var id))
                    {
                        return await FailAsync(stderr, "Usage: isles agent providers delete <provider-guid>").ConfigureAwait(false);
                    }

                    var existing = await repo.GetProviderAsync(id, ct).ConfigureAwait(false);
                    if (existing is null)
                    {
                        return await FailAsync(stderr, $"Provider '{id:D}' not found.").ConfigureAwait(false);
                    }

                    // 先删记录再吊销密钥：中途失败时最多留下一个无人引用的密钥，而不是一个密钥已失效的模型。
                    await repo.DeleteProviderAsync(id, ct).ConfigureAwait(false);

                    // 挂在供应商下的模型与同供应商其他模型共用密钥，只有独立模型才随删除吊销。
                    if (existing.OperatorId is null &&
                        !string.IsNullOrWhiteSpace(existing.SecretRef) &&
                        !(await repo.ListProvidersAsync(ct).ConfigureAwait(false)).Any(p => p.SecretRef == existing.SecretRef) &&
                        !(await repo.ListOperatorsAsync(ct).ConfigureAwait(false)).Any(o => o.SecretRef == existing.SecretRef))
                    {
                        await secretStore.RevokeAsync(existing.SecretRef, ct).ConfigureAwait(false);
                    }

                    await stdout.WriteLineAsync($"Deleted agent provider '{existing.Name}' ({id:D}).").ConfigureAwait(false);
                    return 0;
                }

            case "test":
                {
                    if (args.Count < 2 || !Guid.TryParse(args[1], out var id))
                    {
                        return await FailAsync(stderr, "Usage: isles agent providers test <provider-guid>").ConfigureAwait(false);
                    }

                    var provider = await repo.GetProviderAsync(id, ct).ConfigureAwait(false);
                    if (provider is null)
                    {
                        return await FailAsync(stderr, $"Provider '{id:D}' not found.").ConfigureAwait(false);
                    }

                    var llm = services.GetRequiredService<ILlmProvider>();
                    var (ok, msg) = await llm.TestConnectionAsync(provider, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(msg).ConfigureAwait(false);
                    return ok ? 0 : 1;
                }

            default:
                return await FailAsync(stderr, $"Unknown providers action '{action}'.").ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 读取新增模型所用的密钥：标准输入、环境变量与命令行参数只能选一种，已指定来源却没有内容时报错而不是保存为无密钥。
    /// </summary>
    /// <param name="args">参数列表。</param>
    /// <param name="stdin">标准输入。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>密钥（未指定来源时为 <see langword="null"/>）与错误说明。</returns>
    private static async Task<(string? ApiKey, string? Error)> ReadApiKeyAsync(
        List<string> args,
        TextReader stdin,
        TextWriter stderr,
        CancellationToken ct)
    {
        var inline = GetOptionValue(args, "--api-key");
        var variable = GetOptionValue(args, "--api-key-env");
        var fromStdin = args.Any(a => string.Equals(a, "--api-key-stdin", StringComparison.OrdinalIgnoreCase));
        var sources = (inline is null ? 0 : 1) + (variable is null ? 0 : 1) + (fromStdin ? 1 : 0);
        if (sources == 0)
        {
            return (null, null);
        }

        if (sources > 1)
        {
            return (null, "Use only one of --api-key-stdin, --api-key-env, or --api-key.");
        }

        if (fromStdin)
        {
            // 控制台读取会占住线程，放到线程池等待，按 Ctrl+C 才能立即退出。
            var line = await Task.Run(async () => await stdin.ReadLineAsync(ct).ConfigureAwait(false), ct).WaitAsync(ct).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(line)
                ? (null, "No API key was received on standard input.")
                : (line.Trim(), null);
        }

        if (variable is not null)
        {
            var value = Environment.GetEnvironmentVariable(variable.Trim());
            return string.IsNullOrWhiteSpace(value)
                ? (null, $"Environment variable '{variable.Trim()}' is not set or empty.")
                : (value.Trim(), null);
        }

        if (string.IsNullOrWhiteSpace(inline))
        {
            return (null, "Option '--api-key' must not be empty.");
        }

        await stderr.WriteLineAsync("Warning: a key passed with --api-key is visible in process lists and shell history. Prefer --api-key-stdin or --api-key-env.").ConfigureAwait(false);
        return (inline.Trim(), null);
    }

    /// <summary>
    /// 按 ID 或供应商名称查找模型；同一供应商下有多个模型时必须再用模型名限定，不替用户猜选。
    /// </summary>
    /// <param name="repo">Agent 仓储。</param>
    /// <param name="identifier">模型 ID 或供应商名称。</param>
    /// <param name="modelName">可选模型名。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>唯一命中的模型；未命中或有多个候选时为 <see langword="null"/> 并给出说明。</returns>
    private static async Task<(AgentProviderConfig? Model, string Error)> ResolveModelAsync(
        IAgentRepository repo,
        string identifier,
        string? modelName,
        CancellationToken ct)
    {
        var all = await repo.ListProvidersAsync(ct).ConfigureAwait(false);
        var matches = all
            .Where(p => Guid.TryParse(identifier, out var id)
                ? p.Id == id
                : string.Equals(p.Name, identifier.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(p => modelName is null || string.Equals(p.Model, modelName.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 1)
        {
            return (matches[0], string.Empty);
        }

        if (matches.Count == 0)
        {
            var modelText = modelName is null ? string.Empty : $" with model '{modelName}'";
            return (null, $"Agent provider '{identifier}'{modelText} not found. Run 'isles agent providers list' to see configured models.");
        }

        var candidates = string.Join(Environment.NewLine, matches.Select(p => $"  {p.Id:D}  {p.Name}  {p.Model}"));
        return (null, $"Provider '{identifier}' matches several models. Add --model <name>, or pass one of these ids as --provider:{Environment.NewLine}{candidates}");
    }

    /// <summary>处理 <c>isles agent skills &lt;list|add|delete&gt;</c>。</summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">参数。</param>
    /// <param name="jsonOutput">是否输出 JSON。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleSkillsAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var repo = services.GetRequiredService<IAgentRepository>();
        var action = args.Count > 0 ? args[0].ToLowerInvariant() : "list";
        switch (action)
        {
            case "list":
                var list = await repo.ListSkillsAsync(ct).ConfigureAwait(false);
                if (jsonOutput)
                {
                    await stdout.WriteLineAsync(JsonSerializer.Serialize(list, AgentCoreJsonContext.Default.IReadOnlyListAgentSkill)).ConfigureAwait(false);
                }
                else if (list.Count == 0)
                {
                    await stdout.WriteLineAsync("No agent skills saved.").ConfigureAwait(false);
                }
                else
                {
                    foreach (var s in list)
                    {
                        await stdout.WriteLineAsync($"{s.Id:D}  {s.Name} v{s.Version}  [{s.ApprovalPolicy}]  integrity={s.VerifyIntegrity()}").ConfigureAwait(false);
                    }
                }

                return 0;

            case "add":
                var name = GetOptionValue(args, "--name");
                var prompt = GetOptionValue(args, "--prompt");
                var domains = GetMultiOptionValues(args, "--allow-domain");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(prompt))
                {
                    return await FailAsync(stderr, "Usage: isles agent skills add --name <n> --prompt <text> [--allow-domain <d>]").ConfigureAwait(false);
                }

                _ = AllowedDomainSet.ParseStrict(domains);
                var now = DateTimeOffset.UtcNow;
                var saved = await repo.UpsertSkillAsync(
                    new AgentSkill(
                        Guid.NewGuid(),
                        name.Trim(),
                        "1.0.0",
                        "local-user",
                        "local-user",
                        prompt.Trim(),
                        domains,
                        "standard",
                        string.Empty,
                        null,
                        null,
                        now,
                        now),
                    ct).ConfigureAwait(false);
                if (jsonOutput)
                {
                    await stdout.WriteLineAsync(JsonSerializer.Serialize(saved, AgentCoreJsonContext.Default.AgentSkill)).ConfigureAwait(false);
                }
                else
                {
                    await stdout.WriteLineAsync($"Saved skill '{saved.Name}' ({saved.Id:D}).").ConfigureAwait(false);
                }

                return 0;

            case "delete":
                if (args.Count < 2 || !Guid.TryParse(args[1], out var sid))
                {
                    return await FailAsync(stderr, "Usage: isles agent skills delete <skill-guid>").ConfigureAwait(false);
                }

                var removed = await repo.DeleteSkillAsync(sid, ct).ConfigureAwait(false);
                await stdout.WriteLineAsync(removed ? $"Deleted skill '{sid:D}'." : $"Skill '{sid:D}' not found.").ConfigureAwait(false);
                return removed ? 0 : 1;

            default:
                return await FailAsync(stderr, $"Unknown skills action '{action}'.").ConfigureAwait(false);
        }
    }

    /// <summary>处理 <c>isles agent runs [list]</c>。</summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">参数。</param>
    /// <param name="jsonOutput">是否输出 JSON。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleRunsAsync(
        IServiceProvider services,
        IReadOnlyList<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        _ = args;
        _ = stderr;
        var repo = services.GetRequiredService<IAgentRepository>();
        var runs = await repo.ListRunsAsync(50, ct).ConfigureAwait(false);
        if (jsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(runs, AgentCoreJsonContext.Default.IReadOnlyListAgentRun)).ConfigureAwait(false);
        }
        else if (runs.Count == 0)
        {
            await stdout.WriteLineAsync("No agent runs recorded.").ConfigureAwait(false);
        }
        else
        {
            foreach (var r in runs)
            {
                await stdout.WriteLineAsync($"{r.Id:D}  [{r.Status}]  steps={r.CurrentStep}/{r.MaxSteps}  tokens={r.InputTokens + r.OutputTokens}  {r.Goal}").ConfigureAwait(false);
            }
        }

        return 0;
    }

    /// <summary>处理 <c>isles agent audit [--limit &lt;n&gt;]</c>，按时间顺序输出最近的动作审计记录。</summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">参数。</param>
    /// <param name="jsonOutput">是否输出 JSON。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleAuditAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var limit = CliApplication.ParseOptionalIntFlag(args, "--limit") ?? 50;
        if (limit < 1)
        {
            return await FailAsync(stderr, "Option '--limit' must be at least 1.").ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        var records = FileAgentAuditSink.ReadRecent(services.GetRequiredService<AppPaths>(), limit);
        if (jsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(records, AgentCoreJsonContext.Default.IReadOnlyListAgentAuditRecord)).ConfigureAwait(false);
        }
        else if (records.Count == 0)
        {
            await stdout.WriteLineAsync("No audit records.").ConfigureAwait(false);
        }
        else
        {
            foreach (var r in records)
            {
                var profile = r.ProfileId is { } profileId ? profileId.ToString("D") : "-";
                var outcome = r.ErrorCode is null ? r.Outcome : $"{r.Outcome}:{r.ErrorCode}";
                var time = r.TimestampUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                await stdout.WriteLineAsync($"{time}  {r.Audience}  {r.ToolName}  [{outcome}]  profile={profile}  {r.RedactedDetail}").ConfigureAwait(false);
            }
        }

        return 0;
    }

    /// <summary>处理 <c>isles agent run</c>（通过活跃宿主 API 在宿主真实 Runtime 与真实 Relay Kill Switch 上执行，或显式 <c>--standalone</c> 持锁启动真实受控会话）。</summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">参数。</param>
    /// <param name="jsonOutput">是否输出 JSON。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleRunAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var profileArg = GetOptionValue(args, "--profile");
        var providerArg = GetOptionValue(args, "--provider");
        var goal = GetOptionValue(args, "--goal");
        var allowDomains = GetMultiOptionValues(args, "--allow-domain");
        var allowPublic = args.Any(a => string.Equals(a, "--allow-any-public", StringComparison.OrdinalIgnoreCase));
        var standalone = args.Any(a => string.Equals(a, "--standalone", StringComparison.OrdinalIgnoreCase));
        var autoLaunch = args.Any(a => string.Equals(a, "--auto-launch", StringComparison.OrdinalIgnoreCase));
        var headless = args.Any(a => string.Equals(a, "--headless", StringComparison.OrdinalIgnoreCase));
        var enableSidePanel = args.Any(a => string.Equals(a, "--sidepanel", StringComparison.OrdinalIgnoreCase));
        var maxSteps = CliApplication.ParseOptionalIntFlag(args, "--max-steps");

        if (string.IsNullOrWhiteSpace(profileArg) || string.IsNullOrWhiteSpace(providerArg) || string.IsNullOrWhiteSpace(goal))
        {
            return await FailAsync(stderr, "Usage: isles agent run --profile <id|name> --provider <id|name> [--model <m>] --goal <text> [--allow-domain <d> | --allow-any-public] [--max-steps <n>] [--auto-launch] [--headless] [--sidepanel] [--standalone]").ConfigureAwait(false);
        }

        var paths = services.GetRequiredService<AppPaths>();
        var liveDiscovery = AutomationDiscoveryStore.TryReadLive(paths.AutomationDiscoveryPath);
        var repo = services.GetRequiredService<IAgentRepository>();
        var (provider, providerError) = await ResolveModelAsync(repo, providerArg, GetOptionValue(args, "--model"), ct).ConfigureAwait(false);
        if (provider is null)
        {
            return await FailAsync(stderr, providerError).ConfigureAwait(false);
        }

        var profiles = await services.GetRequiredService<IProfileRepository>().ListAsync(ct).ConfigureAwait(false);
        var profile = CliApplication.MatchProfileIdentifier(profiles, profileArg);
        var allowedSet = allowPublic
            ? AllowedDomainSet.AllowAnyPublicDomain
            : allowDomains.Count > 0
                ? AllowedDomainSet.ParseStrict(allowDomains)
                : AllowedDomainSet.DenyAll;

        // 路径 1：发现活跃宿主时，必须完全委托宿主进程通过唯一 BrowserToolRuntime、共享租约与真实 AgentRelayKillSwitch 执行，
        // 严禁在 CLI 本地伪造 CapabilityAuthority、Runtime 或替代 Kill Switch 直连宿主 CDP。
        if (liveDiscovery is not null)
        {
            // 侧边栏只由桌面端提供，交给无界面宿主只会被忽略。
            if (enableSidePanel && !string.Equals(liveDiscovery.Mode, "desktop", StringComparison.OrdinalIgnoreCase))
            {
                return await FailAsync(stderr, "--sidepanel needs Isles Browser Desktop, but the running host was started without a desktop window ('isles serve').").ConfigureAwait(false);
            }

            using var apiClient = new AutomationApiClient(liveDiscovery, allowInteractiveAdminCapabilities: false);
            var finished = await apiClient.RunAgentAsync(
                new AutomationApiModels.AgentRunApiRequest
                {
                    ProfileId = profile.Id,
                    ProviderId = provider.Id,
                    Goal = goal.Trim(),
                    AllowedDomains = allowDomains,
                    AllowAnyPublic = allowPublic,
                    MaxSteps = maxSteps,
                    AutoLaunchIfStopped = autoLaunch,
                    Headless = headless,
                    EnableSidePanel = enableSidePanel,
                },
                ct).ConfigureAwait(false);

            await WriteRunOutputAsync(finished, jsonOutput, stdout).ConfigureAwait(false);
            return finished.Status == AgentRunStatus.Completed ? 0 : 1;
        }

        // 路径 2：无活跃发现宿主时，若另一宿主正持锁或未显式声明 --standalone 一律 fail-closed。
        var locked = WorkspaceHostLockManager.TryReadActiveRecord(paths.LocksDirectory);
        if (locked is not null)
        {
            return await FailAsync(stderr, $"Fail-closed: another host (owner={locked.OwnerId}, PID {locked.ProcessId}) already owns workspace-host.lock.").ConfigureAwait(false);
        }

        if (!standalone)
        {
            return await FailAsync(stderr, "Fail-closed: no live Isles Browser host was discovered. Start Desktop/daemon or pass --standalone explicitly.").ConfigureAwait(false);
        }

        if (enableSidePanel && services.GetService<ISidePanelSessionProvisioner>() is null)
        {
            return await FailAsync(stderr, "--sidepanel needs Isles Browser Desktop and is not available with --standalone.").ConfigureAwait(false);
        }

        // 显式 --standalone：原子独占获取 workspace-host.lock，启动真实 AgentControlled 会话与真实 AgentEgressRelay，并在退出时完整回收。
        using var hostLock = WorkspaceHostLockManager.TryAcquire(
            paths.LocksDirectory,
            WorkspaceHostMode.ExplicitStandalone,
            ownerId: "cli-agent-standalone",
            publishesDiscovery: false,
            out var lockFileError);
        if (hostLock is null)
        {
            return await FailAsync(
                stderr,
                lockFileError is null
                    ? "Fail-closed: unable to acquire workspace-host.lock; another host is starting or active."
                    : $"Cannot use the workspace-host.lock file: {lockFileError.Message}").ConfigureAwait(false);
        }

        try
        {
            await AgentRunMaintenance.RunAsync(repo, services.GetRequiredService<IAgentArtifactStore>(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            await stderr.WriteLineAsync($"Warning: could not clean up earlier agent runs: {ex.Message}").ConfigureAwait(false);
        }

        var settings = await services.GetRequiredService<ISettingsStore>().LoadAsync(ct).ConfigureAwait(false);
        var kernel = services.GetRequiredService<IKernelLocator>().Locate(settings.KernelPath);
        if (kernel is null)
        {
            hostLock.TryBeginDrain();
            return await FailAsync(stderr, "No valid Chromium kernel detected for --standalone Agent run.").ConfigureAwait(false);
        }

        var launcher = services.GetRequiredService<IProfileLauncher>();
        var killSwitchRegistry = services.GetRequiredService<AgentRelayKillSwitchRegistry>();
        Guid? launchedSessionId = null;

        try
        {
            var launchRes = await launcher.LaunchAsync(
                profile,
                kernel,
                settings,
                new ProfileLaunchOptions(
                    EnableRemoteDebugging: true,
                    Headless: headless,
                    AgentControlled: true,
                    AgentAllowedDomains: allowedSet,
                    EnableAgentSidePanel: enableSidePanel),
                ct).ConfigureAwait(false);

            if (!launchRes.Succeeded || launchRes.Session is null)
            {
                return await FailAsync(stderr, launchRes.ErrorMessage ?? "Failed to launch standalone Agent-controlled browser session.").ConfigureAwait(false);
            }

            var session = launchRes.Session;
            launchedSessionId = session.SessionId == Guid.Empty ? null : session.SessionId;
            if (string.IsNullOrWhiteSpace(session.CdpWebSocketUrl) ||
                !session.IsAgentControlled ||
                string.IsNullOrWhiteSpace(session.RelayIdentity))
            {
                return await FailAsync(stderr, "Fail-closed: standalone launch did not produce a valid Agent-controlled session with Relay Kill Switch.").ConfigureAwait(false);
            }

            var realKillSwitch = killSwitchRegistry.TryGetByRelayIdentity(session.RelayIdentity);
            if (realKillSwitch is null)
            {
                return await FailAsync(stderr, $"Fail-closed: real AgentRelayKillSwitch '{session.RelayIdentity}' was not registered by standalone launcher.").ConfigureAwait(false);
            }

            var hostNonce = hostLock.Record.InstanceNonce;
            var ownerId = hostLock.Record.OwnerId;

            using var authority = new HmacAgentCapabilityAuthority(hostNonce, ownerId);
            var leases = services.GetRequiredService<IProfileActionLeaseCoordinator>();
            var approvals = services.GetRequiredService<IApprovalGrantStore>();
            var riskPolicy = services.GetRequiredService<RiskPolicyTable>();
            var audit = services.GetRequiredService<IAgentAuditSink>();
            var runtime = new BrowserToolRuntime(authority, leases, approvals, riskPolicy, audit, killSwitchRegistry: killSwitchRegistry);
            var orchestrator = new AgentOrchestrator(
                services.GetRequiredService<ILlmProvider>(),
                runtime,
                leases,
                approvals,
                repo,
                services.GetRequiredService<IAgentArtifactStore>());
            orchestrator.RegisterKillSwitch(realKillSwitch);

            using var capability = new AgentRunCapability(authority, session);
            var hubFactory = services.GetService<Func<AgentRelayKillSwitch, ICdpSessionHub>>() ?? (ks => new CdpSessionHub(ks));
            await using var hub = hubFactory(realKillSwitch);
            await hub.ConnectAsync(session.CdpWebSocketUrl, ct).ConfigureAwait(false);

            var finished = await orchestrator.RunAsync(
                new AgentRunRequest(
                    profile.Id,
                    session.SessionId.ToString("D"),
                    session.SessionGeneration,
                    session.RelayIdentity,
                    IsAgentControlledSession: true,
                    provider,
                    goal.Trim(),
                    allowedSet,
                    capability.Token,
                    AgentCapabilityAudience.AgentRuntime,
                    capability.ConnectionNonce,
                    MaxSteps: maxSteps,
                    OwnerId: ownerId,
                    Unattended: true),
                hub,
                evt =>
                {
                    if (!jsonOutput && evt.Kind == "step" && evt.Step is not null)
                    {
                        stdout.WriteLine($"[Step {evt.StepIndex}] {evt.Step.ToolName} ({evt.Step.ApprovalState})");
                    }
                },
                ct).ConfigureAwait(false);

            await WriteRunOutputAsync(finished, jsonOutput, stdout).ConfigureAwait(false);
            return finished.Status == AgentRunStatus.Completed ? 0 : 1;
        }
        finally
        {
            hostLock.TryBeginDrain();
            using var stopCts = new CancellationTokenSource(CliServices.BrowserStopTimeout);
            try
            {
                await launcher.StopWithOutcomeAsync(profile.Id, launchedSessionId, stopCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    /// <summary>输出单次 Agent 任务结果。</summary>
    /// <param name="finished">完成的运行记录。</param>
    /// <param name="jsonOutput">是否 JSON 输出。</param>
    /// <param name="stdout">标准输出流。</param>
    /// <returns>异步任务。</returns>
    private static async Task WriteRunOutputAsync(AgentRun finished, bool jsonOutput, TextWriter stdout)
    {
        if (jsonOutput)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(finished, AgentCoreJsonContext.Default.AgentRun)).ConfigureAwait(false);
        }
        else
        {
            await stdout.WriteLineAsync($"Run {finished.Id:D}: {finished.Status} - {finished.FinalSummary ?? finished.LastError}").ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 处理 <c>isles agent batch</c>（委托活跃宿主执行 Phase 4 受限 <c>depth=1</c> Coordinator → Per-Profile Worker 并行任务并导出结构化报告）。
    /// </summary>
    /// <param name="services">服务容器。</param>
    /// <param name="args">参数列表。</param>
    /// <param name="jsonOutput">是否输出 JSON。</param>
    /// <param name="stdout">标准输出。</param>
    /// <param name="stderr">标准错误。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>退出码。</returns>
    private static async Task<int> HandleBatchAsync(
        IServiceProvider services,
        List<string> args,
        bool jsonOutput,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var profilesRaw = GetOptionValue(args, "--profiles");
        var providerArg = GetOptionValue(args, "--provider");
        var goal = GetOptionValue(args, "--goal");
        var concurrency = CliApplication.ParseOptionalIntFlag(args, "--concurrency") ?? 2;
        var maxSteps = CliApplication.ParseOptionalIntFlag(args, "--max-steps");
        var exportFormat = (GetOptionValue(args, "--export-format") ?? (jsonOutput ? "json" : "md")).Trim().ToLowerInvariant();
        var allowDomains = GetMultiOptionValues(args, "--allow-domain");
        var allowPublic = args.Any(a => string.Equals(a, "--allow-any-public", StringComparison.OrdinalIgnoreCase));
        var autoLaunch = args.Any(a => string.Equals(a, "--auto-launch", StringComparison.OrdinalIgnoreCase));
        var headless = args.Any(a => string.Equals(a, "--headless", StringComparison.OrdinalIgnoreCase));

        if (string.IsNullOrWhiteSpace(profilesRaw) || string.IsNullOrWhiteSpace(providerArg) || string.IsNullOrWhiteSpace(goal))
        {
            return await FailAsync(stderr, "Usage: isles agent batch --profiles <id1,id2,...> --provider <id|name> [--model <m>] --goal <text> [--concurrency 2] [--max-steps <n>] [--auto-launch] [--headless] [--export-format json|csv|md] [--allow-domain <d> | --allow-any-public]").ConfigureAwait(false);
        }

        var paths = services.GetRequiredService<AppPaths>();
        var liveDiscovery = AutomationDiscoveryStore.TryReadLive(paths.AutomationDiscoveryPath);
        if (liveDiscovery is null)
        {
            return await FailAsync(stderr, "Fail-closed: no live Isles Browser host discovered for multi-profile Agent batch execution.").ConfigureAwait(false);
        }

        var repo = services.GetRequiredService<IAgentRepository>();
        var (provider, providerError) = await ResolveModelAsync(repo, providerArg, GetOptionValue(args, "--model"), ct).ConfigureAwait(false);
        if (provider is null)
        {
            return await FailAsync(stderr, providerError).ConfigureAwait(false);
        }

        var allProfiles = await services.GetRequiredService<IProfileRepository>().ListAsync(ct).ConfigureAwait(false);
        var targetProfileIds = profilesRaw
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(id => CliApplication.MatchProfileIdentifier(allProfiles, id).Id)
            .Distinct()
            .ToList();

        if (!allowPublic && allowDomains.Count > 0)
        {
            _ = AllowedDomainSet.ParseStrict(allowDomains);
        }

        using var apiClient = new AutomationApiClient(liveDiscovery, allowInteractiveAdminCapabilities: false);
        var report = await apiClient.RunAgentBatchAsync(
            new AutomationApiModels.AgentBatchApiRequest
            {
                ProfileIds = targetProfileIds,
                ProviderId = provider.Id,
                Goal = goal.Trim(),
                AllowedDomains = allowDomains,
                AllowAnyPublic = allowPublic,
                MaxConcurrency = concurrency,
                MaxSteps = maxSteps,
                AutoLaunchIfStopped = autoLaunch,
                Headless = headless,
            },
            ct).ConfigureAwait(false);

        var output = exportFormat switch
        {
            "json" => report.ToJson(),
            "csv" => report.ToCsv(),
            _ => report.ToMarkdown(),
        };
        await stdout.WriteLineAsync(output).ConfigureAwait(false);
        return report.FailedCount == 0 ? 0 : 1;
    }

    /// <summary>提取命令行选项值。</summary>
    /// <param name="args">参数列表。</param>
    /// <param name="flag">选项名。</param>
    /// <returns>值或 <see langword="null"/>。</returns>
    private static string? GetOptionValue(List<string> args, string flag)
    {
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    /// <summary>提取可重复出现的命令行选项值列表。</summary>
    /// <param name="args">参数列表。</param>
    /// <param name="flag">选项名。</param>
    /// <returns>值列表。</returns>
    private static List<string> GetMultiOptionValues(List<string> args, string flag)
    {
        var list = new List<string>();
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                list.Add(args[i + 1].Trim());
            }
        }

        return list;
    }

    /// <summary>写入标准错误并返回退出码 1。</summary>
    /// <param name="stderr">标准错误流。</param>
    /// <param name="message">错误信息。</param>
    /// <returns>退出码 1。</returns>
    private static async Task<int> FailAsync(TextWriter stderr, string message)
    {
        await stderr.WriteLineAsync($"Error: {message}").ConfigureAwait(false);
        return 1;
    }
}
