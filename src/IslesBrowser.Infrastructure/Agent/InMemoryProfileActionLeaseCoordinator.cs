using System.Collections.Concurrent;
using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 单环境并发严格为 1 的动作租约协调器：维护单调递增 <c>LeaseGeneration</c> 与 <c>DocumentEpoch</c>，
/// 支持暂停/审批时立即撤销旧租约并推进代次，以及恢复时通过 CAS 原子重获并强制重新 <c>observe_page</c>。
/// </summary>
public sealed class InMemoryProfileActionLeaseCoordinator : IProfileActionLeaseCoordinator
{
    private readonly ConcurrentDictionary<Guid, ProfileLeaseSlot> _slots = new();

    /// <inheritdoc />
    public async Task<ProfileActionLeaseResult> TryAcquireAsync(
        Guid profileId,
        string sessionId,
        string ownerId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (profileId == Guid.Empty)
        {
            throw new ArgumentException("ProfileId must not be empty.", nameof(profileId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        var slot = _slots.GetOrAdd(profileId, static _ => new ProfileLeaseSlot());
        var deadline = timeout <= TimeSpan.Zero ? DateTimeOffset.UtcNow : DateTimeOffset.UtcNow.Add(timeout);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Task? waitTask = null;
            lock (slot.Gate)
            {
                if (slot.ActiveLease is null)
                {
                    slot.Generation++;
                    if (!string.Equals(slot.LastSessionId, sessionId, StringComparison.Ordinal))
                    {
                        slot.DocumentEpoch++;
                        slot.LastSessionId = sessionId;
                    }

                    var lease = new ProfileActionLease(
                        profileId,
                        sessionId,
                        ownerId.Trim(),
                        slot.Generation,
                        slot.DocumentEpoch,
                        RequiresReObserve: false,
                        DateTimeOffset.UtcNow);
                    slot.ActiveLease = lease;
                    slot.ResetWaiter();
                    return ProfileActionLeaseResult.Ok(lease);
                }

                var remaining = deadline - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    return ProfileActionLeaseResult.Fail(
                        slot.Generation,
                        "action_lease_busy",
                        $"Profile '{profileId:D}' action lease is currently held by '{slot.ActiveLease.OwnerId}'.");
                }

                waitTask = slot.ReleasedSignal.Task;
            }

            var waitBudget = deadline - DateTimeOffset.UtcNow;
            if (waitBudget <= TimeSpan.Zero)
            {
                lock (slot.Gate)
                {
                    return ProfileActionLeaseResult.Fail(
                        slot.Generation,
                        "action_lease_busy",
                        $"Timed out waiting for profile '{profileId:D}' action lease.");
                }
            }

            try
            {
                await waitTask.WaitAsync(waitBudget, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                lock (slot.Gate)
                {
                    return ProfileActionLeaseResult.Fail(
                        slot.Generation,
                        "action_lease_busy",
                        $"Timed out waiting for profile '{profileId:D}' action lease.");
                }
            }
        }
    }

    /// <inheritdoc />
    public ProfileActionLeaseResult TryReacquireCas(
        Guid profileId,
        string sessionId,
        string ownerId,
        long expectedRevokedGeneration)
    {
        if (profileId == Guid.Empty)
        {
            throw new ArgumentException("ProfileId must not be empty.", nameof(profileId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        var slot = _slots.GetOrAdd(profileId, static _ => new ProfileLeaseSlot());
        lock (slot.Gate)
        {
            if (slot.ActiveLease is not null)
            {
                return ProfileActionLeaseResult.Fail(
                    slot.Generation,
                    "cas_lease_already_claimed",
                    $"Profile '{profileId:D}' action lease was claimed by another owner '{slot.ActiveLease.OwnerId}'.");
            }

            if (slot.Generation != expectedRevokedGeneration)
            {
                return ProfileActionLeaseResult.Fail(
                    slot.Generation,
                    "cas_generation_mismatch",
                    $"Expected generation {expectedRevokedGeneration}, but current generation is {slot.Generation}.");
            }

            if (!string.IsNullOrWhiteSpace(slot.LastSessionId) &&
                !string.Equals(slot.LastSessionId, sessionId, StringComparison.Ordinal))
            {
                return ProfileActionLeaseResult.Fail(
                    slot.Generation,
                    "cas_session_changed",
                    "Browser session changed while paused; cannot resume on a replaced browser instance.");
            }

            slot.Generation++;
            slot.DocumentEpoch++;
            slot.LastSessionId = sessionId;

            var resumed = new ProfileActionLease(
                profileId,
                sessionId,
                ownerId.Trim(),
                slot.Generation,
                slot.DocumentEpoch,
                RequiresReObserve: true,
                DateTimeOffset.UtcNow);
            slot.ActiveLease = resumed;
            slot.ResetWaiter();
            return ProfileActionLeaseResult.Ok(resumed);
        }
    }

    /// <inheritdoc />
    public bool IsLeaseActive(ProfileActionLease? lease)
    {
        if (lease is null || !_slots.TryGetValue(lease.ProfileId, out var slot))
        {
            return false;
        }

        lock (slot.Gate)
        {
            var current = slot.ActiveLease;
            return current is not null &&
                   current.LeaseGeneration == lease.LeaseGeneration &&
                   string.Equals(current.SessionId, lease.SessionId, StringComparison.Ordinal) &&
                   string.Equals(current.OwnerId, lease.OwnerId, StringComparison.Ordinal);
        }
    }

    /// <inheritdoc />
    public ProfileActionLease? MarkObserved(ProfileActionLease lease, long newDocumentEpoch)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (!_slots.TryGetValue(lease.ProfileId, out var slot))
        {
            return null;
        }

        lock (slot.Gate)
        {
            var current = slot.ActiveLease;
            if (current is null ||
                current.LeaseGeneration != lease.LeaseGeneration ||
                !string.Equals(current.SessionId, lease.SessionId, StringComparison.Ordinal) ||
                !string.Equals(current.OwnerId, lease.OwnerId, StringComparison.Ordinal))
            {
                return null;
            }

            if (newDocumentEpoch > slot.DocumentEpoch)
            {
                slot.DocumentEpoch = newDocumentEpoch;
            }

            var updated = current with
            {
                DocumentEpoch = slot.DocumentEpoch,
                RequiresReObserve = false,
            };
            slot.ActiveLease = updated;
            return updated;
        }
    }

    /// <inheritdoc />
    public long RevokeAndAdvanceGeneration(Guid profileId, string reason)
    {
        _ = reason;
        var slot = _slots.GetOrAdd(profileId, static _ => new ProfileLeaseSlot());
        lock (slot.Gate)
        {
            slot.ActiveLease = null;
            slot.Generation++;
            slot.DocumentEpoch++;
            slot.SignalReleased();
            return slot.Generation;
        }
    }

    /// <inheritdoc />
    public void Release(ProfileActionLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (!_slots.TryGetValue(lease.ProfileId, out var slot))
        {
            return;
        }

        lock (slot.Gate)
        {
            var current = slot.ActiveLease;
            if (current is not null &&
                current.LeaseGeneration == lease.LeaseGeneration &&
                string.Equals(current.OwnerId, lease.OwnerId, StringComparison.Ordinal))
            {
                slot.ActiveLease = null;
                slot.SignalReleased();
            }
        }
    }

    /// <summary>
    /// 单个隔离环境的串行租约槽位状态。
    /// </summary>
    private sealed class ProfileLeaseSlot
    {
        /// <summary>获取槽位互斥锁。</summary>
        public Lock Gate { get; } = new();

        /// <summary>获取或设置单调递增租约代次。</summary>
        public long Generation { get; set; }

        /// <summary>获取或设置单调递增页面快照代次。</summary>
        public long DocumentEpoch { get; set; }

        /// <summary>获取或设置最近一次绑定的会话标识。</summary>
        public string? LastSessionId { get; set; }

        /// <summary>获取或设置当前活跃租约。</summary>
        public ProfileActionLease? ActiveLease { get; set; }

        /// <summary>获取释放等待信号源。</summary>
        public TaskCompletionSource ReleasedSignal { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>重置已完成释放信号以供下一等待者订阅。</summary>
        public void ResetWaiter()
        {
            if (ReleasedSignal.Task.IsCompleted)
            {
                ReleasedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        /// <summary>触发释放通知唤醒阻塞等待者。</summary>
        public void SignalReleased()
        {
            ReleasedSignal.TrySetResult();
        }
    }
}
