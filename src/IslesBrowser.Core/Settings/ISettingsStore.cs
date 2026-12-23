namespace IslesBrowser.Core.Settings;

/// <summary>
/// 本机应用配置的持久化读写接口，支持并发安全的原子“读取-修改-写入”更新。
/// </summary>
public interface ISettingsStore
{
    /// <summary>
    /// 加载本机应用配置；若配置文件不存在或损坏则安全回退到默认值。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 归一化后的 <see cref="AppSettings"/> 实例。
    /// </returns>
    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 将完整应用配置原子写入本机配置文件。
    /// </summary>
    /// <param name="settings">
    /// 要保存的配置对象。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 写入完成后的异步任务。
    /// </returns>
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// 在串行锁保护下原子执行“读取最新配置 → 应用局部更新 → 写入磁盘”，避免并发写回覆盖其他字段。
    /// </summary>
    /// <param name="updater">
    /// 接收当前最新配置并返回更新后配置的纯变换函数。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 已持久化且归一化后的最新配置。
    /// </returns>
    Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> updater, CancellationToken cancellationToken = default);
}
