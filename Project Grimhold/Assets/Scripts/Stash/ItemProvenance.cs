using System;

/// <summary>
/// Single owner of loot provenance tokens and their mapping (Sprint 21 FIX-104, inventory schema 7). The backend persists
/// <c>origin</c> (<c>town</c> | <c>dungeon</c>) and <c>expeditionId</c> on stackables; Unity keeps the local tokens
/// <see cref="TownToken"/> and <see cref="DungeonToken"/>. The mapping is normalized once at the boundary (hydration, extraction
/// commit) and every comparison afterwards is exact. Reading is fail closed: anything that is not a complete Dungeon provenance
/// is Town, so a missing, unknown or incomplete provenance can never make a unit eligible.
/// </summary>
public static class ItemProvenance
{
    public const string DungeonToken = "Dungeon";
    public const string TownToken = "Town";
    public const string WireDungeon = "dungeon";
    public const string WireTown = "town";
    public const int MaxExpeditionIdLength = 64;

    /// <summary>First backend inventory schema (and protocol) whose stackables carry provenance.</summary>
    public const int SchemaVersion = 7;

    /// <summary>First backend inventory schema carrying per-unit loot traceability and stackable FIFO lots (US-102).</summary>
    public const int TraceabilitySchemaVersion = 8;

    /// <summary>Exact comparison: the only eligible local origin is the canonical Dungeon token.</summary>
    public static bool IsDungeon(string origin) => string.Equals(origin, DungeonToken, StringComparison.Ordinal);

    /// <summary>Merge key of a stack: Dungeon units merge per expedition, every other unit is Town.</summary>
    public static string KeyOf(string origin, string expeditionId) =>
        IsDungeon(origin) ? DungeonToken + "|" + (expeditionId ?? string.Empty) : TownToken + "|";

    public static bool SameProvenance(in StashItem a, in StashItem b) =>
        string.Equals(KeyOf(a.Origin, a.ExpeditionId), KeyOf(b.Origin, b.ExpeditionId), StringComparison.Ordinal);

    /// <summary>Maps a wire provenance to the local tokens; anything but a complete dungeon provenance is Town.</summary>
    public static void FromWire(string origin, string expeditionId, out string localOrigin, out string localExpeditionId)
    {
        string token = origin == null ? string.Empty : origin.Trim().ToLowerInvariant();
        if (token == WireDungeon && !string.IsNullOrEmpty(expeditionId) && expeditionId.Length <= MaxExpeditionIdLength)
        {
            localOrigin = DungeonToken;
            localExpeditionId = expeditionId;
            return;
        }

        localOrigin = TownToken;
        localExpeditionId = string.Empty;
    }

    /// <summary>Maps local tokens to the wire provenance; Dungeon keeps its (possibly empty) expedition, everything else is town.</summary>
    public static void ToWire(string origin, string expeditionId, out string wireOrigin, out string wireExpeditionId)
    {
        if (IsDungeon(origin))
        {
            wireOrigin = WireDungeon;
            wireExpeditionId = expeditionId ?? string.Empty;
            return;
        }

        wireOrigin = WireTown;
        wireExpeditionId = string.Empty;
    }
}
