using System;

/// <summary>
/// Immutable per-unit loot traceability record (US-102 / TASK-383, Doc 07 §§6-7, inventory schema 8).
/// Tracks acquisition (origin, run, player) and write-once first extraction (flag, run, player).
/// </summary>
public readonly struct LootTraceability : IEquatable<LootTraceability>
{
    public const int MaxRunIdLength = ItemProvenance.MaxExpeditionIdLength;

    private readonly string _origin;
    private readonly string _acquisitionRunId;
    private readonly string _acquiredByPlayerId;
    private readonly string _firstExtractionRunId;
    private readonly string _firstExtractedByPlayerId;

    public string Origin => _origin ?? string.Empty;
    public string AcquisitionRunId => _acquisitionRunId ?? string.Empty;
    public string AcquiredByPlayerId => _acquiredByPlayerId ?? string.Empty;
    public bool HasBeenExtracted { get; }
    public string FirstExtractionRunId => _firstExtractionRunId ?? string.Empty;
    public string FirstExtractedByPlayerId => _firstExtractedByPlayerId ?? string.Empty;

    public bool IsPresent => !string.IsNullOrEmpty(_origin);
    public bool IsXpEligiblePreSeal => string.Equals(_origin, ItemProvenance.WireDungeon, StringComparison.Ordinal) && !HasBeenExtracted;

    public bool IsValidWire => IsValidTraceability(this);

    public LootTraceability(
        string origin,
        string acquisitionRunId,
        string acquiredByPlayerId,
        bool hasBeenExtracted,
        string firstExtractionRunId,
        string firstExtractedByPlayerId)
    {
        _origin = origin ?? string.Empty;
        _acquisitionRunId = acquisitionRunId ?? string.Empty;
        _acquiredByPlayerId = acquiredByPlayerId ?? string.Empty;
        HasBeenExtracted = hasBeenExtracted;
        _firstExtractionRunId = firstExtractionRunId ?? string.Empty;
        _firstExtractedByPlayerId = firstExtractedByPlayerId ?? string.Empty;
    }

    public static bool IsValidOptionalPlayerId(string value) =>
        value != null && (value.Length == 0 || EquipmentInstance.IsValidId(value));

    public static bool IsValidRunId(string value) =>
        value != null && value.Length <= MaxRunIdLength;

    public static bool IsValidTraceability(in LootTraceability trace)
    {
        string origin = trace.Origin;
        if (!string.Equals(origin, ItemProvenance.WireTown, StringComparison.Ordinal) &&
            !string.Equals(origin, ItemProvenance.WireDungeon, StringComparison.Ordinal))
        {
            return false;
        }

        if (!IsValidRunId(trace.AcquisitionRunId)) return false;
        if (string.Equals(origin, ItemProvenance.WireTown, StringComparison.Ordinal) &&
            trace.AcquisitionRunId.Length > 0)
        {
            return false;
        }

        if (!IsValidOptionalPlayerId(trace.AcquiredByPlayerId)) return false;

        if (!trace.HasBeenExtracted)
        {
            return trace.FirstExtractionRunId.Length == 0 && trace.FirstExtractedByPlayerId.Length == 0;
        }

        return IsValidRunId(trace.FirstExtractionRunId) && IsValidOptionalPlayerId(trace.FirstExtractedByPlayerId);
    }

    public static LootTraceability CreateTown(string acquiredByPlayerId = "") => new(
        ItemProvenance.WireTown,
        string.Empty,
        NormalizePlayerId(acquiredByPlayerId),
        false,
        string.Empty,
        string.Empty);

    public static LootTraceability CreateDungeon(string acquisitionRunId, string acquiredByPlayerId = "")
    {
        if (string.IsNullOrEmpty(acquisitionRunId) || acquisitionRunId.Length > MaxRunIdLength)
        {
            return CreateTown(acquiredByPlayerId);
        }

        return new(
            ItemProvenance.WireDungeon,
            acquisitionRunId,
            NormalizePlayerId(acquiredByPlayerId),
            false,
            string.Empty,
            string.Empty);
    }

    /// <summary>
    /// Seals first extraction once if not yet extracted; never overwrites acquisition or a prior first extraction.
    /// </summary>
    public LootTraceability MarkFirstExtraction(string raidId, string extractorPlayerId)
    {
        if (HasBeenExtracted) return this;
        string runId = raidId != null && raidId.Length <= MaxRunIdLength ? raidId : string.Empty;
        return new(
            Origin,
            AcquisitionRunId,
            AcquiredByPlayerId,
            true,
            runId,
            NormalizePlayerId(extractorPlayerId));
    }

    /// <summary>Option A conversion for pre-v8 stackable entries.</summary>
    public static LootTraceability LegacyFromV7(string origin, string expeditionId)
    {
        string token = origin == null ? string.Empty : origin.Trim().ToLowerInvariant();
        if (token == ItemProvenance.WireDungeon &&
            !string.IsNullOrEmpty(expeditionId) &&
            expeditionId.Length <= MaxRunIdLength)
        {
            return new(ItemProvenance.WireDungeon, expeditionId, string.Empty, true, expeditionId, string.Empty);
        }

        return new(ItemProvenance.WireTown, string.Empty, string.Empty, true, string.Empty, string.Empty);
    }

    /// <summary>Option A conversion for pre-v8 gem instances.</summary>
    public static LootTraceability LegacyGem(string origin)
    {
        string token = origin == null ? string.Empty : origin.Trim().ToLowerInvariant();
        string normalizedOrigin = token == ItemProvenance.WireDungeon ? ItemProvenance.WireDungeon : ItemProvenance.WireTown;
        return new(normalizedOrigin, string.Empty, string.Empty, true, string.Empty, string.Empty);
    }

    /// <summary>Option A conversion for pre-v8 equipment instances.</summary>
    public static LootTraceability LegacyEquipment() =>
        new(ItemProvenance.WireTown, string.Empty, string.Empty, true, string.Empty, string.Empty);

    public string ToCompatOrigin() =>
        string.Equals(Origin, ItemProvenance.WireDungeon, StringComparison.Ordinal)
            ? ItemProvenance.DungeonToken
            : ItemProvenance.TownToken;

    public string ToCompatExpeditionId() =>
        string.Equals(Origin, ItemProvenance.WireDungeon, StringComparison.Ordinal)
            ? (!string.IsNullOrEmpty(FirstExtractionRunId) ? FirstExtractionRunId : AcquisitionRunId)
            : string.Empty;

    private static string NormalizePlayerId(string value) =>
        value != null && EquipmentInstance.IsValidId(value) ? value : string.Empty;

    public bool Equals(LootTraceability other) =>
        string.Equals(Origin, other.Origin, StringComparison.Ordinal) &&
        string.Equals(AcquisitionRunId, other.AcquisitionRunId, StringComparison.Ordinal) &&
        string.Equals(AcquiredByPlayerId, other.AcquiredByPlayerId, StringComparison.Ordinal) &&
        HasBeenExtracted == other.HasBeenExtracted &&
        string.Equals(FirstExtractionRunId, other.FirstExtractionRunId, StringComparison.Ordinal) &&
        string.Equals(FirstExtractedByPlayerId, other.FirstExtractedByPlayerId, StringComparison.Ordinal);

    public override bool Equals(object obj) => obj is LootTraceability other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = StringComparer.Ordinal.GetHashCode(Origin);
            hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(AcquisitionRunId);
            hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(AcquiredByPlayerId);
            hash = (hash * 397) ^ HasBeenExtracted.GetHashCode();
            hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(FirstExtractionRunId);
            hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(FirstExtractedByPlayerId);
            return hash;
        }
    }

    public static bool operator ==(LootTraceability left, LootTraceability right) => left.Equals(right);
    public static bool operator !=(LootTraceability left, LootTraceability right) => !left.Equals(right);
}
