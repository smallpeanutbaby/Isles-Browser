using System.Text.Json;

namespace IslesBrowser.Core.Environments;

/// <summary>
/// 浏览器隔离扩展目录列表（本地已解压扩展，含 <c>manifest.json</c>）的归一化、命令行防注入校验、
/// 多行文本解析与磁盘清单预检工具。配合内核补丁 <c>fury/0908</c> 与 <c>isles-0012</c>，
/// 仅挂载当前环境显式白名单的本地扩展，绝不加载宿主机注册表注入扩展。
/// </summary>
public static class ProfileExtensionValidator
{
    /// <summary>单个环境或模板允许绑定的最大本地扩展目录数量。</summary>
    public const int MaxExtensionCount = 20;

    /// <summary>单条扩展目录绝对路径允许的最大字符数。</summary>
    public const int MaxPathLength = 400;

    /// <summary>
    /// 归一化并强校验扩展目录路径集合：拒绝相对路径、控制字符、引号与逗号（防止 Chromium <c>--load-extension</c> 逗号分隔注入），
    /// 自动去重并截去末尾路径分隔符；为空时返回 <see langword="null"/>。
    /// </summary>
    /// <param name="paths">原始扩展目录路径集合。</param>
    /// <returns>归一化后的只读列表或 <see langword="null"/>。</returns>
    public static IReadOnlyList<string>? NormalizeExtensionPaths(IEnumerable<string>? paths)
    {
        if (paths is null)
        {
            return null;
        }

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        var result = new List<string>();
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var normalized = ValidateSinglePath(raw, nameof(paths));
            if (seen.Add(normalized))
            {
                if (result.Count >= MaxExtensionCount)
                {
                    throw new ArgumentException($"At most {MaxExtensionCount} unpacked extension paths are allowed per profile.", nameof(paths));
                }

                result.Add(normalized);
            }
        }

        return result.Count == 0 ? null : result;
    }

    /// <summary>
    /// 校验单条本地已解压扩展目录路径的格式与安全性。
    /// </summary>
    /// <param name="raw">原始路径文本。</param>
    /// <param name="paramName">参数名。</param>
    /// <returns>规范化的绝对目录路径。</returns>
    public static string ValidateSinglePath(string raw, string paramName)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Extension directory path cannot be empty.", paramName);
        }

        if (trimmed.Length > MaxPathLength)
        {
            throw new ArgumentException($"Extension directory path cannot exceed {MaxPathLength} characters.", paramName);
        }

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch) || ch is '"' or '\'' or ',' or ';' or '\r' or '\n')
            {
                throw new ArgumentException(
                    "Extension directory path must not contain quotes, commas, semicolons, or control characters.",
                    paramName);
            }
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            throw new ArgumentException(
                $"Extension directory path must be an absolute path: '{trimmed}'.",
                paramName);
        }

        string full;
        try
        {
            full = Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException($"Invalid extension directory path: '{trimmed}'.", paramName, ex);
        }

        var root = Path.GetPathRoot(full);
        if (!string.Equals(full, root, StringComparison.Ordinal))
        {
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        if (full.Length > MaxPathLength)
        {
            throw new ArgumentException($"Normalized extension path cannot exceed {MaxPathLength} characters.", paramName);
        }

        return full;
    }

    /// <summary>
    /// 启动前 Fail-Closed 校验所有目标扩展目录均真实存在且包含合法的 JSON 对象 <c>manifest.json</c>
    /// （必须声明有效的 <c>manifest_version</c> 与非空 <c>name</c>）。
    /// </summary>
    /// <param name="extensionPaths">已归一化的扩展目录路径列表。</param>
    /// <param name="error">校验失败时返回人类可读错误说明。</param>
    /// <returns>全部扩展目录有效返回 <see langword="true"/>。</returns>
    public static bool ValidateExistingExtensionDirectories(IReadOnlyList<string>? extensionPaths, out string? error)
    {
        error = null;
        if (extensionPaths is null || extensionPaths.Count == 0)
        {
            return true;
        }

        foreach (var dir in extensionPaths)
        {
            if (!Directory.Exists(dir))
            {
                error = $"Extension directory does not exist: '{dir}'.";
                return false;
            }

            var manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath))
            {
                error = $"Extension directory is missing manifest.json: '{dir}'.";
                return false;
            }

            try
            {
                var raw = File.ReadAllText(manifestPath);
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    error = $"Extension manifest.json must be a JSON object: '{manifestPath}'.";
                    return false;
                }

                if (!doc.RootElement.TryGetProperty("manifest_version", out var mvEl) ||
                    mvEl.ValueKind != JsonValueKind.Number ||
                    !mvEl.TryGetInt32(out var mv) ||
                    mv is < 2 or > 3)
                {
                    error = $"Extension manifest.json must declare manifest_version 2 or 3: '{manifestPath}'.";
                    return false;
                }

                if (!doc.RootElement.TryGetProperty("name", out var nameEl) ||
                    nameEl.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(nameEl.GetString()))
                {
                    error = $"Extension manifest.json must declare a non-empty name: '{manifestPath}'.";
                    return false;
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                error = $"Failed to parse extension manifest.json '{manifestPath}': {ex.Message}";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 将桌面端多行文本（每行一条绝对路径，自动忽略空行与 <c>#</c> 注释行）解析并归一化为扩展目录列表。
    /// </summary>
    /// <param name="text">多行文本。</param>
    /// <returns>归一化后的扩展目录列表或 <see langword="null"/>。</returns>
    public static IReadOnlyList<string>? ParseExtensionPathsText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var lines = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l.Length > 0 && !l.StartsWith('#'));

        return NormalizeExtensionPaths(lines);
    }

    /// <summary>将扩展目录列表格式化为桌面端多行文本框内容。</summary>
    /// <param name="paths">扩展目录列表。</param>
    /// <returns>按行拼接的文本。</returns>
    public static string FormatExtensionPathsText(IReadOnlyList<string>? paths) =>
        paths is { Count: > 0 } ? string.Join(Environment.NewLine, paths) : string.Empty;

    /// <summary>以 NativeAOT 源生成方式序列化扩展路径列表供 SQLite 持久化。</summary>
    /// <param name="paths">已归一化的扩展路径列表。</param>
    /// <returns>JSON 字符串或 <see langword="null"/>。</returns>
    public static string? SerializeExtensionPaths(IReadOnlyList<string>? paths)
    {
        var normalized = NormalizeExtensionPaths(paths);
        return normalized is null
            ? null
            : JsonSerializer.Serialize(normalized.ToList(), ProfileExtrasJsonContext.Default.ListString);
    }

    /// <summary>从 SQLite 文本列反序列化扩展路径列表。</summary>
    /// <param name="json">JSON 字符串。</param>
    /// <returns>扩展路径只读列表或 <see langword="null"/>。</returns>
    public static IReadOnlyList<string>? DeserializeExtensionPaths(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        var list = JsonSerializer.Deserialize(json, ProfileExtrasJsonContext.Default.ListString);
        return list is { Count: > 0 } ? list : null;
    }
}
