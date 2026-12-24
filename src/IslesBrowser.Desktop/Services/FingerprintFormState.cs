using System.Globalization;
using System.Security.Cryptography;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Desktop.Views;

namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 细粒度自定义指纹微调弹窗的纯表单状态模型（无 UI 依赖，可独立单测）。
/// 负责将现有 <see cref="BrowserProfile"/> 与 <see cref="FingerprintOverrides"/> 映射为表单字符串，
/// 并在保存前解析、强校验转换为合法 <see cref="ProfileDraft"/>，同时支持一键重摇随机种子与重置自动默认。
/// </summary>
public sealed record FingerprintFormState
{
    /// <summary>
    /// 下拉选择框中代表“自动（使用确定性默认值或随出口 IP 对齐）”的保留值。
    /// </summary>
    public const string AutoOptionValue = "__auto__";

    /// <summary>
    /// 分辨率下拉框中代表“手动输入自定义宽高”的保留值。
    /// </summary>
    public const string CustomResolutionValue = "__custom__";

    /// <summary>
    /// WebGPU 模式下拉框中代表“自动对齐 WebGL 厂商”的选项值。
    /// </summary>
    public const string WebGpuMatchValue = "match";

    /// <summary>
    /// WebGPU 模式下拉框中代表“显式禁用 WebGPU 适配器（<c>gpu.noWebgpuAdapter=true</c>）”的选项值。
    /// </summary>
    public const string WebGpuDisabledValue = "disabled";

    /// <summary>
    /// 电池状态下拉框中代表“充电中”的选项值。
    /// </summary>
    public const string BatteryChargingValue = "charging";

    /// <summary>
    /// 电池状态下拉框中代表“放电中”的选项值。
    /// </summary>
    public const string BatteryDischargingValue = "discharging";

    private static readonly string[] BuiltInResolutionPresets =
    [
        "1920x1080",
        "2560x1440",
        "1680x1050",
        "1440x900",
        "3840x2160",
    ];

    /// <summary>环境名称输入文本。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>分组名输入文本。</summary>
    public string GroupName { get; init; } = string.Empty;

    /// <summary>绑定的代理 GUID 或 <see cref="CreateProfileDialogView.DirectProxyOptionValue"/>。</summary>
    public string ProxySelection { get; init; } = CreateProfileDialogView.DirectProxyOptionValue;

    /// <summary>备注输入文本。</summary>
    public string Notes { get; init; } = string.Empty;

    /// <summary>GPU 预设标识或 <see cref="AutoOptionValue"/>。</summary>
    public string GpuPreset { get; init; } = AutoOptionValue;

    /// <summary>WebGPU 模式（<see cref="WebGpuMatchValue"/> 或 <see cref="WebGpuDisabledValue"/>）。</summary>
    public string WebGpuMode { get; init; } = WebGpuMatchValue;

    /// <summary>CPU 核心数选择或 <see cref="AutoOptionValue"/>。</summary>
    public string CpuCores { get; init; } = AutoOptionValue;

    /// <summary>内存 GB 选择或 <see cref="AutoOptionValue"/>。</summary>
    public string DeviceMemory { get; init; } = AutoOptionValue;

    /// <summary>可选最大触控点数文本（<c>0..32</c>）。</summary>
    public string MaxTouchPoints { get; init; } = string.Empty;

    /// <summary>分辨率预设选择（<see cref="AutoOptionValue"/>、<see cref="CustomResolutionValue"/> 或 <c>WxH</c>）。</summary>
    public string ResolutionPreset { get; init; } = AutoOptionValue;

    /// <summary>自定义分辨率宽度文本（仅在 <see cref="ResolutionPreset"/> 为自定义时生效）。</summary>
    public string CustomWidth { get; init; } = string.Empty;

    /// <summary>自定义分辨率高度文本（仅在 <see cref="ResolutionPreset"/> 为自定义时生效）。</summary>
    public string CustomHeight { get; init; } = string.Empty;

