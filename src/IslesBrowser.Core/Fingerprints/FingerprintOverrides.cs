using System.Text.Json;
using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Fingerprints;

/// <summary>
/// 单个浏览器环境的可选细粒度指纹覆写配置；任意留空（<see langword="null"/>）字段自动回退至基于环境 ID 的确定性默认值或出口地理对齐值。
/// 所有非空字段在保存与生成前均按 C++ 内核 <c>isles-0010</c>/<c>0011</c>/<c>0016</c>/<c>0017</c> 约束严格预检，杜绝落盘非法配置。
/// </summary>
[JsonConverter(typeof(FingerprintOverridesJsonConverter))]
public sealed record FingerprintOverrides
{
    private static readonly int[] ValidMemoryBuckets = [2, 4, 8, 16, 32];
    private static readonly string[] ValidNetTypes = ["slow-2g", "2g", "3g", "4g"];

    /// <summary>
    /// 可选逻辑 CPU 核心数覆写（<c>1..128</c>）。
    /// </summary>
    [JsonPropertyName("hardwareConcurrency")]
    public int? HardwareConcurrency { get; init; }

    /// <summary>
    /// 可选设备内存容量覆写（GB，须为 <c>2</c>、<c>4</c>、<c>8</c>、<c>16</c> 或 <c>32</c>）。
    /// </summary>
    [JsonPropertyName("deviceMemory")]
    public int? DeviceMemory { get; init; }

    /// <summary>
    /// 可选最大触控点数覆写（<c>0..32</c>）。
    /// </summary>
    [JsonPropertyName("maxTouchPoints")]
    public int? MaxTouchPoints { get; init; }

    /// <summary>
    /// 可选屏幕逻辑宽度覆写（<c>320..16384</c>，须与 <see cref="ScreenHeight"/> 成对设置）。
    /// </summary>
    [JsonPropertyName("screenWidth")]
    public int? ScreenWidth { get; init; }

    /// <summary>
    /// 可选屏幕逻辑高度覆写（<c>320..16384</c>，须与 <see cref="ScreenWidth"/> 成对设置）。
    /// </summary>
    [JsonPropertyName("screenHeight")]
    public int? ScreenHeight { get; init; }

    /// <summary>
    /// 可选设备像素比（DPR）覆写（<c>0.5..5.0</c>）。
    /// </summary>
    [JsonPropertyName("devicePixelRatio")]
    public double? DevicePixelRatio { get; init; }

    /// <summary>
    /// 可选桌面端 GPU 预设标识（见 <see cref="FingerprintPersonaGenerator.GpuPresets"/>，自动保证 WebGL 与 WebGPU 厂商一致）。
    /// </summary>
    [JsonPropertyName("gpuPresetId")]
    public string? GpuPresetId { get; init; }

    /// <summary>
    /// 是否显式禁用 WebGPU 适配器（设为 <see langword="true"/> 时输出 <c>gpu.noWebgpuAdapter = true</c> 并省略 <c>gpu.webgpu.*</c>，满足 <c>isles-0017</c> 互斥约束）。
    /// </summary>
    [JsonPropertyName("noWebgpuAdapter")]
    public bool NoWebGpuAdapter { get; init; }

    /// <summary>
    /// 可选固定区域预设代码（如 <c>US</c>、<c>GB</c>、<c>DE</c>、<c>JP</c>、<c>SG</c>、<c>HK</c>、<c>TW</c>、<c>CN</c>）；为空时自动跟随出口 IP 地区。
    /// </summary>
    [JsonPropertyName("regionCode")]
    public string? RegionCode { get; init; }

    /// <summary>
    /// 可选显式 IANA 时区覆写（如 <c>America/Los_Angeles</c>、<c>Asia/Tokyo</c>）。
    /// </summary>
    [JsonPropertyName("timezone")]
    public string? Timezone { get; init; }

    /// <summary>
    /// 可选显式 BCP-47 区域语言覆写（如 <c>en-US</c>、<c>ja-JP</c>）。
    /// </summary>
    [JsonPropertyName("locale")]
    public string? Locale { get; init; }

    /// <summary>
    /// 可选地理位置纬度覆写（<c>-90..90</c>，须与 <see cref="Longitude"/> 成对设置）。
    /// </summary>
    [JsonPropertyName("latitude")]
    public double? Latitude { get; init; }

    /// <summary>
    /// 可选地理位置经度覆写（<c>-180..180</c>，须与 <see cref="Latitude"/> 成对设置）。
    /// </summary>
    [JsonPropertyName("longitude")]
    public double? Longitude { get; init; }

