using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Agent;

/// <summary>
/// 领域层 Agent 安全原语与宿主锁记录的源生成 JSON 上下文（零反射，100% NativeAOT 兼容）。
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = false, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(AgentCapabilityClaims))]
[JsonSerializable(typeof(WorkspaceHostLockRecord))]
[JsonSerializable(typeof(AgentAuditRecord))]
[JsonSerializable(typeof(IReadOnlyList<AgentAuditRecord>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(CdpCapabilitiesSnapshot))]
[JsonSerializable(typeof(PendingJsDialog))]
[JsonSerializable(typeof(SemanticSnapshotElement))]
[JsonSerializable(typeof(SemanticPageSnapshot))]
[JsonSerializable(typeof(AgentProviderConfig))]
[JsonSerializable(typeof(IReadOnlyList<AgentProviderConfig>))]
[JsonSerializable(typeof(AgentTrustRoot))]
[JsonSerializable(typeof(IReadOnlyList<AgentTrustRoot>))]
[JsonSerializable(typeof(AgentSkill))]
[JsonSerializable(typeof(IReadOnlyList<AgentSkill>))]
[JsonSerializable(typeof(AgentRun))]
[JsonSerializable(typeof(IReadOnlyList<AgentRun>))]
[JsonSerializable(typeof(AgentRunStep))]
[JsonSerializable(typeof(IReadOnlyList<AgentRunStep>))]
[JsonSerializable(typeof(AgentPendingApproval))]
[JsonSerializable(typeof(AgentUiEvent))]
[JsonSerializable(typeof(MultiProfileWorkerOutcome))]
[JsonSerializable(typeof(MultiProfileBatchReport))]
public sealed partial class AgentCoreJsonContext : JsonSerializerContext
{
}
