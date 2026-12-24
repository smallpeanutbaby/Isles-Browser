namespace IslesBrowser.Core.Automation;

/// <summary>
/// 供桌面端「自动化任务中心」与后台定时调度器调用的本地脚本执行接口（执行后自动产出标准回执文件并安全清理子进程树）。
/// </summary>
public interface IAutomationTaskRunner
{
    /// <summary>
    /// 对单个指定环境立即执行一条 <c>.mjs</c> / <c>.js</c> 自动化脚本（常用于失败重跑或即时测试）。
    /// </summary>
    /// <param name="scriptPath">脚本绝对路径。</param>
    /// <param name="profileId">目标环境唯一标识。</param>
    /// <param name="headless">是否无头运行。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行是否成功、退出码与简短状态/错误摘要。</returns>
    Task<(bool Succeeded, int ExitCode, string Summary)> RunScriptForProfileAsync(
        string scriptPath,
        Guid profileId,
        bool headless = true,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 立即执行一条已保存的定时自动化任务并回写其最近执行结果。
    /// </summary>
    /// <param name="schedule">待执行的定时任务记录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行是否成功、退出码与简短状态/错误摘要。</returns>
    Task<(bool Succeeded, int ExitCode, string Summary)> RunScheduleAsync(
        AutomationSchedule schedule,
        CancellationToken cancellationToken = default);
}
