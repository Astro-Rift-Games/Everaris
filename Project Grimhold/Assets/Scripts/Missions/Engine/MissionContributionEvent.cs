using System;

/// <summary>
/// A pure, immutable event representing a contribution to a mission objective.
/// </summary>
public readonly struct MissionContributionEvent : IEquatable<MissionContributionEvent>
{
    public readonly ObjectiveFamily Family;
    public readonly int Amount;
    public readonly string TargetId;
    public readonly string ZoneId;
    public readonly ProfileId OwnerId;
    public readonly bool IsCompanionContribution;
    public readonly string EventId;
    public readonly bool HasElevationBand;
    public readonly ElevationBand ElevationBand;
    public readonly bool HasPressurePhase;
    public readonly DungeonPressurePhase PressurePhase;
    public readonly string UniqueKey;

    public MissionContributionEvent(
        ObjectiveFamily family,
        int amount,
        ProfileId ownerId,
        string targetId = null,
        string zoneId = null,
        bool isCompanionContribution = false,
        string eventId = null,
        ElevationBand? elevationBand = null,
        DungeonPressurePhase? pressurePhase = null,
        string uniqueKey = null)
    {
        Family = family;
        Amount = Math.Max(0, amount);
        OwnerId = ownerId;
        TargetId = string.IsNullOrWhiteSpace(targetId) ? null : targetId;
        ZoneId = string.IsNullOrWhiteSpace(zoneId) ? null : zoneId;
        IsCompanionContribution = isCompanionContribution;
        EventId = string.IsNullOrWhiteSpace(eventId) ? null : eventId;
        HasElevationBand = elevationBand.HasValue;
        ElevationBand = elevationBand ?? global::ElevationBand.Base;
        HasPressurePhase = pressurePhase.HasValue;
        PressurePhase = pressurePhase ?? DungeonPressurePhase.Normal;
        UniqueKey = string.IsNullOrWhiteSpace(uniqueKey) ? null : uniqueKey;
    }

    public bool Equals(MissionContributionEvent other)
    {
        return Family == other.Family &&
               Amount == other.Amount &&
               string.Equals(TargetId, other.TargetId, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(ZoneId, other.ZoneId, StringComparison.OrdinalIgnoreCase) &&
               OwnerId.Equals(other.OwnerId) &&
               IsCompanionContribution == other.IsCompanionContribution &&
               string.Equals(EventId, other.EventId, StringComparison.Ordinal) &&
               HasElevationBand == other.HasElevationBand &&
               (!HasElevationBand || ElevationBand == other.ElevationBand) &&
               HasPressurePhase == other.HasPressurePhase &&
               (!HasPressurePhase || PressurePhase == other.PressurePhase) &&
               string.Equals(UniqueKey, other.UniqueKey, StringComparison.OrdinalIgnoreCase);
    }

    public override bool Equals(object obj) => obj is MissionContributionEvent other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add((int)Family);
        hash.Add(Amount);
        hash.Add(TargetId?.ToLowerInvariant());
        hash.Add(ZoneId?.ToLowerInvariant());
        hash.Add(OwnerId);
        hash.Add(IsCompanionContribution);
        hash.Add(EventId);
        hash.Add(HasElevationBand);
        hash.Add(ElevationBand);
        hash.Add(HasPressurePhase);
        hash.Add(PressurePhase);
        hash.Add(UniqueKey?.ToLowerInvariant());
        return hash.ToHashCode();
    }
}
