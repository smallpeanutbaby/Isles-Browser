using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Environments;

/// <summary>
/// 用于环境启动页 URL 列表与预置书签列表持久化存储的 NativeAOT 源生成 JSON 上下文。
/// </summary>
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(List<ProfileBookmark>))]
public sealed partial class ProfileExtrasJsonContext : JsonSerializerContext
{
}
