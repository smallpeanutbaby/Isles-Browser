namespace IslesBrowser.Core.Agent;

/// <summary>
/// 定义浏览器工具与自动化能力的安全分级（数值越高权限越大）。
/// </summary>
public enum AgentToolTier
{
    /// <summary>
    /// 只读页面感知与受控目录截图（输出必经不可信标记与敏感脱敏）。
    /// </summary>
    Tier0ReadOnly = 0,

    /// <summary>
    /// 常规页面交互（导航、点击、输入、滚动、等待、标签切换；命中风险策略时自动升级至 <see cref="Tier2ApprovalRequired"/>）。
    /// </summary>
    Tier1Interaction = 1,

    /// <summary>
    /// 高危或含敏感副作用的操作（支付、删除、表单提交、原生弹窗确认、受控文件上传、后置敏感跳转放行），必须经人工审批签发一次性授权。
    /// </summary>
    Tier2ApprovalRequired = 2,

    /// <summary>
    /// 管理员专属高权限原语（原始 CDP、任意 JS 执行、Cookie 导入导出、自定义磁盘路径导出），严禁暴露给 Agent 模型工具清单。
    /// </summary>
    Tier3AdminOnly = 3,
}
