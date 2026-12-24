namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 桌面主壳子全局快捷键解析后的高层语义动作。
/// </summary>
public enum ShellShortcutAction
{
    /// <summary>无匹配快捷键动作。</summary>
    None = 0,

    /// <summary>关闭最顶层打开的模态对话框（<c>Escape</c>）。</summary>
    CloseTopModal = 1,

    /// <summary>聚焦当前页面搜索输入框（<c>Ctrl/Cmd + K</c>）。</summary>
    FocusSearch = 2,

    /// <summary>新建当前分区主实体（环境 / 代理 / 定时任务，<c>Ctrl/Cmd + N</c>）。</summary>
    CreatePrimary = 3,

    /// <summary>一键网格平铺运行中的浏览器窗口（<c>Ctrl/Cmd + T</c>）。</summary>
    TileWindows = 4,

    /// <summary>刷新当前工作区列表与运行回执（<c>Ctrl/Cmd + R</c> 或 <c>F5</c>）。</summary>
    Refresh = 5,
}
