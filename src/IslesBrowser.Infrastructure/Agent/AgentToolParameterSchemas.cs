using System.Collections.Frozen;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 各工具的参数说明（JSON Schema）。写明必填项与全部可用参数，模型才知道能传什么。
/// </summary>
internal static class AgentToolParameterSchemas
{
    private const string NoParameters = """{"type":"object","properties":{}}""";

    private const string ElementRef = """
        {"type":"object","properties":{"ref":{"type":"string","description":"Fresh element ref (e.g. g2:e5) from the latest page snapshot."}},"required":["ref"]}
        """;

    private const string TargetUrl = """
        {"type":"object","properties":{"url":{"type":"string","description":"Target http:// or https:// URL."}},"required":["url"]}
        """;

    private const string TabId = """
        {"type":"object","properties":{"targetId":{"type":"string","description":"Tab id returned by list_tabs."}},"required":["targetId"]}
        """;

    private static readonly FrozenDictionary<string, string> Schemas = new Dictionary<string, string>
    {
        ["navigate"] = TargetUrl,
        ["new_tab"] = TargetUrl,
        ["click"] = ElementRef,
        ["double_click"] = ElementRef,
        ["hover"] = ElementRef,
        ["submit_form"] = ElementRef,
        ["switch_tab"] = TabId,
        ["close_tab"] = TabId,
        ["type"] = """
            {"type":"object","properties":{
            "ref":{"type":"string","description":"Fresh element ref from the latest page snapshot."},
            "text":{"type":"string","description":"Text to type at the end of the current content."},
            "clearFirst":{"type":"boolean","description":"Delete the current content before typing. Default false."},
            "pressEnter":{"type":"boolean","description":"Press Enter after typing. Default false."}},"required":["ref","text"]}
            """,
        ["select_option"] = """
            {"type":"object","properties":{
            "ref":{"type":"string","description":"Fresh element ref from the latest page snapshot."},
            "value":{"type":"string","description":"Value or visible text of the option to select."}},"required":["ref","value"]}
            """,
        ["press_key"] = """
            {"type":"object","properties":{"key":{"type":"string","description":"One key: a single character, or Enter, Tab, Escape, Backspace, Delete, Space, ArrowUp, ArrowDown, ArrowLeft, ArrowRight, Home, End, PageUp, PageDown, F1 to F12. Key combinations are not supported."}},"required":["key"]}
            """,
        ["scroll"] = """
            {"type":"object","properties":{
            "deltaY":{"type":"number","description":"Pixels to scroll down; negative scrolls up. Default 480."},
            "deltaX":{"type":"number","description":"Pixels to scroll right; negative scrolls left. Default 0."}}}
            """,
        ["wait_for"] = """
            {"type":"object","properties":{
            "text":{"type":"string","description":"Text to wait for on the page. Omit it to wait for the whole time."},
            "timeoutMs":{"type":"integer","description":"Longest time to wait in milliseconds, 100 to 10000. Default 5000 with text, 1000 without."}}}
            """,
        ["capture_screenshot"] = """
            {"type":"object","properties":{"fullPage":{"type":"boolean","description":"Capture the whole page instead of the visible part. Default false."}}}
            """,
        ["handle_dialog"] = """
            {"type":"object","properties":{
            "accept":{"type":"boolean","description":"true for OK, false for Cancel."},
            "promptText":{"type":"string","description":"Text to enter into a prompt dialog."}},"required":["accept"]}
            """,
        ["finish"] = """
            {"type":"object","properties":{"summary":{"type":"string","description":"Concise summary of what was done and the result the user asked for."}},"required":["summary"]}
            """,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 获取某个工具的参数说明。
    /// </summary>
    /// <param name="toolName">工具名。</param>
    /// <returns>JSON Schema 对象文本；没有参数的工具返回空对象定义。</returns>
    public static string Get(string toolName) => Schemas.GetValueOrDefault(toolName, NoParameters);
}
