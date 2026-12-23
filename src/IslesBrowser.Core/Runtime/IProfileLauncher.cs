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
    /// 检查指定浏览器环境当前是否正处于启动握手阶段（用于阻止并发启动或启动中误删）。
    /// </summary>
    /// <param name="profileId">
    /// 环境唯一标识。
    /// </param>
    /// <returns>
    /// 正在启动中返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    bool IsLaunching(Guid profileId);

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
    /// 使用完整启动选项（初始页面、本地回环 CDP 调试与无头模式）启动指定浏览器环境。
    /// </summary>
    /// <param name="profile">
    /// 待启动的浏览器环境元数据。
    /// </param>
    /// <param name="kernel">
    /// 已验证可用的本地 Chromium 内核信息。
    /// </param>
    /// <param name="settings">
    /// 当前客户端全局设置（含出口 IP 查询地址与默认 CDP 策略）。
    /// </param>
    /// <param name="options">
    /// 可选启动控制参数；为空时使用默认直启配置。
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
        ProfileLaunchOptions? options,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 停止指定运行中的浏览器环境并回收其本地 SOCKS5 代理中继资源与跨进程租约。
    /// </summary>
    /// <param name="profileId">
    /// 环境唯一标识。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 若环境原本在运行且已确认停止则返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 仅当目标环境当前运行会话的 <see cref="ProfileSessionInfo.SessionId"/> 与 <paramref name="expectedSessionId"/> 匹配时才执行停机，防止误杀已被替换的新会话实例。
    /// </summary>
    /// <param name="profileId">
    /// 环境唯一标识。
    /// </param>
    /// <param name="expectedSessionId">
    /// 可选期望匹配的会话实例标识；为 <see langword="null"/> 时不校验会话实例。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 匹配且确认停止返回 <see langword="true"/>，未运行、会话已替换或终止失败返回 <see langword="false"/>。
    /// </returns>
    Task<bool> StopAsync(Guid profileId, Guid? expectedSessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 停止指定运行中的浏览器环境并返回区分“已停机 / 未运行 / 会话不匹配 / 停机失败”的详细结果。
    /// </summary>
    /// <param name="profileId">
    /// 环境唯一标识。
    /// </param>
    /// <param name="expectedSessionId">
    /// 可选期望匹配的会话实例标识；为 <see langword="null"/> 时不校验会话实例。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 详细停机结果枚举值。
    /// </returns>
    async Task<ProfileStopOutcome> StopWithOutcomeAsync(
        Guid profileId,
        Guid? expectedSessionId = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsRunning(profileId))
        {
            return ProfileStopOutcome.NotRunning;
        }

        if (expectedSessionId.HasValue &&
            GetRunningSessions().TryGetValue(profileId, out var before) &&
            before.SessionId != expectedSessionId.Value)
        {
            return ProfileStopOutcome.SessionMismatch;
        }

        var stopped = await StopAsync(profileId, expectedSessionId, cancellationToken).ConfigureAwait(false);
        if (stopped)
        {
            return ProfileStopOutcome.Stopped;
        }

        if (!IsRunning(profileId))
        {
            return ProfileStopOutcome.NotRunning;
        }

        if (expectedSessionId.HasValue &&
            GetRunningSessions().TryGetValue(profileId, out var after) &&
            after.SessionId != expectedSessionId.Value)
        {
            return ProfileStopOutcome.SessionMismatch;
        }

        return ProfileStopOutcome.Failed;
    }

    /// <summary>
    /// 停止当前所有运行中的浏览器会话并释放全部本地中继监听端口。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 全部运行中会话均已确认停止返回 <see langword="true"/>，存在部分会话终止失败仍存活返回 <see langword="false"/>。
    /// </returns>
    Task<bool> StopAllAsync(CancellationToken cancellationToken = default);
}
