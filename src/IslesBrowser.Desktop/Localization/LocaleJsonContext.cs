using System.Text.Json.Serialization;

namespace IslesBrowser.Desktop.Localization;

/// <summary>
/// 为嵌入式多语言 JSON 词条字典提供编译期源生成的序列化上下文，确保 NativeAOT 零反射加载。
/// </summary>
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class LocaleJsonContext : JsonSerializerContext
{
}
