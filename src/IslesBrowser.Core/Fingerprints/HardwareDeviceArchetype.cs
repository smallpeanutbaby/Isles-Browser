namespace IslesBrowser.Core.Fingerprints;

/// <summary>
/// 表示真实市场分布中成套自洽的桌面端硬件指纹档案（GPU、CPU 逻辑核数、设备内存、屏幕分辨率与 DPR 协同匹配），
/// 用于降低大批量环境矩阵的指纹聚集度并消除“高端显卡配极低核数/分辨率”的组合穿帮。
/// </summary>
/// <param name="Id">档案唯一标识（如 <c>midrange-rtx4060-fhd</c>）。</param>
/// <param name="DisplayName">面向用户的可读名称。</param>
/// <param name="Category">设备档位分类（如 <c>Office</c>、<c>Ultrabook</c>、<c>Mainstream</c>、<c>Workstation</c>）。</param>
/// <param name="GpuPresetId">关联的 <see cref="GpuPreset.Id"/>（须存在于 <see cref="FingerprintPersonaGenerator.GpuPresets"/>）。</param>
/// <param name="HardwareConcurrency">匹配该硬件档位的逻辑 CPU 核心数。</param>
/// <param name="DeviceMemory">匹配该硬件档位的设备内存容量（GB，须为 2/4/8/16/32）。</param>
/// <param name="ScreenWidth">屏幕逻辑宽度。</param>
/// <param name="ScreenHeight">屏幕逻辑高度。</param>
/// <param name="DevicePixelRatio">设备像素比（DPR）。</param>
/// <param name="MaxTouchPoints">最大触控点数（桌面端默认 <c>0</c>）。</param>
/// <param name="MarketWeight">真实市场权重（正整数，用于加权随机抽样）。</param>
public sealed record HardwareDeviceArchetype(
    string Id,
    string DisplayName,
    string Category,
    string GpuPresetId,
    int HardwareConcurrency,
    int DeviceMemory,
    int ScreenWidth,
    int ScreenHeight,
    double DevicePixelRatio,
    int MaxTouchPoints,
    int MarketWeight);
