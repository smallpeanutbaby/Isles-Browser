using System.Text.Json;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Desktop.Services;
using Xunit;

namespace IslesBrowser.Tests.Fingerprints;

/// <summary>
/// 细粒度自定义指纹覆写模型（<see cref="FingerprintOverrides"/>）、生成器叠加逻辑与桌面表单状态
/// （<see cref="FingerprintFormState"/>）的全维度校验与内核契约回归测试。
/// </summary>
public sealed class FingerprintOverridesTests
{
    /// <summary>
    /// 验证全部细粒度覆写维度（GPU 预设、禁用 WebGPU、CPU/内存/分辨率/DPR、地区/时区/语言/经纬度、
    /// WebRTC IPv4、网络有效类型、电池状态与噪声种子）均精确生效，且输出 JSON 100% 通过内核强预检。
    /// </summary>
    [Fact]
    public void Generate_WithCustomOverrides_AppliesAllDimensionsAndPassesKernelValidation()
    {
        var overrides = new FingerprintOverrides
        {
            GpuPresetId = "rtx-4070",
            NoWebGpuAdapter = true,
            HardwareConcurrency = 12,
            DeviceMemory = 32,
            MaxTouchPoints = 2,
            ScreenWidth = 2560,
            ScreenHeight = 1440,
            DevicePixelRatio = 1.5,
            RegionCode = "JP",
            Timezone = "Asia/Seoul",
            Locale = "ko-KR",
            Latitude = 37.5665,
            Longitude = 126.9780,
            WebRtcPublicIp = "203.0.113.77",
            NetEffectiveType = "3g",
            BatteryCharging = false,
            BatteryLevel = 0.65,
            CanvasSeed = 111222333,
            ClientRectsSeed = -444555666,
            AudioSeed = 777888999,
        };

        var profile = new BrowserProfile(
            Guid.Parse("12345678-1234-4321-8765-123456789abc"),
            "Custom-Tuned-01",
            "QA",
            null,
            null,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            overrides);

        // 即使出口 IP 返回 US，也应严格遵守显式覆写的地区/时区/语言/坐标/WebRTC IPv4。
        var egress = new EgressNetworkInfo("198.51.100.1", "US", "America/New_York", 40.71, -74.0);
        var persona = FingerprintPersonaGenerator.Generate(profile, "159.0.8154.59", egress);
        var json = FingerprintPersonaGenerator.ToKernelJson(persona);

        Assert.True(FingerprintPersonaGenerator.ValidateKernelJson(json, out var error), error);
        Assert.Equal("Google Inc. (NVIDIA)", persona.WebGlVendor);
        Assert.Contains("RTX 4070", persona.WebGlRenderer, StringComparison.Ordinal);
        Assert.True(persona.NoWebGpuAdapter);
        Assert.Null(persona.WebGpuVendor);
        Assert.Equal(12, persona.HardwareConcurrency);
        Assert.Equal(32, persona.DeviceMemory);
        Assert.Equal(2, persona.MaxTouchPoints);
        Assert.Equal(2560, persona.ScreenWidth);
        Assert.Equal(1440, persona.ScreenHeight);
        Assert.Equal(1.5, persona.DevicePixelRatio);
        Assert.Equal("Asia/Seoul", persona.Timezone);
        Assert.Equal("ko-KR", persona.Locale);
        Assert.Equal("ko-KR", persona.Languages[0]);
        Assert.Equal("203.0.113.77", persona.WebRtcPublicIp);
        Assert.Equal("3g", persona.NetEffectiveType);
        Assert.False(persona.BatteryCharging);
        Assert.Equal(0.65, persona.BatteryLevel);
        Assert.Equal(111222333, persona.CanvasSeed);
        Assert.Equal(-444555666, persona.ClientRectsSeed);
        Assert.Equal(777888999, persona.AudioSeed);

        using var doc = JsonDocument.Parse(json);
        var gpuEl = doc.RootElement.GetProperty("gpu");
        Assert.True(gpuEl.GetProperty("noWebgpuAdapter").GetBoolean());
        Assert.False(gpuEl.TryGetProperty("webgpu", out _));
        Assert.Equal("3g", doc.RootElement.GetProperty("netinfo").GetProperty("effectiveType").GetString());
    }

