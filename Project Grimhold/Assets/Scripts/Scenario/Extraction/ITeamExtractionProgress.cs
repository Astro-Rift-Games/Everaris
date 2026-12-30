using Fusion;

/// <summary>
/// Authoritative capability interface for team extraction progress.
/// Replaces individual player progress storage with a shared per-team quota pool.
/// </summary>
public interface ITeamExtractionProgress : IEntity
{
    /// <summary>
    /// Attempts to query the current progress and immutable quota for the specified team.
    /// </summary>
    bool TryGetProgress(RaidTeamId teamId, out int currentProgress, out int quota);

    /// <summary>
    /// Attempts to obtain an immutable snapshot of the specified team's extraction progress.
    /// </summary>
    bool TryGetSnapshot(RaidTeamId teamId, out ExtractionProgressSnapshot snapshot);

    /// <summary>
    /// Applies a contribution toward the specified team's quota.
    /// Only the State Authority can apply contributions during an active simulation tick.
    /// </summary>
    bool TryApplyContribution(RaidTeamId teamId, long amount, out int nextProgress, out bool completedQuota);

    /// <summary>
    /// Applies a fixed-point (10,000 = 1.0) contribution preserving decimals until consolidation (GD-28 §§8–9).
    /// </summary>
    bool TryApplyFractionalContribution(RaidTeamId teamId, long amountTenThousandths, out int nextProgress, out bool completedQuota) =>
        TryApplyContribution(teamId, amountTenThousandths / ExtractionProgressContribution.DecimalScale, out nextProgress, out completedQuota);

    /// <summary>
    /// Queries exact floating-point progress (whole + fractional remainder) and immutable quota.
    /// </summary>
    bool TryGetExactProgress(RaidTeamId teamId, out float exactProgress, out int quota)
    {
        bool ok = TryGetProgress(teamId, out int whole, out quota);
        exactProgress = whole;
        return ok;
    }

    /// <summary>
    /// Initializes team slots from the frozen launch roster.
    /// </summary>
    bool TryInitializeFromRoster(RaidTeamRoster roster);

    /// <summary>
    /// Returns whether the team has an initialized slot in this progress tracker.
    /// </summary>
    bool IsAssignedToTeam(RaidTeamId teamId);
}
