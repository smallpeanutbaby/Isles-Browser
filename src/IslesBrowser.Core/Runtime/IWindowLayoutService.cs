namespace IslesBrowser.Core.Runtime;

/// <summary>
/// 受管浏览器窗口一键平铺与网格排布服务接口。
/// </summary>
public interface IWindowLayoutService
{
    /// <summary>
    /// 按指定布局模式排布当前运行中的受管浏览器窗口（可限定仅排布部分环境 ID）。
    /// </summary>
    /// <param name="mode">排布模式。</param>
    /// <param name="preferredColumns">可选网格列数（1..8）。</param>
    /// <param name="profileIds">可选限定的环境 ID 集合；为空时排布全部运行中会话。</param>
    /// <returns>窗口排布执行结果摘要。</returns>
    WindowArrangeResult ArrangeRunningWindows(
        WindowLayoutMode mode = WindowLayoutMode.Grid,
        int? preferredColumns = null,
        IReadOnlyCollection<Guid>? profileIds = null);
}
