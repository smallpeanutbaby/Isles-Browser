using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Environments;

namespace IslesBrowser.Core.Fingerprints;

/// <summary>
/// 基于环境唯一标识确定性生成合规桌面端指纹人格，并序列化为 Isles Browser 内核可接受的严格 JSON 配置。
/// 同一环境每次启动硬件/GPU/屏幕/微扰种子完全稳定，出口 IP、时区、语言与地理位置可随代理出口自动对齐。
/// </summary>
public static class FingerprintPersonaGenerator
{
    private const string DefaultFallbackPublicIp = "198.51.100.42";

    private static readonly (string Vendor, string Renderer, string WebGpuVendor, string WebGpuArch, string WebGpuDesc)[] DesktopGpus =
    [
        (
            "Google Inc. (NVIDIA)",
            "ANGLE (NVIDIA, NVIDIA GeForce RTX 4060 (0x00002882) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "nvidia",
            "ada-lovelace",
            "NVIDIA GeForce RTX 4060"),
        (
            "Google Inc. (NVIDIA)",
            "ANGLE (NVIDIA, NVIDIA GeForce RTX 3060 (0x00002504) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "nvidia",
            "ampere",
            "NVIDIA GeForce RTX 3060"),
        (
            "Google Inc. (NVIDIA)",
            "ANGLE (NVIDIA, NVIDIA GeForce GTX 1660 SUPER (0x000021C4) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "nvidia",
            "turing",
            "NVIDIA GeForce GTX 1660 SUPER"),
        (
            "Google Inc. (AMD)",
            "ANGLE (AMD, AMD Radeon RX 6600 (0x000073FF) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "amd",
            "rdna-2",
            "AMD Radeon RX 6600"),
        (
            "Google Inc. (Intel)",
            "ANGLE (Intel, Intel(R) Iris(R) Xe Graphics (0x000046A6) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "intel",
            "gen-12lp",
            "Intel(R) Iris(R) Xe Graphics"),
    ];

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

    /// <summary>
    /// 为指定浏览器环境生成完整且满足全部内核强校验规则的 <see cref="FingerprintPersona"/>。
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

