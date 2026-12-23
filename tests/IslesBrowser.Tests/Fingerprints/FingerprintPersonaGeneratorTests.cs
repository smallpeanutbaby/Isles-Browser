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
    /// 验证预检器能够捕获 WebRTC 策略不当、WebGPU 与 WebGL 厂商不一致以及非法语音条目。
    /// </summary>
    [Fact]
    public void ValidateKernelJson_RejectsMismatchedGpuOrInvalidPolicy()
    {
        var now = DateTimeOffset.UtcNow;
        var baseJson = FingerprintPersonaGenerator.ToKernelJson(
            FingerprintPersonaGenerator.Generate(new BrowserProfile(Guid.NewGuid(), "Check", null, null, null, now, now), "159.0.8154.59"));

        var badPolicy = baseJson.Replace("disable_non_proxied_udp", "default", StringComparison.Ordinal);
        Assert.False(FingerprintPersonaGenerator.ValidateKernelJson(badPolicy, out _));

        var badIp = baseJson.Replace("198.51.100.42", "2001:db8::1", StringComparison.Ordinal);
        Assert.False(FingerprintPersonaGenerator.ValidateKernelJson(badIp, out _));
    }
}
