using System;
using System.Collections.Generic;

/// <summary>
/// Pure projection of resolved Raid loot into the Results screen summary.
/// Extraction reuses the XP eligibility classification so the grid and its total value agree
/// with the Loot value that already feeds experience; Defeat and Abandon report everything carried.
/// Equipment is listed piece by piece (TASK-344 S13): every piece is its own entry of amount 1 and the same
/// <see cref="LootId"/> repeats, while every other loot keeps one entry per <see cref="LootId"/> with its amount.
/// </summary>
public static class RaidResultsLootSummaryBuilder
{
    /// <summary>
    /// Most entries a summary can hold: every entry is a non-equipment type or one equipment piece, and each occupies one of
    /// the 30 physical Raid inventory slots or one of the eight equipment slots. It is the capacity of the replicated
    /// <c>ResultsLootAmounts</c> dictionary and bounds the expansion of an equipment amount into pieces.
    /// </summary>
    public const int MaximumEntries = PlayerExtractionLootSaver.MaximumSnapshotEntries;

    public static bool TryBuildExtracted(
        RaidLootEligibilitySnapshot eligibility,
        IRaidLootValueSource valueSource,
        out RaidResultsLootSummary summary,
        out string error) =>
        TryBuildExtracted(eligibility, valueSource, static _ => false, out summary, out error);

    /// <param name="isEquipment">
    /// Tells whether a template is equipment: its eligible quantity of N is listed as N entries of amount 1 instead of one
    /// entry of amount N. The total Value is the same either way.
    /// </param>
    public static bool TryBuildExtracted(
        RaidLootEligibilitySnapshot eligibility,
        IRaidLootValueSource valueSource,
        Func<LootId, bool> isEquipment,
        out RaidResultsLootSummary summary,
        out string error)
    {
        summary = null;
        if (eligibility == null)
        {
            error = "Extracted loot eligibility is required.";
            return false;
        }

        if (isEquipment == null)
        {
            error = "An equipment rule is required.";
            return false;
        }

        var entries = new List<SourceEntry>(eligibility.Entries.Count);
        for (int index = 0; index < eligibility.Entries.Count; index++)
        {
            RaidLootEligibilityEntry entry = eligibility.Entries[index];
            if (!entry.IsValid)
            {
                error = "Extracted loot eligibility contains an invalid entry.";
                return false;
            }

            if (entry.EligibleAmount > 0)
            {
                entries.Add(new SourceEntry(entry.LootId, entry.EligibleAmount, isEquipment(entry.LootId)));
            }
        }

        return TryBuild(RaidResultsLootKind.Extracted, entries, valueSource, out summary, out error);
    }

    /// <summary>
    /// Lists everything carried, with no exclusion. Raid paths that must not report training weapons use
    /// the overload that takes an exclusion rule. Design only asks to show what was lost, never its Value, so this
    /// path has no Value dependency and a catalog gap can never hide a defeat's lost loot.
    /// </summary>
    public static bool TryBuildLost(
        IReadOnlyList<LootEntry> carriedLoot,
        out RaidResultsLootSummary summary,
        out string error) =>
        TryBuildLost(carriedLoot, static _ => false, out summary, out error);

    /// <summary>
    /// Lists the carried loot that the Results screen reports as lost, leaving out what
    /// <paramref name="isExcluded"/> selects (for example training weapons, which Doc 09 §15.2 returns
    /// to the Trainer instead of losing). The whole snapshot is still validated, and a snapshot that
    /// only carried excluded loot yields an empty Lost summary rather than an error. Only entries flagged as equipment
    /// units repeat a <see cref="LootId"/>; use the overload with an equipment rule to also list a stack of equipment
    /// as separate pieces.
    /// </summary>
    public static bool TryBuildLost(
        IReadOnlyList<LootEntry> carriedLoot,
        Func<LootId, bool> isExcluded,
        out RaidResultsLootSummary summary,
        out string error) =>
        TryBuildLost(carriedLoot, isExcluded, static _ => false, out summary, out error);

