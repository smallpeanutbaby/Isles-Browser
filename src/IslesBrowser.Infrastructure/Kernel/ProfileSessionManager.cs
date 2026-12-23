using System.Collections.Concurrent;
using System.Diagnostics;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Infrastructure.Networking;
using IslesBrowser.Infrastructure.Security;

namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 浏览器环境运行时会话管理器：串联代理中继启动、出口 IP 地理探测、确定性指纹人格生成、
/// 匿名管道内核拉起以及进程退出时的资源自动回收。
/// </summary>
public sealed class ProfileSessionManager : IProfileLauncher
{
    private static readonly TimeSpan EarlyExitCheckDelay = TimeSpan.FromMilliseconds(750);
    private static readonly TimeSpan GracefulStopTimeout = TimeSpan.FromSeconds(3);

    private readonly IProxyRepository _proxies;
    private readonly ProfileKeyStore _keyStore;
    private readonly ConcurrentDictionary<Guid, ManagedSession> _sessions = new();
    private bool _disposed;

    /// <summary>
    /// 初始化浏览器会话管理器。
    /// </summary>
    /// <param name="proxies">
    /// 本地代理仓储（用于按需解密上游代理凭据）。
    /// </param>
    /// <param name="keyStore">
    /// 每环境独立的 32 字节 <c>os_crypt</c> 密钥存储器。
    /// </param>
    public ProfileSessionManager(IProxyRepository proxies, ProfileKeyStore keyStore)
    {
        _proxies = proxies ?? throw new ArgumentNullException(nameof(proxies));
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
    }

    /// <inheritdoc />
    public event EventHandler? SessionsChanged;

    /// <inheritdoc />
    public IReadOnlyDictionary<Guid, ProfileSessionInfo> GetRunningSessions()
    {
        var snapshot = new Dictionary<Guid, ProfileSessionInfo>();
        foreach (var (id, managed) in _sessions)
        {
            if (managed.IsAlive)
            {
                snapshot[id] = managed.Info;
            }
        }

        return snapshot;
    }

    /// <inheritdoc />
    public bool IsRunning(Guid profileId) =>
        _sessions.TryGetValue(profileId, out var managed) && managed.IsAlive;

    /// <inheritdoc />
    public async Task<ProfileLaunchResult> LaunchAsync(
        BrowserProfile profile,
        KernelInfo kernel,
        AppSettings settings,
        string? initialUrl = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(settings);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_sessions.TryGetValue(profile.Id, out var existing) && existing.IsAlive)
        {
            return new ProfileLaunchResult(true, existing.Info);
        }

        LocalSocks5Relay? relay = null;
        Process? process = null;

        try
        {
            // 1. 若环境绑定了上游代理，先在 127.0.0.1 随机端口拉起本地 SOCKS5 中继。
            if (profile.ProxyId is Guid proxyId)
            {
                var creds = await _proxies.GetCredentialsByIdAsync(proxyId, cancellationToken).ConfigureAwait(false);
                if (creds is null)
                {
                    return new ProfileLaunchResult(false, null, "Bound proxy was not found in the local store.");
                }

                relay = new LocalSocks5Relay(creds);
                relay.Start();
            }

            // 2. 通过本地中继（或直连）尝试探测出口公网 IP、时区与经纬度（超时或离线自动回退，不阻断启动）。
            var egress = await EgressIpLookupService.LookupAsync(
                settings.IpLookupUrl,
                relay?.Port,
                cancellationToken).ConfigureAwait(false);

            // 3. 读取或首次生成本环境专属的 32 字节 os_crypt 密钥，并构建通过强校验的指纹人格 JSON。
            var osCryptKey = await _keyStore.GetOrCreateKeyAsync(profile.Id, cancellationToken).ConfigureAwait(false);
            var persona = FingerprintPersonaGenerator.Generate(profile, kernel.Version, egress);
            var fingerprintJson = FingerprintPersonaGenerator.ToKernelJson(persona);

            if (!FingerprintPersonaGenerator.ValidateKernelJson(fingerprintJson, out var validationError))
            {
                return new ProfileLaunchResult(false, null, $"Fingerprint config validation failed: {validationError}");
            }

            var userDataDir = _keyStore.GetUserDataDirectory(profile.Id);
            Directory.CreateDirectory(userDataDir);

            // 4. 通过匿名管道拉起 Chromium 内核。
            process = Win32PipeProcessLauncher.StartWithPipes(
                kernel.ExecutablePath,
                userDataDir,
                fingerprintJson,
                osCryptKey,
                relay?.Port,
                initialUrl);

            // 5. 短暂观察早期退出（如配置被内核拒绝导致立即退出码 78）。
            try
            {
                await Task.Delay(EarlyExitCheckDelay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }

            if (process.HasExited)
            {
                var exitCode = process.ExitCode;
                var errMsg = exitCode == KernelSwitches.ConfigRejectedExitCode
                    ? "Kernel rejected the fingerprint configuration (exit code 78)."
                    : $"Kernel process exited immediately with code {exitCode}.";
                process.Dispose();
                process = null;
                if (relay is not null)
                {
                    await relay.DisposeAsync().ConfigureAwait(false);
                    relay = null;
                }

                return new ProfileLaunchResult(false, null, errMsg, exitCode);
            }

            var info = new ProfileSessionInfo(
                profile.Id,
                process.Id,
                kernel.Version,
                relay?.Port,
                persona.WebRtcPublicIp,
                persona.Timezone,
                persona.Locale,
                DateTimeOffset.UtcNow);

            var managed = new ManagedSession(info, process, relay);
            process = null;
            relay = null;

            managed.Process.EnableRaisingEvents = true;
            managed.Process.Exited += (_, _) => OnProcessExited(profile.Id, managed);

            if (!_sessions.TryAdd(profile.Id, managed))
            {
                await managed.DisposeAsync().ConfigureAwait(false);
                return _sessions.TryGetValue(profile.Id, out var raceWinner)
                    ? new ProfileLaunchResult(true, raceWinner.Info)
                    : new ProfileLaunchResult(false, null, "Profile session state changed concurrently.");
            }

            // 防止在注册 Exited 事件前瞬间进程已退出而漏回调。
            if (!managed.IsAlive)
            {
                OnProcessExited(profile.Id, managed);
                return new ProfileLaunchResult(false, null, "Kernel process terminated shortly after launch.");
            }

            RaiseSessionsChanged();
            return new ProfileLaunchResult(true, info);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException or System.Security.Cryptography.CryptographicException)
        {
            process?.Dispose();
            if (relay is not null)
            {
                await relay.DisposeAsync().ConfigureAwait(false);
            }

            return new ProfileLaunchResult(false, null, ex.Message);
        }
    }

