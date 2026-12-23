namespace IslesBrowser.Core.Storage;

/// <summary>
/// 管理单个浏览器环境在本地磁盘上的隔离目录（含 <c>os_crypt</c> 密钥与 Chromium <c>user-data</c>）清理操作。
/// </summary>
public interface IProfileDataStore
{
    /// <summary>
    /// 递归删除指定浏览器环境在本地磁盘上的隔离根目录（若目录不存在则返回 <see langword="false"/>）。
    /// </summary>
    /// <param name="profileId">
    /// 浏览器环境唯一标识。
    /// </param>
    /// <returns>
    /// 目录存在且成功清理返回 <see langword="true"/>，目录本就不存在时返回 <see langword="false"/>。
    /// </returns>
    bool DeleteProfileData(Guid profileId);
}
