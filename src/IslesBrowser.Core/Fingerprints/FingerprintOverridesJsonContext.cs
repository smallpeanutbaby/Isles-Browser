using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Fingerprints;

/// <summary>
/// 用于 <see cref="FingerprintOverrides"/> 持久化与跨机备份的 NativeAOT 源生成 JSON 上下文。
/// </summary>
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(FingerprintOverrides))]
public sealed partial class FingerprintOverridesJsonContext : JsonSerializerContext
{
}