    /// <summary>
    /// 验证全部非法覆写边界在保存预检阶段即被 Fail-Closed 拦截，防止非法配置落盘或触发内核退出码 78 / 致命退出。
    /// </summary>
    [Fact]
    public void NormalizeAndValidate_RejectsInvalidOverrides()
    {
        Assert.Null(new FingerprintOverrides().NormalizeAndValidate());

        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { HardwareConcurrency = 0 }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { DeviceMemory = 6 }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { MaxTouchPoints = 64 }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { ScreenWidth = 1920 }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { ScreenWidth = 200, ScreenHeight = 1080 }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { DevicePixelRatio = 8.0 }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { GpuPresetId = "unknown-gpu" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { RegionCode = "ZZ" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Timezone = "UTC+8" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Locale = "not a locale!" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Locale = "en-12" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Locale = "en-US-US" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Locale = "en-Latn-Latn" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Locale = "en-US-Latn" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Locale = "abcd-US" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Locale = "abcde" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Locale = "german" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Locale = "english-US" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Locale = "abcdefgh" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Locale = "en-００１" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Locale = "en-rozaj-rozaj" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Latitude = 35.0 }.NormalizeAndValidate());

        // 合法 ICU4X 结构化语言标签应全部通过（含 2/3 位语言子标签、脚本、3 位数字地区与变体）
        Assert.True(FingerprintPersonaGenerator.IsValidLocaleTag("en"));
        Assert.True(FingerprintPersonaGenerator.IsValidLocaleTag("en-US"));
        Assert.True(FingerprintPersonaGenerator.IsValidLocaleTag("fil-PH"));
        Assert.True(FingerprintPersonaGenerator.IsValidLocaleTag("ast"));
        Assert.True(FingerprintPersonaGenerator.IsValidLocaleTag("zh-Hans-CN"));
        Assert.True(FingerprintPersonaGenerator.IsValidLocaleTag("es-419"));
        Assert.True(FingerprintPersonaGenerator.IsValidLocaleTag("sl-rozaj-1994"));

        // 内核最终预检也必须拒绝 en-12、en-US-US 与 5..8 位非法主语言（如 german），同时覆盖 locale.locale 与 navigator.languages
        var sampleProfile = new BrowserProfile(Guid.NewGuid(), "L", null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var validJson = FingerprintPersonaGenerator.ToKernelJson(FingerprintPersonaGenerator.Generate(sampleProfile, "159.0.8154.59"));
        foreach (var badLocale in new[] { "en-12", "en-US-US", "abcde", "german", "english-US", "abcdefgh" })
        {
            // 仅替换 locale.locale
            var badLocaleOnly = validJson.Replace("\"locale\":\"en-US\"", $"\"locale\":\"{badLocale}\"", StringComparison.Ordinal);
            Assert.NotEqual(validJson, badLocaleOnly);
            Assert.False(FingerprintPersonaGenerator.ValidateKernelJson(badLocaleOnly, out _), $"locale.locale should reject '{badLocale}'");

            // 仅替换 navigator.languages 首项
            var badNavLangOnly = validJson.Replace("\"languages\":[\"en-US\"", $"\"languages\":[\"{badLocale}\"", StringComparison.Ordinal);
            Assert.NotEqual(validJson, badNavLangOnly);
            Assert.False(FingerprintPersonaGenerator.ValidateKernelJson(badNavLangOnly, out _), $"navigator.languages should reject '{badLocale}'");
        }
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { Latitude = 120.0, Longitude = 10.0 }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { WebRtcPublicIp = "2001:db8::1" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { NetEffectiveType = "5g" }.NormalizeAndValidate());
        Assert.Throws<ArgumentException>(() => new FingerprintOverrides { BatteryLevel = 1.5 }.NormalizeAndValidate());
    }

    /// <summary>
    /// 验证 <see cref="FingerprintFormState"/> 支持从环境无损回填、解析自定义分辨率、安全重摇三项随机种子以及一键恢复自动默认。
    /// </summary>
    [Fact]
    public void FingerprintFormState_RoundTripsRerollsResetsAndBuildsValidDraft()
    {
        var initialOverrides = new FingerprintOverrides
        {
            GpuPresetId = "rx-7600",
            HardwareConcurrency = 16,
            DeviceMemory = 16,
            ScreenWidth = 1600,
            ScreenHeight = 900,
            DevicePixelRatio = 1.25,
            RegionCode = "DE",
            Timezone = "Europe/Berlin",
            Locale = "de-DE",
            NetEffectiveType = "4g",
            BatteryCharging = true,
            BatteryLevel = 0.85,
            CanvasSeed = 42,
        };
        var profile = new BrowserProfile(
            Guid.NewGuid(),
            "DE-Shop",
            "EU",
            null,
            "Note",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            initialOverrides);

        var form = FingerprintFormState.FromProfile(profile);
        Assert.Equal(FingerprintFormState.CustomResolutionValue, form.ResolutionPreset);
        Assert.Equal("1600", form.CustomWidth);
        Assert.Equal("900", form.CustomHeight);

        var rerolled = form.WithRerolledSeeds();
        Assert.False(string.IsNullOrWhiteSpace(rerolled.CanvasSeed));
        Assert.False(string.IsNullOrWhiteSpace(rerolled.ClientRectsSeed));
        Assert.False(string.IsNullOrWhiteSpace(rerolled.AudioSeed));

        var builtDraft = rerolled.BuildDraft();
        Assert.NotNull(builtDraft.FingerprintOverrides);
        Assert.Equal("rx-7600", builtDraft.FingerprintOverrides.GpuPresetId);
        Assert.Equal(1600, builtDraft.FingerprintOverrides.ScreenWidth);
        Assert.Equal(900, builtDraft.FingerprintOverrides.ScreenHeight);

        var reset = rerolled.WithResetFingerprint();
        Assert.Equal("DE-Shop", reset.Name);
        Assert.Equal("EU", reset.GroupName);
        Assert.Null(reset.BuildOverrides());
    }

    /// <summary>
    /// 回归测试（P1-1）：桌面微调表单无操作打开后直接保存必须 100% 无损保留全部 20 个覆写字段，
    /// 包括仅设置 <see cref="FingerprintOverrides.MaxTouchPoints"/> 以及高精度浮点值（DPR <c>1.375</c>、经纬度与电量）。
    /// </summary>
    [Fact]
    public void FingerprintFormState_NoOpRoundTrip_PreservesMaxTouchPointsAndFullFloatPrecision()
    {
        var touchOnly = new FingerprintOverrides { MaxTouchPoints = 5 };
        var touchProfile = new BrowserProfile(
            Guid.NewGuid(),
            "Touch-Only",
            null,
            null,
            null,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            touchOnly);

        var touchRoundTrip = FingerprintFormState.FromProfile(touchProfile).BuildDraft();
        Assert.Equal(touchOnly, touchRoundTrip.FingerprintOverrides);

        var fullOverrides = new FingerprintOverrides
        {
            GpuPresetId = "rtx-4070",
            NoWebGpuAdapter = true,
            HardwareConcurrency = 10,
            DeviceMemory = 16,
            MaxTouchPoints = 5,
            ScreenWidth = 1728,
            ScreenHeight = 1117,
            DevicePixelRatio = 1.375,
            RegionCode = "JP",
            Timezone = "Asia/Tokyo",
            Locale = "ja-JP",
            Latitude = 31.123456,
            Longitude = 121.987654,
            WebRtcPublicIp = "203.0.113.88",
            NetEffectiveType = "3g",
            BatteryCharging = false,
            BatteryLevel = 0.456,
            CanvasSeed = -12345,
            ClientRectsSeed = 67890,
            AudioSeed = 24680,
        };
        var fullProfile = new BrowserProfile(
            Guid.NewGuid(),
            "Full-Precision",
            "QA",
            null,
            "All fields",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            fullOverrides);

        var fullRoundTrip = FingerprintFormState.FromProfile(fullProfile).BuildDraft();
        Assert.Equal(fullOverrides, fullRoundTrip.FingerprintOverrides);
    }

    /// <summary>
    /// 回归测试（P2-1）：严格拒绝 <see cref="FingerprintOverrides"/> JSON 中的未知误拼键、重复键与非对象载荷，
    /// 防止拼写错误被静默吞掉或重复键被末值覆盖。
    /// </summary>
    [Fact]
    public void FingerprintOverrides_JsonDeserialization_RejectsUnknownAndDuplicateKeys()
    {
        Assert.Null(FingerprintOverrides.Deserialize(null));
        Assert.Null(FingerprintOverrides.Deserialize("null"));
        Assert.Null(FingerprintOverrides.Deserialize("{}"));

        Assert.Throws<JsonException>(() => FingerprintOverrides.Deserialize("""{"hardwareConcurreny":8}"""));
        Assert.Throws<JsonException>(() => FingerprintOverrides.Deserialize("""{"hardwareConcurrency":0,"hardwareConcurrency":12}"""));
        Assert.Throws<JsonException>(() => FingerprintOverrides.Deserialize("""{"noWebgpuAdapter":true,"noWebgpuAdapter":false}"""));
        Assert.Throws<JsonException>(() => FingerprintOverrides.Deserialize("""[1,2,3]"""));
        Assert.Throws<JsonException>(() => FingerprintOverrides.Deserialize("""{"hardwareConcurrency":"8"}"""));
    }
}
