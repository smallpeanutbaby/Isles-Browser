using System.Text.Json.Serialization;

namespace IslesBrowser.Cli;

/// <summary>
/// CLI 结构化输出源生成 JSON 序列化上下文（零反射，兼容 NativeAOT）。
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(CliOutputModels.DiagnoseResult))]
[JsonSerializable(typeof(CliOutputModels.ServeReadyResult))]
[JsonSerializable(typeof(CliOutputModels.ScreenshotFileResult))]
[JsonSerializable(typeof(CliOutputModels.CookieExportFileResult))]
[JsonSerializable(typeof(CliOutputModels.BatchRunProfileResult))]
[JsonSerializable(typeof(CliOutputModels.BatchRunSummary))]
internal sealed partial class CliJsonContext : JsonSerializerContext
{
}
