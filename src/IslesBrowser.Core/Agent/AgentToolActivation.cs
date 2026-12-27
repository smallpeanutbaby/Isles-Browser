using System.Text.Json;

namespace IslesBrowser.Core.Agent;

/// <summary>
/// 识别「名义上不是点击、实际会激活目标」的工具调用，供唯一总闸按点击规则评估风险，
/// 避免用 <c>type</c> 点中按钮、或用回车/空格提交表单来绕过人工审批。
/// </summary>
public static class AgentToolActivation
{
    private const string ClickToolName = "click";

    /// <summary>
    /// 判断工具是否真正作用于参数中的 <c>ref</c>。其余工具即使模型附带了 <c>ref</c>，派发时也会忽略它，
    /// 因此不得拿它来评估风险（例如 <c>press_key</c> 实际作用于焦点元素）。
    /// </summary>
    /// <param name="toolName">工具名。</param>
    /// <returns>作用于元素引用时返回 <see langword="true"/>。</returns>
    public static bool UsesElementRef(string? toolName) =>
        toolName?.Trim().ToUpperInvariant() is
            "CLICK" or "DOUBLE_CLICK" or "HOVER" or "TYPE" or "SELECT_OPTION" or "SUBMIT_FORM";

    /// <summary>
    /// 判断按键是否会激活当前焦点元素（回车或空格）。
    /// </summary>
    /// <param name="key">逻辑按键名；为空时与编排器派发默认值一致，按 <c>Enter</c> 处理。</param>
    /// <returns>会激活焦点元素时返回 <see langword="true"/>。</returns>
    public static bool IsActivationKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return true;
        }

        return key.Trim().ToUpperInvariant() is "ENTER" or "NUMPADENTER" or "RETURN" or "SPACE" or "SPACEBAR";
    }

    /// <summary>
    /// 判断元素被鼠标点中后是否会触发动作（按钮、链接、提交/复选类控件等），而不是仅获得文本光标。
    /// </summary>
    /// <param name="tag">小写 HTML 标签名。</param>
    /// <param name="role">无障碍角色。</param>
    /// <param name="inputType">输入控件类型。</param>
    /// <returns>点中即触发动作时返回 <see langword="true"/>。</returns>
    public static bool ActivatesOnClick(string? tag, string? role, string? inputType)
    {
        if (role?.Trim().ToUpperInvariant() is "BUTTON" or "LINK")
        {
            return true;
        }

        return tag?.Trim().ToUpperInvariant() switch
        {
            "BUTTON" or "A" or "SELECT" => true,
            "INPUT" => inputType?.Trim().ToUpperInvariant() is
                "BUTTON" or "SUBMIT" or "RESET" or "IMAGE" or "CHECKBOX" or "RADIO" or "FILE",
            _ => false,
        };
    }

    /// <summary>
    /// 解析工具调用在风险评估上等效的点击类工具名。
    /// </summary>
    /// <param name="toolName">规范工具名。</param>
    /// <param name="argsJson">工具参数 JSON。</param>
    /// <param name="targetTag">目标元素标签名。</param>
    /// <param name="targetRole">目标元素无障碍角色。</param>
    /// <param name="targetInputType">目标输入控件类型。</param>
    /// <returns>等效时返回 <c>click</c>，否则返回 <see langword="null"/>。</returns>
    public static string? ResolveEquivalentToolName(
        string toolName,
        string? argsJson,
        string? targetTag,
        string? targetRole,
        string? targetInputType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);

        if (string.Equals(toolName, "type", StringComparison.OrdinalIgnoreCase))
        {
            return ActivatesOnClick(targetTag, targetRole, targetInputType) || ReadPressEnter(argsJson)
                ? ClickToolName
                : null;
        }

        if (string.Equals(toolName, "press_key", StringComparison.OrdinalIgnoreCase))
        {
            return IsActivationKey(ReadKey(argsJson)) ? ClickToolName : null;
        }

        // 选中下拉项可能立即生效（如「批量操作 → 删除」），与点击同名菜单项等效。
        if (string.Equals(toolName, "select_option", StringComparison.OrdinalIgnoreCase))
        {
            return ClickToolName;
        }

        return null;
    }

    /// <summary>
    /// 读取 <c>type</c> 参数中的 <c>pressEnter</c> 开关。
    /// </summary>
    /// <param name="argsJson">工具参数 JSON。</param>
    /// <returns>显式为 <c>true</c> 时返回 <see langword="true"/>。</returns>
    private static bool ReadPressEnter(string? argsJson)
    {
        using var doc = TryParseObject(argsJson);
        return doc is not null &&
               doc.RootElement.TryGetProperty("pressEnter", out var el) &&
               el.ValueKind == JsonValueKind.True;
    }

    /// <summary>
    /// 读取 <c>press_key</c> 参数中的逻辑按键名。
    /// </summary>
    /// <param name="argsJson">工具参数 JSON。</param>
    /// <returns>按键名；缺失时返回 <see langword="null"/>。</returns>
    private static string? ReadKey(string? argsJson)
    {
        using var doc = TryParseObject(argsJson);
        return doc is not null &&
               doc.RootElement.TryGetProperty("key", out var el) &&
               el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;
    }

    /// <summary>
    /// 解析参数 JSON 对象，非法或非对象时返回 <see langword="null"/>。
    /// </summary>
    /// <param name="argsJson">工具参数 JSON。</param>
    /// <returns>由调用方释放的 JSON 文档。</returns>
    private static JsonDocument? TryParseObject(string? argsJson)
    {
        if (string.IsNullOrWhiteSpace(argsJson))
        {
            return null;
        }

        try
        {
            var doc = JsonDocument.Parse(argsJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                return doc;
            }

            doc.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
