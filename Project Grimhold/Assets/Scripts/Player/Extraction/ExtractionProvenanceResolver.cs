using System;
using System.Collections.Generic;

/// <summary>
/// Maps the Raid loot origin of an extracting participant to the persistent provenance of each unit (FIX-104).
/// Pure and deterministic: State Authority publishes the result with it and Input Authority commits the same split locally.
///
/// Raid <c>Dungeon</c> units are Dungeon of the current expedition. The participant's own carried units (<c>Player(self)</c>) keep the
/// provenance they were admitted with; when fewer survive than were admitted the survivors take the Town key first and then the
/// oldest Dungeon keys (admission order), so an ambiguity always resolves toward the non-eligible side. Units received from another
/// participant (<c>Player(other)</c>, Duo transfers) and every unit that cannot be proven are Town. The backend reconciles the
/// published split against the admitted reservation again, so nothing here can upgrade a unit it did not admit.
/// </summary>
internal static class ExtractionProvenanceResolver
{
    /// <summary>
    /// Splits <paramref name="total"/> units of one loot id into provenance stacks that add up to exactly <paramref name="total"/>.
    /// <paramref name="origins"/> is the participant's Raid origin snapshot (null when it cannot be resolved: everything is Town) and
    /// <paramref name="admitted"/> the provenance the carried units were admitted with (null or empty: carried units are Town).
    /// </summary>
    internal static List<ProvenanceStack> ResolveStacks(
        LootId lootId,
        int total,
        IReadOnlyList<RaidLootOriginEntry> origins,
        RaidParticipantId self,
        IReadOnlyList<AdmittedProvenanceEntry> admitted,
        string currentExpeditionId)
    {
        var stacks = new List<ProvenanceStack>(3);
        if (total <= 0) return stacks;

        long dungeon = 0, own = 0;
        if (origins != null)
        {
            for (int i = 0; i < origins.Count; i++)
            {
                RaidLootOriginEntry entry = origins[i];
                if (entry.LootId != lootId || entry.Amount <= 0) continue;
                if (entry.Origin.IsDungeon) dungeon += entry.Amount;
                else if (entry.Origin.IsPlayer && entry.Origin.PlayerParticipantId == self) own += entry.Amount;
            }
        }

        int dungeonUnits = (int)Math.Min(dungeon, total);
        int ownUnits = (int)Math.Min(own, total - dungeonUnits);
        int townUnits = total - dungeonUnits - ownUnits;

        // Carried-in units: survivors take the Town key first, then the oldest Dungeon keys. Any excess is Town.
        int survivors = ownUnits;
        int admittedTotal = 0, admittedTown = 0;
        if (admitted != null)
        {
            for (int i = 0; i < admitted.Count; i++)
            {
                if (admitted[i].LootId != lootId || !admitted[i].IsValid) continue;
                admittedTotal += admitted[i].Amount;
                if (!admitted[i].IsDungeon) admittedTown += admitted[i].Amount;
            }
        }

        survivors = Math.Min(survivors, admittedTotal);
        townUnits += ownUnits - survivors;
        int fromTown = Math.Min(survivors, admittedTown);
        townUnits += fromTown;
        int remaining = survivors - fromTown;

        if (townUnits > 0) stacks.Add(new ProvenanceStack(ItemProvenance.TownToken, string.Empty, townUnits));
        if (remaining > 0 && admitted != null)
        {
            for (int i = 0; i < admitted.Count && remaining > 0; i++)
            {
                if (admitted[i].LootId != lootId || !admitted[i].IsValid || !admitted[i].IsDungeon) continue;
                int take = Math.Min(remaining, admitted[i].Amount);
                AddOrMerge(stacks, ItemProvenance.DungeonToken, admitted[i].ExpeditionId, take);
                remaining -= take;
            }
        }

        if (dungeonUnits > 0)
            AddOrMerge(stacks, ItemProvenance.DungeonToken, currentExpeditionId ?? string.Empty, dungeonUnits);
        return stacks;
    }

    /// <summary>
    /// The Dungeon units a participant still carries, assigned with the same rule as <see cref="ResolveStacks"/> (Town first), and the
    /// most any single carried expedition accounts for. Allocation free: it feeds the live mission counters on every inventory change.
    /// </summary>
    internal static void CountCarriedDungeon(
        IReadOnlyList<AdmittedProvenanceEntry> admitted,
        LootId lootId,
        int selfUnits,
        out int dungeonUnits,
        out int bestSingleExpedition)
    {
        dungeonUnits = 0;
        bestSingleExpedition = 0;
        if (admitted == null || selfUnits <= 0) return;

        int admittedTown = 0;
        for (int i = 0; i < admitted.Count; i++)
        {
            if (admitted[i].LootId == lootId && admitted[i].IsValid && !admitted[i].IsDungeon) admittedTown += admitted[i].Amount;
        }

        int remaining = selfUnits - Math.Min(selfUnits, admittedTown);
        for (int i = 0; i < admitted.Count && remaining > 0; i++)
        {
            if (admitted[i].LootId != lootId || !admitted[i].IsValid || !admitted[i].IsDungeon) continue;
            int take = Math.Min(remaining, admitted[i].Amount);
            remaining -= take;
            dungeonUnits += take;
            if (take > bestSingleExpedition) bestSingleExpedition = take;
        }
    }

    /// <summary>
    /// Resolves every non-equipment aggregate of an extraction (parallel to <paramref name="catalogIndices"/>). Returns null when the
    /// catalog is unavailable; the caller then labels nothing Dungeon.
    /// </summary>
    internal static ProvenanceStack[][] ResolveAggregates(
        LootDefinitionCatalog catalog,
        int[] catalogIndices,
        int[] totalAmounts,
        IReadOnlyList<RaidLootOriginEntry> origins,
        RaidParticipantId self,
        IReadOnlyList<AdmittedProvenanceEntry> admitted,
        string currentExpeditionId)
    {
        if (catalog == null || catalogIndices == null || totalAmounts == null || catalogIndices.Length != totalAmounts.Length)
            return null;

        var result = new ProvenanceStack[catalogIndices.Length][];
        for (int i = 0; i < catalogIndices.Length; i++)
        {
            if (!catalog.TryGetByIndex(catalogIndices[i], out LootDefinition definition) || definition == null) return null;
            result[i] = ResolveStacks(definition.LootId, totalAmounts[i], origins, self, admitted, currentExpeditionId).ToArray();
        }

        return result;
    }

    private static void AddOrMerge(List<ProvenanceStack> stacks, string origin, string expeditionId, int amount)
    {
        for (int i = 0; i < stacks.Count; i++)
        {
            if (!string.Equals(stacks[i].Origin, origin, StringComparison.Ordinal) ||
                !string.Equals(stacks[i].ExpeditionId, expeditionId, StringComparison.Ordinal)) continue;
            stacks[i] = new ProvenanceStack(origin, expeditionId, stacks[i].Amount + amount);
            return;
        }

        stacks.Add(new ProvenanceStack(origin, expeditionId, amount));
    }
}
