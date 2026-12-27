using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 批量任务中单个环境的专用资源：任务结束时先断开浏览器连接，再吊销任务令牌。
/// </summary>
/// <param name="capability">任务令牌。</param>
/// <param name="hub">浏览器连接。</param>
internal sealed class AgentWorkerScope(AgentRunCapability capability, ICdpSessionHub hub) : IAsyncDisposable
{
    /// <summary>获取任务令牌。</summary>
    public AgentRunCapability Capability { get; } = capability;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            await hub.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            Capability.Dispose();
        }
    }
}
