using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Automation;

/// <summary>
/// 领域层自动化模型源生成 JSON 上下文（零反射，完整支持 NativeAOT 裁剪）。
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(BrowserCookie))]
[JsonSerializable(typeof(IReadOnlyList<BrowserCookie>))]
[JsonSerializable(typeof(List<BrowserCookie>))]
[JsonSerializable(typeof(CookieExportEnvelope))]
[JsonSerializable(typeof(CdpTargetInfo))]
[JsonSerializable(typeof(IReadOnlyList<CdpTargetInfo>))]
[JsonSerializable(typeof(PageInteractiveElement))]
[JsonSerializable(typeof(PageObservation))]
[JsonSerializable(typeof(AutomationDiscoveryInfo))]
public sealed partial class AutomationCoreJsonContext : JsonSerializerContext
{
}
