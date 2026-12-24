namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 环境列表快捷分组筛选胶囊的数据项（含展示标签、筛选键值与命中环境数量）。
/// </summary>
/// <param name="Key">筛选键值（<see cref="ProfileGroupFilter.AllGroupKey"/>、<see cref="ProfileGroupFilter.UngroupedKey"/> 或具体分组名）。</param>
/// <param name="Label">显示给用户的标签文本（已针对全部/未分组做本地化或保留原分组名）。</param>
/// <param name="Count">匹配该分组的环境数量。</param>
/// <param name="IsSpecial">是否为内置“全部/未分组”胶囊。</param>
public sealed record ProfileGroupChip(
    string Key,
    string Label,
    int Count,
    bool IsSpecial = false);
