using System.Text.Json;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using Xunit;

namespace IslesBrowser.Tests.Fingerprints;

/// <summary>
/// 验证 <see cref="FingerprintPersonaGenerator"/> 确定性人格生成、WebGPU/WebGL 一致性、
/// 语音列表格式、防漏 IP 策略以及严格内核预检逻辑的单元测试。
/// </summary>
public sealed class FingerprintPersonaGeneratorTests
{
    /// <summary>
    /// 验证同一环境多次生成的人格硬件种子、GPU 与屏幕完全一致，且序列化出的 JSON 通过全部严格内核预检。
    /// </summary>
    [Fact]
    public void GenerateAndSerialize_IsDeterministicAndPassesKernelValidation()
    {
        var now = DateTimeOffset.UtcNow;
        var profile = new BrowserProfile(
            Guid.Parse("11111111-2222-4333-8444-555555555555"),
            "US Research 01",
            "Research",
            null,
            null,
            now,
            now);

        var p1 = FingerprintPersonaGenerator.Generate(profile, "159.0.8154.59");
        var p2 = FingerprintPersonaGenerator.Generate(profile, "159.0.8154.59");

        Assert.Equal(p1.CanvasSeed, p2.CanvasSeed);
        Assert.Equal(p1.ClientRectsSeed, p2.ClientRectsSeed);
        Assert.Equal(p1.AudioSeed, p2.AudioSeed);
        Assert.Equal(p1.WebGlRenderer, p2.WebGlRenderer);
        Assert.Equal(p1.ScreenWidth, p2.ScreenWidth);
        Assert.Contains("Chrome/159.0.0.0", p1.UserAgent, StringComparison.Ordinal);

        var json = FingerprintPersonaGenerator.ToKernelJson(p1);
        Assert.True(FingerprintPersonaGenerator.ValidateKernelJson(json, out var err), err);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(1, doc.RootElement.GetProperty("schema_version").GetInt32());
        Assert.Equal("US Research 01", doc.RootElement.GetProperty("window").GetProperty("profileName").GetString());
        Assert.Equal("disable_non_proxied_udp", doc.RootElement.GetProperty("webrtc").GetProperty("ipHandlingPolicy").GetString());
    }

    /// <summary>
    /// 验证传入代理出口地理信息（如日本东京）时，人格自动对齐公网 IP、时区、语言、经纬度与日语语音列表。
    /// </summary>
    [Fact]
    public void Generate_AlignsTimezoneLocaleVoicesAndPublicIpWithEgressInfo()
    {
        var now = DateTimeOffset.UtcNow;
        var profile = new BrowserProfile(Guid.NewGuid(), "Tokyo Ops", "JP", null, null, now, now);
        var egress = new EgressNetworkInfo("203.0.113.88", "JP", "Asia/Tokyo", 35.6895, 139.6917);

        var persona = FingerprintPersonaGenerator.Generate(profile, "159.0.8154.59", egress);
        var json = FingerprintPersonaGenerator.ToKernelJson(persona);

        Assert.True(FingerprintPersonaGenerator.ValidateKernelJson(json, out var err), err);
        Assert.Equal("203.0.113.88", persona.WebRtcPublicIp);
        Assert.Equal("Asia/Tokyo", persona.Timezone);
        Assert.Equal("ja-JP", persona.Locale);
        Assert.Contains(persona.SpeechVoiceList, v => v.Contains("|ja-JP|local", StringComparison.Ordinal));
        Assert.Contains("Microsoft YaHei", persona.FontsHidden);
    }

    /// <summary>
    /// 验证电池时间与充电状态自洽：充电时放电时间为 <c>Infinity</c>（负值），放电时充电时间为 <c>Infinity</c> 且放电时间按环境稳定。
    /// </summary>
    [Fact]
    public void ToKernelJson_BatteryTimesMatchChargingState()
    {
        var now = DateTimeOffset.UtcNow;
        var plugged = new BrowserProfile(Guid.NewGuid(), "Plugged", null, null, null, now, now);
        Assert.Equal((0d, -1d), ReadBatteryTimes(plugged));

        var partlyCharged = plugged with { FingerprintOverrides = new FingerprintOverrides { BatteryLevel = 0.5 } };
        Assert.Equal((-1d, -1d), ReadBatteryTimes(partlyCharged));

        var unplugged = plugged with { FingerprintOverrides = new FingerprintOverrides { BatteryCharging = false, BatteryLevel = 0.5 } };
        var (chargingTime, dischargingTime) = ReadBatteryTimes(unplugged);
        Assert.Equal(-1d, chargingTime);
        Assert.InRange(dischargingTime, 2 * 3600, 4 * 3600);
        Assert.Equal((chargingTime, dischargingTime), ReadBatteryTimes(unplugged));
    }

