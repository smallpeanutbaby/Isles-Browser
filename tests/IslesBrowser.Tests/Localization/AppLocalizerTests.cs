using System.Globalization;
using System.Text.RegularExpressions;
using IslesBrowser.Core.Settings;
using IslesBrowser.Desktop.Localization;
using Xunit;

namespace IslesBrowser.Tests.Localization;

/// <summary>
/// 验证中英双语嵌入式词条完整性、占位符一致性、系统区域解析与循环切换逻辑的单元测试。
/// </summary>
public sealed partial class AppLocalizerTests
{
    /// <summary>
    /// 验证内置语言为中英双语，且两套词条集拥有完全一致的键集合、非空翻译文本以及一致的格式化占位符。
    /// </summary>
    [Fact]
    public void AllLocaleCatalogs_HaveExactKeyAndPlaceholderParity()
    {
        Assert.Equal(2, AppLocalizer.SupportedLocales.Count);

        var baseline = AppLocalizer.GetCatalog(AppLocalizer.ZhCnCode);
        Assert.NotEmpty(baseline);

        foreach (var descriptor in AppLocalizer.SupportedLocales)
        {
            var catalog = AppLocalizer.GetCatalog(descriptor.Code);
            var missing = baseline.Keys.Except(catalog.Keys, StringComparer.Ordinal).ToArray();
            var extra = catalog.Keys.Except(baseline.Keys, StringComparer.Ordinal).ToArray();

            Assert.True(
                missing.Length == 0 && extra.Length == 0,
                $"Locale '{descriptor.Code}' key mismatch. Missing: [{string.Join(", ", missing)}], Extra: [{string.Join(", ", extra)}]");

            foreach (var (key, value) in catalog)
            {
                Assert.False(string.IsNullOrWhiteSpace(value), $"Locale '{descriptor.Code}' has blank value for key '{key}'.");

                var expectedPlaceholders = ExtractPlaceholders(baseline[key]);
                var actualPlaceholders = ExtractPlaceholders(value);
                Assert.Equal(expectedPlaceholders, actualPlaceholders);
            }
        }
    }

    /// <summary>
    /// 验证自动模式（<c>auto</c>）能按操作系统 UI 区域正确解析中文或默认英语。
    /// </summary>
    /// <param name="cultureName">
    /// 模拟的操作系统区域标签。
    /// </param>
    /// <param name="expectedCode">
    /// 预期解析出的内置语言代码。
    /// </param>
    [Theory]
    [InlineData("zh-CN", AppLocalizer.ZhCnCode)]
    [InlineData("zh-SG", AppLocalizer.ZhCnCode)]
    [InlineData("zh-TW", AppLocalizer.ZhCnCode)]
    [InlineData("zh-HK", AppLocalizer.ZhCnCode)]
    [InlineData("en-US", AppLocalizer.EnUsCode)]
    [InlineData("en-GB", AppLocalizer.EnUsCode)]
    [InlineData("ja-JP", AppLocalizer.EnUsCode)]
    [InlineData("fr-FR", AppLocalizer.EnUsCode)]
    public void ResolveEffectiveCode_AutoModeMatchesSystemCulture(string cultureName, string expectedCode)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        var resolved = AppLocalizer.ResolveEffectiveCode(AppSettings.DefaultLanguage, culture);
        Assert.Equal(expectedCode, resolved);
    }

    /// <summary>
    /// 验证显式指定的语言偏好及常见简写别名均可归一化为规范代码，不受系统语言干扰。
    /// </summary>
    /// <param name="preference">
    /// 用户保存的语言偏好值。
    /// </param>
    /// <param name="expectedCode">
    /// 预期生效的内置语言代码。
    /// </param>
    [Theory]
    [InlineData("zh", AppLocalizer.ZhCnCode)]
    [InlineData("zh-hans", AppLocalizer.ZhCnCode)]
    [InlineData("zh-CN", AppLocalizer.ZhCnCode)]
    [InlineData("en", AppLocalizer.EnUsCode)]
    [InlineData("en-GB", AppLocalizer.EnUsCode)]
    [InlineData("en-US", AppLocalizer.EnUsCode)]
    public void ResolveEffectiveCode_ExplicitPreferenceOverridesSystemCulture(string preference, string expectedCode)
    {
        var french = CultureInfo.GetCultureInfo("fr-FR");
        var resolved = AppLocalizer.ResolveEffectiveCode(preference, french);
        Assert.Equal(expectedCode, resolved);
    }

    /// <summary>
    /// 验证侧边栏快捷切换按钮在中英之间正确循环切换。
    /// </summary>
    [Fact]
    public void GetNextLocaleCode_CyclesBetweenChineseAndEnglish()
    {
        Assert.Equal(AppLocalizer.EnUsCode, AppLocalizer.GetNextLocaleCode(AppLocalizer.ZhCnCode));
        Assert.Equal(AppLocalizer.ZhCnCode, AppLocalizer.GetNextLocaleCode(AppLocalizer.EnUsCode));
    }

    /// <summary>
    /// 验证查询不存在的词条键时安全回退返回键名本身且不抛异常。
    /// </summary>
    [Fact]
    public void Get_UnknownKeyFallsBackToKeyName()
    {
        var text = AppLocalizer.Get(AppLocalizer.ZhCnCode, "nonexistent.demo.key");
        Assert.Equal("nonexistent.demo.key", text);
    }

    /// <summary>
    /// 提取格式化模板中去重并排序后的占位符集合（如 <c>{0}</c>、<c>{1}</c>）。
    /// </summary>
    /// <param name="template">
    /// 待检查的本地化文案模板。
    /// </param>
    /// <returns>
    /// 排序后的占位符数组。
    /// </returns>
    private static string[] ExtractPlaceholders(string template) =>
        PlaceholderRegex()
            .Matches(template)
            .Select(m => m.Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// 匹配标准 .NET 复合格式占位符（如 <c>{0}</c>、<c>{1}</c>）的编译期正则表达式。
    /// </summary>
    /// <returns>
    /// 编译后的正则实例。
    /// </returns>
    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex PlaceholderRegex();
}
