using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Proxies;

namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 环境列表分组快捷筛选与关键字组合过滤的纯逻辑服务（无 UI 依赖，便于独立单测）。
/// </summary>
public static class ProfileGroupFilter
{
    /// <summary>表示“全部环境”的保留分组筛选键值。</summary>
    public const string AllGroupKey = "__all__";

    /// <summary>表示“未分组环境”的保留分组筛选键值。</summary>
    public const string UngroupedKey = "__ungrouped__";

    /// <summary>
    /// 基于当前全部环境构建按字母序排列的分组快捷筛选胶囊列表（始终包含“全部”，存在未分组项时附加“未分组”）。
    /// </summary>
    /// <param name="profiles">当前全部浏览器环境。</param>
    /// <param name="allLabel">“全部”胶囊本地化文本。</param>
    /// <param name="ungroupedLabel">“未分组”胶囊本地化文本。</param>
    /// <returns>分组胶囊有序列表。</returns>
    public static IReadOnlyList<ProfileGroupChip> BuildChips(
        IReadOnlyList<BrowserProfile> profiles,
        string allLabel,
        string ungroupedLabel)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        var chips = new List<ProfileGroupChip>
        {
            new(AllGroupKey, allLabel, profiles.Count, IsSpecial: true),
        };

        var ungroupedCount = 0;
        var counts = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            if (string.IsNullOrWhiteSpace(profile.GroupName))
            {
                ungroupedCount++;
            }
            else
            {
                var group = profile.GroupName.Trim();
                counts[group] = counts.GetValueOrDefault(group) + 1;
            }
        }

        if (ungroupedCount > 0)
        {
            chips.Add(new ProfileGroupChip(UngroupedKey, ungroupedLabel, ungroupedCount, IsSpecial: true));
        }

        foreach (var (group, count) in counts)
        {
            chips.Add(new ProfileGroupChip(group, group, count, IsSpecial: false));
        }

        return chips;
    }

    /// <summary>
    /// 按选中的分组筛选键值与搜索关键字同时过滤环境列表。
    /// </summary>
    /// <param name="profiles">全部环境列表。</param>
    /// <param name="proxyLookup">代理查找表。</param>
    /// <param name="selectedGroupKey">当前选中的分组键值（为空或 <see cref="AllGroupKey"/> 表示不限分组）。</param>
    /// <param name="searchQuery">当前搜索框文本。</param>
    /// <returns>过滤后的环境列表。</returns>
    public static IReadOnlyList<BrowserProfile> Apply(
        IReadOnlyList<BrowserProfile> profiles,
        IReadOnlyDictionary<Guid, ProxyServer> proxyLookup,
        string? selectedGroupKey,
        string? searchQuery)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(proxyLookup);

        IEnumerable<BrowserProfile> seq = profiles;
        if (!string.IsNullOrWhiteSpace(selectedGroupKey) &&
            !string.Equals(selectedGroupKey, AllGroupKey, StringComparison.Ordinal))
        {
            if (string.Equals(selectedGroupKey, UngroupedKey, StringComparison.Ordinal))
            {
                seq = seq.Where(p => string.IsNullOrWhiteSpace(p.GroupName));
            }
            else
            {
                var target = selectedGroupKey.Trim();
                seq = seq.Where(p => string.Equals(p.GroupName?.Trim(), target, StringComparison.OrdinalIgnoreCase));
            }
        }

        var query = searchQuery?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(query))
        {
            seq = seq.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (p.GroupName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (p.Notes?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (p.ProxyId is Guid pid && proxyLookup.TryGetValue(pid, out var bound) &&
                    (bound.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     bound.EndpointDisplay.Contains(query, StringComparison.OrdinalIgnoreCase))));
        }

        return seq.ToList();
    }

    /// <summary>
    /// 若当前选中的分组在最新环境列表中已不存在，则安全回退为 <see cref="AllGroupKey"/>。
    /// </summary>
    /// <param name="selectedGroupKey">当前选中的分组键。</param>
    /// <param name="profiles">最新环境列表。</param>
    /// <returns>规范化后的有效分组键。</returns>
    public static string CoerceSelection(string? selectedGroupKey, IReadOnlyList<BrowserProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        if (string.IsNullOrWhiteSpace(selectedGroupKey) ||
            string.Equals(selectedGroupKey, AllGroupKey, StringComparison.Ordinal))
        {
            return AllGroupKey;
        }

        if (string.Equals(selectedGroupKey, UngroupedKey, StringComparison.Ordinal))
        {
            return profiles.Any(p => string.IsNullOrWhiteSpace(p.GroupName)) ? UngroupedKey : AllGroupKey;
        }

        var target = selectedGroupKey.Trim();
        return profiles.Any(p => string.Equals(p.GroupName?.Trim(), target, StringComparison.OrdinalIgnoreCase))
            ? target
            : AllGroupKey;
    }
}
