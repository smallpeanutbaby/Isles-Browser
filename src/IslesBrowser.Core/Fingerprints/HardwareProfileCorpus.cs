using System.Security.Cryptography;

namespace IslesBrowser.Core.Fingerprints;

/// <summary>
/// 真实桌面硬件指纹语料库：提供 18 款通过 <c>isles-0017</c> 厂商一致性验证的 NVIDIA/AMD/Intel 桌面 GPU 预设，
/// 以及 14 套按真实市场占比加权的成套硬件配置档案（<see cref="HardwareDeviceArchetype"/>），
/// 供新建环境、指纹模板与桌面微调面板一键抽选真实硬件组合。
/// </summary>
public static class HardwareProfileCorpus
{
    private static readonly GpuPreset[] ExtendedGpuPresets =
    [
        new(
            "rtx-4070",
            "NVIDIA GeForce RTX 4070",
            "Google Inc. (NVIDIA)",
            "ANGLE (NVIDIA, NVIDIA GeForce RTX 4070 (0x00002786) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "nvidia",
            "ada-lovelace",
            "NVIDIA GeForce RTX 4070"),
        new(
            "rtx-4070-super",
            "NVIDIA GeForce RTX 4070 SUPER",
            "Google Inc. (NVIDIA)",
            "ANGLE (NVIDIA, NVIDIA GeForce RTX 4070 SUPER (0x00002783) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "nvidia",
            "ada-lovelace",
            "NVIDIA GeForce RTX 4070 SUPER"),
        new(
            "rtx-4060-ti",
            "NVIDIA GeForce RTX 4060 Ti",
            "Google Inc. (NVIDIA)",
            "ANGLE (NVIDIA, NVIDIA GeForce RTX 4060 Ti (0x00002803) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "nvidia",
            "ada-lovelace",
            "NVIDIA GeForce RTX 4060 Ti"),
        new(
            "rtx-4080",
            "NVIDIA GeForce RTX 4080",
            "Google Inc. (NVIDIA)",
            "ANGLE (NVIDIA, NVIDIA GeForce RTX 4080 (0x00002704) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "nvidia",
            "ada-lovelace",
            "NVIDIA GeForce RTX 4080"),
        new(
            "rtx-4090",
            "NVIDIA GeForce RTX 4090",
            "Google Inc. (NVIDIA)",
            "ANGLE (NVIDIA, NVIDIA GeForce RTX 4090 (0x00002684) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "nvidia",
            "ada-lovelace",
            "NVIDIA GeForce RTX 4090"),
        new(
            "rtx-3070",
            "NVIDIA GeForce RTX 3070",
            "Google Inc. (NVIDIA)",
            "ANGLE (NVIDIA, NVIDIA GeForce RTX 3070 (0x00002484) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "nvidia",
            "ampere",
            "NVIDIA GeForce RTX 3070"),
        new(
            "rtx-3050",
            "NVIDIA GeForce RTX 3050",
            "Google Inc. (NVIDIA)",
            "ANGLE (NVIDIA, NVIDIA GeForce RTX 3050 (0x00002507) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "nvidia",
            "ampere",
            "NVIDIA GeForce RTX 3050"),
        new(
            "rx-7600",
            "AMD Radeon RX 7600",
            "Google Inc. (AMD)",
            "ANGLE (AMD, AMD Radeon RX 7600 (0x00007480) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "amd",
            "rdna-3",
            "AMD Radeon RX 7600"),
        new(
            "rx-7800-xt",
            "AMD Radeon RX 7800 XT",
            "Google Inc. (AMD)",
            "ANGLE (AMD, AMD Radeon RX 7800 XT (0x0000747E) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "amd",
            "rdna-3",
            "AMD Radeon RX 7800 XT"),
        new(
            "rx-7900-xt",
            "AMD Radeon RX 7900 XT",
            "Google Inc. (AMD)",
            "ANGLE (AMD, AMD Radeon RX 7900 XT (0x0000744C) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "amd",
            "rdna-3",
            "AMD Radeon RX 7900 XT"),
        new(
            "rx-6700-xt",
            "AMD Radeon RX 6700 XT",
            "Google Inc. (AMD)",
            "ANGLE (AMD, AMD Radeon RX 6700 XT (0x000073DF) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "amd",
            "rdna-2",
            "AMD Radeon RX 6700 XT"),
        new(
            "intel-uhd-770",
            "Intel UHD Graphics 770",
            "Google Inc. (Intel)",
            "ANGLE (Intel, Intel(R) UHD Graphics 770 (0x00004680) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "intel",
            "gen-12lp",
            "Intel(R) UHD Graphics 770"),
        new(
            "intel-arc-a770",
            "Intel Arc A770 Graphics",
            "Google Inc. (Intel)",
            "ANGLE (Intel, Intel(R) Arc(TM) A770 Graphics (0x000056A0) Direct3D11 vs_5_0 ps_5_0, D3D11)",
            "intel",
            "xe-hpg",
            "Intel(R) Arc(TM) A770 Graphics"),
    ];

