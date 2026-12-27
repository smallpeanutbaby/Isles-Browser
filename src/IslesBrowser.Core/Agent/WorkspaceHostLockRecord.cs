using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Agent;

/// <summary>
/// 写入工作区全生命周期独占宿主锁（<c>workspace-host.lock</c>）的宿主强身份记录，用于防 Windows PID 复用与双宿主分裂。
/// </summary>
public sealed record WorkspaceHostLockRecord
{
    /// <summary>
    /// 持锁宿主进程的操作系统 PID。
    /// </summary>
    [JsonPropertyName("processId")]
    public int ProcessId { get; init; }

    /// <summary>
    /// 持锁宿主进程的精确启动时间（UTC Ticks，用于防范操作系统 PID 复用）。
    /// </summary>
    [JsonPropertyName("hostStartTicks")]
    public long HostStartTicks { get; init; }

    /// <summary>
    /// 每次宿主启动生成的 128-bit 随机实例标识。
    /// </summary>
    [JsonPropertyName("instanceNonce")]
    public string InstanceNonce { get; init; } = string.Empty;

    /// <summary>
    /// 宿主归属标识（如 <c>desktop</c>、<c>cli-serve</c>、<c>standalone</c>）。
    /// </summary>
    [JsonPropertyName("ownerId")]
    public string OwnerId { get; init; } = string.Empty;

    /// <summary>
    /// 宿主运行模式。
    /// </summary>
    [JsonPropertyName("mode")]
    public WorkspaceHostMode Mode { get; init; }

    /// <summary>
    /// 持锁实例是否对外发布了发现文件（即使为 <see langword="false"/> 仍须独占持锁，不可绕过单宿主互斥）。
    /// </summary>
    [JsonPropertyName("publishesDiscovery")]
    public bool PublishesDiscovery { get; init; }

    /// <summary>
    /// 锁记录写入 UTC 时间。
    /// </summary>
    [JsonPropertyName("acquiredAtUtc")]
    public DateTimeOffset AcquiredAtUtc { get; init; } = DateTimeOffset.UtcNow;
}
