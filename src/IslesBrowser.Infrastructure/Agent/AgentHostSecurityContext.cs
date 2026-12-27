using System.Globalization;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 单宿主进程级 Agent 安全上下文（集中持有宿主实例 Nonce、归属标识、Side Panel 命名管道名以及共享 <see cref="HmacAgentCapabilityAuthority"/>），
/// 供桌面端工作台、侧边栏扩展物化器与命名管道桥接器共享同一验签根。
/// </summary>
public sealed class AgentHostSecurityContext : IDisposable
{
    /// <summary>初始化当前宿主进程的 Agent 安全上下文（可选复用进程启动阶段已获取的宿主锁身份）。</summary>
    /// <param name="rolePrefix">宿主角色前缀（如 <c>desktop</c> 或 <c>daemon</c>）。</param>
    /// <param name="hostNonceOverride">可选已持有的宿主锁实例 Nonce。</param>
    /// <param name="ownerIdOverride">可选已持有的宿主锁归属标识。</param>
    public AgentHostSecurityContext(
        string rolePrefix = "desktop",
        string? hostNonceOverride = null,
        string? ownerIdOverride = null)
    {
        var prefix = string.IsNullOrWhiteSpace(rolePrefix) ? "host" : rolePrefix.Trim().ToLowerInvariant();
        HostNonce = !string.IsNullOrWhiteSpace(hostNonceOverride)
            ? hostNonceOverride.Trim()
            : Guid.NewGuid().ToString("N");
        OwnerId = !string.IsNullOrWhiteSpace(ownerIdOverride)
            ? ownerIdOverride.Trim()
            : $"{prefix}-{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}";
        SidePanelPipeName = $"isles-sidepanel-{HostNonce[..Math.Min(16, HostNonce.Length)]}";
        CapabilityAuthority = new HmacAgentCapabilityAuthority(HostNonce, OwnerId);
    }

    /// <summary>获取本次宿主进程实例的唯一 Nonce。</summary>
    public string HostNonce { get; }

    /// <summary>获取本次宿主进程的归属标识。</summary>
    public string OwnerId { get; }

    /// <summary>获取本宿主监听的浏览器内 Side Panel OS ACL 命名管道名称。</summary>
    public string SidePanelPipeName { get; }

    /// <summary>获取宿主唯一的 HMAC 能力令牌签发与验签机构。</summary>
    public HmacAgentCapabilityAuthority CapabilityAuthority { get; }

    /// <inheritdoc />
    public void Dispose() => CapabilityAuthority.Dispose();
}
