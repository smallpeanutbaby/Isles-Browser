namespace IslesBrowser.Core.Agent;

/// <summary>
/// 版本化浏览器工具能力清单（<c>ToolManifest v1</c>），将 Agent 可见的安全类型化原语与 Tier 3 管理员专属能力物理分离。
/// </summary>
public static class AgentToolManifest
{
    /// <summary>
    /// 当前工具清单版本号（写入能力令牌与 MCP 能力协商声明）。
    /// </summary>
    public const string CurrentVersion = "1.0";

    private static readonly Dictionary<string, AgentToolDefinition> ToolMap = CreateToolMap();

    /// <summary>
    /// 获取清单中登记的全部工具定义（含 Tier 0–3）。
    /// </summary>
    public static IReadOnlyCollection<AgentToolDefinition> AllTools => ToolMap.Values;

    /// <summary>
    /// 获取允许暴露给 Agent 模型与默认安全 MCP 会话的类型化工具子集（严格仅含 Tier 0–2，绝不含 raw CDP / eval / Cookie / 任意路径写入）。
    /// </summary>
    public static IReadOnlyList<AgentToolDefinition> AgentExposedTools { get; } =
        ToolMap.Values.Where(static t => t.IsAgentExposed && t.Tier <= AgentToolTier.Tier2ApprovalRequired).ToArray();

    /// <summary>
    /// 获取仅限显式管理员能力令牌授权后使用的 Tier 3 专属原语列表。
    /// </summary>
    public static IReadOnlyList<AgentToolDefinition> AdminOnlyTools { get; } =
        ToolMap.Values.Where(static t => !t.IsAgentExposed || t.Tier == AgentToolTier.Tier3AdminOnly).ToArray();

    /// <summary>
    /// 按规范名称查找工具定义（忽略大小写）。
    /// </summary>
    /// <param name="toolName">工具名称。</param>
    /// <param name="definition">查找到的工具定义。</param>
    /// <returns>命中清单返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    public static bool TryGet(string? toolName, out AgentToolDefinition? definition)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            definition = null;
            return false;
        }

        return ToolMap.TryGetValue(toolName.Trim(), out definition);
    }

    /// <summary>
    /// 判断指定工具是否允许在给定的最高安全级别与 Agent 模式下执行。
    /// </summary>
    /// <param name="toolName">工具名称。</param>
    /// <param name="maxTier">调用方持有的最高能力级别。</param>
    /// <param name="agentMode">是否处于受限 Agent 模型调用模式（该模式下物理禁止 Tier 3）。</param>
    /// <returns>允许返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    public static bool IsAllowed(string? toolName, AgentToolTier maxTier, bool agentMode)
    {
        if (!TryGet(toolName, out var def) || def is null)
        {
            return false;
        }

        if (agentMode && (!def.IsAgentExposed || def.Tier >= AgentToolTier.Tier3AdminOnly))
        {
            return false;
        }

        return def.Tier <= maxTier;
    }

    /// <summary>
    /// 构建静态不可变工具注册表。
    /// </summary>
    /// <returns>按名称索引的工具字典。</returns>
    private static Dictionary<string, AgentToolDefinition> CreateToolMap()
    {
        AgentToolDefinition[] items =
        [
            // Tier 0：只读感知（受控脱敏）
            new("observe_page", AgentToolTier.Tier0ReadOnly, "Capture a sanitized semantic page snapshot with documentEpoch and element refs.", true, false, false),
            new("extract_text", AgentToolTier.Tier0ReadOnly, "Extract sanitized visible text from the active page or a referenced element.", true, false, false),
            new("list_tabs", AgentToolTier.Tier0ReadOnly, "List open page targets in the bound browser session.", true, false, false),
            new("capture_screenshot", AgentToolTier.Tier0ReadOnly, "Capture a screenshot into the sandboxed run artifact directory.", true, false, false),

            // Tier 1：常规页面交互（命中策略表自动升至 Tier 2）
            new("navigate", AgentToolTier.Tier1Interaction, "Navigate the active tab to a policy-validated HTTP(S) URL.", true, true, true),
            new("click", AgentToolTier.Tier1Interaction, "Click an interactive element identified by a fresh g<epoch>:e<n> ref.", true, true, true),
            new("double_click", AgentToolTier.Tier1Interaction, "Double-click an interactive element identified by a fresh ref.", true, true, true),
            new("hover", AgentToolTier.Tier1Interaction, "Move pointer over an interactive element identified by a fresh ref.", true, true, false),
            new("type", AgentToolTier.Tier1Interaction, "Type text into an editable element identified by a fresh ref.", true, true, false),
            new("select_option", AgentToolTier.Tier1Interaction, "Select an option on a combobox/select element identified by a fresh ref.", true, true, true),
            new("press_key", AgentToolTier.Tier1Interaction, "Press one key on the focused element, for example Enter, Tab, Escape or ArrowDown.", true, true, true),
            new("scroll", AgentToolTier.Tier1Interaction, "Scroll the page by a number of pixels.", true, true, false),
            new("wait_for", AgentToolTier.Tier1Interaction, "Wait until the given text appears on the page, or for a fixed time when no text is given.", true, false, false),
            new("switch_tab", AgentToolTier.Tier1Interaction, "Switch active focus to another page target in the same session.", true, true, false),
            new("new_tab", AgentToolTier.Tier1Interaction, "Open a new tab inside the same isolated session.", true, true, true),
            new("close_tab", AgentToolTier.Tier1Interaction, "Close a specific tab in the same isolated session.", true, true, false),
            new("go_back", AgentToolTier.Tier1Interaction, "Navigate back in the active tab history.", true, true, true),
            new("reload", AgentToolTier.Tier1Interaction, "Reload the active tab.", true, true, true),

            // Tier 2：默认高危需人工审批
            new("handle_dialog", AgentToolTier.Tier2ApprovalRequired, "Accept or dismiss a pending native JavaScript alert/confirm/prompt dialog.", true, true, true),
            new("submit_form", AgentToolTier.Tier2ApprovalRequired, "Submit a form, identified by a fresh ref to its submit button or to one of its input fields.", true, true, true),

            // Tier 3：管理员专属（严禁进入模型工具清单）
            new("raw_cdp", AgentToolTier.Tier3AdminOnly, "Execute an arbitrary raw CDP command (admin capability required; never exposed to models).", false, true, false),
            new("eval_js", AgentToolTier.Tier3AdminOnly, "Evaluate arbitrary JavaScript in the page context (admin capability required; never exposed to models).", false, true, false),
            new("cookies_export", AgentToolTier.Tier3AdminOnly, "Export browser cookies from a running session (admin capability required; never exposed to models).", false, true, false),
            new("cookies_import", AgentToolTier.Tier3AdminOnly, "Import browser cookies into a running session (admin capability required; never exposed to models).", false, true, false),
            new("custom_path_export", AgentToolTier.Tier3AdminOnly, "Write artifacts to a caller-supplied host filesystem path (admin capability required; never exposed to models).", false, false, false),
        ];

        var map = new Dictionary<string, AgentToolDefinition>(items.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            map.Add(item.Name, item);
        }

        return map;
    }
}
