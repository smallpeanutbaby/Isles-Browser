using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Automation;

/// <summary>
/// 管理贯穿宿主全生命周期的跨进程唯一工作区宿主独占锁（<c>&lt;dataDir&gt;\locks\workspace-host.lock</c>）及原子状态机：
/// <c>Unclaimed → ActiveHost(Desktop | CliServe | ExplicitStandalone) → Draining → Released</c>。
/// 无论 <c>writeDiscoveryFile</c> 为 <see langword="true"/> 或 <see langword="false"/>，所有生产托管宿主（含 <c>--standalone</c>）均须先独占持有本锁，
/// 彻底杜绝双宿主并发分裂、Windows PID 复用与失联静默回退。
/// </summary>
public static class WorkspaceHostLockManager
{
    /// <summary>
    /// 工作区唯一宿主锁文件名。
    /// </summary>
    public const string LockFileName = "workspace-host.lock";

    /// <summary>
    /// Linux / macOS 上保存持锁宿主身份记录的文件名；那里的独占锁不允许他人读取锁文件本身。
    /// </summary>
    private const string UnixRecordFileName = "workspace-host.json";

    /// <summary>
    /// 为当前数据目录原子抢占贯穿全生命周期的唯一宿主独占锁，并在锁内写入强身份记录（PID + 进程启动 Ticks + 128-bit 实例 Nonce + OwnerId + Mode）。
    /// </summary>
    /// <param name="locksDirectory">跨进程锁目录绝对路径。</param>
    /// <param name="mode">宿主运行模式。</param>
    /// <param name="ownerId">宿主归属标识（如 <c>desktop</c>、<c>cli-serve</c>、<c>standalone</c>）。</param>
    /// <param name="publishesDiscovery">该宿主是否同时写入发现文件（仅作元数据，绝不影响互斥约束）。</param>
    /// <param name="instanceNonce">可选指定实例 Nonce（为空时自动生成 128-bit 随机十六进制标识）。</param>
    /// <returns>抢占成功返回活跃宿主锁句柄；已被其他存活宿主持有返回 <see langword="null"/>。</returns>
    public static WorkspaceHostLockHandle? TryAcquire(
        string locksDirectory,
        WorkspaceHostMode mode,
        string ownerId,
        bool publishesDiscovery,
        string? instanceNonce = null) =>
        TryAcquire(locksDirectory, mode, ownerId, publishesDiscovery, out _, instanceNonce);

