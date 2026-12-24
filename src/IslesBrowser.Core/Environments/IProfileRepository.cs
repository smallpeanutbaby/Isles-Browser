namespace IslesBrowser.Core.Environments;

/// <summary>
/// 本地浏览器环境的持久化仓储接口。
/// </summary>
public interface IProfileRepository
{
    /// <summary>
    /// 读取全部本地浏览器环境，按创建时间倒序返回。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 环境只读列表。
    /// </returns>
    Task<IReadOnlyList<BrowserProfile>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 按唯一标识读取单个浏览器环境。
    /// </summary>
    /// <param name="id">
    /// 环境唯一标识。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 找到时返回对应环境，否则返回 <see langword="null"/>。
    /// </returns>
    Task<BrowserProfile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 创建一个新的浏览器环境。
    /// </summary>
    /// <param name="draft">
    /// 环境创建草稿。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 已持久化的环境对象。
    /// </returns>
    Task<BrowserProfile> CreateAsync(ProfileDraft draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// 更新指定浏览器环境的基础信息。
    /// </summary>
    /// <param name="id">
    /// 要更新的环境唯一标识。
    /// </param>
    /// <param name="draft">
    /// 新的环境字段。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 更新后的环境对象。
    /// </returns>
    Task<BrowserProfile> UpdateAsync(Guid id, ProfileDraft draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// 使用可选乐观并发令牌更新指定浏览器环境的基础信息与自定义指纹覆写；
    /// 当 <paramref name="expectedUpdatedAt"/> 非空且与数据库当前 <c>updated_at</c> 不匹配时抛出 <see cref="ProfileConcurrencyException"/>。
    /// </summary>
    /// <param name="id">
    /// 要更新的环境唯一标识。
    /// </param>
    /// <param name="draft">
    /// 新的环境字段。
    /// </param>
    /// <param name="expectedUpdatedAt">
    /// 可选乐观并发版本令牌（原记录的 <see cref="BrowserProfile.UpdatedAt"/>）。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 更新后的环境对象。
    /// </returns>
    Task<BrowserProfile> UpdateAsync(
        Guid id,
        ProfileDraft draft,
        DateTimeOffset? expectedUpdatedAt,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 删除指定浏览器环境。
    /// </summary>
    /// <param name="id">
    /// 要删除的环境唯一标识。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 若存在并成功删除则返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
