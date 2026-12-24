using System.Reflection;

namespace IslesBrowser.Core;

/// <summary>
/// 提供编译期注入的产品版本号（来自 <c>Directory.Build.props</c> 或构建参数 <c>-p:Version=...</c>），
/// 供桌面端、本地自动化 HTTP API 与 MCP Server 统一对外汇报一致的运行期版本。
/// </summary>
public static class ProductVersion
{
    private const string FallbackVersion = "0.1.0";

    /// <summary>
    /// 获取当前构建的规范版本号字符串（已剔除可选 <c>+commit</c> 构建元数据）。
    /// </summary>
    public static string Current { get; } = ResolveVersion();

    /// <summary>
    /// 从当前程序集元数据解析产品版本号。
    /// </summary>
    /// <returns>规范版本号字符串。</returns>
    private static string ResolveVersion()
    {
        var assembly = typeof(ProductVersion).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plusIdx = informational.IndexOf('+', StringComparison.Ordinal);
            var clean = (plusIdx >= 0 ? informational[..plusIdx] : informational).Trim();
            if (!string.IsNullOrWhiteSpace(clean))
            {
                return clean;
            }
        }

        var version = assembly.GetName().Version;
        if (version is not null)
        {
            return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        }

        return FallbackVersion;
    }
}
