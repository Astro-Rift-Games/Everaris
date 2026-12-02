using System;
using System.Collections.Generic;

/// <summary>
/// Pure, deterministic conversion between a <see cref="RaidResultsLootSummary"/> and the
/// key / amount arrays replicated on the participant.
/// </summary>
/// <remarks>
/// The Results grid lists equipment piece by piece (TASK-344 S13), so one catalog index can appear several times. The key of
/// an entry is <c>(unitOrdinal &lt;&lt; 8) | catalogIndex</c>: the ordinal is 0 for every entry that is alone for its
/// template, and 0, 1, 2, ... for the pieces of a template that repeats. A repeated template is made of single units only
/// (amount 1); a repeated stack stays a duplicate, as before. The carrier is the same
/// <c>NetworkDictionary&lt;int, int&gt;</c> of at most <see cref="RaidResultsLootSummaryBuilder.MaximumEntries"/> entries.
/// </remarks>
public static class RaidResultsLootWire
{
    /// <summary>Bits of the key that hold the catalog index; the unit ordinal sits above them.</summary>
    public const int CatalogIndexBits = 8;

    private const int CatalogIndexMask = (1 << CatalogIndexBits) - 1;

    public delegate bool TryGetCatalogIndex(LootId lootId, out int index);
    public delegate bool TryGetLootId(int index, out LootId lootId);

    public static bool TryEncode(
        RaidResultsLootSummary summary,
        TryGetCatalogIndex tryGetIndex,
        int maximumEntries,
        int maximumCatalogEntries,
        out int[] keys,
        out int[] amounts,
        out string error)
    {
        keys = null;
        amounts = null;
        error = null;
        if (summary == null || summary.Kind == RaidResultsLootKind.None || tryGetIndex == null ||
            summary.TotalValue < 0)
        {
            error = "Results loot summary is missing, empty-kind or has a negative value.";
            return false;
        }

        if (summary.Entries.Count > maximumEntries)
        {
            error = "Results loot summary exceeds the replicated capacity.";
            return false;
        }

        var ordered = new List<(int Key, int Amount)>(summary.Entries.Count);
        var unitsOfIndex = new Dictionary<int, int>();
        var stackIndices = new HashSet<int>();
        for (int i = 0; i < summary.Entries.Count; i++)
        {
            RaidResultsLootEntry entry = summary.Entries[i];
            if (!entry.IsValid ||
                !tryGetIndex(entry.LootId, out int index) ||
                index < 0 || index >= maximumCatalogEntries || index > CatalogIndexMask)
            {
                error = "Results loot summary contains an invalid or unknown entry.";
                return false;
            }

            unitsOfIndex.TryGetValue(index, out int ordinal);
            unitsOfIndex[index] = ordinal + 1;
            if (entry.Amount != 1)
            {
                stackIndices.Add(index);
            }

            ordered.Add(((ordinal << CatalogIndexBits) | index, entry.Amount));
        }

        // Only single units repeat: a template that appears more than once cannot hold a stack.
        foreach (KeyValuePair<int, int> units in unitsOfIndex)
        {
            if (units.Value > 1 && stackIndices.Contains(units.Key))
            {
                error = "Results loot summary contains a duplicate entry.";
                return false;
            }
        }

        ordered.Sort((left, right) => left.Key.CompareTo(right.Key));
        keys = new int[ordered.Count];
        amounts = new int[ordered.Count];
        for (int i = 0; i < ordered.Count; i++)
        {
            keys[i] = ordered[i].Key;
            amounts[i] = ordered[i].Amount;
        }

        return true;
    }

    public static bool TryDecode(
        RaidResultsLootKind kind,
        long totalValue,
        IReadOnlyList<int> keys,
        IReadOnlyList<int> amounts,
        TryGetLootId tryGetLootId,
        out RaidResultsLootSummary summary)
    {
        summary = null;
        if (kind == RaidResultsLootKind.None || totalValue < 0 || keys == null ||
            amounts == null || keys.Count != amounts.Count || tryGetLootId == null)
        {
            return false;
        }

        // Group by catalog index, then by unit ordinal, so the pieces of one template are listed together
        // whatever order the replicated dictionary enumerates them in.
        var decoded = new List<(int Index, int Ordinal, LootId LootId, int Amount)>(keys.Count);
        var seenKeys = new HashSet<int>();
        for (int i = 0; i < keys.Count; i++)
        {
            int key = keys[i];
            if (key < 0 || amounts[i] <= 0 || !seenKeys.Add(key))
            {
                return false;
            }

            int index = key & CatalogIndexMask;
            if (!tryGetLootId(index, out LootId lootId) || !lootId.IsValid)
            {
                return false;
            }

            decoded.Add((index, key >> CatalogIndexBits, lootId, amounts[i]));
        }

        decoded.Sort((left, right) =>
        {
            int byIndex = left.Index.CompareTo(right.Index);
            return byIndex != 0 ? byIndex : left.Ordinal.CompareTo(right.Ordinal);
        });

        var entries = new RaidResultsLootEntry[decoded.Count];
        int run = 0;
        for (int i = 0; i < decoded.Count; i++)
        {
            // Ordinals of one template count 0, 1, 2, ... with no gap, and a template that repeats holds single units.
            run = i > 0 && decoded[i - 1].Index == decoded[i].Index ? run + 1 : 0;
            if (decoded[i].Ordinal != run ||
                (run > 0 && (decoded[i].Amount != 1 || decoded[i - 1].Amount != 1)))
            {
                return false;
            }

            entries[i] = new RaidResultsLootEntry(decoded[i].LootId, decoded[i].Amount);
        }

        summary = new RaidResultsLootSummary(kind, entries, totalValue);
        return true;
    }
}
