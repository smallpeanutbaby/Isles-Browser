using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Automation;

/// <summary>
/// 表示从运行中隔离环境导出的标准化 Cookie 快照封套（可直接作为导入源，亦兼容 Playwright <c>cookies</c> 字段）。
/// </summary>
public sealed record CookieExportEnvelope
{
    /// <summary>
    /// 当前导出的封套架构版本号。
    /// </summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>
    /// 封套版本号。
    /// </summary>
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>
    /// 导出时间（UTC）。
    /// </summary>
    [JsonPropertyName("exportedAtUtc")]
    public DateTimeOffset ExportedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// 来源隔离环境标识。
    /// </summary>
    [JsonPropertyName("profileId")]
    public Guid ProfileId { get; init; }

    /// <summary>
    /// 导出的 Cookie 列表。
    /// </summary>
    [JsonPropertyName("cookies")]
    public IReadOnlyList<BrowserCookie> Cookies { get; init; } = [];
}
