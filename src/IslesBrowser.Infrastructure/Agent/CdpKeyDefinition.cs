using System.Collections.Frozen;
using System.Globalization;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 一个按键的完整键盘事件数据。只给按键名时，浏览器会通知网页脚本，却不会真正换行、删除字符或提交表单。
/// </summary>
/// <param name="Key">逻辑按键名（<c>KeyboardEvent.key</c>）。</param>
/// <param name="Code">物理按键名（<c>KeyboardEvent.code</c>）；没有固定按键的字符为空。</param>
/// <param name="VirtualKeyCode">Windows 虚拟键码；没有固定按键的字符为 0。</param>
/// <param name="Text">按下后输入的文字；不产生文字的按键为 <see langword="null"/>。</param>
internal sealed record CdpKeyDefinition(string Key, string Code, int VirtualKeyCode, string? Text = null)
{
    private static readonly FrozenDictionary<string, CdpKeyDefinition> NamedKeys = CreateNamedKeys();

    /// <summary>
    /// 按名称查找按键，忽略大小写；单个字符按键盘上的对应按键处理。
    /// </summary>
    /// <param name="name">逻辑按键名或单个字符。</param>
    /// <returns>按键数据。</returns>
    public static CdpKeyDefinition Resolve(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        if (NamedKeys.TryGetValue(trimmed, out var named))
        {
            return named;
        }

        if (new StringInfo(trimmed).LengthInTextElements != 1)
        {
            throw new ArgumentException(
                $"Key '{trimmed}' is not supported. Use one character or a key name such as Enter, Tab, Escape, Backspace, Delete, Space, ArrowDown, Home, End, PageUp, PageDown or F5. Key combinations are not supported.",
                nameof(name));
        }

        var upper = char.ToUpperInvariant(trimmed[0]);
        return trimmed.Length == 1 && char.IsAsciiLetterOrDigit(upper)
            ? new CdpKeyDefinition(trimmed, char.IsAsciiDigit(upper) ? $"Digit{upper}" : $"Key{upper}", upper, trimmed)
            : new CdpKeyDefinition(trimmed, string.Empty, 0, trimmed);
    }

    /// <summary>
    /// 建立按键名称表，含常见别名。
    /// </summary>
    /// <returns>名称到按键数据的只读字典。</returns>
    private static FrozenDictionary<string, CdpKeyDefinition> CreateNamedKeys()
    {
        var keys = new Dictionary<string, CdpKeyDefinition>(StringComparer.OrdinalIgnoreCase)
        {
            ["Enter"] = new("Enter", "Enter", 13, "\r"),
            ["Return"] = new("Enter", "Enter", 13, "\r"),
            ["NumpadEnter"] = new("Enter", "NumpadEnter", 13, "\r"),
            ["Space"] = new(" ", "Space", 32, " "),
            ["Spacebar"] = new(" ", "Space", 32, " "),
            ["Tab"] = new("Tab", "Tab", 9),
            ["Escape"] = new("Escape", "Escape", 27),
            ["Esc"] = new("Escape", "Escape", 27),
            ["Backspace"] = new("Backspace", "Backspace", 8),
            ["Delete"] = new("Delete", "Delete", 46),
            ["Del"] = new("Delete", "Delete", 46),
            ["Insert"] = new("Insert", "Insert", 45),
            ["Home"] = new("Home", "Home", 36),
            ["End"] = new("End", "End", 35),
            ["PageUp"] = new("PageUp", "PageUp", 33),
            ["PageDown"] = new("PageDown", "PageDown", 34),
        };

        string[] directions = ["Left", "Up", "Right", "Down"];
        for (var i = 0; i < directions.Length; i++)
        {
            var arrow = new CdpKeyDefinition($"Arrow{directions[i]}", $"Arrow{directions[i]}", 37 + i);
            keys[arrow.Key] = arrow;
            keys[directions[i]] = arrow;
        }

        for (var i = 1; i <= 12; i++)
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"F{i}");
            keys[name] = new CdpKeyDefinition(name, name, 111 + i);
        }

        return keys.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