    /// <summary>设备像素比选择或 <see cref="AutoOptionValue"/>。</summary>
    public string DevicePixelRatio { get; init; } = AutoOptionValue;

    /// <summary>地区预设代码或 <see cref="AutoOptionValue"/>。</summary>
    public string RegionCode { get; init; } = AutoOptionValue;

    /// <summary>可选自定义 IANA 时区文本。</summary>
    public string Timezone { get; init; } = string.Empty;

    /// <summary>可选自定义 BCP-47 Locale 文本。</summary>
    public string Locale { get; init; } = string.Empty;

    /// <summary>可选自定义纬度文本。</summary>
    public string Latitude { get; init; } = string.Empty;

    /// <summary>可选自定义经度文本。</summary>
    public string Longitude { get; init; } = string.Empty;

    /// <summary>可选自定义 WebRTC 公网 IPv4 文本。</summary>
    public string WebRtcPublicIp { get; init; } = string.Empty;

    /// <summary>网络有效类型选择或 <see cref="AutoOptionValue"/>。</summary>
    public string NetEffectiveType { get; init; } = AutoOptionValue;

    /// <summary>电池状态选择（<see cref="AutoOptionValue"/>、<see cref="BatteryChargingValue"/> 或 <see cref="BatteryDischargingValue"/>）。</summary>
    public string BatteryMode { get; init; } = AutoOptionValue;

    /// <summary>可选自定义电池电量文本（<c>0.0..1.0</c>）。</summary>
    public string BatteryLevel { get; init; } = string.Empty;

    /// <summary>可选自定义 Canvas 种子文本（32 位有符号整数）。</summary>
    public string CanvasSeed { get; init; } = string.Empty;

    /// <summary>可选自定义字形推进量种子文本（32 位有符号整数）。</summary>
    public string ClientRectsSeed { get; init; } = string.Empty;

    /// <summary>可选自定义 Audio 种子文本（32 位有符号整数）。</summary>
    public string AudioSeed { get; init; } = string.Empty;

    /// <summary>每行一条每次启动自动打开的绝对 <c>http(s)://</c> 启动页 URL 文本。</summary>
    public string StartupUrlsText { get; init; } = string.Empty;

    /// <summary>每行一条预置书签文本（支持 <c>标题 | https://...</c> 或 <c>分组 | 标题 | https://...</c>）。</summary>
    public string BookmarksText { get; init; } = string.Empty;

    /// <summary>每行一条独立未打包浏览器扩展根目录绝对路径（需含 <c>manifest.json</c>）。</summary>
    public string ExtensionPathsText { get; init; } = string.Empty;

