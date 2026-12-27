using System.Collections.Concurrent;
using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 有界线程安全脱敏审计接收器（保留最近 <c>MaxCapacity</c> 条审计记录，所有明细强制经 <see cref="AgentObservationSanitizer.RedactSecrets"/> 净化）。
/// </summary>
public sealed class InMemoryAgentAuditSink : IAgentAuditSink
{
    private readonly int _maxCapacity;
    private readonly ConcurrentQueue<AgentAuditRecord> _records = new();
    private int _count;

    /// <summary>
    /// 初始化有界审计接收器。
    /// </summary>
    /// <param name="maxCapacity">保留的最大记录条数（默认 2000）。</param>
    public InMemoryAgentAuditSink(int maxCapacity = 2000)
    {
        _maxCapacity = Math.Clamp(maxCapacity, 32, 50000);
    }

    /// <inheritdoc />
    public void Record(AgentAuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var sanitized = record with
        {
            RedactedDetail = AgentObservationSanitizer.RedactSecrets(record.RedactedDetail),
        };
        _records.Enqueue(sanitized);
        var current = Interlocked.Increment(ref _count);
        while (current > _maxCapacity && _records.TryDequeue(out _))
        {
            current = Interlocked.Decrement(ref _count);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<AgentAuditRecord> GetRecent(int maxCount = 200)
    {
        var take = Math.Clamp(maxCount, 1, _maxCapacity);
        var snapshot = _records.ToArray();
        if (snapshot.Length <= take)
        {
            return snapshot;
        }

        return snapshot[^take..];
    }
}
