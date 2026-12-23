using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Settings;

namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 浏览器环境运行时启动器与生命周期管理契约，负责代理中继、指纹管道注入与进程状态追踪。
/// </summary>
public interface IProfileLauncher : IDisposable
{
    /// <summary>
    /// 当任意浏览器环境启动成功、手动停止或进程自行退出时触发。
    /// </summary>
    event EventHandler? SessionsChanged;

    /// <summary>
    /// 获取当前所有处于运行态的浏览器环境会话快照字典（按环境 ID 索引）。
    /// </summary>
    /// <returns>
    /// 不可变快照字典。
    /// </returns>
    IReadOnlyDictionary<Guid, ProfileSessionInfo> GetRunningSessions();

    /// <summary>
    /// 检查指定浏览器环境当前是否正在运行。
    /// </summary>
    /// <param name="profileId">
    /// 环境唯一标识。
    /// </param>
    /// <returns>
    /// 正在运行返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    bool IsRunning(Guid profileId);

    /// <summary>
    /// 启动指定浏览器环境（自动拉起本地 SOCKS5 中继、探测出口 IP、生成人格并通过匿名管道拉起内核）。
    /// </summary>
    /// <param name="profile">
    /// 待启动的浏览器环境元数据。
    /// </param>
    /// <param name="kernel">
    /// 已验证可用的本地 Chromium 内核信息。
    /// </param>
    /// <param name="settings">
    /// 当前客户端全局设置（含出口 IP 查询地址）。
    /// </param>
    /// <param name="initialUrl">
    /// 可选初始打开的 HTTP/HTTPS 页面地址（例如本地回环离线指纹自检页）。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 启动结果对象。
    /// </returns>
    Task<ProfileLaunchResult> LaunchAsync(
        BrowserProfile profile,
        KernelInfo kernel,
        AppSettings settings,
        string? initialUrl = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 停止指定运行中的浏览器环境并回收其本地 SOCKS5 代理中继资源。
    /// </summary>
    /// <param name="profileId">
    /// 环境唯一标识。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 若环境原本在运行且已停止则返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 停止当前所有运行中的浏览器会话并释放全部本地中继监听端口。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 全部停止完成后的异步任务。
    /// </returns>
    Task StopAllAsync(CancellationToken cancellationToken = default);
}
