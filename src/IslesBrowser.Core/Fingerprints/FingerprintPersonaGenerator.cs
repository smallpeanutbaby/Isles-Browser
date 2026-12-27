using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Environments;

namespace IslesBrowser.Core.Fingerprints;

/// <summary>
/// 基于环境唯一标识确定性生成合规桌面端指纹人格，并支持应用细粒度 <see cref="FingerprintOverrides"/> 自定义覆写，
/// 最终序列化为 Isles Browser 内核可接受的严格 JSON 配置。
/// 同一环境每次启动硬件/GPU/屏幕/微扰种子完全稳定，出口 IP、时区、语言与地理位置可随代理出口自动对齐或手动锁定。
/// </summary>
public static class FingerprintPersonaGenerator
{
    private const string DefaultFallbackPublicIp = "198.51.100.42";

    private static readonly double[] ValidDeviceMemoryBuckets = [2, 4, 8, 16, 32];
    private static readonly double[] ValidColorDepths = [24, 30, 32, 48];
    private static readonly string[] ValidNetEffectiveTypes = ["slow-2g", "2g", "3g", "4g"];

    private static readonly KernelConfigRule[] KernelConfigRules =
    [
        new("schema_version", KernelValueKind.Int, true),

        new("noise.canvasSeed", KernelValueKind.Int, true),
        new("noise.clientRectsSeed", KernelValueKind.Int, true),
        new("noise.audioSeed", KernelValueKind.Int, true),

        new("navigator.userAgent", KernelValueKind.String, true),
        new("navigator.platform", KernelValueKind.String, true),
        new("navigator.languages", KernelValueKind.StringList, true),
        new("navigator.hardwareConcurrency", KernelValueKind.Int, true),
        new("navigator.deviceMemory", KernelValueKind.Number, true),
        new("navigator.maxTouchPoints", KernelValueKind.Int, false),

        new("clientHints.platform", KernelValueKind.String, true),
        new("clientHints.platformVersion", KernelValueKind.String, true),
        new("clientHints.architecture", KernelValueKind.String, true),
        new("clientHints.bitness", KernelValueKind.String, true),
        new("clientHints.fullVersion", KernelValueKind.String, true),
        new("clientHints.brands", KernelValueKind.StringList, true),
        new("clientHints.fullVersionList", KernelValueKind.StringList, true),
        new("clientHints.model", KernelValueKind.String, false),
        new("clientHints.mobile", KernelValueKind.Bool, false),
        new("clientHints.wow64", KernelValueKind.Bool, false),
        new("clientHints.formFactors", KernelValueKind.StringList, false),

        new("screen.width", KernelValueKind.Int, true),
        new("screen.height", KernelValueKind.Int, true),
        new("screen.availWidth", KernelValueKind.Int, true),
        new("screen.availHeight", KernelValueKind.Int, true),
        new("screen.colorDepth", KernelValueKind.Int, true),
        new("screen.devicePixelRatio", KernelValueKind.Number, true),
        new("screen.availLeft", KernelValueKind.Int, false),
        new("screen.availTop", KernelValueKind.Int, false),
        new("screen.chromeWidthDelta", KernelValueKind.Int, false),
        new("screen.chromeHeightDelta", KernelValueKind.Int, false),
        new("screen.scrollbarWidth", KernelValueKind.Int, false),

        new("mobile.enabled", KernelValueKind.Bool, false),

        new("gpu.webglParams.UNMASKED_VENDOR_WEBGL", KernelValueKind.String, true),
        new("gpu.webglParams.UNMASKED_RENDERER_WEBGL", KernelValueKind.String, true),
        new("gpu.webglParams.*", KernelValueKind.IntOrString, false),
        new("gpu.shaderPrecision.*.*", KernelValueKind.String, false),
        new("gpu.webgl1Extensions", KernelValueKind.StringList, false),
        new("gpu.webgl2Extensions", KernelValueKind.StringList, false),
        new("gpu.webglExtensions", KernelValueKind.StringList, false),
        new("gpu.webgpu.features", KernelValueKind.StringList, false),
        new("gpu.webgpu.vendor", KernelValueKind.String, false),
        new("gpu.webgpu.architecture", KernelValueKind.String, false),
        new("gpu.webgpu.device", KernelValueKind.String, false),
        new("gpu.webgpu.description", KernelValueKind.String, false),
        new("gpu.webgpu.limits.*", KernelValueKind.Number, false),
        new("gpu.noWebgpuAdapter", KernelValueKind.Bool, false),

        new("audio.baseLatency", KernelValueKind.Number, false),
        new("audio.outputLatency", KernelValueKind.Number, false),

        new("speech.voiceList", KernelValueKind.StringList, true),
        new("speech.voices", KernelValueKind.StringList, false),
        new("fontsHidden", KernelValueKind.StringList, false),
        new("fonts", KernelValueKind.StringList, false),

        new("mediaDevices.audioInputCount", KernelValueKind.Int, false),
        new("mediaDevices.audioOutputCount", KernelValueKind.Int, false),
        new("mediaDevices.videoInputCount", KernelValueKind.Int, false),

        new("webrtc.ipHandlingPolicy", KernelValueKind.String, true),
        new("webrtc.publicIp", KernelValueKind.String, true),
        new("webrtc.hostName", KernelValueKind.String, false),

        new("locale.timezone", KernelValueKind.String, true),
        new("locale.locale", KernelValueKind.String, true),

        new("geolocation.latitude", KernelValueKind.Number, true),
        new("geolocation.longitude", KernelValueKind.Number, true),
        new("geolocation.accuracy", KernelValueKind.Number, false),

        new("engine.jsHeapSizeLimit", KernelValueKind.Number, false),

        new("battery.charging", KernelValueKind.Bool, true),
        new("battery.level", KernelValueKind.Number, true),
        new("battery.chargingTime", KernelValueKind.Number, true),
        new("battery.dischargingTime", KernelValueKind.Number, true),

        new("netinfo.effectiveType", KernelValueKind.String, false),
        new("netinfo.rtt", KernelValueKind.Int, false),
        new("netinfo.downlink", KernelValueKind.Number, false),
        new("netinfo.saveData", KernelValueKind.Bool, false),

        new("automation.hideTraces", KernelValueKind.Bool, false),

        new("window.profileName", KernelValueKind.String, false),
    ];

