using System.Net;
using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 负责原子写入、读取、校验与安全清理本机自动化控制 API 的发现文件（<c>automation-api.json</c>）。
/// 发现文件仅用于只读寻址，所有权严格由 <see cref="WorkspaceHostLockManager"/> 管理的 <c>workspace-host.lock</c> 授予。
/// </summary>
public static class AutomationDiscoveryStore
{
    /// <summary>
    /// 为当前数据目录获取贯穿全生命周期的跨进程唯一宿主独占锁（委托至 <see cref="WorkspaceHostLockManager"/>），
    /// 保证同一数据目录至多存在一个托管宿主，并串行保护发现文件的写入与清理。
    /// </summary>
    /// <param name="locksDirectory">
    /// 数据目录下的跨进程锁目录绝对路径。
    /// </param>
    /// <returns>
    /// 获取成功返回独占锁句柄（由宿主持有至停机清理完成），已被其它存活宿主持有则返回 <see langword="null"/>。
    /// </returns>
    public static IDisposable? TryAcquirePublisherLock(string locksDirectory) =>
        WorkspaceHostLockManager.TryAcquire(
            locksDirectory,
            WorkspaceHostMode.CliServe,
            ownerId: "publisher",
            publishesDiscovery: true);

    /// <summary>
    /// 通过临时文件原子替换将自动化 API 运行时发现信息写入磁盘；Linux / macOS 上仅当前用户可读写。
    /// </summary>
    /// <param name="filePath">
    /// 发现文件绝对路径。
    /// </param>
    /// <param name="info">
    /// 待落盘的发现信息（包含 PID、回环地址与随机 Bearer 令牌）。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 落盘完成后的异步任务。
    /// </returns>
    public static async Task WriteAsync(string filePath, AutomationDiscoveryInfo info, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(info);

        var parentDir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(info, AutomationCoreJsonContext.Default.AutomationDiscoveryInfo);
        var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        };
        if (!OperatingSystem.IsWindows())
        {
            // 文件里有访问令牌：创建时就只允许当前用户读写，不能先按默认权限写出再收紧。
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            var stream = new FileStream(tempPath, options);
            await using (stream.ConfigureAwait(false))
            {
                await stream.WriteAsync(json, cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, filePath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    /// <summary>
    /// 读取并校验发现文件；若文件缺失、损坏、非本机回环地址或对应宿主进程已退出则返回 <see langword="null"/>。
    /// </summary>
    /// <param name="filePath">
    /// 发现文件绝对路径。
    /// </param>
    /// <returns>
    /// 有效的存活发现信息；不可用时返回 <see langword="null"/>。
    /// </returns>
    public static AutomationDiscoveryInfo? TryReadLive(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(filePath);
            var info = JsonSerializer.Deserialize(json, AutomationCoreJsonContext.Default.AutomationDiscoveryInfo);
            if (info is null ||
                info.ProcessId <= 0 ||
                info.Port is < 1 or > 65535 ||
                string.IsNullOrWhiteSpace(info.Token) ||
                !IsValidLoopbackBaseUrl(info.BaseUrl, info.Port))
            {
                return null;
            }

            if (!WorkspaceHostLockManager.IsProcessMatchingIdentity(info.ProcessId, info.HostStartTicks))
            {
                return null;
            }

            // 若同数据目录存在有效 workspace-host.lock 且携带强实例标识，校验发现文件未与当前持锁宿主失配。
            var dataDir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dataDir))
            {
                var activeLock = WorkspaceHostLockManager.TryReadActiveRecord(Path.Combine(dataDir, "locks"));
                if (activeLock is not null &&
                    (activeLock.ProcessId != info.ProcessId ||
                     (!string.IsNullOrWhiteSpace(info.InstanceNonce) &&
                      !string.Equals(activeLock.InstanceNonce, info.InstanceNonce, StringComparison.Ordinal))))
                {
                    return null;
                }
            }

            return info;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 仅当磁盘上的发现文件仍属于当前进程与令牌时才将其删除，避免误删新启动实例覆盖后的发现文件。
    /// </summary>
    /// <param name="filePath">
    /// 发现文件绝对路径。
    /// </param>
    /// <param name="expectedProcessId">
    /// 当前进程 PID。
    /// </param>
    /// <param name="expectedToken">
    /// 当前实例的 Bearer 令牌。
    /// </param>
    /// <param name="expectedInstanceNonce">
    /// 可选当前实例的随机 Nonce 标识（非空时参与归属核对）。
    /// </param>
    public static void TryRemoveIfOwned(
        string filePath,
        int expectedProcessId,
        string expectedToken,
        string? expectedInstanceNonce = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(filePath);
            var existing = JsonSerializer.Deserialize(json, AutomationCoreJsonContext.Default.AutomationDiscoveryInfo);
            if (existing is null ||
                existing.ProcessId != expectedProcessId ||
                !string.Equals(existing.Token, expectedToken, StringComparison.Ordinal) ||
                (!string.IsNullOrWhiteSpace(expectedInstanceNonce) &&
                 !string.IsNullOrWhiteSpace(existing.InstanceNonce) &&
                 !string.Equals(existing.InstanceNonce, expectedInstanceNonce, StringComparison.Ordinal)))
            {
                return;
            }

            File.Delete(filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
    }

    /// <summary>
    /// 校验基础地址是否严格为本机回环 HTTP 地址且与端口匹配。
    /// </summary>
    /// <param name="baseUrl">待检 URL。</param>
    /// <param name="expectedPort">期望端口。</param>
    /// <returns>合法返回 <see langword="true"/>。</returns>
    public static bool IsValidLoopbackBaseUrl(string? baseUrl, int expectedPort)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) ||
            !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
            uri.Port != expectedPort)
        {
            return false;
        }

        return string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal) ||
            (IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip));
    }

    /// <summary>
    /// 静默删除临时文件。
    /// </summary>
    /// <param name="path">文件路径。</param>
    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
