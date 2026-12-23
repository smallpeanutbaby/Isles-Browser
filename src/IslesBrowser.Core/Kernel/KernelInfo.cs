namespace IslesBrowser.Core.Kernel;

/// <summary>
/// 描述本机已定位到的浏览器内核二进制及其元数据。
/// </summary>
/// <param name="ExecutablePath">
/// 内核可执行文件（<c>chrome.exe</c>）的绝对路径。
/// </param>
/// <param name="Version">
/// 内核版本号（优先读取 PE 文件版本，缺失时回退至 <c>kernel.json</c>）。
/// </param>
/// <param name="CodecProfile">
/// 内核对应的编解码构建配置。
/// </param>
/// <param name="SourceLabel">
/// 命中来源说明（如自定义路径、程序目录或开发仓库目录）。
/// </param>
public sealed record KernelInfo(
    string ExecutablePath,
    string Version,
    KernelCodecProfile CodecProfile,
    string SourceLabel);