    /// <summary>
    /// 可选 WebRTC 合成候选公网 IPv4 覆写（标准点分十进制 IPv4；策略始终锁定 <c>disable_non_proxied_udp</c>）。
    /// </summary>
    [JsonPropertyName("webrtcPublicIp")]
    public string? WebRtcPublicIp { get; init; }

    /// <summary>
    /// 可选网络有效类型覆写（<c>slow-2g</c>、<c>2g</c>、<c>3g</c> 或 <c>4g</c>）。
    /// </summary>
    [JsonPropertyName("netEffectiveType")]
    public string? NetEffectiveType { get; init; }

    /// <summary>
    /// 可选电池充电状态覆写。
    /// </summary>
    [JsonPropertyName("batteryCharging")]
    public bool? BatteryCharging { get; init; }

    /// <summary>
    /// 可选电池电量比例覆写（<c>0.0..1.0</c>）。
    /// </summary>
    [JsonPropertyName("batteryLevel")]
    public double? BatteryLevel { get; init; }

    /// <summary>
    /// 可选 Canvas 2D 微扰确定性种子覆写（32 位有符号整数）。
    /// </summary>
    [JsonPropertyName("canvasSeed")]
    public int? CanvasSeed { get; init; }

    /// <summary>
    /// 可选字形推进量（ClientRects）微扰确定性种子覆写（32 位有符号整数）。
    /// </summary>
    [JsonPropertyName("clientRectsSeed")]
    public int? ClientRectsSeed { get; init; }

    /// <summary>
    /// 可选 WebAudio 微扰确定性种子覆写（32 位有符号整数）。
    /// </summary>
    [JsonPropertyName("audioSeed")]
    public int? AudioSeed { get; init; }

    /// <summary>
    /// 判断当前覆写对象是否全部为空或默认值（即完全采用自动指纹）。
    /// </summary>
    [JsonIgnore]
    public bool IsEmpty =>
        HardwareConcurrency is null &&
        DeviceMemory is null &&
        MaxTouchPoints is null &&
        ScreenWidth is null &&
        ScreenHeight is null &&
        DevicePixelRatio is null &&
        string.IsNullOrWhiteSpace(GpuPresetId) &&
        !NoWebGpuAdapter &&
        string.IsNullOrWhiteSpace(RegionCode) &&
        string.IsNullOrWhiteSpace(Timezone) &&
        string.IsNullOrWhiteSpace(Locale) &&
        Latitude is null &&
        Longitude is null &&
        string.IsNullOrWhiteSpace(WebRtcPublicIp) &&
        string.IsNullOrWhiteSpace(NetEffectiveType) &&
        BatteryCharging is null &&
        BatteryLevel is null &&
        CanvasSeed is null &&
        ClientRectsSeed is null &&
        AudioSeed is null;

