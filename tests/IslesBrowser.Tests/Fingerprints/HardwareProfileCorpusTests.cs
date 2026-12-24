using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using Xunit;

namespace IslesBrowser.Tests.Fingerprints;

/// <summary>
/// 验证真实桌面硬件指纹语料库（18 款 GPU 预设与 14 套成套市场加权硬件档案）的
/// ID 唯一性、<c>isles-0017</c> 厂商对齐、75 规则内核契约全通过与确定性加权抽样分布。
/// </summary>
public sealed class HardwareProfileCorpusTests
{
    /// <summary>
    /// 验证全部 18 款桌面 GPU 预设标识唯一，且每一款都能生成通过内核 75 规则与 <c>isles-0017</c> 校验的配置 JSON。
    /// </summary>
    [Fact]
    public void AllGpuPresets_AreUniqueAndPassKernelValidation()
    {
        var presets = FingerprintPersonaGenerator.GpuPresets;
        Assert.Equal(18, presets.Count);
        Assert.Equal(presets.Count, presets.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var profileId = Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");
        foreach (var gpu in presets)
        {
            var profile = new BrowserProfile(
                profileId,
                $"GPU-{gpu.Id}",
                null,
                null,
                null,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                new FingerprintOverrides { GpuPresetId = gpu.Id });

            var persona = FingerprintPersonaGenerator.Generate(profile, "159.0.8154.59");
            var json = FingerprintPersonaGenerator.ToKernelJson(persona);
            Assert.True(FingerprintPersonaGenerator.ValidateKernelJson(json, out var error), $"GPU '{gpu.Id}' failed: {error}");
            Assert.Equal(gpu.WebGlVendor, persona.WebGlVendor);
            Assert.Equal(gpu.WebGpuVendor, persona.WebGpuVendor);
        }
    }

    /// <summary>
    /// 验证全部 14 套硬件指纹档案均可转换为有效覆写并通过内核预检，同时保留既有区域/网络字段与按需重摇种子。
    /// </summary>
    [Fact]
    public void AllHardwareArchetypes_ConvertToValidKernelConfigsAndPreserveNonHardwareFields()
    {
        var archetypes = HardwareProfileCorpus.Archetypes;
        Assert.Equal(14, archetypes.Count);
        Assert.Equal(archetypes.Count, archetypes.Select(a => a.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var existing = new FingerprintOverrides
        {
            RegionCode = "JP",
            Timezone = "Asia/Tokyo",
            Locale = "ja-JP",
            NetEffectiveType = "3g",
        };

        foreach (var archetype in archetypes)
        {
            Assert.True(archetype.MarketWeight > 0);
            Assert.NotNull(FingerprintPersonaGenerator.FindGpuPreset(archetype.GpuPresetId));
            Assert.Equal(archetype, HardwareProfileCorpus.FindArchetype(archetype.Id));

            var merged = HardwareProfileCorpus.ToOverrides(archetype, existing, rerollNoiseSeeds: true);
            Assert.Equal("JP", merged.RegionCode);
            Assert.Equal("Asia/Tokyo", merged.Timezone);
            Assert.Equal("ja-JP", merged.Locale);
            Assert.Equal("3g", merged.NetEffectiveType);
            Assert.Equal(archetype.HardwareConcurrency, merged.HardwareConcurrency);
            Assert.Equal(archetype.DeviceMemory, merged.DeviceMemory);
            Assert.Equal(archetype.ScreenWidth, merged.ScreenWidth);
            Assert.Equal(archetype.ScreenHeight, merged.ScreenHeight);
            Assert.Equal(archetype.DevicePixelRatio, merged.DevicePixelRatio);
            Assert.NotNull(merged.CanvasSeed);

            var profile = new BrowserProfile(
                Guid.NewGuid(),
                archetype.DisplayName,
                null,
                null,
                null,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                merged);
            var json = FingerprintPersonaGenerator.ToKernelJson(FingerprintPersonaGenerator.Generate(profile, "159.0.8154.59"));
            Assert.True(FingerprintPersonaGenerator.ValidateKernelJson(json, out var error), $"Archetype '{archetype.Id}' failed: {error}");
        }

        // 加权确定性抽样覆盖全部 14 个档案且高频办公/主流档位占比显著高于工作站。
        var hits = new Dictionary<string, int>(StringComparer.Ordinal);
        for (uint i = 0; i < 1400; i++)
        {
            var picked = HardwareProfileCorpus.SampleWeightedDeterministic(i);
            hits[picked.Id] = hits.GetValueOrDefault(picked.Id) + 1;
        }

        Assert.Equal(archetypes.Count, hits.Count);
        Assert.True(hits["office-uhd770-fhd"] > hits["workstation-rtx4080-4k"]);
        Assert.NotNull(HardwareProfileCorpus.SampleWeightedRandom());
    }
}