    /// <summary>
    /// 验证隐藏字体与语音跟随最终生效的 Locale：繁体中文环境必须保留繁体系统字体。
    /// </summary>
    /// <param name="countryCode">出口国家代码。</param>
    /// <param name="localeOverride">可选 Locale 覆写。</param>
    /// <param name="hiddenFont">必须隐藏的字体。</param>
    /// <param name="visibleFont">必须保留的字体。</param>
    /// <param name="voiceLanguage">首个语音的语言标签。</param>
    [Theory]
    [InlineData("TW", null, "KaiTi", "Microsoft JhengHei", "zh-TW")]
    [InlineData("HK", null, "KaiTi", "PMingLiU", "zh-TW")]
    [InlineData("CN", null, "Meiryo", "Microsoft YaHei", "zh-CN")]
    [InlineData("US", null, "Microsoft JhengHei", "Meiryo", "en-US")]
    [InlineData("US", "zh-Hant-HK", "KaiTi", "Microsoft JhengHei", "zh-TW")]
    [InlineData("TW", "zh-Hans-TW", "Meiryo", "Microsoft YaHei", "zh-CN")]
    [InlineData("CN", "en-GB", "Microsoft YaHei", "Meiryo", "en-GB")]
    public void Generate_FontsAndVoicesFollowEffectiveLocale(
        string countryCode,
        string? localeOverride,
        string hiddenFont,
        string visibleFont,
        string voiceLanguage)
    {
        var now = DateTimeOffset.UtcNow;
        var profile = new BrowserProfile(
            Guid.NewGuid(),
            "Fonts",
            null,
            null,
            null,
            now,
            now,
            localeOverride is null ? null : new FingerprintOverrides { Locale = localeOverride });

        var persona = FingerprintPersonaGenerator.Generate(
            profile,
            "159.0.8154.59",
            new EgressNetworkInfo("203.0.113.10", countryCode, null, null, null));

        Assert.Contains(hiddenFont, persona.FontsHidden);
        Assert.DoesNotContain(visibleFont, persona.FontsHidden);
        Assert.Contains($"|{voiceLanguage}|", persona.SpeechVoiceList[0], StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证不同环境 ID 会产生不同的微扰种子，避免跨环境指纹碰撞。
    /// </summary>
    [Fact]
    public void Generate_ProducesDistinctSeedsForDifferentProfiles()
    {
        var now = DateTimeOffset.UtcNow;
        var a = FingerprintPersonaGenerator.Generate(new BrowserProfile(Guid.NewGuid(), "A", null, null, null, now, now), "159.0.8154.59");
        var b = FingerprintPersonaGenerator.Generate(new BrowserProfile(Guid.NewGuid(), "B", null, null, null, now, now), "159.0.8154.59");

        Assert.NotEqual(a.CanvasSeed, b.CanvasSeed);
        Assert.NotEqual(a.ClientRectsSeed, b.ClientRectsSeed);
        Assert.NotEqual(a.AudioSeed, b.AudioSeed);
    }

    /// <summary>
    /// 验证预检器与内核 <c>isles-0010</c>/<c>0016</c>/<c>0017</c> 语义等价：
    /// 拒绝未知键、非法策略、非 IPv4、越界数值、非 IANA 时区与冲突 WebGPU 配置，并正确支持 <c>gpu.noWebgpuAdapter=true</c> 模式。
    /// </summary>
    [Fact]
    public void ValidateKernelJson_EnforcesFullCppRuleEquivalenceAndIanaTimezoneSafety()
    {
        var now = DateTimeOffset.UtcNow;
        var profile = new BrowserProfile(Guid.NewGuid(), "Check", null, null, null, now, now);

        // 非法出口时区（如 UTC+8 / Mars/Olympus）不得透传导致内核 isles-0011 LOG(FATAL)，应回退到区域默认 IANA 时区。
        var badTzPersona = FingerprintPersonaGenerator.Generate(
            profile,
            "159.0.8154.59",
            new EgressNetworkInfo("203.0.113.10", "JP", "UTC+9", 35.0, 139.0));
        Assert.Equal("Asia/Tokyo", badTzPersona.Timezone);
        Assert.True(FingerprintPersonaGenerator.IsValidIanaTimezone("America/New_York"));
        Assert.False(FingerprintPersonaGenerator.IsValidIanaTimezone("UTC+8"));
        Assert.False(FingerprintPersonaGenerator.IsValidIanaTimezone("Mars/Olympus"));

        var baseJson = FingerprintPersonaGenerator.ToKernelJson(
            FingerprintPersonaGenerator.Generate(profile, "159.0.8154.59"));

        Assert.False(FingerprintPersonaGenerator.ValidateKernelJson(
            baseJson.Replace("disable_non_proxied_udp", "default", StringComparison.Ordinal),
            out _));

        Assert.False(FingerprintPersonaGenerator.ValidateKernelJson(
            baseJson.Replace("198.51.100.42", "2001:db8::1", StringComparison.Ordinal),
            out _));

        // 未知键必须被拒绝。
        var unknownKey = System.Text.Json.Nodes.JsonNode.Parse(baseJson)!.AsObject();
        unknownKey["unexpectedExtra"] = 123;
        Assert.False(FingerprintPersonaGenerator.ValidateKernelJson(unknownKey.ToJsonString(), out _));

        // 越界硬件值必须被拒绝。
        var badCores = System.Text.Json.Nodes.JsonNode.Parse(baseJson)!.AsObject();
        badCores["navigator"]!.AsObject()["hardwareConcurrency"] = 512;
        Assert.False(FingerprintPersonaGenerator.ValidateKernelJson(badCores.ToJsonString(), out _));

        // 非法 IANA 时区必须被预检拦截。
        var badLocaleTz = System.Text.Json.Nodes.JsonNode.Parse(baseJson)!.AsObject();
        badLocaleTz["locale"]!.AsObject()["timezone"] = "GMT+8";
        Assert.False(FingerprintPersonaGenerator.ValidateKernelJson(badLocaleTz.ToJsonString(), out _));

        // gpu.noWebgpuAdapter=true（不含 vendor/architecture）必须通过；同时携带 vendor 则冲突拒绝。
        var noAdapterObj = System.Text.Json.Nodes.JsonNode.Parse(baseJson)!.AsObject();
        var gpuObj = noAdapterObj["gpu"]!.AsObject();
        gpuObj["noWebgpuAdapter"] = true;
        gpuObj.Remove("webgpu");
        Assert.True(FingerprintPersonaGenerator.ValidateKernelJson(noAdapterObj.ToJsonString(), out var noAdapterErr), noAdapterErr);

        gpuObj["webgpu"] = new System.Text.Json.Nodes.JsonObject { ["vendor"] = "nvidia" };
        Assert.False(FingerprintPersonaGenerator.ValidateKernelJson(noAdapterObj.ToJsonString(), out _));

        // 顶层含点号键名（如 "screen.width": 1920）不可替代嵌套对象 screen.width，必须与 C++ FindByDottedPath 语义一致被拒绝。
        var flatDottedObj = System.Text.Json.Nodes.JsonNode.Parse(baseJson)!.AsObject();
        flatDottedObj["screen"]!.AsObject().Remove("width");
        flatDottedObj["screen.width"] = 1920;
        Assert.False(FingerprintPersonaGenerator.ValidateKernelJson(flatDottedObj.ToJsonString(), out _));
    }

    /// <summary>
    /// 读取环境内核 JSON 中的电池时间字段。
    /// </summary>
    /// <param name="profile">目标环境。</param>
    /// <returns>充电剩余秒数与放电剩余秒数。</returns>
    private static (double ChargingTime, double DischargingTime) ReadBatteryTimes(BrowserProfile profile)
    {
        var json = FingerprintPersonaGenerator.ToKernelJson(FingerprintPersonaGenerator.Generate(profile, "159.0.8154.59"));
        Assert.True(FingerprintPersonaGenerator.ValidateKernelJson(json, out var error), error);

        using var doc = JsonDocument.Parse(json);
        var battery = doc.RootElement.GetProperty("battery");
        return (battery.GetProperty("chargingTime").GetDouble(), battery.GetProperty("dischargingTime").GetDouble());
    }
}
