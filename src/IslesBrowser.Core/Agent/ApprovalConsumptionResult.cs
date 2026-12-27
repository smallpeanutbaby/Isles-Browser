namespace IslesBrowser.Core.Agent;

/// <summary>
/// 一次性审批授权核验与消费结果。
/// </summary>
/// <param name="Consumed">是否验证全部绑定字段通过并成功消费（单次有效）。</param>
/// <param name="ErrorCode">失败时的结构化拒绝码。</param>
/// <param name="ErrorMessage">失败时的脱敏错误说明。</param>
public sealed record ApprovalConsumptionResult(
    bool Consumed,
    string? ErrorCode,
    string? ErrorMessage)
{
    /// <summary>
    /// 构造审批核验并消费成功的结果。
    /// </summary>
    public static ApprovalConsumptionResult Ok { get; } = new(true, null, null);

    /// <summary>
    /// 构造审批核验失败结果。
    /// </summary>
    /// <param name="errorCode">结构化错误码。</param>
    /// <param name="errorMessage">拒绝原因。</param>
    /// <returns>失败结果实例。</returns>
    public static ApprovalConsumptionResult Fail(string errorCode, string errorMessage) =>
        new(false, errorCode, errorMessage);
}