    /// <summary>
    /// 从既有 <see cref="BrowserProfile"/> 初始化细粒度指纹编辑表单状态。
    /// </summary>
    /// <param name="profile">待编辑的环境对象。</param>
    /// <returns>初始化后的表单状态。</returns>
    public static FingerprintFormState FromProfile(BrowserProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var ov = profile.FingerprintOverrides;

        var resPreset = AutoOptionValue;
        var customW = string.Empty;
        var customH = string.Empty;
        if (ov?.ScreenWidth is int sw && ov.ScreenHeight is int sh)
        {
            var token = $"{sw.ToString(CultureInfo.InvariantCulture)}x{sh.ToString(CultureInfo.InvariantCulture)}";
            if (BuiltInResolutionPresets.Contains(token, StringComparer.Ordinal))
            {
                resPreset = token;
            }
            else
            {
                resPreset = CustomResolutionValue;
                customW = sw.ToString(CultureInfo.InvariantCulture);
                customH = sh.ToString(CultureInfo.InvariantCulture);
            }
        }

        var batteryMode = ov?.BatteryCharging switch
        {
            true => BatteryChargingValue,
            false => BatteryDischargingValue,
            null => AutoOptionValue,
        };

        return new FingerprintFormState
        {
            Name = profile.Name,
            GroupName = profile.GroupName ?? string.Empty,
            ProxySelection = profile.ProxyId?.ToString("D") ?? CreateProfileDialogView.DirectProxyOptionValue,
            Notes = profile.Notes ?? string.Empty,
            GpuPreset = ov?.GpuPresetId ?? AutoOptionValue,
            WebGpuMode = ov?.NoWebGpuAdapter == true ? WebGpuDisabledValue : WebGpuMatchValue,
            CpuCores = ov?.HardwareConcurrency?.ToString(CultureInfo.InvariantCulture) ?? AutoOptionValue,
            DeviceMemory = ov?.DeviceMemory?.ToString(CultureInfo.InvariantCulture) ?? AutoOptionValue,
            MaxTouchPoints = ov?.MaxTouchPoints?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ResolutionPreset = resPreset,
            CustomWidth = customW,
            CustomHeight = customH,
            DevicePixelRatio = ov?.DevicePixelRatio?.ToString("G17", CultureInfo.InvariantCulture) ?? AutoOptionValue,
            RegionCode = ov?.RegionCode ?? AutoOptionValue,
            Timezone = ov?.Timezone ?? string.Empty,
            Locale = ov?.Locale ?? string.Empty,
            Latitude = ov?.Latitude?.ToString("G17", CultureInfo.InvariantCulture) ?? string.Empty,
            Longitude = ov?.Longitude?.ToString("G17", CultureInfo.InvariantCulture) ?? string.Empty,
            WebRtcPublicIp = ov?.WebRtcPublicIp ?? string.Empty,
            NetEffectiveType = ov?.NetEffectiveType ?? AutoOptionValue,
            BatteryMode = batteryMode,
            BatteryLevel = ov?.BatteryLevel?.ToString("G17", CultureInfo.InvariantCulture) ?? string.Empty,
            CanvasSeed = ov?.CanvasSeed?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ClientRectsSeed = ov?.ClientRectsSeed?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            AudioSeed = ov?.AudioSeed?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            StartupUrlsText = ProfileStartupValidator.FormatStartupUrlsText(profile.StartupUrls),
            BookmarksText = ProfileStartupValidator.FormatBookmarksText(profile.Bookmarks),
            ExtensionPathsText = ProfileExtensionValidator.FormatExtensionPathsText(profile.ExtensionPaths),
        };
    }

    /// <summary>
    /// 使用密码学安全随机数重摇 Canvas、ClientRects 与 Audio 三项确定性噪声种子。
    /// </summary>
    /// <returns>更新种子后的新表单状态。</returns>
    public FingerprintFormState WithRerolledSeeds()
    {
        Span<byte> bytes = stackalloc byte[12];
        RandomNumberGenerator.Fill(bytes);
        var canvas = BitConverter.ToInt32(bytes[..4]);
        var rects = BitConverter.ToInt32(bytes[4..8]);
        var audio = BitConverter.ToInt32(bytes[8..12]);
        return this with
        {
            CanvasSeed = canvas.ToString(CultureInfo.InvariantCulture),
            ClientRectsSeed = rects.ToString(CultureInfo.InvariantCulture),
            AudioSeed = audio.ToString(CultureInfo.InvariantCulture),
        };
    }

    /// <summary>
    /// 保留环境基础元数据（名称、分组、代理、备注、启动页与书签），将全部细粒度指纹微调项恢复为自动默认。
    /// </summary>
    /// <returns>指纹覆写已清空的新表单状态。</returns>
    public FingerprintFormState WithResetFingerprint() =>
        new()
        {
            Name = Name,
            GroupName = GroupName,
            ProxySelection = ProxySelection,
            Notes = Notes,
            StartupUrlsText = StartupUrlsText,
            BookmarksText = BookmarksText,
            ExtensionPathsText = ExtensionPathsText,
        };

