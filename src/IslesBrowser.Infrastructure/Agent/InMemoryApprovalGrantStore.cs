using System.Collections.Concurrent;
using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 线程安全的内存态两阶段一次性审批授权存储（严格单次消费、逐字段强比对与任务级批量撤销）。
/// </summary>
public sealed class InMemoryApprovalGrantStore : IApprovalGrantStore
{
    private readonly ConcurrentDictionary<string, PreActionGrant> _preActionGrants = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, NetworkReleaseGrant> _networkGrants = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public void RegisterPreActionGrant(PreActionGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentException.ThrowIfNullOrWhiteSpace(grant.GrantId);
        if (!_preActionGrants.TryAdd(grant.GrantId, grant))
        {
            throw new InvalidOperationException($"Pre-action approval grant '{grant.GrantId}' is already registered.");
        }
    }

    /// <inheritdoc />
    public ApprovalConsumptionResult TryConsumePreActionGrant(
        string? grantId,
        PreActionGrant expected,
        DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (string.IsNullOrWhiteSpace(grantId))
        {
            return ApprovalConsumptionResult.Fail("approval_missing", "A valid pre-action approval grant is required.");
        }

        if (!_preActionGrants.TryRemove(grantId.Trim(), out var stored))
        {
            return ApprovalConsumptionResult.Fail("approval_not_found_or_used", "Pre-action approval grant does not exist or has already been consumed.");
        }

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        if (now > stored.ExpiresAtUtc)
        {
            return ApprovalConsumptionResult.Fail("approval_expired", "Pre-action approval grant has expired.");
        }

        if (stored.RunId != expected.RunId || stored.StepIndex != expected.StepIndex)
        {
            return ApprovalConsumptionResult.Fail("approval_run_step_mismatch", "Pre-action approval grant does not match the current run or step.");
        }

        if (!string.Equals(stored.ActionHash, expected.ActionHash, StringComparison.Ordinal))
        {
            return ApprovalConsumptionResult.Fail("approval_action_mismatch", "Pre-action approval grant action hash does not match.");
        }

        if (!string.Equals(stored.InitialCanonicalOrigin, expected.InitialCanonicalOrigin, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(stored.InitialUrl, expected.InitialUrl, StringComparison.Ordinal))
        {
            return ApprovalConsumptionResult.Fail("approval_origin_mismatch", "Pre-action approval grant initial page origin or URL has changed.");
        }

        if (stored.ProfileId != expected.ProfileId ||
            !string.Equals(stored.SessionId, expected.SessionId, StringComparison.Ordinal) ||
            !string.Equals(stored.TargetId, expected.TargetId, StringComparison.Ordinal) ||
            stored.LeaseGeneration != expected.LeaseGeneration)
        {
            return ApprovalConsumptionResult.Fail("approval_session_mismatch", "Pre-action approval grant target, session, or lease generation is stale.");
        }

        if (!string.Equals(stored.RefId ?? string.Empty, expected.RefId ?? string.Empty, StringComparison.Ordinal) ||
            stored.DocumentEpoch != expected.DocumentEpoch)
        {
            return ApprovalConsumptionResult.Fail("approval_ref_epoch_mismatch", "Pre-action approval grant element ref or documentEpoch is stale.");
        }

        if (!string.Equals(stored.ExpectedActionKind, expected.ExpectedActionKind, StringComparison.OrdinalIgnoreCase) ||
            stored.RiskTier < expected.RiskTier)
        {
            return ApprovalConsumptionResult.Fail("approval_risk_mismatch", "Pre-action approval grant action kind or risk tier does not cover this action.");
        }

        return ApprovalConsumptionResult.Ok;
    }

    /// <inheritdoc />
    public void RegisterNetworkReleaseGrant(NetworkReleaseGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentException.ThrowIfNullOrWhiteSpace(grant.GrantId);
        if (!_networkGrants.TryAdd(grant.GrantId, grant))
        {
            throw new InvalidOperationException($"Network release grant '{grant.GrantId}' is already registered.");
        }
    }

    /// <inheritdoc />
    public ApprovalConsumptionResult TryConsumeNetworkReleaseGrant(
        string? grantId,
        NetworkReleaseGrant expected,
        DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (string.IsNullOrWhiteSpace(grantId))
        {
            return ApprovalConsumptionResult.Fail("network_approval_missing", "A valid post-navigation network release grant is required.");
        }

        if (!_networkGrants.TryRemove(grantId.Trim(), out var stored))
        {
            return ApprovalConsumptionResult.Fail("network_approval_not_found_or_used", "Network release grant does not exist or has already been consumed.");
        }

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        if (now > stored.ExpiresAtUtc)
        {
            return ApprovalConsumptionResult.Fail("network_approval_expired", "Network release grant has expired.");
        }

        if (stored.RunId != expected.RunId || stored.StepIndex != expected.StepIndex)
        {
            return ApprovalConsumptionResult.Fail("network_approval_run_mismatch", "Network release grant does not match the current run or step.");
        }

        if (stored.ProfileId != expected.ProfileId ||
            !string.Equals(stored.SessionId, expected.SessionId, StringComparison.Ordinal) ||
            !string.Equals(stored.TargetId, expected.TargetId, StringComparison.Ordinal) ||
            stored.LeaseGeneration != expected.LeaseGeneration)
        {
            return ApprovalConsumptionResult.Fail("network_approval_session_mismatch", "Network release grant session or lease generation is stale.");
        }

        if (!string.Equals(stored.HttpMethod, expected.HttpMethod, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(stored.DestinationCanonicalOrigin, expected.DestinationCanonicalOrigin, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(stored.DestinationUrl, expected.DestinationUrl, StringComparison.Ordinal))
        {
            return ApprovalConsumptionResult.Fail("network_approval_destination_mismatch", "Network release grant destination URL or HTTP method does not match.");
        }

        return ApprovalConsumptionResult.Ok;
    }

    /// <inheritdoc />
    public void RevokeAllForRun(Guid runId)
    {
        foreach (var pair in _preActionGrants)
        {
            if (pair.Value.RunId == runId)
            {
                _preActionGrants.TryRemove(pair.Key, out _);
            }
        }

        foreach (var pair in _networkGrants)
        {
            if (pair.Value.RunId == runId)
            {
                _networkGrants.TryRemove(pair.Key, out _);
            }
        }
    }
}