        var cleanVersion = NormalizeKernelVersion(kernelVersion);
        var majorVersion = cleanVersion.Split('.')[0];
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"isles-persona-v1:{profile.Id:N}"));

        var canvasSeed = BitConverter.ToInt32(hash, 0);
        var rectsSeed = BitConverter.ToInt32(hash, 4);
        var audioSeed = BitConverter.ToInt32(hash, 8);
        var gpu = DesktopGpus[hash[12] % DesktopGpus.Length];
        var screen = DesktopScreens[hash[13] % DesktopScreens.Length];
        var cores = HardwareConcurrencyBuckets[hash[14] % HardwareConcurrencyBuckets.Length];
        var memory = DeviceMemoryBuckets[hash[15] % DeviceMemoryBuckets.Length];

        var region = ResolveRegionProfile(egress);
        var publicIp = IsValidIpv4(egress?.PublicIp) ? egress!.PublicIp.Trim() : DefaultFallbackPublicIp;

        return new FingerprintPersona
        {
            SchemaVersion = FingerprintPersona.SupportedSchemaVersion,
            CanvasSeed = canvasSeed,
            ClientRectsSeed = rectsSeed,
            AudioSeed = audioSeed,
            UserAgent = $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{majorVersion}.0.0.0 Safari/537.36",
            NavigatorPlatform = "Win32",
            Languages = region.Languages,
            HardwareConcurrency = cores,
            DeviceMemory = memory,
            MaxTouchPoints = 0,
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
            ScreenWidth = screen.Width,
            ScreenHeight = screen.Height,
            ScreenAvailWidth = screen.Width,
            ScreenAvailHeight = screen.Height - 40,
            ScreenColorDepth = 24,
            DevicePixelRatio = screen.Dpr,
            ScrollbarWidth = 17,
            WebGlVendor = gpu.Vendor,
            WebGlRenderer = gpu.Renderer,
            WebGpuVendor = gpu.WebGpuVendor,
            WebGpuArchitecture = gpu.WebGpuArch,
            WebGpuDescription = gpu.WebGpuDesc,
            SpeechVoiceList = region.Voices,
            FontsHidden = region.IsZhCn ? NonZhFontsToHide : CjkFontsToHide,
            WebRtcIpHandlingPolicy = FingerprintPersona.RequiredWebRtcPolicy,
            WebRtcPublicIp = publicIp,
            Timezone = region.Timezone,
            Locale = region.Locale,
            Latitude = region.Latitude,
            Longitude = region.Longitude,
            GeolocationAccuracy = 35.0,
            BatteryCharging = true,
            BatteryLevel = 1.0,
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
            writer.WriteStartObject("webgpu");
            writer.WriteString("vendor", persona.WebGpuVendor);
            writer.WriteString("architecture", persona.WebGpuArchitecture);
            writer.WriteString("description", persona.WebGpuDescription);
            writer.WriteEndObject();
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
            writer.WriteNumber("chargingTime", 0);
            writer.WriteNumber("dischargingTime", 0);
            writer.WriteEndObject();

            writer.WriteStartObject("netinfo");
            writer.WriteString("effectiveType", "4g");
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
    /// 在启动内核前执行客户端侧镜像预检，验证 JSON 满足 <c>isles-0010</c>/<c>0016</c>/<c>0017</c> 全部必填与一致性约束。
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

            if (!root.TryGetProperty("schema_version", out var sv) || sv.GetInt32() != FingerprintPersona.SupportedSchemaVersion)
            {
                error = "schema_version must equal 1.";
                return false;
            }

            if (!TryGetPath(root, "webrtc.ipHandlingPolicy", out var policy) ||
                policy.GetString() != FingerprintPersona.RequiredWebRtcPolicy)
            {
                error = "webrtc.ipHandlingPolicy must be disable_non_proxied_udp.";
                return false;
            }

            if (!TryGetPath(root, "webrtc.publicIp", out var pubIp) || !IsValidIpv4(pubIp.GetString()))
            {
                error = "webrtc.publicIp must be dotted IPv4.";
                return false;
            }

            if (!TryGetPath(root, "gpu.webglParams.UNMASKED_VENDOR_WEBGL", out var webglVendor) ||
                !TryGetPath(root, "gpu.webgpu.vendor", out var webgpuVendor) ||
                !TryGetPath(root, "gpu.webgpu.architecture", out var webgpuArch))
            {
                error = "WebGL and WebGPU vendor/architecture are required.";
                return false;
            }

            var glVendorStr = webglVendor.GetString() ?? string.Empty;
            var gpuVendorStr = webgpuVendor.GetString() ?? string.Empty;
            var gpuArchStr = webgpuArch.GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(gpuVendorStr) || string.IsNullOrWhiteSpace(gpuArchStr) ||
                !glVendorStr.Contains($"({gpuVendorStr})", StringComparison.OrdinalIgnoreCase))
            {
                error = "gpu.webgpu.vendor does not match gpu.webglParams.UNMASKED_VENDOR_WEBGL.";
                return false;
            }

            if (!TryGetPath(root, "speech.voiceList", out var voices) ||
                voices.ValueKind != JsonValueKind.Array ||
                voices.GetArrayLength() == 0)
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

            var hasFontsHidden = root.TryGetProperty("fontsHidden", out var fh) &&
                                 fh.ValueKind == JsonValueKind.Array &&
                                 fh.GetArrayLength() > 0;
            var hasFonts = root.TryGetProperty("fonts", out var f) &&
                           f.ValueKind == JsonValueKind.Array &&
                           f.GetArrayLength() > 0;
            if (!hasFontsHidden && !hasFonts)
            {
                error = "One of fontsHidden or fonts must be non-empty.";
                return false;
            }

            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            error = ex.Message;
            return false;
        }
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
    /// 按点分路径查找 JSON 元素节点。
    /// </summary>
    /// <param name="root">
    /// JSON 根对象。
    /// </param>
    /// <param name="dottedPath">
    /// 点分属性路径。
    /// </param>
    /// <param name="element">
    /// 查找到的目标元素。
    /// </param>
    /// <returns>
    /// 找到返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    private static bool TryGetPath(JsonElement root, string dottedPath, out JsonElement element)
    {
        element = root;
        foreach (var segment in dottedPath.Split('.'))
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(segment, out element))
            {
                return false;
            }
        }

        return true;
    }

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
    private static (string Locale, IReadOnlyList<string> Languages, string Timezone, double Latitude, double Longitude, IReadOnlyList<string> Voices, bool IsZhCn)
        ResolveRegionProfile(EgressNetworkInfo? egress)
    {
        var country = egress?.CountryCode?.Trim().ToUpperInvariant();
        var (locale, languages, defaultTz, defaultLat, defaultLon, voices, isZhCn) = country switch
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
                ],
                false),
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
                ],
                false),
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
                ],
                false),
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
                ],
                false),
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
                ],
                false),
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
                ],
                true),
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
                ],
                false),
        };

        var timezone = !string.IsNullOrWhiteSpace(egress?.Timezone) ? egress!.Timezone.Trim() : defaultTz;
        var lat = egress?.Latitude is double dLat && double.IsFinite(dLat) && dLat is >= -90 and <= 90 ? dLat : defaultLat;
        var lon = egress?.Longitude is double dLon && double.IsFinite(dLon) && dLon is >= -180 and <= 180 ? dLon : defaultLon;
        return (locale, languages, timezone, lat, lon, voices, isZhCn);
    }
}
