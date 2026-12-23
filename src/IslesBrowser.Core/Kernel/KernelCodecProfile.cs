namespace IslesBrowser.Core.Kernel;

/// <summary>
/// 浏览器内核编译时采用的音视频编解码配置类型。
/// </summary>
public enum KernelCodecProfile
{
    /// <summary>
    /// 未知（缺少 <c>kernel.json</c> 清单或未记录编解码配置）。
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// 纯开源编解码器构建（<c>proprietary_codecs = false</c>），无第三方专利编解码依赖。
    /// </summary>
    Oss = 1,

    /// <summary>
    /// 完整编解码器构建（<c>proprietary_codecs = true</c>，含 H.264/AAC），用于个人自编以对齐 Chrome 媒体特征。
    /// </summary>
    Full = 2,
}
