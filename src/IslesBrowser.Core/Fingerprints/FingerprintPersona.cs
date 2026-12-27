namespace IslesBrowser.Core.Fingerprints;

/// <summary>
/// 完整的桌面端浏览器指纹人格快照，与 Isles Browser 内核 <c>schema_version = 1</c> 严格校验规则（<c>isles-0010</c>/<c>0016</c>/<c>0017</c>）一一对应。
/// </summary>
public sealed record FingerprintPersona
{
    /// <summary>
    /// 当前内核支持的指纹配置协议版本号。
    /// </summary>
    public const int SupportedSchemaVersion = 1;

    /// <summary>
    /// 内核唯一允许的防漏 IP WebRTC 路由策略。
    /// </summary>
    public const string RequiredWebRtcPolicy = "disable_non_proxied_udp";

    /// <summary>
    /// 配置协议版本号（固定为 1）。
    /// </summary>
    public int SchemaVersion { get; init; } = SupportedSchemaVersion;

    /// <summary>
    /// Canvas 2D 像素微扰确定性种子（32 位有符号整数）。
    /// </summary>
    public required int CanvasSeed { get; init; }

    /// <summary>
    /// 字形推进量（<c>isles-0018</c>）微扰确定性种子（32 位有符号整数）。
    /// </summary>
    public required int ClientRectsSeed { get; init; }

    /// <summary>
    /// WebAudio 节点微扰确定性种子（32 位有符号整数）。
    /// </summary>
    public required int AudioSeed { get; init; }

    /// <summary>
    /// HTTP 与 <c>navigator.userAgent</c> 一致的桌面端 User-Agent 字符串。
    /// </summary>
    public required string UserAgent { get; init; }

    /// <summary>
    /// <c>navigator.platform</c> 值（Windows 桌面端固定为 <c>Win32</c>）。
    /// </summary>
    public required string NavigatorPlatform { get; init; }

    /// <summary>
    /// <c>navigator.languages</c> 有序语言偏好列表。
    /// </summary>
    public required IReadOnlyList<string> Languages { get; init; }

    /// <summary>
    /// 逻辑 CPU 核心数（<c>1..128</c>）。
    /// </summary>
    public required int HardwareConcurrency { get; init; }

    /// <summary>
    /// 近似设备内存容量（GB，须为 Chrome 标准档位 <c>2/4/8/16/32</c> 之一）。
    /// </summary>
    public required int DeviceMemory { get; init; }

    /// <summary>
    /// 最大触控点数（桌面端默认为 0）。
    /// </summary>
    public int MaxTouchPoints { get; init; }

    /// <summary>
    /// Client Hints 平台名（如 <c>Windows</c>）。
    /// </summary>
    public required string ClientHintsPlatform { get; init; }

    /// <summary>
    /// Client Hints 操作系统版本（如 <c>15.0.0</c>）。
    /// </summary>
    public required string ClientHintsPlatformVersion { get; init; }

    /// <summary>
    /// Client Hints CPU 架构（如 <c>x86</c>）。
    /// </summary>
    public required string ClientHintsArchitecture { get; init; }

    /// <summary>
    /// Client Hints 位数（如 <c>64</c>）。
    /// </summary>
    public required string ClientHintsBitness { get; init; }

    /// <summary>
    /// Client Hints 完整浏览器版本号（如 <c>159.0.8154.59</c>）。
    /// </summary>
    public required string ClientHintsFullVersion { get; init; }

    /// <summary>
    /// 低熵 Client Hints 品牌列表（每项为 <c>Brand/MajorVersion</c> 格式）。
    /// </summary>
    public required IReadOnlyList<string> ClientHintsBrands { get; init; }

    /// <summary>
    /// 高熵 Client Hints 完整品牌版本列表（每项为 <c>Brand/FullVersion</c> 格式）。
    /// </summary>
    public required IReadOnlyList<string> ClientHintsFullVersionList { get; init; }

    /// <summary>
    /// 屏幕总宽度（逻辑像素）。
    /// </summary>
    public required int ScreenWidth { get; init; }

    /// <summary>
    /// 屏幕总高度（逻辑像素）。
    /// </summary>
    public required int ScreenHeight { get; init; }

    /// <summary>
    /// 屏幕可用宽度（逻辑像素）。
    /// </summary>
    public required int ScreenAvailWidth { get; init; }

    /// <summary>
    /// 屏幕可用高度（扣除任务栏后逻辑像素）。
    /// </summary>
    public required int ScreenAvailHeight { get; init; }

    /// <summary>
    /// 屏幕色深（24/30/32/48）。
    /// </summary>
    public int ScreenColorDepth { get; init; } = 24;

