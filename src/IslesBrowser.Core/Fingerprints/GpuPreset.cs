namespace IslesBrowser.Core.Fingerprints;

/// <summary>
/// 经过 <c>isles-0017</c> WebGL/WebGPU 厂商一致性核验的桌面端 GPU 预设项。
/// </summary>
/// <param name="Id">
/// 预设稳定标识（如 <c>rtx-4060</c>、<c>rx-6600</c>、<c>iris-xe</c>），持久化于 <see cref="FingerprintOverrides.GpuPresetId"/>。
/// </param>
/// <param name="DisplayName">
/// 界面展示名称（如 <c>NVIDIA GeForce RTX 4060</c>）。
/// </param>
/// <param name="WebGlVendor">
/// <c>UNMASKED_VENDOR_WEBGL</c> 字段值（如 <c>Google Inc. (NVIDIA)</c>）。
/// </param>
/// <param name="WebGlRenderer">
/// <c>UNMASKED_RENDERER_WEBGL</c> 字段值。
/// </param>
/// <param name="WebGpuVendor">
/// WebGPU 厂商名（须与 <see cref="WebGlVendor"/> 括号内厂商一致）。
/// </param>
/// <param name="WebGpuArchitecture">
/// WebGPU 架构标识（如 <c>ada-lovelace</c>、<c>ampere</c>、<c>rdna-2</c>）。
/// </param>
/// <param name="WebGpuDescription">
/// WebGPU 适配器描述文本。
/// </param>
public sealed record GpuPreset(
    string Id,
    string DisplayName,
    string WebGlVendor,
    string WebGlRenderer,
    string WebGpuVendor,
    string WebGpuArchitecture,
    string WebGpuDescription);