    private static readonly HardwareDeviceArchetype[] AllArchetypes =
    [
        new("office-uhd770-fhd", "Office Desktop · Intel UHD 770 · 8C/16GB · 1080p", "Office", "intel-uhd-770", 8, 16, 1920, 1080, 1.0, 0, 18),
        new("ultrabook-iris-fhd", "Ultrabook · Intel Iris Xe · 8C/16GB · 1080p @1.25x", "Ultrabook", "iris-xe", 8, 16, 1920, 1080, 1.25, 0, 16),
        new("ultrabook-iris-qhd", "Ultrabook HiDPI · Intel Iris Xe · 12C/16GB · 1440p @1.5x", "Ultrabook", "iris-xe", 12, 16, 2560, 1440, 1.5, 0, 10),
        new("mainstream-rtx4060-fhd", "Mainstream PC · RTX 4060 · 12C/16GB · 1080p", "Mainstream", "rtx-4060", 12, 16, 1920, 1080, 1.0, 0, 16),
        new("mainstream-rtx3060-fhd", "Mainstream PC · RTX 3060 · 8C/16GB · 1080p", "Mainstream", "rtx-3060", 8, 16, 1920, 1080, 1.0, 0, 14),
        new("mainstream-rtx4060ti-qhd", "Mainstream QHD · RTX 4060 Ti · 12C/16GB · 1440p", "Mainstream", "rtx-4060-ti", 12, 16, 2560, 1440, 1.0, 0, 9),
        new("budget-gtx1660s-fhd", "Budget Desktop · GTX 1660 SUPER · 6C/16GB · 1080p", "Budget", "gtx-1660-super", 6, 16, 1920, 1080, 1.0, 0, 8),
        new("budget-rtx3050-fhd", "Entry Desktop · RTX 3050 · 8C/8GB · 1080p", "Budget", "rtx-3050", 8, 8, 1920, 1080, 1.0, 0, 8),
        new("amd-rx6600-fhd", "AMD Mainstream · RX 6600 · 8C/16GB · 1080p", "Mainstream", "rx-6600", 8, 16, 1920, 1080, 1.0, 0, 9),
        new("amd-rx7600-qhd", "AMD Mid-Range · RX 7600 · 12C/16GB · 1440p @1.25x", "Mainstream", "rx-7600", 12, 16, 2560, 1440, 1.25, 0, 7),
        new("amd-rx7800xt-qhd", "AMD Performance · RX 7800 XT · 16C/32GB · 1440p", "Performance", "rx-7800-xt", 16, 32, 2560, 1440, 1.0, 0, 6),
        new("performance-rtx4070-qhd", "Performance PC · RTX 4070 · 16C/32GB · 1440p", "Performance", "rtx-4070", 16, 32, 2560, 1440, 1.0, 0, 8),
        new("creator-arc-a770-qhd", "Creator PC · Intel Arc A770 · 16C/32GB · 1440p @1.25x", "Creator", "intel-arc-a770", 16, 32, 2560, 1440, 1.25, 0, 4),
        new("workstation-rtx4080-4k", "Workstation · RTX 4080 · 24C/32GB · 4K @1.5x", "Workstation", "rtx-4080", 24, 32, 3840, 2160, 1.5, 0, 5),
    ];

    private static readonly int TotalWeight = AllArchetypes.Sum(a => a.MarketWeight);

    /// <summary>
    /// 获取扩展语料库中的额外桌面端 GPU 预设列表（供 <see cref="FingerprintPersonaGenerator"/> 合并暴露）。
    /// </summary>
    public static IReadOnlyList<GpuPreset> AdditionalGpuPresets => ExtendedGpuPresets;