    /// <summary>
    /// 将真实世界硬件设备档案（GPU/CPU/内存/分辨率/DPR/触控点）应用到当前表单，并自动重摇三项噪声种子。
    /// </summary>
    /// <param name="archetype">目标真实硬件设备档案。</param>
    /// <returns>应用后的新表单状态。</returns>
    public FingerprintFormState WithHardwareArchetype(HardwareDeviceArchetype archetype)
    {
        ArgumentNullException.ThrowIfNull(archetype);
        var ov = HardwareProfileCorpus.ToOverrides(archetype, rerollNoiseSeeds: true);
        var token = $"{archetype.ScreenWidth.ToString(CultureInfo.InvariantCulture)}x{archetype.ScreenHeight.ToString(CultureInfo.InvariantCulture)}";
        var isBuiltIn = BuiltInResolutionPresets.Contains(token, StringComparer.Ordinal);
        return this with
        {
            GpuPreset = archetype.GpuPresetId,
            WebGpuMode = WebGpuMatchValue,
            CpuCores = archetype.HardwareConcurrency.ToString(CultureInfo.InvariantCulture),
            DeviceMemory = archetype.DeviceMemory.ToString(CultureInfo.InvariantCulture),
            MaxTouchPoints = archetype.MaxTouchPoints.ToString(CultureInfo.InvariantCulture),
            ResolutionPreset = isBuiltIn ? token : CustomResolutionValue,
            CustomWidth = isBuiltIn ? string.Empty : archetype.ScreenWidth.ToString(CultureInfo.InvariantCulture),
            CustomHeight = isBuiltIn ? string.Empty : archetype.ScreenHeight.ToString(CultureInfo.InvariantCulture),
            DevicePixelRatio = archetype.DevicePixelRatio.ToString("G17", CultureInfo.InvariantCulture),
            CanvasSeed = ov.CanvasSeed?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ClientRectsSeed = ov.ClientRectsSeed?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            AudioSeed = ov.AudioSeed?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        };
    }

    /// <summary>
    /// 仅解析并校验细粒度指纹覆写对象（供实时预览与草稿构造复用）。
    /// </summary>
    /// <returns>通过校验的 <see cref="FingerprintOverrides"/>，全自动时返回 <see langword="null"/>。</returns>
    public FingerprintOverrides? BuildOverrides()
    {
        int? width = null;
        int? height = null;
        if (string.Equals(ResolutionPreset, CustomResolutionValue, StringComparison.Ordinal))
        {
            width = ParseOptionalInt(CustomWidth, "Screen width");
            height = ParseOptionalInt(CustomHeight, "Screen height");
            if (!width.HasValue || !height.HasValue)
            {
                throw new ArgumentException("Custom resolution requires both width and height integers (320..16384).");
            }
        }
        else if (!IsAuto(ResolutionPreset))
        {
            var parts = ResolutionPreset.Split('x', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 ||
                !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pw) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ph))
            {
                throw new ArgumentException($"Invalid resolution preset '{ResolutionPreset}'.");
            }

