namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 桌面端 AI 模型供应商预设目录（2026 最新官方 OpenAI 兼容接口地址与推荐模型清单，不包含任何密钥）。
/// </summary>
/// <param name="Id">供应商唯一标识。</param>
/// <param name="DisplayName">供应商中文/通用显示名称。</param>
/// <param name="DisplayNameEn">供应商英文显示名称。</param>
/// <param name="Category">分类标签键（<c>cn</c>、<c>global</c>、<c>gateway</c>、<c>local</c>、<c>custom</c>）。</param>
/// <param name="BaseUrl">官方 OpenAI 兼容基础 API 地址。</param>
/// <param name="DefaultModel">默认预选模型标识。</param>
/// <param name="RequiresApiKey">是否通常需要 API Key（本地 Ollama 可留空）。</param>
/// <param name="Models">该供应商当前最新官方推荐模型清单。</param>
public sealed record AgentProviderPreset(
    string Id,
    string DisplayName,
    string DisplayNameEn,
    string Category,
    string BaseUrl,
    string DefaultModel,
    bool RequiresApiKey,
    IReadOnlyList<AgentModelCatalogItem> Models)
{
    /// <summary>
    /// 2026 最新内置主流 AI 供应商及官方模型目录（均原生支持 OpenAI 兼容 <c>/chat/completions</c> 接口）。
    /// </summary>
    public static IReadOnlyList<AgentProviderPreset> BuiltIn { get; } =
    [
        new(
            "deepseek",
            "DeepSeek",
            "DeepSeek",
            "cn",
            "https://api.deepseek.com/v1",
            "deepseek-flash",
            true,
            [
                new("deepseek-flash", "DeepSeek-V4.1-Flash", "1M · 高速多模态", "1M · Fast Vision"),
                new("deepseek-v4-pro", "DeepSeek-V4-Pro", "1M · 旗舰 Agent 推理", "1M · Flagship Agent"),
            ]),
        new(
            "openai",
            "OpenAI",
            "OpenAI",
            "global",
            "https://api.openai.com/v1",
            "gpt-6.2-sol",
            true,
            [
                new("gpt-6.3-astra", "GPT-6.3 Astra", "旗舰推理与编码", "Flagship Reasoning"),
                new("gpt-6.2-sol", "GPT-6.2 Sol", "均衡 Agent 首选", "Balanced Agentic"),
                new("gpt-6.1-terra", "GPT-6.1 Terra", "高速视觉执行", "Fast Vision"),
                new("gpt-6-luna", "GPT-6 Luna", "高吞吐轻量", "High Volume"),
            ]),
        new(
            "gemini",
            "Google Gemini",
            "Google Gemini",
            "global",
            "https://generativelanguage.googleapis.com/v1beta/openai",
            "gemini-3.8-flash",
            true,
            [
                new("gemini-4-neon", "Gemini 4 Neon", "旗舰多模态", "Flagship Multimodal"),
                new("gemini-4-carbon", "Gemini 4 Carbon", "深度推理", "Heavy Reasoning"),
                new("gemini-3.8-flash", "Gemini 3.8 Flash", "高速均衡", "Fast Balanced"),
                new("gemini-3.5-flash-lite", "Gemini 3.5 Flash-Lite", "极速低成本", "Ultra Low Cost"),
            ]),
        new(
            "openrouter",
            "OpenRouter（聚合 Claude 5 / GPT-6）",
            "OpenRouter (Claude 5 / GPT-6)",
            "gateway",
            "https://openrouter.ai/api/v1",
            "anthropic/claude-sonnet-5-6",
            true,
            [
                new("anthropic/claude-sonnet-5-6", "Claude Sonnet 5.6", "Agent 均衡主力", "Balanced Agent"),
                new("anthropic/claude-opus-5-6", "Claude Opus 5.6", "旗舰复杂任务", "Flagship Complex"),
                new("anthropic/claude-haiku-5-5", "Claude Haiku 5.5", "高并发极速", "High Speed"),
                new("openai/gpt-6.3-astra", "GPT-6.3 Astra", "OpenAI 旗舰", "OpenAI Flagship"),
                new("google/gemini-4-neon", "Gemini 4 Neon", "Google 旗舰", "Google Flagship"),
                new("deepseek/deepseek-flash", "DeepSeek-V4.1-Flash", "高性价比", "Cost Efficient"),
                new("xai/grok-4.7", "Grok 4.7", "xAI 旗舰", "xAI Flagship"),
                new("minimax/minimax-m4", "MiniMax-M4", "1M 多模态", "1M Multimodal"),
            ]),
        new(
            "dashscope",
            "阿里云百炼（通义千问 Qwen）",
            "Alibaba DashScope (Qwen)",
            "cn",
            "https://dashscope.aliyuncs.com/compatible-mode/v1",
            "qwen3.8-plus",
            true,
            [
                new("qwen4-max", "Qwen4-Max", "旗舰推理", "Flagship"),
                new("qwen3.8-max", "Qwen3.8-Max", "高性能主力", "High Performance"),
                new("qwen3.8-plus", "Qwen3.8-Plus", "均衡推荐", "Balanced"),
                new("qwen3.8-flash", "Qwen3.8-Flash", "高速低价", "Fast Economy"),
            ]),
        new(
            "zhipu",
            "智谱 AI（GLM）",
            "Zhipu AI (GLM)",
            "cn",
            "https://open.bigmodel.cn/api/paas/v4",
            "glm-5.4",
            true,
            [
                new("glm-5.4", "GLM-5.4", "最新旗舰", "Latest Flagship"),
                new("glm-5.3", "GLM-5.3", "通用稳定", "General Stable"),
                new("glm-5.3-flash", "GLM-5.3-Flash", "高速轻量", "Fast"),
            ]),
        new(
            "moonshot",
            "月之暗面（Kimi）",
            "Moonshot AI (Kimi)",
            "cn",
            "https://api.moonshot.ai/v1",
            "kimi-k3.1-pro",
            true,
            [
                new("kimi-k3.1-pro", "Kimi K3.1 Pro", "长上下文旗舰", "Long-Context Flagship"),
                new("kimi-k3.1-pro-highspeed", "Kimi K3.1 Pro Highspeed", "极速推理", "Highspeed"),
                new("k3.2-flash", "Kimi K3.2 Flash", "高效轻量", "Fast"),
            ]),
        new(
            "volcengine",
            "火山引擎（豆包 Doubao）",
            "Volcengine Ark (Doubao)",
            "cn",
            "https://ark.cn-beijing.volces.com/api/v3",
            "doubao-seed-2-1-pro-260915",
            true,
            [
                new("doubao-seed-2-1-pro-260915", "Doubao-Seed-2.1-Pro", "旗舰推理", "Flagship"),
                new("doubao-seed-evolving", "Doubao-Seed-Evolving", "持续进化版", "Continuous"),
                new("doubao-seed-2-1-lite-260915", "Doubao-Seed-2.1-Lite", "轻量高速", "Lite Fast"),
            ]),
        new(
            "xai",
            "xAI（Grok）",
            "xAI (Grok)",
            "global",
            "https://api.x.ai/v1",
            "grok-4.7",
            true,
            [
                new("grok-4.7", "Grok 4.7", "旗舰编码与 Agent", "Flagship Agent"),
                new("grok-4.6", "Grok 4.6", "稳定通用", "General"),
            ]),
        new(
            "minimax",
            "MiniMax",
            "MiniMax",
            "cn",
            "https://api.minimax.io/v1",
            "MiniMax-M4",
            true,
            [
                new("MiniMax-M4", "MiniMax-M4", "1M 多模态旗舰", "1M Multimodal"),
                new("MiniMax-M4-Highspeed", "MiniMax-M4-Highspeed", "极速版", "Highspeed"),
                new("MiniMax-M3.1-Flash", "MiniMax-M3.1-Flash", "高性价比", "Fast"),
            ]),
        new(
            "siliconflow",
            "硅基流动（SiliconFlow）",
            "SiliconFlow",
            "gateway",
            "https://api.siliconflow.cn/v1",
            "deepseek-ai/DeepSeek-V4.1-Flash",
            true,
            [
                new("deepseek-ai/DeepSeek-V4.1-Flash", "DeepSeek-V4.1-Flash", "高速托管", "Hosted Fast"),
                new("deepseek-ai/DeepSeek-V4-Pro", "DeepSeek-V4-Pro", "旗舰推理托管", "Hosted Pro"),
                new("Qwen/Qwen3.8-Max", "Qwen3.8-Max", "千问托管", "Hosted Qwen"),
            ]),
        new(
            "ollama",
            "Ollama（本地私有模型）",
            "Ollama (Local)",
            "local",
            "http://127.0.0.1:11434/v1",
            "qwen3.8:14b",
            false,
            [
                new("qwen3.8:14b", "Qwen 3.8 14B", "本地中文推荐", "Local Recommended"),
                new("deepseek-v4:16b", "DeepSeek V4 16B", "本地推理", "Local Reasoning"),
                new("gemma4:12b", "Gemma 4 12B", "本地均衡", "Local Balanced"),
                new("llama4:8b", "Llama 4 8B", "轻量本地", "Local Light"),
            ]),
        new(
            "custom",
            "自定义 OpenAI 兼容供应商",
            "Custom OpenAI-Compatible",
            "custom",
            string.Empty,
            string.Empty,
            true,
            []),
    ];

    /// <summary>按语言获取供应商显示名称。</summary>
    /// <param name="locale">界面语言代码。</param>
    /// <returns>本地化名称。</returns>
    public string GetLocalizedName(string locale) =>
        locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? DisplayName : DisplayNameEn;

    /// <summary>根据预设 ID 查找供应商；未命中时返回首个内置供应商。</summary>
    /// <param name="presetId">预设 ID。</param>
    /// <returns>匹配的预设对象。</returns>
    public static AgentProviderPreset FindOrDefault(string? presetId) =>
        BuiltIn.FirstOrDefault(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase)) ?? BuiltIn[0];

    /// <summary>按接口地址匹配内置供应商（忽略大小写与末尾斜杠）；自定义端点返回 <see langword="null"/>。</summary>
    /// <param name="baseUrl">接口基础地址。</param>
    /// <returns>匹配的预设对象或 <see langword="null"/>。</returns>
    public static AgentProviderPreset? FindByBaseUrl(string? baseUrl) =>
        string.IsNullOrWhiteSpace(baseUrl)
            ? null
            : BuiltIn.FirstOrDefault(p => string.Equals(p.BaseUrl.TrimEnd('/'), baseUrl.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
}
