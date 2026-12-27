namespace IslesBrowser.Core.Agent;

/// <summary>
/// 浏览器内零侵入 Side Panel（形态 2）Native Messaging 宿主显式 Opt-In 注册与清理契约。
/// </summary>
public interface ISidePanelHostRegistrar
{
    /// <summary>
    /// 在用户显式开启形态 2 时生成指向真实可执行文件（<c>isles.exe</c>）的 Native Messaging 清单并完成当前用户注册；
    /// 失败时返回 <see langword="false"/> 并输出脱敏错误说明（调用方须保持 Side Panel Fail-Closed）。
    /// </summary>
    /// <param name="errorMessage">失败原因说明。</param>
    /// <returns>注册成功返回 <see langword="true"/>。</returns>
    bool TryEnsureRegistered(out string? errorMessage);

    /// <summary>
    /// 检查用户之前是否已开启形态 2：当前用户的 Native Messaging 宿主已指向本数据目录生成的清单，且清单文件仍在。
    /// </summary>
    /// <returns>已注册返回 <see langword="true"/>；读取失败按未注册处理。</returns>
    bool IsRegistered();

    /// <summary>
    /// 用户取消 Opt-In 或卸载时清理当前用户注册表中的 Native Messaging 宿主项。
    /// </summary>
    void Unregister();
}