    /// <summary>
    /// 设备像素比（<c>0.5..5</c>）。
    /// </summary>
    public required double DevicePixelRatio { get; init; }

    /// <summary>
    /// 经典滚动条宽度（Windows 默认 17px）。
    /// </summary>
    public int ScrollbarWidth { get; init; } = 17;

    /// <summary>
    /// WebGL <c>UNMASKED_VENDOR_WEBGL</c> 字符串（如 <c>Google Inc. (NVIDIA)</c>）。
    /// </summary>
    public required string WebGlVendor { get; init; }

    /// <summary>
    /// WebGL <c>UNMASKED_RENDERER_WEBGL</c> 字符串。
    /// </summary>
    public required string WebGlRenderer { get; init; }

    /// <summary>
    /// 是否显式禁用 WebGPU 适配器（为 <see langword="true"/> 时输出 <c>gpu.noWebgpuAdapter = true</c> 且不输出 <c>gpu.webgpu.*</c>）。
    /// </summary>
    public bool NoWebGpuAdapter { get; init; }

    /// <summary>
    /// WebGPU 适配器厂商名（<see cref="NoWebGpuAdapter"/> 为 <see langword="false"/> 时必填且须与 <see cref="WebGlVendor"/> 括号内厂商一致，满足 <c>isles-0017</c>）。
    /// </summary>
    public string? WebGpuVendor { get; init; }

    /// <summary>
    /// WebGPU 适配器架构名（如 <c>ada-lovelace</c>、<c>ampere</c>、<c>gen-12lp</c>）。
    /// </summary>
    public string? WebGpuArchitecture { get; init; }

    /// <summary>
    /// WebGPU 适配器描述文本。
    /// </summary>
    public string? WebGpuDescription { get; init; }

    /// <summary>
    /// 人格语音合成列表（每项严格符合 <c>name|lang|local</c> 或 <c>name|lang|remote</c>，满足 <c>isles-0016</c>）。
    /// </summary>
    public required IReadOnlyList<string> SpeechVoiceList { get; init; }

    /// <summary>
    /// 对网页隐藏的宿主机本地字体名列表（非空，防止暴露宿主地区字体）。
    /// </summary>
    public required IReadOnlyList<string> FontsHidden { get; init; }

    /// <summary>
    /// WebRTC 路由策略（固定为 <c>disable_non_proxied_udp</c>）。
    /// </summary>
    public string WebRtcIpHandlingPolicy { get; init; } = RequiredWebRtcPolicy;

    /// <summary>
    /// WebRTC 合成候选公网 IPv4 地址。
    /// </summary>
    public required string WebRtcPublicIp { get; init; }

    /// <summary>
    /// ICU IANA 时区标识（如 <c>America/New_York</c>）。
    /// </summary>
    public required string Timezone { get; init; }

    /// <summary>
    /// BCP-47 区域语言标识（如 <c>en-US</c>）。
    /// </summary>
    public required string Locale { get; init; }

    /// <summary>
    /// 地理位置纬度（<c>-90..90</c>）。
    /// </summary>
    public required double Latitude { get; init; }

    /// <summary>
    /// 地理位置经度（<c>-180..180</c>）。
    /// </summary>
    public required double Longitude { get; init; }

    /// <summary>
    /// 地理位置精度（米，须大于 0）。
    /// </summary>
    public double GeolocationAccuracy { get; init; } = 35.0;

    /// <summary>
    /// 电池是否处于充电状态（桌面端通常为 <see langword="true"/>）。
    /// </summary>
    public bool BatteryCharging { get; init; } = true;

    /// <summary>
    /// 电池电量比例（<c>0..1</c>）。
    /// </summary>
    public double BatteryLevel { get; init; } = 1.0;

    /// <summary>
    /// 距离充满的秒数（负值表示 <c>Infinity</c>）。
    /// </summary>
    public double BatteryChargingTime { get; init; }

    /// <summary>
    /// 距离电量耗尽的秒数（负值表示 <c>Infinity</c>）。
    /// </summary>
    public double BatteryDischargingTime { get; init; } = -1;

    /// <summary>
    /// 网络有效类型（<c>slow-2g</c>、<c>2g</c>、<c>3g</c> 或 <c>4g</c>）。
    /// </summary>
    public string NetEffectiveType { get; init; } = "4g";

    /// <summary>
    /// 窗口标题栏、任务栏与环境徽章显示的环境名称（由补丁 0904/0905 读取）。
    /// </summary>
    public required string WindowProfileName { get; init; }
}