    /// <summary>
    /// As the overload with an exclusion, and every equipment piece is its own entry of amount 1 (TASK-344 S13): an entry
    /// flagged as an equipment unit, or an entry of a template that <paramref name="isEquipment"/> selects, is listed once per
    /// piece (an amount of N gives N entries) and may repeat its <see cref="LootId"/>; every other repeated
    /// <see cref="LootId"/> is still rejected. Exclusion applies per template, piece by piece.
    /// </summary>
    public static bool TryBuildLost(
        IReadOnlyList<LootEntry> carriedLoot,
        Func<LootId, bool> isExcluded,
        Func<LootId, bool> isEquipment,
        out RaidResultsLootSummary summary,
        out string error)
    {
        summary = null;
        error = null;
        if (isExcluded == null)
        {
            error = "A loot exclusion rule is required.";
            return false;
        }

        if (isEquipment == null)
        {
            error = "An equipment rule is required.";
            return false;
        }

        if (carriedLoot == null)
        {
            error = "Carried loot snapshot is required.";
            return false;
        }

        var seen = new HashSet<LootId>();
        var entries = new List<RaidResultsLootEntry>(carriedLoot.Count);
        for (int index = 0; index < carriedLoot.Count; index++)
        {
            LootEntry entry = carriedLoot[index];
            bool equipment = entry.IsValid && (entry.IsEquipmentUnit || isEquipment(entry.LootId));
            if (!entry.IsValid || (!equipment && !seen.Add(entry.LootId)))
            {
                error = "Carried loot snapshot contains an invalid or duplicate entry.";
                return false;
            }

            if (isExcluded(entry.LootId))
            {
                continue;
            }

            if (!equipment)
            {
                entries.Add(new RaidResultsLootEntry(entry.LootId, entry.Amount));
                continue;
            }

            if (entry.Amount > MaximumEntries - entries.Count)
            {
                error = "Results loot exceeds the entries the Raid can carry.";
                return false;
            }

            for (int piece = 0; piece < entry.Amount; piece++)
            {
                entries.Add(new RaidResultsLootEntry(entry.LootId, 1));
            }
        }

        summary = new RaidResultsLootSummary(RaidResultsLootKind.Lost, entries.ToArray(), 0);
        return true;
    }

    /// <summary>
    /// The equipment rule of a Raid snapshot: a template is equipment when the snapshot holds a unit of it or the loot
    /// catalog classifies it as equipment. Either source may be absent.
    /// </summary>
    public static Func<LootId, bool> CreateEquipmentPredicate(
        IReadOnlyList<ExpeditionEquipmentUnit> units,
        LootDefinitionCatalog catalog)
    {
        var templates = new HashSet<LootId>();
        if (units != null)
        {
            for (int index = 0; index < units.Count; index++)
            {
                templates.Add(units[index].LootId);
            }
        }

        return lootId =>
            templates.Contains(lootId) ||
            (catalog != null && catalog.TryGetIndex(lootId, out int catalogIndex) &&
             catalog.TryGetByIndex(catalogIndex, out LootDefinition definition) && EquipmentInstance.IsEquipment(definition));
    }

    private static bool TryBuild(
        RaidResultsLootKind kind,
        List<SourceEntry> source,
        IRaidLootValueSource valueSource,
        out RaidResultsLootSummary summary,
        out string error)
    {
        summary = null;
        error = null;
        if (valueSource == null)
        {
            error = "Loot value source is required.";
            return false;
        }

        var seen = new HashSet<LootId>();
        var entries = new List<RaidResultsLootEntry>(source.Count);
        long totalValue = 0;
        try
        {
            for (int index = 0; index < source.Count; index++)
            {
                SourceEntry item = source[index];
                if (!item.IsEquipment && !seen.Add(item.LootId))
                {
                    error = "Results loot contains a duplicate LootId.";
                    return false;
                }

                if (!valueSource.TryGetValuePerUnit(item.LootId, out long valuePerUnit) || valuePerUnit <= 0)
                {
                    error = $"Results loot has no valid Value for '{item.LootId.Value}'.";
                    return false;
                }

                totalValue = checked(totalValue + checked(valuePerUnit * item.Amount));
                if (!item.IsEquipment)
                {
                    entries.Add(new RaidResultsLootEntry(item.LootId, item.Amount));
                    continue;
                }

                if (item.Amount > MaximumEntries - entries.Count)
                {
                    error = "Results loot exceeds the entries the Raid can carry.";
                    return false;
                }

                for (int piece = 0; piece < item.Amount; piece++)
                {
                    entries.Add(new RaidResultsLootEntry(item.LootId, 1));
                }
            }
        }
        catch (OverflowException)
        {
            error = "Results loot value overflowed.";
            return false;
        }

        summary = new RaidResultsLootSummary(kind, entries.ToArray(), totalValue);
        return true;
    }

    private readonly struct SourceEntry
    {
        public SourceEntry(LootId lootId, int amount, bool isEquipment)
        {
            LootId = lootId;
            Amount = amount;
            IsEquipment = isEquipment;
        }

        public LootId LootId { get; }
        public int Amount { get; }
        public bool IsEquipment { get; }
    }
}
