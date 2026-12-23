using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using IslesBrowser.Core.Settings;

namespace IslesBrowser.Desktop.Localization;

/// <summary>
/// 基于嵌入式 JSON 词条资源的多语言本地化服务，支持自动跟随系统语言、实时无缝切换与缺失词条回退。
/// 新增社区语言仅需在 <c>Localization/Locales/</c> 目录添加对应 JSON 并注册元数据即可。
/// </summary>
public static class AppLocalizer
{
    /// <summary>
    /// 简体中文语言代码。
    /// </summary>
    public const string ZhCnCode = "zh-CN";

    /// <summary>
    /// 繁體中文语言代码。
    /// </summary>
    public const string ZhTwCode = "zh-TW";

    /// <summary>
    /// 英语（美国）语言代码（同时作为跨语言词条缺失时的默认回退语言）。
    /// </summary>
    public const string EnUsCode = "en-US";

    /// <summary>
    /// 日语语言代码。
    /// </summary>
    public const string JaJpCode = "ja-JP";

    private const string ResourcePrefix = "IslesBrowser.Desktop.Localization.Locales.";

    private static readonly IReadOnlyList<LocaleDescriptor> Locales =
    [
        new(ZhCnCode, "简体中文", "简中"),
        new(ZhTwCode, "繁體中文", "繁中"),
        new(EnUsCode, "English", "EN"),
        new(JaJpCode, "日本語", "JP"),
    ];

    private static readonly FrozenDictionary<string, FrozenDictionary<string, string>> Catalogs = LoadAllCatalogs();

    /// <summary>
    /// 获取所有内置支持的界面语言列表。
    /// </summary>
    public static IReadOnlyList<LocaleDescriptor> SupportedLocales => Locales;

    /// <summary>
    /// 将任意用户输入或配置文件中的语言偏好字符串归一化为规范值（<c>auto</c> 或内置语言代码）。
    /// </summary>
    /// <param name="preference">
    /// 待归一化的语言偏好值。
    /// </param>
    /// <returns>
    /// 规范化的语言偏好字符串。
    /// </returns>
    public static string NormalizePreference(string? preference)
    {
        if (string.IsNullOrWhiteSpace(preference))
        {
            return AppSettings.DefaultLanguage;
        }

        var trimmed = preference.Trim();
        if (trimmed.Equals(AppSettings.DefaultLanguage, StringComparison.OrdinalIgnoreCase))
        {
            return AppSettings.DefaultLanguage;
        }

        return TryMapLanguageCode(trimmed) ?? AppSettings.DefaultLanguage;
    }

    /// <summary>
    /// 根据用户语言偏好与操作系统区域设置解析最终生效的界面语言代码。
    /// </summary>
    /// <param name="preference">
    /// 用户保存的语言偏好（如 <c>auto</c>、<c>zh-CN</c>、<c>en-US</c>）。
    /// </param>
    /// <param name="systemCulture">
    /// 可选操作系统 UI 区域设置（为空时读取 <see cref="CultureInfo.CurrentUICulture"/>）。
    /// </param>
    /// <returns>
    /// 最终生效的内置语言代码（保证在 <see cref="SupportedLocales"/> 中存在）。
    /// </returns>
    public static string ResolveEffectiveCode(string? preference, CultureInfo? systemCulture = null)
    {
        var normalized = NormalizePreference(preference);
        if (!normalized.Equals(AppSettings.DefaultLanguage, StringComparison.OrdinalIgnoreCase))
        {
            return normalized;
        }

        var culture = systemCulture ?? CultureInfo.CurrentUICulture;
        return TryMapLanguageCode(culture.Name) ?? EnUsCode;
    }

