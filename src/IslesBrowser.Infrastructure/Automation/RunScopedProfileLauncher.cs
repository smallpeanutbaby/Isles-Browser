using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 包装宿主共享启动器并记录经由本实例新启动的会话，使单次任务在超时或被取消后也能只回收自己打开的浏览器，
/// 而不影响用户手动打开或被复用的会话。
/// </summary>
/// <param name="inner">宿主共享的会话启动器（生命周期由宿主管理）。</param>
internal sealed class RunScopedProfileLauncher(IProfileLauncher inner) : IProfileLauncher
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Guid> _launchedSessions = [];
    private bool _closed;

    /// <inheritdoc />
    public event EventHandler? SessionsChanged
    {
        add => inner.SessionsChanged += value;
        remove => inner.SessionsChanged -= value;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<Guid, ProfileSessionInfo> GetRunningSessions() => inner.GetRunningSessions();

    /// <inheritdoc />
    public bool IsRunning(Guid profileId) => inner.IsRunning(profileId);

    /// <inheritdoc />
    public bool IsLaunching(Guid profileId) => inner.IsLaunching(profileId);

    /// <inheritdoc />
    public async Task<ProfileLaunchResult> LaunchAsync(
        BrowserProfile profile,
        KernelInfo kernel,
        AppSettings settings,
        string? initialUrl = null,
        CancellationToken cancellationToken = default) =>
        await TrackAsync(await inner.LaunchAsync(profile, kernel, settings, initialUrl, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<ProfileLaunchResult> LaunchAsync(
        BrowserProfile profile,
        KernelInfo kernel,
        AppSettings settings,
        ProfileLaunchOptions? options,
        CancellationToken cancellationToken = default) =>
        await TrackAsync(await inner.LaunchAsync(profile, kernel, settings, options, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        inner.StopAsync(profileId, cancellationToken);

    /// <inheritdoc />
    public Task<bool> StopAsync(Guid profileId, Guid? expectedSessionId, CancellationToken cancellationToken = default) =>
        inner.StopAsync(profileId, expectedSessionId, cancellationToken);

    /// <inheritdoc />
    public Task<ProfileStopOutcome> StopWithOutcomeAsync(
        Guid profileId,
        Guid? expectedSessionId = null,
        CancellationToken cancellationToken = default) =>
        inner.StopWithOutcomeAsync(profileId, expectedSessionId, cancellationToken);

    /// <inheritdoc />
    public Task<bool> StopAllAsync(CancellationToken cancellationToken = default) => inner.StopAllAsync(cancellationToken);

    /// <summary>
    /// 停止接管新会话，并关闭本实例启动后仍在运行的会话。
    /// </summary>
    /// <returns>回收完成后的异步任务。</returns>
    public async Task CloseAsync()
    {
        KeyValuePair<Guid, Guid>[] owned;
        lock (_gate)
        {
            _closed = true;
            owned = [.. _launchedSessions];
            _launchedSessions.Clear();
        }

        await Task.WhenAll(owned.Select(kv => StopOwnedAsync(kv.Key, kv.Value))).ConfigureAwait(false);
    }

    /// <summary>
    /// 不释放共享启动器；其生命周期由宿主管理。
    /// </summary>
    public void Dispose()
    {
    }

    /// <summary>
    /// 记录新启动的会话；若任务已经收尾，则立即停止迟到的会话并返回失败。
    /// </summary>
    /// <param name="result">底层启动结果。</param>
    /// <returns>对调用方可见的启动结果。</returns>
    private async Task<ProfileLaunchResult> TrackAsync(ProfileLaunchResult result)
    {
        if (!result.Succeeded || result.Session is not { ReusedExisting: false } session)
        {
            return result;
        }

        lock (_gate)
        {
            if (!_closed)
            {
                _launchedSessions[session.ProfileId] = session.SessionId;
                return result;
            }
        }

        await StopOwnedAsync(session.ProfileId, session.SessionId).ConfigureAwait(false);
        return new ProfileLaunchResult(false, null, "Automation task has already finished.");
    }

    /// <summary>
    /// 限时停止指定会话实例；会话已退出或已被替换时不做任何事。
    /// </summary>
    /// <param name="profileId">环境标识。</param>
    /// <param name="sessionId">本任务启动的会话实例标识。</param>
    /// <returns>停止完成后的异步任务。</returns>
    private async Task StopOwnedAsync(Guid profileId, Guid sessionId)
    {
        if (!inner.GetRunningSessions().TryGetValue(profileId, out var running) || running.SessionId != sessionId)
        {
            return;
        }

        using var cts = new CancellationTokenSource(StopTimeout);
        try
        {
            await inner.StopAsync(profileId, sessionId, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or IOException)
        {
        }
    }
}
