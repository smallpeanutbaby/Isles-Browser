namespace IslesBrowser.Core.Agent;

/// <summary>
/// 进程级能力令牌签发、核验与吊销权威接口（签名密钥仅驻留宿主进程内存，永不落盘）。
/// </summary>
public interface IAgentCapabilityAuthority
{
    /// <summary>
    /// 获取当前活跃宿主实例的随机实例标识（每次进程启动唯一生成）。
    /// </summary>
    string HostInstanceNonce { get; }

    /// <summary>
    /// 获取当前活跃宿主的归属标识（如 <c>desktop</c>、<c>cli-serve</c>、<c>standalone</c>）。
    /// </summary>
    string OwnerId { get; }

    /// <summary>
    /// 为受控传输连接签发绑定上下文的短效 HMAC 能力令牌。
    /// </summary>
    /// <param name="claims">令牌声明（须与当前宿主实例匹配）。</param>
    /// <returns>已签名的紧凑字符串令牌。</returns>
    string Issue(AgentCapabilityClaims claims);

    /// <summary>
    /// 严格核验能力令牌签名、有效期、吊销状态以及全部受众/宿主/连接/环境/代次/中继身份绑定。
    /// </summary>
    /// <param name="token">待核验令牌字符串。</param>
    /// <param name="request">期望的上下文约束。</param>
    /// <returns>核验结果（任一失配均按 fail-closed 返回拒绝）。</returns>
    AgentCapabilityVerificationResult Verify(string? token, AgentCapabilityVerificationRequest request);

    /// <summary>
    /// 立即吊销指定令牌标识，后续任何复用尝试均将被拒绝。
    /// </summary>
    /// <param name="tokenId">待吊销令牌的 <see cref="AgentCapabilityClaims.TokenId"/>。</param>
    void Revoke(string tokenId);
}
