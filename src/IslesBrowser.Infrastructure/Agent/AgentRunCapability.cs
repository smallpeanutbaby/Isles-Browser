using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Runtime;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 一次 Agent 任务专用的能力令牌：签发后一直有效，任务结束释放时立即吊销。
/// 任务可能长时间等用户审批或暂停，不能按固定时长过期，否则恢复后每一步都会被拒绝。
/// </summary>
public sealed class AgentRunCapability : IDisposable
{
    private readonly IAgentCapabilityAuthority _authority;
    private readonly string _tokenId;

    /// <summary>为指定受控会话签发仅限 Tier 0–2 的任务令牌。</summary>
    /// <param name="authority">宿主令牌权威。</param>
    /// <param name="session">任务所在的 Agent 受控会话。</param>
    public AgentRunCapability(IAgentCapabilityAuthority authority, ProfileSessionInfo session)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(session);

        _authority = authority;
        _tokenId = $"tok_{Guid.NewGuid():N}";
        ConnectionNonce = Guid.NewGuid().ToString("N");
        Token = authority.Issue(new AgentCapabilityClaims(
            _tokenId,
            AgentToolManifest.CurrentVersion,
            AgentToolTier.Tier2ApprovalRequired,
            session.ProfileId,
            session.SessionGeneration,
            session.RelayIdentity,
            authority.HostInstanceNonce,
            authority.OwnerId,
            AgentCapabilityAudience.AgentRuntime,
            ConnectionNonce,
            InteractiveAuthorized: false,
            DateTimeOffset.UtcNow.AddSeconds(-5),
            DateTimeOffset.MaxValue));
    }

    /// <summary>获取已签名的能力令牌。</summary>
    public string Token { get; }

    /// <summary>获取与令牌绑定的连接随机数。</summary>
    public string ConnectionNonce { get; }

    /// <summary>吊销令牌；任务结束后不能再用它执行任何工具。</summary>
    public void Dispose() => _authority.Revoke(_tokenId);
}
