using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Automation;

/// <summary>
/// 表示一次同步广播动作在主控窗口与全部从属窗口上的执行统计结果。
/// </summary>
/// <param name="MasterSucceeded">主控窗口是否执行成功（或主控跳过时为 <see langword="true"/>）。</param>
/// <param name="SucceededFollowers">成功重放动作的从属环境标识列表。</param>
/// <param name="FailedFollowers">执行失败的从属环境标识及脱敏错误消息映射。</param>
/// <param name="SkippedFollowers">因已停止或未开启本地 CDP 而跳过的从属环境标识列表。</param>
public sealed record WindowSyncBroadcastResult(
    [property: JsonPropertyName("masterSucceeded")] bool MasterSucceeded,
    [property: JsonPropertyName("succeededFollowers")] IReadOnlyList<Guid> SucceededFollowers,
    [property: JsonPropertyName("failedFollowers")] IReadOnlyDictionary<string, string> FailedFollowers,
    [property: JsonPropertyName("skippedFollowers")] IReadOnlyList<Guid> SkippedFollowers);
