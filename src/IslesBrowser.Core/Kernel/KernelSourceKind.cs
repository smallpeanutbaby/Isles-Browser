namespace IslesBrowser.Core.Kernel;

/// <summary>
/// 表示本地浏览器内核可执行文件的命中来源，避免在层间传递魔法字符串。
/// </summary>
public enum KernelSourceKind
{
    /// <summary>
    /// 来自用户在应用设置中显式配置的 <c>KernelPath</c>。
    /// </summary>
    Settings = 0,

    /// <summary>
    /// 来自客户端程序目录下的 <c>kernel/</c> 子目录。
    /// </summary>
    AppDirectory = 1,

    /// <summary>
    /// 来自开发源码仓库根目录下的 <c>kernel/current/</c> 子目录。
    /// </summary>
    RepoCurrent = 2,

    /// <summary>
    /// 来自环境变量 <c>ISLES_KERNEL_PATH</c> 指定的路径。
    /// </summary>
    EnvironmentVariable = 3,
}
