using System;

/// <summary>
/// Pure summary of the local player's Town party for the preparation panel's no-preparation state
/// ("Tu Party"). Display names are normalized to empty strings when unresolved.
/// </summary>
public readonly struct TownRaidPreparationPartySummary : IEquatable<TownRaidPreparationPartySummary>
{
    private readonly string _localDisplayName;
    private readonly string _companionDisplayName;

    public static TownRaidPreparationPartySummary None => default;

    public TownRaidPreparationPartySummaryKind Kind { get; }
    public string LocalDisplayName => _localDisplayName ?? string.Empty;

    /// <summary>The Duo partner's name; empty for Solo, None or an unresolved name.</summary>
    public string CompanionDisplayName => _companionDisplayName ?? string.Empty;

    private TownRaidPreparationPartySummary(
        TownRaidPreparationPartySummaryKind kind, string localDisplayName, string companionDisplayName)
    {
        Kind = kind;
        _localDisplayName = localDisplayName;
        _companionDisplayName = companionDisplayName;
    }

    /// <summary>
    /// Builds the summary from the authoritative Town party that contains the local player;
    /// an invalid party, or one that does not contain the local player, yields <see cref="None"/>.
    /// </summary>
    public static TownRaidPreparationPartySummary FromParty(
        in TownPartySnapshot party,
        ProfileId localProfileId,
        string localDisplayName,
        string companionDisplayName)
    {
        if (!TownPartyRules.IsValid(party) || !party.Contains(localProfileId)) return None;

        string local = Normalize(localDisplayName);
        return party.Members.Count == TownPartyRules.MaxMembers
            ? new TownRaidPreparationPartySummary(
                TownRaidPreparationPartySummaryKind.Duo, local, Normalize(companionDisplayName))
            : new TownRaidPreparationPartySummary(TownRaidPreparationPartySummaryKind.Solo, local, string.Empty);
    }

    public bool Equals(TownRaidPreparationPartySummary other) =>
        Kind == other.Kind &&
        string.Equals(LocalDisplayName, other.LocalDisplayName, StringComparison.Ordinal) &&
        string.Equals(CompanionDisplayName, other.CompanionDisplayName, StringComparison.Ordinal);

    public override bool Equals(object obj) => obj is TownRaidPreparationPartySummary other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(
        Kind,
        StringComparer.Ordinal.GetHashCode(LocalDisplayName),
        StringComparer.Ordinal.GetHashCode(CompanionDisplayName));

    public static bool operator ==(TownRaidPreparationPartySummary left, TownRaidPreparationPartySummary right) =>
        left.Equals(right);

    public static bool operator !=(TownRaidPreparationPartySummary left, TownRaidPreparationPartySummary right) =>
        !left.Equals(right);

    private static string Normalize(string name) => string.IsNullOrWhiteSpace(name) ? string.Empty : name;
}