            width = pw;
            height = ph;
        }

        bool? batteryCharging = BatteryMode switch
        {
            BatteryChargingValue => true,
            BatteryDischargingValue => false,
            _ => null,
        };

        var candidate = new FingerprintOverrides
        {
            GpuPresetId = IsAuto(GpuPreset) ? null : GpuPreset,
            NoWebGpuAdapter = string.Equals(WebGpuMode, WebGpuDisabledValue, StringComparison.Ordinal),
            HardwareConcurrency = IsAuto(CpuCores) ? null : ParseRequiredInt(CpuCores, "CPU cores"),
            DeviceMemory = IsAuto(DeviceMemory) ? null : ParseRequiredInt(DeviceMemory, "Device memory"),
            MaxTouchPoints = ParseOptionalInt(MaxTouchPoints, "Max touch points"),
            ScreenWidth = width,
            ScreenHeight = height,
            DevicePixelRatio = IsAuto(DevicePixelRatio) ? null : ParseRequiredDouble(DevicePixelRatio, "Device pixel ratio"),
            RegionCode = IsAuto(RegionCode) ? null : RegionCode,
            Timezone = string.IsNullOrWhiteSpace(Timezone) ? null : Timezone.Trim(),
            Locale = string.IsNullOrWhiteSpace(Locale) ? null : Locale.Trim(),
            Latitude = ParseOptionalDouble(Latitude, "Latitude"),
            Longitude = ParseOptionalDouble(Longitude, "Longitude"),
            WebRtcPublicIp = string.IsNullOrWhiteSpace(WebRtcPublicIp) ? null : WebRtcPublicIp.Trim(),
            NetEffectiveType = IsAuto(NetEffectiveType) ? null : NetEffectiveType,
            BatteryCharging = batteryCharging,
            BatteryLevel = ParseOptionalDouble(BatteryLevel, "Battery level"),
            CanvasSeed = ParseOptionalInt(CanvasSeed, "Canvas seed"),
            ClientRectsSeed = ParseOptionalInt(ClientRectsSeed, "ClientRects seed"),
            AudioSeed = ParseOptionalInt(AudioSeed, "Audio seed"),
        };

        return candidate.NormalizeAndValidate();
    }

    /// <summary>
    /// 解析并验证完整环境编辑草稿（含基础元数据、细粒度指纹覆写、启动页与预置书签）。
    /// </summary>
    /// <returns>归一化并通过校验的 <see cref="ProfileDraft"/>。</returns>
    public ProfileDraft BuildDraft()
    {
        Guid? proxyId = Guid.TryParse(ProxySelection, out var parsedProxy) ? parsedProxy : null;
        var overrides = BuildOverrides();
        var startupUrls = ProfileStartupValidator.ParseStartupUrlsText(StartupUrlsText);
        var bookmarks = ProfileStartupValidator.ParseBookmarksText(BookmarksText);
        var extensionPaths = ProfileExtensionValidator.ParseExtensionPathsText(ExtensionPathsText);
        return new ProfileDraft(Name, GroupName, proxyId, Notes, overrides, startupUrls, bookmarks, extensionPaths).NormalizeAndValidate();
    }

    /// <summary>判断下拉值是否为自动占位符。</summary>
    /// <param name="value">下拉框值。</param>
    /// <returns>为自动占位或空时返回 <see langword="true"/>。</returns>
    private static bool IsAuto(string? value) =>
        string.IsNullOrWhiteSpace(value) || string.Equals(value, AutoOptionValue, StringComparison.Ordinal);

    /// <summary>解析可选 32 位整数输入框文本。</summary>
    /// <param name="raw">原始文本。</param>
    /// <param name="fieldName">字段名称（用于错误提示）。</param>
    /// <returns>解析值或 <see langword="null"/>。</returns>
    private static int? ParseOptionalInt(string? raw, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var val))
        {
            throw new ArgumentException($"{fieldName} must be a valid 32-bit integer.");
        }

        return val;
    }

    /// <summary>解析必填 32 位整数选择值。</summary>
    /// <param name="raw">原始文本。</param>
    /// <param name="fieldName">字段名称。</param>
    /// <returns>解析后的整数。</returns>
    private static int ParseRequiredInt(string raw, string fieldName) =>
        ParseOptionalInt(raw, fieldName) ?? throw new ArgumentException($"{fieldName} must be a valid 32-bit integer.");

    /// <summary>解析可选浮点数输入框文本。</summary>
    /// <param name="raw">原始文本。</param>
    /// <param name="fieldName">字段名称（用于错误提示）。</param>
    /// <returns>解析值或 <see langword="null"/>。</returns>
    private static double? ParseOptionalDouble(string? raw, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var val) || !double.IsFinite(val))
        {
            throw new ArgumentException($"{fieldName} must be a valid number.");
        }

        return val;
    }

    /// <summary>解析必填浮点数选择值。</summary>
    /// <param name="raw">原始文本。</param>
    /// <param name="fieldName">字段名称。</param>
    /// <returns>解析后的浮点数。</returns>
    private static double ParseRequiredDouble(string raw, string fieldName) =>
        ParseOptionalDouble(raw, fieldName) ?? throw new ArgumentException($"{fieldName} must be a valid number.");
}