    /// <summary>
    /// 获取指定语言代码对应的元数据描述；未匹配时回退到英语元数据。
    /// </summary>
    /// <param name="localeCode">
    /// 内置语言代码。
    /// </param>
    /// <returns>
    /// 对应的 <see cref="LocaleDescriptor"/> 实例。
    /// </returns>
    public static LocaleDescriptor GetDescriptor(string localeCode)
    {
        foreach (var item in Locales)
        {
            if (item.Code.Equals(localeCode, StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
        }

        return Locales[2];
    }

    /// <summary>
    /// 计算侧边栏快捷切换按钮的下一项内置语言代码（循环顺序与 <see cref="SupportedLocales"/> 一致）。
    /// </summary>
    /// <param name="currentEffectiveCode">
    /// 当前正在显示的生效语言代码。
    /// </param>
    /// <returns>
    /// 下一个要切换到的内置语言代码。
    /// </returns>
    public static string GetNextLocaleCode(string currentEffectiveCode)
    {
        for (var i = 0; i < Locales.Count; i++)
        {
            if (Locales[i].Code.Equals(currentEffectiveCode, StringComparison.OrdinalIgnoreCase))
            {
                return Locales[(i + 1) % Locales.Count].Code;
            }
        }

        return Locales[0].Code;
    }

    /// <summary>
    /// 按语言代码与词条键获取本地化文案；若当前语言缺少词条则回退到 <c>en-US</c>，仍缺失则返回键名本身。
    /// </summary>
    /// <param name="effectiveLocaleCode">
    /// 已解析的内置语言代码。
    /// </param>
    /// <param name="key">
    /// 词条键名。
    /// </param>
    /// <returns>
    /// 对应的本地化文案。
    /// </returns>
    public static string Get(string effectiveLocaleCode, string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        if (Catalogs.TryGetValue(effectiveLocaleCode, out var table) && table.TryGetValue(key, out var value))
        {
            return value;
        }

        if (Catalogs.TryGetValue(EnUsCode, out var fallback) && fallback.TryGetValue(key, out var fallbackValue))
        {
            return fallbackValue;
        }

        return key;
    }

    /// <summary>
    /// 获取本地化模板并使用指定参数格式化文本。
    /// </summary>
    /// <param name="effectiveLocaleCode">
    /// 已解析的内置语言代码。
    /// </param>
    /// <param name="key">
    /// 词条键名。
    /// </param>
    /// <param name="args">
    /// 占位符替换参数。
    /// </param>
    /// <returns>
    /// 格式化后的本地化文案。
    /// </returns>
    public static string Format(string effectiveLocaleCode, string key, params object[] args)
    {
        var template = Get(effectiveLocaleCode, key);
        return string.Format(CultureInfo.InvariantCulture, template, args);
    }

    /// <summary>
    /// 返回指定内置语言的完整词条字典（只读），供单元测试校验多语言词条一致性。
    /// </summary>
    /// <param name="localeCode">
    /// 内置语言代码。
    /// </param>
    /// <returns>
    /// 词条键值对只读字典。
    /// </returns>
    public static IReadOnlyDictionary<string, string> GetCatalog(string localeCode)
    {
        if (!Catalogs.TryGetValue(localeCode, out var table))
        {
            throw new KeyNotFoundException($"Unsupported locale catalog '{localeCode}'.");
        }

        return table;
    }

    /// <summary>
    /// 将常见区域标签与语言别名映射到内置支持的规范语言代码。
    /// </summary>
    /// <param name="tag">
    /// 原始语言或区域标签（如 <c>zh-HK</c>、<c>zh-Hans</c>、<c>en-GB</c>、<c>ja</c>）。
    /// </param>
    /// <returns>
    /// 匹配到的内置语言代码；不匹配时返回 <see langword="null"/>。
    /// </returns>
    private static string? TryMapLanguageCode(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        var normalized = tag.Trim().Replace('_', '-');
        if (normalized.Equals(ZhTwCode, StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-MO", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase))
        {
            return ZhTwCode;
        }

        if (normalized.Equals("zh", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-", StringComparison.OrdinalIgnoreCase))
        {
            return ZhCnCode;
        }

        if (normalized.Equals("ja", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("ja-", StringComparison.OrdinalIgnoreCase))
        {
            return JaJpCode;
        }

        if (normalized.Equals("en", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("en-", StringComparison.OrdinalIgnoreCase))
        {
            return EnUsCode;
        }

        return null;
    }

    /// <summary>
    /// 从当前程序集的嵌入式 JSON 资源加载全部语言词条并冻结为不可变字典。
    /// </summary>
    /// <returns>
    /// 按语言代码索引的冻结词条字典。
    /// </returns>
    private static FrozenDictionary<string, FrozenDictionary<string, string>> LoadAllCatalogs()
    {
        var assembly = typeof(AppLocalizer).Assembly;
        var builder = new Dictionary<string, FrozenDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var descriptor in Locales)
        {
            var resourceName = $"{ResourcePrefix}{descriptor.Code}.json";
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Missing embedded localization resource '{resourceName}'.");

            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
                ?? throw new InvalidOperationException($"Failed to parse localization resource '{resourceName}'.");

            builder[descriptor.Code] = parsed.ToFrozenDictionary(StringComparer.Ordinal);
        }

        return builder.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
