namespace IslesBrowser.Core.Agent;

/// <summary>
/// 能力令牌校验结果（失败时返回明确结构化拒绝码，绝不回显原始令牌密文）。
/// </summary>
/// <param name="IsValid">校验是否通过。</param>
/// <param name="Claims">校验通过时解析出的不可变声明。</param>
/// <param name="ErrorCode">失败时的机器可读拒绝码。</param>
/// <param name="ErrorMessage">失败时的脱敏错误说明。</param>
public sealed record AgentCapabilityVerificationResult(
    bool IsValid,
    AgentCapabilityClaims? Claims,
    string? ErrorCode,
    string? ErrorMessage)
{
    /// <summary>
    /// 构造校验通过结果。
    /// </summary>
    /// <param name="claims">已通过签名与上下文验证的声明。</param>
    /// <returns>成功结果实例。</returns>
    public static AgentCapabilityVerificationResult Success(AgentCapabilityClaims claims) =>
        new(true, claims, null, null);

    /// <summary>
    /// 构造 fail-closed 拒绝结果。
    /// </summary>
    /// <param name="errorCode">结构化错误码。</param>
    /// <param name="errorMessage">脱敏错误说明。</param>
    /// <returns>拒绝结果实例。</returns>
    public static AgentCapabilityVerificationResult Failure(string errorCode, string errorMessage) =>
        new(false, null, errorCode, errorMessage);
}
