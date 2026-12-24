namespace IslesBrowser.Core.Environments;

/// <summary>
/// 本地环境与指纹预设模板（<see cref="ProfileTemplate"/>）的持久化仓储接口。
/// </summary>
public interface IProfileTemplateRepository
{
    /// <summary>列出全部已保存的模板（按创建时间倒序）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>模板只读列表。</returns>
    Task<IReadOnlyList<ProfileTemplate>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>按唯一标识读取单个模板。</summary>
    /// <param name="id">模板唯一标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在时返回模板对象，否则返回 <see langword="null"/>。</returns>
    Task<ProfileTemplate?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>创建并持久化新的环境指纹模板。</summary>
    /// <param name="draft">模板草稿。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已持久化的模板对象。</returns>
    Task<ProfileTemplate> CreateAsync(ProfileTemplateDraft draft, CancellationToken cancellationToken = default);

    /// <summary>更新指定模板内容。</summary>
    /// <param name="id">模板唯一标识。</param>
    /// <param name="draft">新模板草稿。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>更新后的模板对象。</returns>
    Task<ProfileTemplate> UpdateAsync(Guid id, ProfileTemplateDraft draft, CancellationToken cancellationToken = default);

    /// <summary>删除指定模板。</summary>
    /// <param name="id">模板唯一标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>存在并成功删除返回 <see langword="true"/>。</returns>
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
