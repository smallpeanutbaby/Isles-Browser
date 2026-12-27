namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 单个最新推荐模型元数据条目（仅含官方公开 Model ID、展示名与简短能力标签）。
/// </summary>
/// <param name="ModelId">发送给 OpenAI 兼容接口的精确模型标识。</param>
/// <param name="DisplayName">界面友好展示名称。</param>
/// <param name="Tag">中文能力/定位简签。</param>
/// <param name="TagEn">英文能力/定位简签。</param>
public sealed record AgentModelCatalogItem(
    string ModelId,
    string DisplayName,
    string Tag,
    string TagEn);
