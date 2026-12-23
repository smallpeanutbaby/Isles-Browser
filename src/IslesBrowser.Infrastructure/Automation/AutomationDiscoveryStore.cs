using System.Diagnostics;
using System.Net;
using System.Text.Json;
using IslesBrowser.Core.Automation;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 负责原子写入、读取、校验与安全清理本机自动化控制 API 的发现文件（<c>automation-api.json</c>）。
/// </summary>
public static class AutomationDiscoveryStore
{
    private const string PublisherLockFileName = "automation-api.lock";

    /// <summary>
    /// 为当前数据目录获取跨进程独占的自动化 API 发布者锁，保证同一数据目录至多存在一个对外发布的自动化守护/桌面宿主，并串行保护发现文件的写入与清理。
    /// </summary>
    /// <param name="locksDirectory">
    /// 数据目录下的跨进程锁目录绝对路径。
    /// </param>
    /// <returns>
    /// 获取成功返回独占锁句柄（由宿主持有至停机清理完成），已被其它存活宿主持有则返回 <see langword="null"/>。
    /// </returns>
    public static IDisposable? TryAcquirePublisherLock(string locksDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(locksDirectory);
        Directory.CreateDirectory(locksDirectory);
        var lockPath = Path.Combine(locksDirectory, PublisherLockFileName);

        try
        {
            var stream = new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 128,
                FileOptions.None);
            return new PublisherLockHandle(stream, lockPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// 通过临时文件原子替换将自动化 API 运行时发现信息写入磁盘。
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

        var json = JsonSerializer.Serialize(info, AutomationCoreJsonContext.Default.AutomationDiscoveryInfo);
        var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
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

            if (!IsProcessAlive(info.ProcessId))
            {
                return null;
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
    public static void TryRemoveIfOwned(string filePath, int expectedProcessId, string expectedToken)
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
                !string.Equals(existing.Token, expectedToken, StringComparison.Ordinal))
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
    /// 检查指定 PID 进程是否仍在运行。
    /// </summary>
    /// <param name="processId">操作系统 PID。</param>
    /// <returns>存活返回 <see langword="true"/>。</returns>
    private static bool IsProcessAlive(int processId)
    {
        try
        {
            using var proc = Process.GetProcessById(processId);
            return !proc.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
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

    /// <summary>
    /// 封装自动化 API 发布者独占文件锁句柄，释放时关闭句柄并尽力清理锁文件。
    /// </summary>
    private sealed class PublisherLockHandle(FileStream stream, string lockPath) : IDisposable
    {
        private FileStream? _stream = stream;

        /// <inheritdoc />
        public void Dispose()
        {
            var current = Interlocked.Exchange(ref _stream, null);
            if (current is null)
            {
                return;
            }

            try
            {
                current.Dispose();
            }
            finally
            {
                TryDeleteFile(lockPath);
            }
        }
    }
}
