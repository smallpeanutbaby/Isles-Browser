namespace IslesBrowser.Core.Agent;

/// <summary>
/// 全系统唯一的浏览器工具安全执行总闸：统一强制执行能力令牌校验、工具清单分级隔离、单环境串行租约校验、
/// Relay Kill Switch 状态校验、静态/后置 SSRF 策略、两阶段审批与不可绕过脱敏审计。
/// </summary>
public interface IBrowserToolRuntime
{
    /// <summary>
    /// 在完成全部安全门禁与审批校验后执行指定浏览器工具动作；任何门禁未通过均按 fail-closed 拒绝并落审计。
    /// </summary>
    /// <param name="request">强类型工具执行请求。</param>
    /// <param name="executor">通过全部安全校验后真正驱动底层浏览器/会话的委托（返回值将自动脱敏）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结构化执行结果。</returns>
    Task<AgentToolExecutionResult> ExecuteAsync(
        AgentToolExecutionRequest request,
        Func<CancellationToken, Task<string>> executor,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 阶段 B：对动作触发后的实际导航/网络请求执行实时复核，必要时消耗 <see cref="NetworkReleaseGrant"/> 或立即 Hold 触发二次审批。
    /// </summary>
    /// <param name="request">原动作上下文。</param>
    /// <param name="navRequest">实际截获的导航/网络请求。</param>
    /// <param name="networkReleaseGrantId">可选已获人工批准的一次性网络放行授权 ID。</param>
    /// <returns>复核结果（<c>Succeeded=true</c> 表示放行，<c>PostNavigationHold=true</c> 表示暂停审批，其余为硬阻断）。</returns>
    AgentToolExecutionResult EvaluatePostNavigationRecheck(
        AgentToolExecutionRequest request,
        PostNavigationCheckRequest navRequest,
        string? networkReleaseGrantId = null);
}
