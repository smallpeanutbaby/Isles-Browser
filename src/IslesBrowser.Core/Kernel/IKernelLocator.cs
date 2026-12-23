namespace IslesBrowser.Core.Kernel;

/// <summary>
/// 本机浏览器内核发现服务接口。
/// </summary>
public interface IKernelLocator
{
    /// <summary>
    /// 按“自定义路径 → 程序目录 → 仓库开发目录”的优先级定位可用内核。
    /// </summary>
    /// <param name="configuredPath">
    /// 用户设置中指定的内核目录或可执行文件路径；为空时跳过自定义路径查找。
    /// </param>
    /// <returns>
    /// 定位成功返回 <see cref="KernelInfo"/>，未找到时返回 <see langword="null"/>。
    /// </returns>
    KernelInfo? Locate(string? configuredPath);
}