    private static readonly GpuPreset[] DefaultDeterministicGpus =
    [
        new(
            "rtx-4060",
            "NVIDIA GeForce RTX 4060",
            "Google Inc. (NVIDIA)",
            "ANGLE (NVIDIA, NVIDIA GeForce RTX 4060 (0x00002882) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "nvidia",
            "ada-lovelace",
            "NVIDIA GeForce RTX 4060"),
        new(
            "rtx-3060",
            "NVIDIA GeForce RTX 3060",
            "Google Inc. (NVIDIA)",
            "ANGLE (NVIDIA, NVIDIA GeForce RTX 3060 (0x00002504) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "nvidia",
            "ampere",
            "NVIDIA GeForce RTX 3060"),
        new(
            "gtx-1660-super",
            "NVIDIA GeForce GTX 1660 SUPER",
            "Google Inc. (NVIDIA)",
            "ANGLE (NVIDIA, NVIDIA GeForce GTX 1660 SUPER (0x000021C4) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "nvidia",
            "turing",
            "NVIDIA GeForce GTX 1660 SUPER"),
        new(
            "rx-6600",
            "AMD Radeon RX 6600",
            "Google Inc. (AMD)",
            "ANGLE (AMD, AMD Radeon RX 6600 (0x000073FF) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "amd",
            "rdna-2",
            "AMD Radeon RX 6600"),
        new(
            "iris-xe",
            "Intel Iris Xe Graphics",
            "Google Inc. (Intel)",
            "ANGLE (Intel, Intel(R) Iris(R) Xe Graphics (0x000046A6) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "intel",
            "gen-12lp",
            "Intel(R) Iris(R) Xe Graphics"),
    ];

    private static readonly GpuPreset[] AllGpuPresets =
    [
        .. DefaultDeterministicGpus,
        .. HardwareProfileCorpus.AdditionalGpuPresets,
    ];

    private static readonly string[] RegionCodeList = ["US", "GB", "DE", "JP", "SG", "HK", "TW", "CN"];

    private static readonly (int Width, int Height, double Dpr)[] DesktopScreens =
    [
        (1920, 1080, 1.0),
        (1920, 1080, 1.25),
        (2560, 1440, 1.25),
        (1680, 1050, 1.0),
        (1440, 900, 1.0),
    ];

    private static readonly int[] HardwareConcurrencyBuckets = [4, 8, 8, 12, 16];
    private static readonly int[] DeviceMemoryBuckets = [8, 8, 16, 16];

    private static readonly string[] CjkFontsToHide =
    [
        "Microsoft YaHei",
        "Microsoft YaHei UI",
        "SimSun",
        "NSimSun",
        "SimHei",
        "FangSong",
        "KaiTi",
        "DengXian",
        "Microsoft JhengHei",
        "Microsoft JhengHei UI",
        "MingLiU",
        "PMingLiU",
    ];

    private static readonly string[] NonZhFontsToHide =
    [
        "Meiryo",
        "Meiryo UI",
        "Yu Gothic",
        "MS Gothic",
        "Malgun Gothic",
    ];

    // 仅隐藏繁体中文版 Windows 默认不带的简体与日文补充字体；微软雅黑、宋体等属于所有语言版本的基础字体。
    private static readonly string[] NonZhHantFontsToHide =
    [
        "SimHei",
        "FangSong",
        "KaiTi",
        "DengXian",
        "Meiryo",
        "Meiryo UI",
    ];

    /// <summary>
    /// 获取所有经过 <c>isles-0017</c> 校验的可选桌面端 GPU 预设列表。
    /// </summary>
    public static IReadOnlyList<GpuPreset> GpuPresets => AllGpuPresets;

    /// <summary>
    /// 获取所有受支持的内置地区指纹预设代码列表。
    /// </summary>
    public static IReadOnlyList<string> SupportedRegionCodes => RegionCodeList;

