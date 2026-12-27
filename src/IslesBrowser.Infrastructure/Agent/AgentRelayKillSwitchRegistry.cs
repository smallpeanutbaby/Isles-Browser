using System.Collections.Concurrent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 进程内共享的活跃 <see cref="AgentRelayKillSwitch"/> 注册表，
/// 将受控浏览器会话的真实本地 SOCKS5 出网闸门与 <see cref="BrowserToolRuntime"/>、<see cref="AgentOrchestrator"/> 及 <see cref="CdpSessionHub"/> 绑定。
/// </summary>
public sealed class AgentRelayKillSwitchRegistry
{
    private readonly ConcurrentDictionary<string, AgentRelayKillSwitch> _byRelayId = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, AgentRelayKillSwitch> _byProfileId = new();

    /// <summary>注册一个活跃环境会话的 Kill Switch 实例。</summary>
    /// <param name="killSwitch">Kill Switch 实例。</param>
    public void Register(AgentRelayKillSwitch killSwitch)
    {
        ArgumentNullException.ThrowIfNull(killSwitch);
        _byRelayId[killSwitch.RelayIdentity] = killSwitch;
        _byProfileId[killSwitch.ProfileId] = killSwitch;
    }

    /// <summary>
    /// 登记某环境当前的 Kill Switch，并移除该环境先前会话留下的实例；每次启动环境都会换新的中继标识，不移除会越积越多。
    /// </summary>
    /// <param name="switches">按中继标识索引的登记表。</param>
    /// <param name="killSwitch">当前会话的 Kill Switch。</param>
    internal static void ReplaceForProfile(ConcurrentDictionary<string, AgentRelayKillSwitch> switches, AgentRelayKillSwitch killSwitch)
    {
        switches[killSwitch.RelayIdentity] = killSwitch;
        foreach (var pair in switches)
        {
            if (pair.Value.ProfileId == killSwitch.ProfileId && !ReferenceEquals(pair.Value, killSwitch))
            {
                switches.TryRemove(pair);
            }
        }
    }

    /// <summary>按中继标识查找活跃 Kill Switch。</summary>
    /// <param name="relayIdentity">中继身份标识。</param>
    /// <returns>匹配的 Kill Switch 或 <see langword="null"/>。</returns>
    public AgentRelayKillSwitch? TryGetByRelayIdentity(string? relayIdentity) =>
        string.IsNullOrWhiteSpace(relayIdentity)
            ? null
            : _byRelayId.TryGetValue(relayIdentity, out var ks) ? ks : null;

    /// <summary>按环境 ID 查找活跃 Kill Switch。</summary>
    /// <param name="profileId">环境 ID。</param>
    /// <returns>匹配的 Kill Switch 或 <see langword="null"/>。</returns>
    public AgentRelayKillSwitch? TryGetByProfileId(Guid profileId) =>
        _byProfileId.TryGetValue(profileId, out var ks) ? ks : null;

    /// <summary>移除并撤销指定中继的 Kill Switch。</summary>
    /// <param name="relayIdentity">中继身份标识。</param>
    /// <param name="reason">撤销原因。</param>
    public void UnregisterAndRevoke(string? relayIdentity, string reason)
    {
        if (string.IsNullOrWhiteSpace(relayIdentity))
        {
            return;
        }

        if (_byRelayId.TryRemove(relayIdentity, out var ks))
        {
            _byProfileId.TryRemove(new KeyValuePair<Guid, AgentRelayKillSwitch>(ks.ProfileId, ks));
            ks.Revoke(reason);
        }
    }
}
