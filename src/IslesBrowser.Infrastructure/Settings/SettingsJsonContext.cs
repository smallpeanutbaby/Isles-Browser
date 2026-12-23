using System.Text.Json.Serialization;
using IslesBrowser.Core.Settings;

namespace IslesBrowser.Infrastructure.Settings;

/// <summary>
/// 为本机 <see cref="AppSettings"/> 提供编译期源生成的 JSON 序列化上下文，满足 NativeAOT 零反射要求。
/// </summary>
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext
{
}
