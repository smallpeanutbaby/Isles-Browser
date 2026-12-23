namespace IslesBrowser.Core.Storage;

/// <summary>
/// 暴露客户端本机只读存储路径信息的领域接口，避免表现层直接依赖基础设施路径实现类。
/// </summary>
public interface IAppStoragePaths
{
    /// <summary>
    /// 获取客户端本机数据根目录的绝对路径。
    /// </summary>
    string DataDirectory { get; }

    /// <summary>
    /// 获取各浏览器环境隔离资料根目录的绝对路径。
    /// </summary>
    string ProfilesDirectory { get; }

    /// <summary>
    /// 获取客户端本地诊断日志目录的绝对路径。
    /// </summary>
    string LogsDirectory { get; }

    /// <summary>
    /// 获取本地自动化 API 运行时发现文件（<c>automation-api.json</c>）的绝对路径。
    /// </summary>
    string AutomationDiscoveryPath { get; }

    /// <summary>
    /// 获取跨进程互斥锁文件目录（<c>locks</c>）的绝对路径。
    /// </summary>
    string LocksDirectory { get; }
}
