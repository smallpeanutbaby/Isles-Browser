using System.Text.Json.Serialization;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 基础设施层自动化 API 源生成 JSON 序列化上下文（零反射，完整兼容 NativeAOT）。
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AutomationApiModels.ErrorResponse))]
[JsonSerializable(typeof(AutomationApiModels.HealthResponse))]
[JsonSerializable(typeof(AutomationApiModels.ProfileItemResponse))]
[JsonSerializable(typeof(AutomationApiModels.ProfilesListResponse))]
[JsonSerializable(typeof(AutomationApiModels.CreateProfileRequest))]
[JsonSerializable(typeof(AutomationApiModels.DeleteProfileResponse))]
[JsonSerializable(typeof(AutomationApiModels.ProxiesListResponse))]
[JsonSerializable(typeof(AutomationApiModels.BatchImportProxiesRequest))]
[JsonSerializable(typeof(AutomationApiModels.BatchImportProxiesResponse))]
[JsonSerializable(typeof(AutomationApiModels.LaunchProfileRequest))]
[JsonSerializable(typeof(AutomationApiModels.StopProfileRequest))]
[JsonSerializable(typeof(AutomationApiModels.SessionsListResponse))]
[JsonSerializable(typeof(AutomationApiModels.StopSessionResponse))]
[JsonSerializable(typeof(AutomationApiModels.TargetsListResponse))]
[JsonSerializable(typeof(AutomationApiModels.CookieImportResponse))]
[JsonSerializable(typeof(AutomationApiModels.NavigateRequest))]
[JsonSerializable(typeof(AutomationApiModels.NavigateResponse))]
[JsonSerializable(typeof(AutomationApiModels.ObserveRequest))]
[JsonSerializable(typeof(AutomationApiModels.EvalRequest))]
[JsonSerializable(typeof(AutomationApiModels.EvalResponse))]
[JsonSerializable(typeof(AutomationApiModels.ScreenshotRequest))]
[JsonSerializable(typeof(AutomationApiModels.ScreenshotResponse))]
[JsonSerializable(typeof(AutomationApiModels.CdpCommandRequest))]
[JsonSerializable(typeof(AutomationApiModels.CdpCommandResponse))]
[JsonSerializable(typeof(BrowserProfile))]
[JsonSerializable(typeof(FingerprintOverrides))]
[JsonSerializable(typeof(ProxyServer))]
[JsonSerializable(typeof(ProfileSessionInfo))]
[JsonSerializable(typeof(BrowserCookie))]
[JsonSerializable(typeof(CookieExportEnvelope))]
[JsonSerializable(typeof(CookieImportError))]
[JsonSerializable(typeof(CdpTargetInfo))]
[JsonSerializable(typeof(PageObservation))]
[JsonSerializable(typeof(AutomationDiscoveryInfo))]
public sealed partial class AutomationApiJsonContext : JsonSerializerContext
{
}
