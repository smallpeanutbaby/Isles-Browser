namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 主界面左侧导航栏的功能分区枚举。
/// </summary>
public enum NavSection
{
    /// <summary>
    /// 浏览器环境（Profiles）管理页。
    /// </summary>
    Profiles = 0,

    /// <summary>
    /// 本地代理池（Proxies）管理页。
    /// </summary>
    Proxies = 1,

    /// <summary>
    /// 系统设置（外观语言、浏览器内核、自动化 API 与开源合规）页。
    /// </summary>
    Settings = 2,

    /// <summary>
    /// 自动化与本地定时任务中心。
    /// </summary>
    Automation = 3,

    /// <summary>
    /// 新增任务与 AI Agent 主对话画布（形态 1 桌面工作台）。
    /// </summary>
    Agent = 4,

    /// <summary>
    /// AI 模型配置页（在已配置的供应商下添加、测试与管理模型）。
    /// </summary>
    AgentModels = 5,

    /// <summary>
    /// AI 技能配置页（可复用自然语言技能模板、域名策略与 SHA-256 校验）。
    /// </summary>
    AgentSkills = 6,

    /// <summary>
    /// 插件与连接器配置页（形态 2 浏览器内置侧边栏插件、MCP Server 与本地 API 连接器）。
    /// </summary>
    AgentPlugins = 7,

    /// <summary>
    /// AI 供应商配置页（接口地址与 DPAPI 凭据管理）。
    /// </summary>
    AgentOperators = 8,
}