    /// <summary>
    /// 按标识查找内置桌面端 GPU 预设。
    /// </summary>
    /// <param name="presetId">GPU 预设标识（忽略大小写）。</param>
    /// <returns>匹配的预设；未命中返回 <see langword="null"/>。</returns>
    public static GpuPreset? FindGpuPreset(string? presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId))
        {
            return null;
        }

        var needle = presetId.Trim();
        foreach (var preset in AllGpuPresets)
        {
            if (preset.Id.Equals(needle, StringComparison.OrdinalIgnoreCase))
            {
                return preset;
            }
        }

        return null;
    }

    /// <summary>
    /// 按 Chromium 159 ICU4X（<c>icu_locale_core::LanguageIdentifier</c> / UTS #35 <c>unicode_language_id</c>）结构化语法
    /// 校验 BCP-47 区域语言标签（<c>language[-script][-region][-variant]*</c>），
    /// 严格拒绝非 ASCII 字符、2 位数字地区（如 <c>en-12</c>）、重复地区/脚本/变体（如 <c>en-US-US</c>）与乱序子标签，
    /// 防止触发 <c>isles-0011</c> 启动期 <c>LOG(FATAL)</c>。
    /// </summary>
    /// <param name="locale">待校验的区域语言字符串。</param>
    /// <returns>满足 ICU4X 结构化语言标识语法返回 <see langword="true"/>。</returns>
    public static bool IsValidLocaleTag(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
        {
            return false;
        }

        var trimmed = locale.Trim();
        if (trimmed.Length > 35 || trimmed.StartsWith('-') || trimmed.EndsWith('-'))
        {
            return false;
        }

        var parts = trimmed.Split('-');
        if (parts.Length == 0)
        {
            return false;
        }

        // 1. 必填 language 子标签：严格匹配 Chromium 159 ICU4X Language::try_from_utf8，仅允许 2..3 位纯 ASCII 字母（拒绝 5..8 位如 "german"）。
        var lang = parts[0];
        if (lang.Length is < 2 or > 3 || !IsAllAsciiLetters(lang))
        {
            return false;
        }

        var idx = 1;

        // 2. 可选 script 子标签（至多 1 个）：恰好 4 位纯 ASCII 字母。
        if (idx < parts.Length && parts[idx].Length == 4 && IsAllAsciiLetters(parts[idx]))
        {
            idx++;
        }

        // 3. 可选 region 子标签（至多 1 个）：2 位 ASCII 字母或 3 位 ASCII 数字（拒绝 2 位数字如 "12"）。
        if (idx < parts.Length && IsValidLocaleRegionSubtag(parts[idx]))
        {
            idx++;
        }

        // 4. 可选 variant 子标签（0 个或多个，大小写不敏感去重）：5..8 位字母数字，或 1 位数字 + 3 位字母数字。
        HashSet<string>? seenVariants = null;
        while (idx < parts.Length)
        {
            var variant = parts[idx];
            if (!IsValidLocaleVariantSubtag(variant))
            {
                return false;
            }

            seenVariants ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!seenVariants.Add(variant))
            {
                return false;
            }

            idx++;
        }

        return true;
    }

    /// <summary>
    /// 为指定浏览器环境生成完整且满足全部内核强校验规则的 <see cref="FingerprintPersona"/>。
    /// 若环境配置了 <see cref="BrowserProfile.FingerprintOverrides"/>，则先经强校验再安全叠加到确定性基线上。
    /// </summary>
    /// <param name="profile">
    /// 目标浏览器环境元数据。
    /// </param>
    /// <param name="kernelVersion">
    /// 即将启动的 Chromium 内核完整版本号（如 <c>159.0.8154.59</c>）。
    /// </param>
    /// <param name="egress">
    /// 可选出口网络地理信息；为空时使用默认美国东部桌面人格配置。
    /// </param>
    /// <returns>
    /// 生成的确定性指纹人格实例。
    /// </returns>
    public static FingerprintPersona Generate(
        BrowserProfile profile,
        string kernelVersion,
        EgressNetworkInfo? egress = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var overrides = profile.FingerprintOverrides?.NormalizeAndValidate();
        var cleanVersion = NormalizeKernelVersion(kernelVersion);
        var majorVersion = cleanVersion.Split('.')[0];
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"isles-persona-v1:{profile.Id:N}"));

        var canvasSeed = overrides?.CanvasSeed ?? BitConverter.ToInt32(hash, 0);
        var rectsSeed = overrides?.ClientRectsSeed ?? BitConverter.ToInt32(hash, 4);
        var audioSeed = overrides?.AudioSeed ?? BitConverter.ToInt32(hash, 8);
        var gpu = overrides?.GpuPresetId is not null
            ? FindGpuPreset(overrides.GpuPresetId)!
            : DefaultDeterministicGpus[hash[12] % DefaultDeterministicGpus.Length];
        var defaultScreen = DesktopScreens[hash[13] % DesktopScreens.Length];
        var screenWidth = overrides?.ScreenWidth ?? defaultScreen.Width;
        var screenHeight = overrides?.ScreenHeight ?? defaultScreen.Height;
        var screenDpr = overrides?.DevicePixelRatio ?? defaultScreen.Dpr;
        var cores = overrides?.HardwareConcurrency ?? HardwareConcurrencyBuckets[hash[14] % HardwareConcurrencyBuckets.Length];
        var memory = overrides?.DeviceMemory ?? DeviceMemoryBuckets[hash[15] % DeviceMemoryBuckets.Length];
        var maxTouchPoints = overrides?.MaxTouchPoints ?? 0;

        var effectiveEgress = overrides?.RegionCode is not null
            ? new EgressNetworkInfo(
                egress?.PublicIp ?? DefaultFallbackPublicIp,
                overrides.RegionCode,
                Timezone: null,
                Latitude: null,
                Longitude: null)
            : egress;
        var region = ResolveRegionProfile(effectiveEgress);

        var locale = overrides?.Locale ?? region.Locale;
        var languages = overrides?.Locale is not null
            ? BuildLanguagesWithPrimary(locale, region.Languages)
            : region.Languages;
        var timezone = overrides?.Timezone ?? region.Timezone;
        var latitude = overrides?.Latitude ?? region.Latitude;
        var longitude = overrides?.Longitude ?? region.Longitude;
        var publicIp = overrides?.WebRtcPublicIp
            ?? (IsValidIpv4(egress?.PublicIp) ? egress!.PublicIp.Trim() : DefaultFallbackPublicIp);
        var noWebGpu = overrides?.NoWebGpuAdapter ?? false;
        var batteryCharging = overrides?.BatteryCharging ?? true;
        var batteryLevel = overrides?.BatteryLevel ?? 1.0;
        var (batteryChargingTime, batteryDischargingTime) = ResolveBatteryTimes(batteryCharging, batteryLevel, hash);
        var netEffectiveType = overrides?.NetEffectiveType ?? "4g";

        return new FingerprintPersona
        {
            SchemaVersion = FingerprintPersona.SupportedSchemaVersion,
            CanvasSeed = canvasSeed,
            ClientRectsSeed = rectsSeed,
            AudioSeed = audioSeed,
            UserAgent = $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{majorVersion}.0.0.0 Safari/537.36",
            NavigatorPlatform = "Win32",
            Languages = languages,
            HardwareConcurrency = cores,
            DeviceMemory = memory,
            MaxTouchPoints = maxTouchPoints,
            ClientHintsPlatform = "Windows",
            ClientHintsPlatformVersion = "15.0.0",
            ClientHintsArchitecture = "x86",
            ClientHintsBitness = "64",
            ClientHintsFullVersion = cleanVersion,
            ClientHintsBrands =
            [
                $"Chromium/{majorVersion}",
                "Not;A=Brand/99",
                $"Google Chrome/{majorVersion}",
            ],
            ClientHintsFullVersionList =
            [
                $"Chromium/{cleanVersion}",
                "Not;A=Brand/99.0.0.0",
                $"Google Chrome/{cleanVersion}",
            ],
            ScreenWidth = screenWidth,
            ScreenHeight = screenHeight,
            ScreenAvailWidth = screenWidth,
            ScreenAvailHeight = Math.Max(1, screenHeight - 40),
            ScreenColorDepth = 24,
            DevicePixelRatio = screenDpr,
            ScrollbarWidth = 17,
            WebGlVendor = gpu.WebGlVendor,
            WebGlRenderer = gpu.WebGlRenderer,
            NoWebGpuAdapter = noWebGpu,
            WebGpuVendor = noWebGpu ? null : gpu.WebGpuVendor,
            WebGpuArchitecture = noWebGpu ? null : gpu.WebGpuArchitecture,
            WebGpuDescription = noWebGpu ? null : gpu.WebGpuDescription,
            SpeechVoiceList = ResolveVoices(locale, region.Locale, region.Voices),
            FontsHidden = ResolveHiddenFonts(locale),
            WebRtcIpHandlingPolicy = FingerprintPersona.RequiredWebRtcPolicy,
            WebRtcPublicIp = publicIp,
            Timezone = timezone,
            Locale = locale,
            Latitude = latitude,
            Longitude = longitude,
            GeolocationAccuracy = 35.0,
            BatteryCharging = batteryCharging,
            BatteryLevel = batteryLevel,
            BatteryChargingTime = batteryChargingTime,
            BatteryDischargingTime = batteryDischargingTime,
            NetEffectiveType = netEffectiveType,
            WindowProfileName = profile.Name,
        };
    }

    /// <summary>
    /// 将 <see cref="FingerprintPersona"/> 序列化为符合 RFC 8259 与内核校验规则的紧凑 UTF-8 JSON 字符串。
    /// </summary>
    /// <param name="persona">
    /// 待序列化的指纹人格。
    /// </param>
    /// <returns>
    /// 可直接写入匿名管道的 JSON 字符串。
    /// </returns>
    public static string ToKernelJson(FingerprintPersona persona)
    {
        ArgumentNullException.ThrowIfNull(persona);

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema_version", persona.SchemaVersion);

            writer.WriteStartObject("noise");
            writer.WriteNumber("canvasSeed", persona.CanvasSeed);
            writer.WriteNumber("clientRectsSeed", persona.ClientRectsSeed);
            writer.WriteNumber("audioSeed", persona.AudioSeed);
            writer.WriteEndObject();

            writer.WriteStartObject("navigator");
            writer.WriteString("userAgent", persona.UserAgent);
            writer.WriteString("platform", persona.NavigatorPlatform);
            WriteStringArray(writer, "languages", persona.Languages);
            writer.WriteNumber("hardwareConcurrency", persona.HardwareConcurrency);
            writer.WriteNumber("deviceMemory", persona.DeviceMemory);
            writer.WriteNumber("maxTouchPoints", persona.MaxTouchPoints);
            writer.WriteEndObject();

            writer.WriteStartObject("clientHints");
            writer.WriteString("platform", persona.ClientHintsPlatform);
            writer.WriteString("platformVersion", persona.ClientHintsPlatformVersion);
            writer.WriteString("architecture", persona.ClientHintsArchitecture);
            writer.WriteString("bitness", persona.ClientHintsBitness);
            writer.WriteString("fullVersion", persona.ClientHintsFullVersion);
            WriteStringArray(writer, "brands", persona.ClientHintsBrands);
            WriteStringArray(writer, "fullVersionList", persona.ClientHintsFullVersionList);
            writer.WriteString("model", string.Empty);
            writer.WriteBoolean("mobile", false);
            writer.WriteBoolean("wow64", false);
            WriteStringArray(writer, "formFactors", ["Desktop"]);
            writer.WriteEndObject();

            writer.WriteStartObject("screen");
            writer.WriteNumber("width", persona.ScreenWidth);
            writer.WriteNumber("height", persona.ScreenHeight);
            writer.WriteNumber("availWidth", persona.ScreenAvailWidth);
            writer.WriteNumber("availHeight", persona.ScreenAvailHeight);
            writer.WriteNumber("colorDepth", persona.ScreenColorDepth);
            writer.WriteNumber("devicePixelRatio", persona.DevicePixelRatio);
            writer.WriteNumber("availLeft", 0);
            writer.WriteNumber("availTop", 0);
            writer.WriteNumber("scrollbarWidth", persona.ScrollbarWidth);
            writer.WriteEndObject();

            writer.WriteStartObject("gpu");
            writer.WriteStartObject("webglParams");
            writer.WriteString("UNMASKED_VENDOR_WEBGL", persona.WebGlVendor);
            writer.WriteString("UNMASKED_RENDERER_WEBGL", persona.WebGlRenderer);
            writer.WriteEndObject();
            if (persona.NoWebGpuAdapter)
            {
                writer.WriteBoolean("noWebgpuAdapter", true);
            }
            else
            {
                writer.WriteStartObject("webgpu");
                writer.WriteString("vendor", persona.WebGpuVendor ?? string.Empty);
                writer.WriteString("architecture", persona.WebGpuArchitecture ?? string.Empty);
                if (!string.IsNullOrEmpty(persona.WebGpuDescription))
                {
                    writer.WriteString("description", persona.WebGpuDescription);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();

            writer.WriteStartObject("speech");
            WriteStringArray(writer, "voiceList", persona.SpeechVoiceList);
            writer.WriteEndObject();

            WriteStringArray(writer, "fontsHidden", persona.FontsHidden);

            writer.WriteStartObject("webrtc");
            writer.WriteString("ipHandlingPolicy", persona.WebRtcIpHandlingPolicy);
            writer.WriteString("publicIp", persona.WebRtcPublicIp);
            writer.WriteEndObject();

            writer.WriteStartObject("locale");
            writer.WriteString("timezone", persona.Timezone);
            writer.WriteString("locale", persona.Locale);
            writer.WriteEndObject();

            writer.WriteStartObject("geolocation");
            writer.WriteNumber("latitude", persona.Latitude);
            writer.WriteNumber("longitude", persona.Longitude);
            writer.WriteNumber("accuracy", persona.GeolocationAccuracy);
            writer.WriteEndObject();

            writer.WriteStartObject("battery");
            writer.WriteBoolean("charging", persona.BatteryCharging);
            writer.WriteNumber("level", persona.BatteryLevel);
            writer.WriteNumber("chargingTime", persona.BatteryChargingTime);
            writer.WriteNumber("dischargingTime", persona.BatteryDischargingTime);
            writer.WriteEndObject();

            writer.WriteStartObject("netinfo");
            writer.WriteString("effectiveType", persona.NetEffectiveType);
            writer.WriteNumber("rtt", 50);
            writer.WriteNumber("downlink", 10.0);
            writer.WriteBoolean("saveData", false);
            writer.WriteEndObject();

            writer.WriteStartObject("automation");
            writer.WriteBoolean("hideTraces", true);
            writer.WriteEndObject();

            writer.WriteStartObject("window");
            writer.WriteString("profileName", persona.WindowProfileName);
            writer.WriteEndObject();

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// 在启动内核前执行与 C++ <c>isles-0010</c>/<c>0016</c>/<c>0017</c> 语义等价的客户端全量预检：
    /// 逐键核验 75 条白名单形状与类型（拒绝未知键与越界数值）、全部必填键、WebGPU/WebGL 互斥或厂商对齐、
    /// 合法 IANA 时区以及语音/字体规则。
    /// </summary>
    /// <param name="json">
    /// 待送入内核管道的指纹配置 JSON 文本。
    /// </param>
    /// <param name="error">
    /// 预检失败时的具体原因；通过时为 <see langword="null"/>。
    /// </param>
    /// <returns>
    /// 满足全部约束返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    public static bool ValidateKernelJson(string json, out string? error)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Config root must be a JSON object.";
                return false;
            }

            var leaves = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            if (!CheckShapeAndCollectLeaves(root, string.Empty, leaves, out error))
            {
                return false;
            }

            foreach (var rule in KernelConfigRules)
            {
                if (rule.Required && !leaves.ContainsKey(rule.Pattern))
                {
                    error = $"Missing required key '{rule.Pattern}'.";
                    return false;
                }
            }

            if (leaves["schema_version"].GetInt32() != FingerprintPersona.SupportedSchemaVersion)
            {
                error = "schema_version must equal 1.";
                return false;
            }

            var languages = leaves["navigator.languages"];
            if (languages.GetArrayLength() == 0)
            {
                error = "navigator.languages is empty.";
                return false;
            }

            foreach (var lang in languages.EnumerateArray())
            {
                if (string.IsNullOrEmpty(lang.GetString()))
                {
                    error = "navigator.languages has an empty entry.";
                    return false;
                }
            }

            if (!InRange(leaves["navigator.hardwareConcurrency"].GetDouble(), 1, 128))
            {
                error = "navigator.hardwareConcurrency must be 1..128.";
                return false;
            }

            var memory = leaves["navigator.deviceMemory"].GetDouble();
            if (!ValidDeviceMemoryBuckets.Contains(memory))
            {
                error = "navigator.deviceMemory must be one of 2, 4, 8, 16, 32.";
                return false;
            }

            if (leaves.TryGetValue("navigator.maxTouchPoints", out var touch) &&
                !InRange(touch.GetDouble(), 0, 32))
            {
                error = "navigator.maxTouchPoints must be 0..32.";
                return false;
            }

            var width = leaves["screen.width"].GetDouble();
            var height = leaves["screen.height"].GetDouble();
            if (!InRange(width, 320, 16384) || !InRange(height, 320, 16384))
            {
                error = "screen.width/height must be 320..16384.";
                return false;
            }

            if (!InRange(leaves["screen.availWidth"].GetDouble(), 1, width) ||
                !InRange(leaves["screen.availHeight"].GetDouble(), 1, height))
            {
                error = "screen.availWidth/availHeight must be within screen dimensions.";
                return false;
            }

            if (!InRange(leaves["screen.devicePixelRatio"].GetDouble(), 0.5, 5))
            {
                error = "screen.devicePixelRatio must be 0.5..5.";
                return false;
            }

            if (!ValidColorDepths.Contains(leaves["screen.colorDepth"].GetDouble()))
            {
                error = "screen.colorDepth must be 24, 30, 32, or 48.";
                return false;
            }

            if (leaves.TryGetValue("mobile.enabled", out var mobile) && mobile.GetBoolean())
            {
                error = "mobile.enabled is not supported (desktop-only build).";
                return false;
            }

            if (!string.Equals(leaves["webrtc.ipHandlingPolicy"].GetString(), FingerprintPersona.RequiredWebRtcPolicy, StringComparison.Ordinal))
            {
                error = "webrtc.ipHandlingPolicy must be disable_non_proxied_udp.";
                return false;
            }

            if (!IsValidIpv4(leaves["webrtc.publicIp"].GetString()))
            {
                error = "webrtc.publicIp must be dotted IPv4.";
                return false;
            }

            var timezone = leaves["locale.timezone"].GetString();
            var locale = leaves["locale.locale"].GetString();
            if (string.IsNullOrEmpty(timezone) || string.IsNullOrEmpty(locale))
            {
                error = "locale.timezone and locale.locale must not be empty.";
                return false;
            }

            if (!IsValidIanaTimezone(timezone))
            {
                error = $"locale.timezone '{timezone}' is not a valid IANA timezone identifier.";
                return false;
            }

            if (!IsValidLocaleTag(locale))
            {
                error = $"locale.locale '{locale}' is not a valid BCP-47/ICU4X language identifier.";
                return false;
            }

            foreach (var langItem in leaves["navigator.languages"].EnumerateArray())
            {
                var langTag = langItem.GetString();
                if (!IsValidLocaleTag(langTag))
                {
                    error = $"navigator.languages contains invalid BCP-47/ICU4X language tag '{langTag}'.";
                    return false;
                }
            }

            if (!InRange(leaves["geolocation.latitude"].GetDouble(), -90, 90) ||
                !InRange(leaves["geolocation.longitude"].GetDouble(), -180, 180))
            {
                error = "geolocation.latitude/longitude out of range.";
                return false;
            }

            if (leaves.TryGetValue("geolocation.accuracy", out var accuracy) && !(accuracy.GetDouble() > 0))
            {
                error = "geolocation.accuracy must be > 0.";
                return false;
            }

            if (!InRange(leaves["battery.level"].GetDouble(), 0, 1))
            {
                error = "battery.level must be 0..1.";
                return false;
            }

            var voices = leaves["speech.voiceList"];
            if (voices.GetArrayLength() == 0)
            {
                error = "speech.voiceList must be a non-empty array.";
                return false;
            }

            foreach (var item in voices.EnumerateArray())
            {
                var entry = item.GetString() ?? string.Empty;
                var parts = entry.Split('|');
                if (parts.Length != 3 ||
                    string.IsNullOrWhiteSpace(parts[0]) ||
                    string.IsNullOrWhiteSpace(parts[1]) ||
                    (parts[2] != "local" && parts[2] != "remote"))
                {
                    error = $"Invalid speech.voiceList entry: '{entry}'.";
                    return false;
                }
            }

            var hasFontsHidden = leaves.TryGetValue("fontsHidden", out var fh) && fh.GetArrayLength() > 0;
            var hasFonts = leaves.TryGetValue("fonts", out var f) && f.GetArrayLength() > 0;
            if (!hasFontsHidden && !hasFonts)
            {
                error = "One of fontsHidden or fonts must be non-empty.";
                return false;
            }

            var noWebGpu = leaves.TryGetValue("gpu.noWebgpuAdapter", out var noneEl) && noneEl.GetBoolean();
            var hasGpuVendor = leaves.TryGetValue("gpu.webgpu.vendor", out var gpuVendorEl);
            var hasGpuArch = leaves.TryGetValue("gpu.webgpu.architecture", out var gpuArchEl);
            if (noWebGpu)
            {
                if (hasGpuVendor || hasGpuArch)
                {
                    error = "gpu.noWebgpuAdapter contradicts gpu.webgpu.vendor/architecture.";
                    return false;
                }
            }
            else
            {
                var gpuVendorStr = hasGpuVendor ? gpuVendorEl.GetString() : null;
                var gpuArchStr = hasGpuArch ? gpuArchEl.GetString() : null;
                if (string.IsNullOrEmpty(gpuVendorStr) || string.IsNullOrEmpty(gpuArchStr))
                {
                    error = "gpu.webgpu.vendor and gpu.webgpu.architecture are required unless gpu.noWebgpuAdapter is true.";
                    return false;
                }

                var glVendorStr = leaves["gpu.webglParams.UNMASKED_VENDOR_WEBGL"].GetString() ?? string.Empty;
                if (!glVendorStr.Contains($"({gpuVendorStr})", StringComparison.OrdinalIgnoreCase))
                {
                    error = "gpu.webgpu.vendor does not match gpu.webglParams.UNMASKED_VENDOR_WEBGL.";
                    return false;
                }
            }

            if (leaves.TryGetValue("netinfo.effectiveType", out var netType) &&
                !ValidNetEffectiveTypes.Contains(netType.GetString(), StringComparer.Ordinal))
            {
                error = "netinfo.effectiveType must be slow-2g, 2g, 3g, or 4g.";
                return false;
            }

            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 校验时区字符串是否为合法的 IANA 时区标识（防止非法时区触发内核 <c>isles-0011</c> ICU 致命退出）。
    /// </summary>
    /// <param name="timezone">
    /// 待验证的 IANA 时区字符串（如 <c>America/New_York</c>、<c>Asia/Tokyo</c>）。
    /// </param>
    /// <returns>
    /// 合法 IANA 时区返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    public static bool IsValidIanaTimezone(string? timezone)
    {
        if (string.IsNullOrWhiteSpace(timezone))
        {
            return false;
        }

        var trimmed = timezone.Trim();
        if (trimmed.Length > 64)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                return false;
            }
        }

        // 仅接受标准 IANA 标识（如 Area/Location 或 UTC），拒绝 Windows 时区名或裸偏移量（如 "UTC+8"、"EST"）。
        if (string.Equals(trimmed, "UTC", StringComparison.Ordinal))
        {
            return true;
        }

        if (!trimmed.Contains('/', StringComparison.Ordinal))
        {
            return false;
        }

        return TimeZoneInfo.TryConvertIanaIdToWindowsId(trimmed, out _);
    }

    /// <summary>
    /// 校验字符串是否为标准四段式点分十进制 IPv4 地址（与内核 <c>IsIPv4</c> 规则一致）。
    /// </summary>
    /// <param name="value">
    /// 待检查字符串。
    /// </param>
    /// <returns>
    /// 有效点分 IPv4 返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    public static bool IsValidIpv4(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        var parts = trimmed.Split('.');
        if (parts.Length != 4)
        {
            return false;
        }

        foreach (var part in parts)
        {
            if (part.Length == 0 || part.Length > 3 || part[0] == '+' ||
                !byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                return false;
            }
        }

        return IPAddress.TryParse(trimmed, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork;
    }

    /// <summary>
    /// 写入字符串数组 JSON 属性。
    /// </summary>
    /// <param name="writer">
    /// JSON 写入器。
    /// </param>
    /// <param name="propertyName">
    /// 属性名。
    /// </param>
    /// <param name="values">
    /// 字符串列表。
    /// </param>
    private static void WriteStringArray(Utf8JsonWriter writer, string propertyName, IReadOnlyList<string> values)
    {
        writer.WriteStartArray(propertyName);
        foreach (var item in values)
        {
            writer.WriteStringValue(item);
        }

        writer.WriteEndArray();
    }

    /// <summary>
    /// 递归遍历 JSON 对象并镜像 C++ <c>CheckShape</c> 校验全部键名白名单与值类型。
    /// </summary>
    /// <param name="obj">当前 JSON 对象节点。</param>
    /// <param name="prefix">当前点分路径前缀。</param>
    /// <param name="leaves">收集到的合法叶子路径映射。</param>
    /// <param name="error">失败时的具体错误原因。</param>
    /// <returns>形状与类型均合法返回 <see langword="true"/>。</returns>
    private static bool CheckShapeAndCollectLeaves(
        JsonElement obj,
        string prefix,
        Dictionary<string, JsonElement> leaves,
        out string? error)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            // C++ FindByDottedPath 按嵌套 JSON 对象逐层查找；单段属性名包含 '.' 会与嵌套路径歧义，必须直接拒绝。
            if (prop.Name.Contains('.', StringComparison.Ordinal))
            {
                error = $"Property name '{prop.Name}' must not contain '.' (use nested JSON objects).";
                return false;
            }

            var path = string.IsNullOrEmpty(prefix) ? prop.Name : $"{prefix}.{prop.Name}";
            KernelConfigRule? leafRule = null;
            var isBranch = false;

            foreach (var rule in KernelConfigRules)
            {
                if (leafRule is null && MatchesPattern(rule.Pattern, path, prefixOnly: false))
                {
                    leafRule = rule;
                }

                if (MatchesPattern(rule.Pattern, path, prefixOnly: true))
                {
                    isBranch = true;
                }
            }

            if (prop.Value.ValueKind == JsonValueKind.Object && isBranch)
            {
                if (!CheckShapeAndCollectLeaves(prop.Value, path, leaves, out error))
                {
                    return false;
                }

                continue;
            }

            if (leafRule is null)
            {
                error = $"Unknown key '{path}'.";
                return false;
            }

            if (!MatchesKind(leafRule.Kind, prop.Value))
            {
                error = $"Wrong type for '{path}' (integers must fit in 32 bits, numbers must be finite).";
                return false;
            }

            leaves[path] = prop.Value;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// 判断点分路径是否匹配规则模式（<c>*</c> 精确匹配单个段）。
    /// </summary>
    /// <param name="pattern">规则模式。</param>
    /// <param name="path">JSON 点分路径。</param>
    /// <param name="prefixOnly">为 <see langword="true"/> 时判断严格前缀匹配。</param>
    /// <returns>匹配返回 <see langword="true"/>。</returns>
    private static bool MatchesPattern(string pattern, string path, bool prefixOnly)
    {
        var want = pattern.Split('.');
        var have = path.Split('.');
        if (prefixOnly ? have.Length >= want.Length : have.Length != want.Length)
        {
            return false;
        }

        for (var i = 0; i < have.Length; i++)
        {
            if (want[i] != "*" && !string.Equals(want[i], have[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 判断 JSON 元素是否满足 C++ <c>KindMatches</c> 类型要求。
    /// </summary>
    /// <param name="kind">规则值类型。</param>
    /// <param name="value">JSON 元素。</param>
    /// <returns>匹配返回 <see langword="true"/>。</returns>
    private static bool MatchesKind(KernelValueKind kind, JsonElement value) => kind switch
    {
        KernelValueKind.Int => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
        KernelValueKind.Number => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d),
        KernelValueKind.String => value.ValueKind == JsonValueKind.String,
        KernelValueKind.Bool => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        KernelValueKind.IntOrString => value.ValueKind == JsonValueKind.String || (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _)),
        KernelValueKind.StringList => value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String),
        _ => false,
    };

    /// <summary>
    /// 判断数值是否落在闭区间 <c>[low, high]</c> 内。
    /// </summary>
    /// <param name="value">待检测数值。</param>
    /// <param name="low">下界（含）。</param>
    /// <param name="high">上界（含）。</param>
    /// <returns>处于区间内返回 <see langword="true"/>。</returns>
    private static bool InRange(double value, double low, double high) =>
        double.IsFinite(value) && value >= low && value <= high;

    /// <summary>
    /// 将内核版本字符串归一化为标准四段式版本（无合法版本时回退到 159.0.8154.59）。
    /// </summary>
    /// <param name="rawVersion">
    /// 原始内核版本字符串。
    /// </param>
    /// <returns>
    /// 规范化的 Chromium 版本号。
    /// </returns>
    private static string NormalizeKernelVersion(string? rawVersion)
    {
        if (!string.IsNullOrWhiteSpace(rawVersion))
        {
            var trimmed = rawVersion.Trim();
            var parts = trimmed.Split('.');
            if (parts.Length >= 4 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) && major >= 100)
            {
                return string.Join('.', parts[0], parts[1], parts[2], parts[3]);
            }
        }

        return "159.0.8154.59";
    }

    /// <summary>
    /// 根据出口地理信息解析匹配的区域预设（时区、语言、经纬度与语音列表）。
    /// </summary>
    /// <param name="egress">
    /// 可选出口网络信息。
    /// </param>
    /// <returns>
    /// 区域人格参数元组。
    /// </returns>
    private static (string Locale, IReadOnlyList<string> Languages, string Timezone, double Latitude, double Longitude, IReadOnlyList<string> Voices)
        ResolveRegionProfile(EgressNetworkInfo? egress)
    {
        var country = egress?.CountryCode?.Trim().ToUpperInvariant();
        var (locale, languages, defaultTz, defaultLat, defaultLon, voices) = country switch
        {
            "JP" => (
                "ja-JP",
                (IReadOnlyList<string>)["ja-JP", "ja", "en-US", "en"],
                "Asia/Tokyo",
                35.6762,
                139.6503,
                (IReadOnlyList<string>)
                [
                    "Microsoft Haruka - Japanese (Japan)|ja-JP|local",
                    "Microsoft Ayumi - Japanese (Japan)|ja-JP|local",
                    "Microsoft Ichiro - Japanese (Japan)|ja-JP|local",
                    "Google 日本語|ja-JP|remote",
                    "Google US English|en-US|remote",
                ]),
            "DE" => (
                "de-DE",
                (IReadOnlyList<string>)["de-DE", "de", "en-US", "en"],
                "Europe/Berlin",
                50.1109,
                8.6821,
                (IReadOnlyList<string>)
                [
                    "Microsoft Hedda - German (Germany)|de-DE|local",
                    "Microsoft Katja - German (Germany)|de-DE|local",
                    "Microsoft Stefan - German (Germany)|de-DE|local",
                    "Google Deutsch|de-DE|remote",
                    "Google US English|en-US|remote",
                ]),
            "GB" or "UK" => (
                "en-GB",
                (IReadOnlyList<string>)["en-GB", "en"],
                "Europe/London",
                51.5072,
                -0.1276,
                (IReadOnlyList<string>)
                [
                    "Microsoft Hazel - English (United Kingdom)|en-GB|local",
                    "Microsoft George - English (United Kingdom)|en-GB|local",
                    "Microsoft Susan - English (United Kingdom)|en-GB|local",
                    "Google UK English Female|en-GB|remote",
                    "Google UK English Male|en-GB|remote",
                ]),
            "SG" => (
                "en-SG",
                (IReadOnlyList<string>)["en-SG", "en-US", "en"],
                "Asia/Singapore",
                1.3521,
                103.8198,
                (IReadOnlyList<string>)
                [
                    "Microsoft David - English (United States)|en-US|local",
                    "Microsoft Zira - English (United States)|en-US|local",
                    "Google US English|en-US|remote",
                ]),
            "HK" or "TW" => (
                "zh-TW",
                (IReadOnlyList<string>)["zh-TW", "zh", "en-US", "en"],
                country == "HK" ? "Asia/Hong_Kong" : "Asia/Taipei",
                country == "HK" ? 22.3193 : 25.0330,
                country == "HK" ? 114.1694 : 121.5654,
                (IReadOnlyList<string>)
                [
                    "Microsoft Hanhan - Chinese (Traditional, Taiwan)|zh-TW|local",
                    "Microsoft Zhiwei - Chinese (Traditional, Taiwan)|zh-TW|local",
                    "Google 國語（臺灣）|zh-TW|remote",
                ]),
            "CN" => (
                "zh-CN",
                (IReadOnlyList<string>)["zh-CN", "zh", "en-US", "en"],
                "Asia/Shanghai",
                31.2304,
                121.4737,
                (IReadOnlyList<string>)
                [
                    "Microsoft Huihui - Chinese (Simplified, PRC)|zh-CN|local",
                    "Microsoft Kangkang - Chinese (Simplified, PRC)|zh-CN|local",
                    "Microsoft Yaoyao - Chinese (Simplified, PRC)|zh-CN|local",
                    "Google 普通话（中国大陆）|zh-CN|remote",
                ]),
            _ => (
                "en-US",
                (IReadOnlyList<string>)["en-US", "en"],
                "America/New_York",
                40.7128,
                -74.0060,
                (IReadOnlyList<string>)
                [
                    "Microsoft David - English (United States)|en-US|local",
                    "Microsoft Mark - English (United States)|en-US|local",
                    "Microsoft Zira - English (United States)|en-US|local",
                    "Google US English|en-US|remote",
                ]),
        };

        var timezone = IsValidIanaTimezone(egress?.Timezone) ? egress!.Timezone!.Trim() : defaultTz;
        var lat = egress?.Latitude is double dLat && double.IsFinite(dLat) && dLat is >= -90 and <= 90 ? dLat : defaultLat;
        var lon = egress?.Longitude is double dLon && double.IsFinite(dLon) && dLon is >= -180 and <= 180 ? dLon : defaultLon;
        return (locale, languages, timezone, lat, lon, voices);
    }

    /// <summary>
    /// 按最终生效的 Locale 选择语音列表；内置预设未覆盖该语言时沿用地区预设语音。
    /// </summary>
    /// <param name="locale">最终生效的 Locale 标签。</param>
    /// <param name="regionLocale">地区预设 Locale 标签。</param>
    /// <param name="regionVoices">地区预设语音列表。</param>
    /// <returns><c>name|lang|local</c> 格式的语音列表。</returns>
    private static IReadOnlyList<string> ResolveVoices(string locale, string regionLocale, IReadOnlyList<string> regionVoices)
    {
        if (string.Equals(locale, regionLocale, StringComparison.OrdinalIgnoreCase))
        {
            return regionVoices;
        }

        var subtags = locale.Split('-');
        var country = subtags[0].ToLowerInvariant() switch
        {
            "zh" => IsTraditionalChinese(subtags) ? "TW" : "CN",
            "ja" => "JP",
            "de" => "DE",
            "en" => subtags.Contains("GB", StringComparer.OrdinalIgnoreCase) ? "GB" : "US",
            _ => null,
        };
        return country is null
            ? regionVoices
            : ResolveRegionProfile(new EgressNetworkInfo(DefaultFallbackPublicIp, country, Timezone: null, Latitude: null, Longitude: null)).Voices;
    }

    /// <summary>
    /// 按最终生效的 Locale 选择需要对页面隐藏的宿主机字体。
    /// </summary>
    /// <param name="locale">最终生效的 Locale 标签。</param>
    /// <returns>需要隐藏的字体名称列表。</returns>
    private static string[] ResolveHiddenFonts(string locale)
    {
        var subtags = locale.Split('-');
        if (!string.Equals(subtags[0], "zh", StringComparison.OrdinalIgnoreCase))
        {
            return CjkFontsToHide;
        }

        return IsTraditionalChinese(subtags) ? NonZhHantFontsToHide : NonZhFontsToHide;
    }

    /// <summary>
    /// 判断中文 Locale 是否使用繁体：显式脚本子标签优先，否则按台湾、香港、澳门地区推断。
    /// </summary>
    /// <param name="subtags">以 <c>-</c> 拆分的中文 Locale 子标签。</param>
    /// <returns>繁体中文返回 <see langword="true"/>。</returns>
    private static bool IsTraditionalChinese(string[] subtags)
    {
        if (subtags.Contains("Hans", StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        return subtags.Contains("Hant", StringComparer.OrdinalIgnoreCase) ||
               subtags.Contains("TW", StringComparer.OrdinalIgnoreCase) ||
               subtags.Contains("HK", StringComparer.OrdinalIgnoreCase) ||
               subtags.Contains("MO", StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 推算与充电状态、电量自洽的电池时间；<c>-1</c> 按内核约定表示 <c>Infinity</c>。
    /// </summary>
    /// <param name="charging">是否处于充电状态。</param>
    /// <param name="level">电量比例（<c>0..1</c>）。</param>
    /// <param name="hash">环境确定性哈希，用于派生稳定的整机续航时长。</param>
    /// <returns>充电剩余秒数与放电剩余秒数。</returns>
    private static (double ChargingTime, double DischargingTime) ResolveBatteryTimes(bool charging, double level, byte[] hash)
    {
        if (charging)
        {
            // Windows 不提供充满所需时间，Chromium 仅在满电（按两位小数取整）时报告 0，其余报告 Infinity。
            return (Math.Round(level, 2) >= 1.0 ? 0 : -1, -1);
        }

        var fullRuntimeSeconds = (4 * 3600) + (BitConverter.ToUInt16(hash, 16) % (4 * 3600));
        return (-1, Math.Max(60, Math.Round(fullRuntimeSeconds * level)));
    }

    /// <summary>
    /// 在保留地区备用语言列表的前提下，将显式自定义 Locale（及其主语言前缀）置顶并去重。
    /// </summary>
    /// <param name="primaryLocale">显式自定义 Locale 标签。</param>
    /// <param name="fallbackLanguages">地区预设备用语言列表。</param>
    /// <returns>去重后的有序语言偏好列表。</returns>
    private static List<string> BuildLanguagesWithPrimary(string primaryLocale, IReadOnlyList<string> fallbackLanguages)
    {
        var result = new List<string> { primaryLocale };
        var dash = primaryLocale.IndexOf('-', StringComparison.Ordinal);
        if (dash > 0)
        {
            var baseLang = primaryLocale[..dash];
            if (!result.Contains(baseLang, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(baseLang);
            }
        }

        foreach (var lang in fallbackLanguages)
        {
            if (!result.Contains(lang, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(lang);
            }
        }

        return result;
    }

    /// <summary>判断字符串是否完全由 ASCII 字母组成。</summary>
    /// <param name="value">待检测子标签。</param>
    /// <returns>全部为 ASCII 字母返回 <see langword="true"/>。</returns>
    private static bool IsAllAsciiLetters(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (!char.IsAsciiLetter(ch))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>判断子标签是否为合法的 ISO 3166-1 alpha-2 或 UN M.49 3 位数字地区码。</summary>
    /// <param name="subtag">候选地区子标签。</param>
    /// <returns>合法返回 <see langword="true"/>。</returns>
    private static bool IsValidLocaleRegionSubtag(string subtag)
    {
        if (subtag.Length == 2)
        {
            return char.IsAsciiLetter(subtag[0]) && char.IsAsciiLetter(subtag[1]);
        }

        if (subtag.Length == 3)
        {
            return char.IsAsciiDigit(subtag[0]) && char.IsAsciiDigit(subtag[1]) && char.IsAsciiDigit(subtag[2]);
        }

        return false;
    }

    /// <summary>判断子标签是否为合法的 UTS #35 variant 子标签（5..8 位 ASCII 字母数字，或 1 位 ASCII 数字 + 3 位字母数字）。</summary>
    /// <param name="subtag">候选变体子标签。</param>
    /// <returns>合法返回 <see langword="true"/>。</returns>
    private static bool IsValidLocaleVariantSubtag(string subtag)
    {
        if (subtag.Length is >= 5 and <= 8)
        {
            foreach (var ch in subtag)
            {
                if (!char.IsAsciiLetterOrDigit(ch))
                {
                    return false;
                }
            }

            return true;
        }

        if (subtag.Length == 4 && char.IsAsciiDigit(subtag[0]))
        {
            return char.IsAsciiLetterOrDigit(subtag[1]) &&
                   char.IsAsciiLetterOrDigit(subtag[2]) &&
                   char.IsAsciiLetterOrDigit(subtag[3]);
        }

        return false;
    }

    /// <summary>
    /// 内核配置白名单规则值类型枚举（镜像 C++ <c>fury_config.cc</c> 中的 <c>Kind</c>）。
    /// </summary>
    private enum KernelValueKind
    {
        /// <summary>32 位有符号整数。</summary>
        Int,

        /// <summary>有限浮点数或整数。</summary>
        Number,

        /// <summary>UTF-8 字符串。</summary>
        String,

        /// <summary>布尔值。</summary>
        Bool,

        /// <summary>字符串数组。</summary>
        StringList,

        /// <summary>32 位整数或字符串。</summary>
        IntOrString,
    }

    /// <summary>
    /// 描述单条内核指纹配置白名单规则。
    /// </summary>
    /// <param name="Pattern">点分键路径（支持单段通配符 <c>*</c>）。</param>
    /// <param name="Kind">允许的 JSON 值类型。</param>
    /// <param name="Required">是否必填。</param>
    private sealed record KernelConfigRule(string Pattern, KernelValueKind Kind, bool Required);
}
