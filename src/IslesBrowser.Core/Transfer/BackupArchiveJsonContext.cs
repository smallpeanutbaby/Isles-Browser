using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Transfer;

/// <summary>
/// 为工作区加密备份信封与导出载荷提供编译期源生成的 JSON 序列化上下文，确保 NativeAOT 零反射运行。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true)]
[JsonSerializable(typeof(WorkspaceExportPackage))]
[JsonSerializable(typeof(ProfileTemplateTransferRecord))]
[JsonSerializable(typeof(BackupArchiveEnvelope))]
internal sealed partial class BackupArchiveJsonContext : JsonSerializerContext
{
}