    /// <summary>
    /// 归一化字符串字段并按内核强校验规则验证全部覆写项；若所有字段均为空则返回 <see langword="null"/>。
    /// </summary>
    /// <returns>
    /// 归一化且通过校验的 <see cref="FingerprintOverrides"/>，或全空时的 <see langword="null"/>。
    /// </returns>
    public FingerprintOverrides? NormalizeAndValidate()
    {
        var gpuPresetId = NormalizeOptional(GpuPresetId)?.ToLowerInvariant();
        var regionCode = NormalizeOptional(RegionCode)?.ToUpperInvariant();
        var timezone = NormalizeOptional(Timezone);
        var locale = NormalizeOptional(Locale);
        var publicIp = NormalizeOptional(WebRtcPublicIp);
        var netType = NormalizeOptional(NetEffectiveType)?.ToLowerInvariant();

        var normalized = this with
        {
            GpuPresetId = gpuPresetId,
            RegionCode = regionCode,
            Timezone = timezone,
            Locale = locale,
            WebRtcPublicIp = publicIp,
            NetEffectiveType = netType,
        };

        if (normalized.IsEmpty)
        {
            return null;
        }

        if (normalized.HardwareConcurrency is int cores && (cores < 1 || cores > 128))
        {
            throw new ArgumentException("Hardware concurrency must be between 1 and 128.", nameof(HardwareConcurrency));
        }

        if (normalized.DeviceMemory is int mem && !ValidMemoryBuckets.Contains(mem))
        {
            throw new ArgumentException("Device memory must be one of 2, 4, 8, 16, or 32 GB.", nameof(DeviceMemory));
        }

        if (normalized.MaxTouchPoints is int touch && (touch < 0 || touch > 32))
        {
            throw new ArgumentException("Max touch points must be between 0 and 32.", nameof(MaxTouchPoints));
        }

        if (normalized.ScreenWidth.HasValue != normalized.ScreenHeight.HasValue)
        {
            throw new ArgumentException("Screen width and height must both be set or both left automatic.");
        }

        if (normalized.ScreenWidth is int w && (w < 320 || w > 16384))
        {
            throw new ArgumentException("Screen width must be between 320 and 16384.", nameof(ScreenWidth));
        }

        if (normalized.ScreenHeight is int h && (h < 320 || h > 16384))
        {
            throw new ArgumentException("Screen height must be between 320 and 16384.", nameof(ScreenHeight));
        }

        if (normalized.DevicePixelRatio is double dpr && (!double.IsFinite(dpr) || dpr < 0.5 || dpr > 5.0))
        {
            throw new ArgumentException("Device pixel ratio must be between 0.5 and 5.0.", nameof(DevicePixelRatio));
        }

        if (gpuPresetId is not null && FingerprintPersonaGenerator.FindGpuPreset(gpuPresetId) is null)
        {
            throw new ArgumentException($"Unsupported GPU preset '{gpuPresetId}'.", nameof(GpuPresetId));
        }

        if (regionCode is not null && !FingerprintPersonaGenerator.SupportedRegionCodes.Contains(regionCode, StringComparer.Ordinal))
        {
            throw new ArgumentException($"Unsupported region preset '{regionCode}'.", nameof(RegionCode));
        }

        if (timezone is not null && !FingerprintPersonaGenerator.IsValidIanaTimezone(timezone))
        {
            throw new ArgumentException($"Invalid IANA timezone identifier '{timezone}'.", nameof(Timezone));
        }

        if (locale is not null && !FingerprintPersonaGenerator.IsValidLocaleTag(locale))
        {
            throw new ArgumentException($"Invalid BCP-47 locale tag '{locale}'.", nameof(Locale));
        }

        if (normalized.Latitude.HasValue != normalized.Longitude.HasValue)
        {
            throw new ArgumentException("Latitude and longitude must both be set or both left automatic.");
        }

        if (normalized.Latitude is double lat && (!double.IsFinite(lat) || lat < -90.0 || lat > 90.0))
        {
            throw new ArgumentException("Latitude must be between -90 and 90.", nameof(Latitude));
        }

        if (normalized.Longitude is double lon && (!double.IsFinite(lon) || lon < -180.0 || lon > 180.0))
        {
            throw new ArgumentException("Longitude must be between -180 and 180.", nameof(Longitude));
        }

        if (publicIp is not null && !FingerprintPersonaGenerator.IsValidIpv4(publicIp))
        {
            throw new ArgumentException($"WebRTC public IP '{publicIp}' must be a valid dotted IPv4 address.", nameof(WebRtcPublicIp));
        }

        if (netType is not null && !ValidNetTypes.Contains(netType, StringComparer.Ordinal))
        {
            throw new ArgumentException("Network effective type must be slow-2g, 2g, 3g, or 4g.", nameof(NetEffectiveType));
        }

        if (normalized.BatteryLevel is double level && (!double.IsFinite(level) || level < 0.0 || level > 1.0))
        {
            throw new ArgumentException("Battery level must be between 0.0 and 1.0.", nameof(BatteryLevel));
        }

        return normalized;
    }

    /// <summary>
    /// 使用源生成 JSON 上下文将覆写配置序列化为紧凑 JSON（空覆写返回 <see langword="null"/>）。
    /// </summary>
    /// <returns>
    /// 紧凑 JSON 文本或 <see langword="null"/>。
    /// </returns>
    public string? Serialize()
    {
        var clean = NormalizeAndValidate();
        return clean is null
            ? null
            : JsonSerializer.Serialize(clean, FingerprintOverridesJsonContext.Default.FingerprintOverrides);
    }

    /// <summary>
    /// 从持久化 JSON 文本反序列化并校验 <see cref="FingerprintOverrides"/>。
    /// </summary>
    /// <param name="json">
    /// 数据库中保存的可选 JSON 文本。
    /// </param>
    /// <returns>
    /// 反序列化并归一化后的覆写对象，空串返回 <see langword="null"/>。
    /// </returns>
    public static FingerprintOverrides? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        var parsed = JsonSerializer.Deserialize(json, FingerprintOverridesJsonContext.Default.FingerprintOverrides);
        return parsed?.NormalizeAndValidate();
    }

    /// <summary>
    /// 去除可选字符串首尾空白，空白串转为 <see langword="null"/>。
    /// </summary>
    /// <param name="raw">原始字符串。</param>
    /// <returns>去空白后的字符串或 <see langword="null"/>。</returns>
    private static string? NormalizeOptional(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
}