    /// <inheritdoc />
    public async Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        if (!_sessions.TryRemove(profileId, out var managed))
        {
            return false;
        }

        await TerminateSessionAsync(managed, cancellationToken).ConfigureAwait(false);
        RaiseSessionsChanged();
        return true;
    }

    /// <inheritdoc />
    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        var ids = _sessions.Keys.ToArray();
        foreach (var id in ids)
        {
            await StopAsync(id, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 释放会话管理器并停止全部受管的本地代理中继。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var (_, managed) in _sessions)
        {
            managed.DisposeSync();
        }

        _sessions.Clear();
    }

    /// <summary>
    /// 处理浏览器主进程自行退出事件并清理中继资源。
    /// </summary>
    /// <param name="profileId">
    /// 退出的环境唯一标识。
    /// </param>
    /// <param name="managed">
    /// 对应的受管会话对象。
    /// </param>
    private void OnProcessExited(Guid profileId, ManagedSession managed)
    {
        if (_sessions.TryRemove(new KeyValuePair<Guid, ManagedSession>(profileId, managed)))
        {
            _ = managed.DisposeAsync().AsTask();
            RaiseSessionsChanged();
        }
    }

    /// <summary>
    /// 优雅请求关闭浏览器窗口，超时后强制终止进程树并销毁对应中继。
    /// </summary>
    /// <param name="managed">
    /// 待停止的受管会话。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 停止并清理完成后的异步任务。
    /// </returns>
    private static async Task TerminateSessionAsync(ManagedSession managed, CancellationToken cancellationToken)
    {
        try
        {
            if (managed.IsAlive)
            {
                try
                {
                    managed.Process.CloseMainWindow();
                }
                catch (InvalidOperationException)
                {
                }

                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                waitCts.CancelAfter(GracefulStopTimeout);
                try
                {
                    await managed.Process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (managed.IsAlive)
                    {
                        try
                        {
                            managed.Process.Kill(entireProcessTree: true);
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                        {
                        }
                    }
                }
            }
        }
        finally
        {
            await managed.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 安全触发 <see cref="SessionsChanged"/> 状态变化通知。
    /// </summary>
    private void RaiseSessionsChanged()
    {
        try
        {
            SessionsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// 封装单条运行中的内核进程与其绑定的本地 SOCKS5 代理中继句柄。
    /// </summary>
    private sealed class ManagedSession : IAsyncDisposable
    {
        private int _disposed;

        /// <summary>
        /// 初始化受管会话对象。
        /// </summary>
        /// <param name="info">
        /// 对外公开的只读会话快照。
        /// </param>
        /// <param name="process">
        /// 浏览器主进程对象。
        /// </param>
        /// <param name="relay">
        /// 可选本地 SOCKS5 中继对象。
        /// </param>
        public ManagedSession(ProfileSessionInfo info, Process process, LocalSocks5Relay? relay)
        {
            Info = info;
            Process = process;
            Relay = relay;
        }

        /// <summary>
        /// 获取只读会话快照。
        /// </summary>
        public ProfileSessionInfo Info { get; }

        /// <summary>
        /// 获取浏览器主进程实例。
        /// </summary>
        public Process Process { get; }

        /// <summary>
        /// 获取可选本地 SOCKS5 代理中继实例。
        /// </summary>
        public LocalSocks5Relay? Relay { get; }

        /// <summary>
        /// 获取进程是否仍在运行。
        /// </summary>
        public bool IsAlive
        {
            get
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return false;
                }

                try
                {
                    return !Process.HasExited;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// 异步释放中继和进程句柄。
        /// </summary>
        /// <returns>
        /// 释放完成后的异步任务。
        /// </returns>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            if (Relay is not null)
            {
                await Relay.DisposeAsync().ConfigureAwait(false);
            }

            Process.Dispose();
        }

        /// <summary>
        /// 同步释放中继和进程句柄（供宿主退出时调用）。
        /// </summary>
        public void DisposeSync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Relay?.Dispose();
            Process.Dispose();
        }
    }
}