    /// <summary>
    /// 与不带 <paramref name="fileError"/> 的重载相同，并区分“已被其他宿主持有”与“无法读写锁文件”。
    /// </summary>
    /// <param name="locksDirectory">跨进程锁目录绝对路径。</param>
    /// <param name="mode">宿主运行模式。</param>
    /// <param name="ownerId">宿主归属标识（如 <c>desktop</c>、<c>cli-serve</c>、<c>standalone</c>）。</param>
    /// <param name="publishesDiscovery">该宿主是否同时写入发现文件（仅作元数据，绝不影响互斥约束）。</param>
    /// <param name="fileError">因权限不足、磁盘已满等原因无法读写锁文件时的异常；成功或锁已被占用时为 <see langword="null"/>。</param>
    /// <param name="instanceNonce">可选指定实例 Nonce（为空时自动生成 128-bit 随机十六进制标识）。</param>
    /// <returns>抢占成功返回活跃宿主锁句柄；否则返回 <see langword="null"/>。</returns>
    public static WorkspaceHostLockHandle? TryAcquire(
        string locksDirectory,
        WorkspaceHostMode mode,
        string ownerId,
        bool publishesDiscovery,
        out Exception? fileError,
        string? instanceNonce = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(locksDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        Directory.CreateDirectory(locksDirectory);
        var recordPath = GetRecordPath(locksDirectory);
        fileError = null;

        FileStream? stream = null;
        try
        {
            // Windows 上 FileShare.Read 已能阻止第二个宿主，同时允许他人读取身份记录；
            // Linux / macOS 上只有 FileShare.None 才是独占锁，其他取值都可被多个进程同时持有。
            stream = new FileStream(
                Path.Combine(locksDirectory, LockFileName),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                OperatingSystem.IsWindows() ? FileShare.Read : FileShare.None,
                bufferSize: 512,
                FileOptions.WriteThrough);

            var nonce = string.IsNullOrWhiteSpace(instanceNonce)
                ? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()
                : instanceNonce.Trim();

            var record = new WorkspaceHostLockRecord
            {
                ProcessId = Environment.ProcessId,
                HostStartTicks = GetCurrentProcessStartTicks(),
                InstanceNonce = nonce,
                OwnerId = ownerId.Trim(),
                Mode = mode,
                PublishesDiscovery = publishesDiscovery,
                AcquiredAtUtc = DateTimeOffset.UtcNow,
            };

            var bytes = JsonSerializer.SerializeToUtf8Bytes(record, AgentCoreJsonContext.Default.WorkspaceHostLockRecord);
            if (OperatingSystem.IsWindows())
            {
                stream.SetLength(0);
                stream.Position = 0;
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }
            else
            {
                var tempPath = recordPath + ".tmp";
                File.WriteAllBytes(tempPath, bytes);
                File.Move(tempPath, recordPath, overwrite: true);
            }

            return new WorkspaceHostLockHandle(stream, recordPath, record);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            fileError = stream is null && IsLockedByAnotherHost(ex) ? null : ex;
            stream?.Dispose();
            return null;
        }
    }

    /// <summary>
    /// 以只读方式检查工作区唯一宿主锁的当前记录（仅用于诊断与 fail-closed 提示，不授予所有权）。
    /// </summary>
    /// <param name="locksDirectory">跨进程锁目录绝对路径。</param>
    /// <returns>存在且对应持锁进程存活（含启动时间比对防 PID 复用）时返回记录，否则返回 <see langword="null"/>。</returns>
    public static WorkspaceHostLockRecord? TryReadActiveRecord(string locksDirectory)
    {
        if (string.IsNullOrWhiteSpace(locksDirectory))
        {
            return null;
        }

        var recordPath = GetRecordPath(locksDirectory);
        if (!File.Exists(recordPath))
        {
            return null;
        }

        try
        {
            using var fs = new FileStream(recordPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            var json = reader.ReadToEnd();
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            var record = JsonSerializer.Deserialize(json, AgentCoreJsonContext.Default.WorkspaceHostLockRecord);
            if (record is null ||
                record.ProcessId <= 0 ||
                record.HostStartTicks <= 0 ||
                string.IsNullOrWhiteSpace(record.InstanceNonce) ||
                !IsProcessMatchingIdentity(record.ProcessId, record.HostStartTicks))
            {
                return null;
            }

            return record;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 获取当前进程的精确 UTC 启动 Ticks（用于防 Windows PID 复用校验）。
    /// </summary>
    /// <returns>UTC 启动 Ticks。</returns>
    public static long GetCurrentProcessStartTicks()
    {
        using var current = Process.GetCurrentProcess();
        return current.StartTime.ToUniversalTime().Ticks;
    }

    /// <summary>
    /// 校验指定 PID 进程是否仍在运行且其精确启动时间与期望值匹配（彻底防范操作系统 PID 复用）。
    /// </summary>
    /// <param name="processId">操作系统 PID。</param>
    /// <param name="expectedStartTicks">期望的 UTC 启动 Ticks（小于等于 0 时仅允许兼容旧记录降级为存活校验）。</param>
    /// <returns>存活且身份一致返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    public static bool IsProcessMatchingIdentity(int processId, long expectedStartTicks)
    {
        if (processId <= 0)
        {
            return false;
        }

        try
        {
            using var proc = Process.GetProcessById(processId);
            if (proc.HasExited)
            {
                return false;
            }

            if (expectedStartTicks > 0)
            {
                var actualTicks = proc.StartTime.ToUniversalTime().Ticks;
                // 允许极微小系统时间换算误差（1 秒内），不同进程复用同一 PID 的启动时间通常差异显著。
                if (Math.Abs(actualTicks - expectedStartTicks) > TimeSpan.TicksPerSecond)
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 获取身份记录所在文件：Windows 上就是锁文件，其他系统上是旁边的独立文件。
    /// </summary>
    /// <param name="locksDirectory">跨进程锁目录绝对路径。</param>
    /// <returns>记录文件绝对路径。</returns>
    private static string GetRecordPath(string locksDirectory) =>
        Path.Combine(locksDirectory, OperatingSystem.IsWindows() ? LockFileName : UnixRecordFileName);

    /// <summary>
    /// 判断打开锁文件失败是否因为其他宿主正持有它。
    /// </summary>
    /// <param name="ex">打开锁文件时的异常。</param>
    /// <returns>锁已被占用返回 <see langword="true"/>。</returns>
    private static bool IsLockedByAnotherHost(Exception ex) =>
        ex is IOException && (OperatingSystem.IsWindows()
            ? ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021) // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION
            : ex.HResult is 11 or 35); // EWOULDBLOCK：Linux 为 11，macOS 为 35
}
