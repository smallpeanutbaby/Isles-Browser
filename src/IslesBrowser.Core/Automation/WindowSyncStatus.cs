using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Automation;

/// <summary>
/// 表示当前多窗口受控 CDP 同步器的运行状态快照。
/// </summary>
/// <param name="Active">同步会话是否处于开启状态。</param>
/// <param name="MasterProfileId">主控环境唯一标识（未开启时为空）。</param>
/// <param name="FollowerProfileIds">当前受控同步的从属环境标识列表。</param>
/// <param name="SyncedActionsCount">本次同步会话累计成功广播的动作次数。</param>
/// <param name="JitterMinMs">拟人随机延迟下限（毫秒）。</param>
/// <param name="JitterMaxMs">拟人随机延迟上限（毫秒）。</param>
/// <param name="StartedAtUtc">同步开始时间（UTC）。</param>
/// <param name="UnresponsiveProfileIds">暂时无响应、恢复后会自动继续同步的窗口（主控或从属）环境标识列表。</param>
public sealed record WindowSyncStatus(
    [property: JsonPropertyName("active")] bool Active,
    [property: JsonPropertyName("masterProfileId")] Guid? MasterProfileId,
    [property: JsonPropertyName("followerProfileIds")] IReadOnlyList<Guid> FollowerProfileIds,
    [property: JsonPropertyName("syncedActionsCount")] long SyncedActionsCount,
    [property: JsonPropertyName("jitterMinMs")] int JitterMinMs,
    [property: JsonPropertyName("jitterMaxMs")] int JitterMaxMs,
    [property: JsonPropertyName("startedAtUtc")] DateTimeOffset? StartedAtUtc,
    [property: JsonPropertyName("unresponsiveProfileIds")] IReadOnlyList<Guid>? UnresponsiveProfileIds = null);
