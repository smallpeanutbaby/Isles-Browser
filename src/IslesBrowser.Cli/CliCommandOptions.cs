namespace IslesBrowser.Cli;

/// <summary>
/// 登记每个 <c>isles</c> 命令接受的选项，并在执行前拒绝拼写错误的选项与漏写的选项值。
/// </summary>
internal static class CliCommandOptions
{
    private static readonly Dictionary<string, (string[] ValueFlags, string[] Switches)> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        ["diagnose"] = ([], []),
        ["serve"] = (["--port"], []),
        ["mcp"] = ([], ["--allow-admin-tools", "--require-host"]),
        ["profiles list"] = ([], []),
        ["profiles create"] = (["--group", "--notes", "--proxy", "--extension"], []),
        ["profiles clone"] = (["--name"], ["--no-proxy"]),
        ["profiles delete"] = ([], []),
        ["proxies list"] = ([], []),
        ["proxies import"] = (["--in"], []),
        ["proxies check"] = (["--lookup-url", "--concurrency"], []),
        ["templates list"] = ([], []),
        ["templates create"] = (["--desc", "--group", "--from-profile", "--extension"], []),
        ["templates delete"] = ([], []),
        ["launch"] = (["--url", "--cdp-port", "--extension"], ["--cdp", "--no-cdp", "--headless", "--wait"]),
        ["stop"] = ([], ["--all"]),
        ["sessions"] = ([], []),
        ["sessions arrange"] = (["--mode", "--cols"], []),
        ["sync status"] = ([], []),
        ["sync start"] = (["--jitter-min", "--jitter-max"], []),
        ["sync stop"] = ([], []),
        ["targets"] = ([], []),
        ["navigate"] = (["--target"], []),
        ["observe"] = (["--target", "--screenshot"], []),
        ["eval"] = (["--target"], []),
        ["screenshot"] = (["--out", "--target"], ["--full-page"]),
        ["cookies export"] = (["--out"], []),
        ["cookies import"] = (["--in"], []),
        ["run"] = (["--profile", "--artifacts", "--url", "--node"], ["--headless", "--keep-open"]),
        ["batch run"] = (
            ["--profiles", "--group", "--concurrency", "--url", "--node", "--report-out", "--markdown-out", "--artifacts"],
            ["--all", "--headless"]),
        ["agent providers"] = ([], []),
        ["agent providers add"] = (
            ["--name", "--base-url", "--model", "--api-key", "--api-key-env", "--llm-proxy", "--max-steps"],
            ["--api-key-stdin"]),
        ["agent skills"] = ([], []),
        ["agent skills add"] = (["--name", "--prompt", "--allow-domain"], []),
        ["agent runs"] = ([], []),
        ["agent audit"] = (["--limit"], []),
        ["agent run"] = (
            ["--profile", "--provider", "--model", "--goal", "--allow-domain", "--max-steps"],
            ["--allow-any-public", "--standalone", "--auto-launch", "--headless", "--sidepanel"]),
        ["agent batch"] = (
            ["--profiles", "--provider", "--model", "--goal", "--concurrency", "--max-steps", "--export-format", "--allow-domain"],
            ["--allow-any-public", "--auto-launch", "--headless"]),
    };

    /// <summary>
    /// 校验命令后的全部选项。
    /// </summary>
    /// <param name="commandArgs">去除全局选项后的命令与参数。</param>
    /// <returns>错误说明；全部有效或命令未登记（由命令处理函数报告）时返回 <see langword="null"/>。</returns>
    public static string? Validate(List<string> commandArgs)
    {
        // 子命令最深三级（如 agent providers add），优先匹配最具体的一级。
        for (var depth = Math.Min(3, commandArgs.Count); depth > 0; depth--)
        {
            var name = string.Join(' ', commandArgs.Take(depth)).ToLowerInvariant();
            if (Commands.TryGetValue(name, out var options))
            {
                return ValidateOptions(name, commandArgs, depth, options.ValueFlags, options.Switches);
            }
        }

        return null;
    }

    /// <summary>
    /// 判断指定选项是否带后续值。
    /// </summary>
    /// <param name="flag">选项名。</param>
    /// <returns>任一命令把它登记为带值选项时返回 <see langword="true"/>。</returns>
    public static bool IsValueFlag(string flag) =>
        Commands.Values.Any(options => Contains(options.ValueFlags, flag));

    /// <summary>
    /// 逐个校验单个命令的选项。
    /// </summary>
    /// <param name="name">命令全名。</param>
    /// <param name="args">命令与参数。</param>
    /// <param name="start">首个参数的下标。</param>
    /// <param name="valueFlags">带值选项。</param>
    /// <param name="switches">开关选项。</param>
    /// <returns>错误说明；全部有效时返回 <see langword="null"/>。</returns>
    private static string? ValidateOptions(string name, List<string> args, int start, string[] valueFlags, string[] switches)
    {
        for (var i = start; i < args.Count; i++)
        {
            var token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal) || Contains(switches, token))
            {
                continue;
            }

            if (!Contains(valueFlags, token))
            {
                return $"Unknown option '{token}' for 'isles {name}'. Run 'isles --help' for usage.";
            }

            // 紧跟着本命令的另一个选项说明漏写了值，否则那个选项会被当成值吞掉。
            if (i + 1 >= args.Count || Contains(valueFlags, args[i + 1]) || Contains(switches, args[i + 1]))
            {
                return $"Option '{token}' requires a value.";
            }

            i++;
        }

        return null;
    }

    /// <summary>
    /// 忽略大小写判断选项是否在列表中。
    /// </summary>
    /// <param name="flags">选项列表。</param>
    /// <param name="flag">待查选项。</param>
    /// <returns>存在返回 <see langword="true"/>。</returns>
    private static bool Contains(string[] flags, string flag) =>
        flags.Contains(flag, StringComparer.OrdinalIgnoreCase);
}
