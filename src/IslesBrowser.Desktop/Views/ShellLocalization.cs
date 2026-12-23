using IslesBrowser.Core.Kernel;
using IslesBrowser.Desktop.Localization;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 视图层共享的本地化快捷查询与内核来源枚举文本映射辅助类。
/// </summary>
public static class ShellLocalization
{
    /// <summary>
    /// 按生效语言代码获取指定键名的本地化文案。
    /// </summary>
    /// <param name="locale">
    /// 已解析的内置语言代码。
    /// </param>
    /// <param name="key">
    /// 词条键名。
    /// </param>
    /// <returns>
    /// 本地化文本。
    /// </returns>
    public static string T(string locale, string key) => AppLocalizer.Get(locale, key);

    /// <summary>
    /// 按生效语言代码格式化带占位符的本地化文案。
    /// </summary>
    /// <param name="locale">
    /// 已解析的内置语言代码。
    /// </param>
    /// <param name="key">
    /// 词条键名。
    /// </param>
    /// <param name="args">
    /// 格式化参数列表。
    /// </param>
    /// <returns>
    /// 格式化后的本地化文本。
    /// </returns>
    public static string Tf(string locale, string key, params object[] args) => AppLocalizer.Format(locale, key, args);

    /// <summary>
    /// 将强类型 <see cref="KernelSourceKind"/> 映射为对应语言的展示标签。
    /// </summary>
    /// <param name="locale">
    /// 已解析的内置语言代码。
    /// </param>
    /// <param name="source">
    /// 内核命中来源枚举值。
    /// </param>
    /// <returns>
    /// 本地化后的来源标签。
    /// </returns>
    public static string LocalizeKernelSource(string locale, KernelSourceKind source) => source switch
    {
        KernelSourceKind.Settings => T(locale, "settings.kernel.source.settings"),
        KernelSourceKind.AppDirectory => T(locale, "settings.kernel.source.appKernel"),
        KernelSourceKind.RepoCurrent => T(locale, "settings.kernel.source.repoCurrent"),
        KernelSourceKind.EnvironmentVariable => T(locale, "settings.kernel.source.envVar"),
        _ => source.ToString(),
    };
}