    /// <summary>
    /// 获取全部 14 套按真实桌面市场占比组织的硬件指纹档案。
    /// </summary>
    public static IReadOnlyList<HardwareDeviceArchetype> Archetypes => AllArchetypes;

    /// <summary>
    /// 按标识查找硬件指纹档案（忽略大小写）。
    /// </summary>
    /// <param name="archetypeId">硬件档案标识。</param>
    /// <returns>命中时返回档案对象，否则返回 <see langword="null"/>。</returns>
    public static HardwareDeviceArchetype? FindArchetype(string? archetypeId)
    {
        if (string.IsNullOrWhiteSpace(archetypeId))
        {
            return null;
        }

        var needle = archetypeId.Trim();
        foreach (var item in AllArchetypes)
        {
            if (item.Id.Equals(needle, StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>
    /// 使用密码学安全随机数按真实市场权重抽选一套自洽的桌面硬件指纹档案。
    /// </summary>
    /// <returns>抽选出的硬件指纹档案。</returns>
    public static HardwareDeviceArchetype SampleWeightedRandom()
    {
        var roll = RandomNumberGenerator.GetInt32(TotalWeight);
        return PickByRoll(roll);
    }

    /// <summary>
    /// 基于指定确定性种子按真实市场权重抽选一套硬件指纹档案（便于确定性测试与批量生成）。
    /// </summary>
    /// <param name="seed">确定性无符号整数种子。</param>
    /// <returns>抽选出的硬件指纹档案。</returns>
    public static HardwareDeviceArchetype SampleWeightedDeterministic(uint seed) =>
        PickByRoll((int)(seed % (uint)TotalWeight));

    /// <summary>
    /// 将指定硬件档案转换为已通过强校验的 <see cref="FingerprintOverrides"/>，并可选合并现有区域/网络等非硬件覆写。
    /// </summary>
    /// <param name="archetype">目标硬件档案。</param>
    /// <param name="existing">可选既有覆写（保留地区、时区、语言、经纬度、WebRTC、网络、电池与种子字段）。</param>
    /// <param name="rerollNoiseSeeds">是否同时重摇三项密码学随机微扰种子。</param>
    /// <returns>通过 <see cref="FingerprintOverrides.NormalizeAndValidate"/> 校验的覆写配置。</returns>
    public static FingerprintOverrides ToOverrides(
        HardwareDeviceArchetype archetype,
        FingerprintOverrides? existing = null,
        bool rerollNoiseSeeds = false)
    {
        ArgumentNullException.ThrowIfNull(archetype);

        var canvasSeed = existing?.CanvasSeed;
        var rectsSeed = existing?.ClientRectsSeed;
        var audioSeed = existing?.AudioSeed;
        if (rerollNoiseSeeds)
        {
            Span<byte> bytes = stackalloc byte[12];
            RandomNumberGenerator.Fill(bytes);
            canvasSeed = BitConverter.ToInt32(bytes[..4]);
            rectsSeed = BitConverter.ToInt32(bytes[4..8]);
            audioSeed = BitConverter.ToInt32(bytes[8..12]);
        }

        var merged = (existing ?? new FingerprintOverrides()) with
        {
            GpuPresetId = archetype.GpuPresetId,
            NoWebGpuAdapter = false,
            HardwareConcurrency = archetype.HardwareConcurrency,
            DeviceMemory = archetype.DeviceMemory,
            MaxTouchPoints = archetype.MaxTouchPoints,
            ScreenWidth = archetype.ScreenWidth,
            ScreenHeight = archetype.ScreenHeight,
            DevicePixelRatio = archetype.DevicePixelRatio,
            CanvasSeed = canvasSeed,
            ClientRectsSeed = rectsSeed,
            AudioSeed = audioSeed,
        };

        return merged.NormalizeAndValidate()!;
    }

    /// <summary>按累计权重定位目标硬件档案。</summary>
    /// <param name="roll">位于 <c>[0, TotalWeight)</c> 的抽样值。</param>
    /// <returns>命中的硬件档案。</returns>
    private static HardwareDeviceArchetype PickByRoll(int roll)
    {
        var acc = 0;
        foreach (var item in AllArchetypes)
        {
            acc += item.MarketWeight;
            if (roll < acc)
            {
                return item;
            }
        }

        return AllArchetypes[^1];
    }
}
