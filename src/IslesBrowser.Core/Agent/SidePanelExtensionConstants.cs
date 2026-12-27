using System.Security.Cryptography;
using System.Text.Json;

namespace IslesBrowser.Core.Agent;

/// <summary>
/// 浏览器内置零侵入 MV3 Side Panel 扩展（形态 2）的固定身份常量与零指纹表面 Fail-Closed 清单校验工具。
/// </summary>
public static class SidePanelExtensionConstants
{
    /// <summary>由固定 RSA-2048 SPKI 公钥推导出的确定性 32 字符 Chromium 扩展 ID。</summary>
    public const string FixedExtensionId = "hddmeapndnoilkeiheiklekkhhilejml";

    /// <summary>Chromium Native Messaging 宿主名称。</summary>
    public const string NativeHostName = "org.islesbrowser.agent.sidepanel";

    /// <summary>允许声明的最小权限集合（严格仅 <c>sidePanel</c> 与 <c>nativeMessaging</c>）。</summary>
    public static IReadOnlySet<string> AllowedPermissions { get; } =
        new HashSet<string>(StringComparer.Ordinal) { "sidePanel", "nativeMessaging" };

    /// <summary>严禁出现在零侵入扩展清单中的高危/页面注入键名。</summary>
    public static IReadOnlyList<string> ForbiddenManifestKeys { get; } =
    [
        "content_scripts",
        "web_accessible_resources",
        "externally_connectable",
        "host_permissions",
        "optional_host_permissions",
        "optional_permissions",
    ];

    /// <summary>
    /// 按 Chromium 规范对 Base64 编码的 DER SubjectPublicKeyInfo 公钥计算 32 字符 <c>a..p</c> 扩展 ID。
    /// </summary>
    /// <param name="base64SpkiKey"><c>manifest.json</c> 中的 <c>key</c> 字段值。</param>
    /// <returns>32 字符小写扩展 ID。</returns>
    public static string ComputeExtensionIdFromBase64Spki(string base64SpkiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(base64SpkiKey);
        var der = Convert.FromBase64String(base64SpkiKey.Trim());
        var hash = SHA256.HashData(der);
        var chars = new char[32];
        for (var i = 0; i < 16; i++)
        {
            chars[i * 2] = (char)('a' + ((hash[i] >> 4) & 0x0F));
            chars[(i * 2) + 1] = (char)('a' + (hash[i] & 0x0F));
        }

        return new string(chars);
    }

    /// <summary>
    /// 对 Side Panel 扩展 <c>manifest.json</c> 执行 Fail-Closed 零指纹表面校验：
    /// 必须为 MV3、具有匹配的固定公钥/扩展 ID、仅申请 <c>sidePanel</c>+<c>nativeMessaging</c>，且不含任何页面注入或跨站权限字段。
    /// </summary>
    /// <param name="manifestJson">原始 <c>manifest.json</c> 文本。</param>
    /// <param name="error">校验失败时的具体原因。</param>
    /// <returns>完全符合零侵入约束返回 <see langword="true"/>。</returns>
    public static bool ValidateZeroFootprintManifest(string manifestJson, out string? error)
    {
        if (string.IsNullOrWhiteSpace(manifestJson))
        {
            error = "Side Panel manifest.json is empty.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(manifestJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Side Panel manifest root must be a JSON object.";
                return false;
            }

            if (!root.TryGetProperty("manifest_version", out var mv) || mv.ValueKind != JsonValueKind.Number || mv.GetInt32() != 3)
            {
                error = "Side Panel extension must use manifest_version 3.";
                return false;
            }

            foreach (var forbidden in ForbiddenManifestKeys)
            {
                if (root.TryGetProperty(forbidden, out _))
                {
                    error = $"Side Panel manifest contains forbidden key '{forbidden}' that violates zero-page-footprint isolation.";
                    return false;
                }
            }

            if (!root.TryGetProperty("key", out var keyEl) || keyEl.ValueKind != JsonValueKind.String)
            {
                error = "Side Panel manifest must declare a deterministic public 'key'.";
                return false;
            }

            var derivedId = ComputeExtensionIdFromBase64Spki(keyEl.GetString()!);
            if (!string.Equals(derivedId, FixedExtensionId, StringComparison.Ordinal))
            {
                error = $"Side Panel manifest key derives extension ID '{derivedId}', expected '{FixedExtensionId}'.";
                return false;
            }

            if (!root.TryGetProperty("permissions", out var permsEl) || permsEl.ValueKind != JsonValueKind.Array)
            {
                error = "Side Panel manifest must declare permissions.";
                return false;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in permsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    error = "Side Panel manifest permissions must be strings.";
                    return false;
                }

                var perm = item.GetString()!;
                if (!AllowedPermissions.Contains(perm))
                {
                    error = $"Side Panel manifest declares forbidden permission '{perm}'.";
                    return false;
                }

                seen.Add(perm);
            }

            if (!seen.SetEquals(AllowedPermissions))
            {
                error = "Side Panel manifest permissions must equal ['sidePanel', 'nativeMessaging'].";
                return false;
            }

            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            error = $"Invalid Side Panel manifest.json: {ex.Message}";
            return false;
        }
    }
}
