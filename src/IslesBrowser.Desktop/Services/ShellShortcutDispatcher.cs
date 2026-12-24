namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 桌面主壳子全局快捷键匹配器（纯逻辑、无 UI 依赖，可独立单测）。
/// 统一处理 <c>Ctrl/Cmd + K</c>（聚焦搜索）、<c>Ctrl/Cmd + N</c>（新建）、<c>Ctrl/Cmd + T</c>（平铺窗口）、
/// <c>Ctrl/Cmd + R</c>/<c>F5</c>（刷新）与 <c>Escape</c>（关闭顶层弹窗），并严格尊重弹窗与 IME 组合态防误触边界。
/// </summary>
public static class ShellShortcutDispatcher
{
    /// <summary>
    /// 根据当前按键与上下文状态解析应触发的全局快捷键动作。
    /// </summary>
    /// <param name="key">规范化按键名（如 <c>"k"</c>、<c>"Escape"</c>、<c>"F5"</c>）。</param>
    /// <param name="hasPrimaryModifier">是否按下主修饰键（Windows/Linux 为 Ctrl，macOS 为 Cmd）。</param>
    /// <param name="hasAltOrShift">是否同时按下 Alt 修饰键（避免与 AltGr/系统快捷键冲突）。</param>
    /// <param name="isComposing">是否处于输入法组合输入状态。</param>
    /// <param name="isRepeat">是否为长按自动重复事件。</param>
    /// <param name="hasOpenModal">当前是否存在打开的模态对话框。</param>
    /// <returns>匹配到的快捷键语义动作；无匹配时返回 <see cref="ShellShortcutAction.None"/>。</returns>
    public static ShellShortcutAction Resolve(
        string? key,
        bool hasPrimaryModifier,
        bool hasAltOrShift,
        bool isComposing,
        bool isRepeat,
        bool hasOpenModal)
    {
        if (string.IsNullOrWhiteSpace(key) || isComposing || isRepeat)
        {
            return ShellShortcutAction.None;
        }

        var normalized = key.Trim();

        if (string.Equals(normalized, "Escape", StringComparison.OrdinalIgnoreCase) &&
            !hasPrimaryModifier &&
            !hasAltOrShift)
        {
            return hasOpenModal ? ShellShortcutAction.CloseTopModal : ShellShortcutAction.None;
        }

        // 模态弹窗打开时禁止触发底层页面的新建/平铺/刷新/搜索快捷键，避免误操作。
        if (hasOpenModal)
        {
            return ShellShortcutAction.None;
        }

        if (string.Equals(normalized, "F5", StringComparison.OrdinalIgnoreCase) &&
            !hasPrimaryModifier &&
            !hasAltOrShift)
        {
            return ShellShortcutAction.Refresh;
        }

        if (!hasPrimaryModifier || hasAltOrShift)
        {
            return ShellShortcutAction.None;
        }

        return normalized.ToUpperInvariant() switch
        {
            "K" => ShellShortcutAction.FocusSearch,
            "N" => ShellShortcutAction.CreatePrimary,
            "T" => ShellShortcutAction.TileWindows,
            "R" => ShellShortcutAction.Refresh,
            _ => ShellShortcutAction.None,
        };
    }
}
