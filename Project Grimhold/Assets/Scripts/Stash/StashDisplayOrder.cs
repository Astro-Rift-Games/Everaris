using System;
using System.Collections.Generic;

/// <summary>Shared category/name comparer for explicit Sort intentions.</summary>
public static class StashDisplayOrder
{
    public static List<StashItem> SortedCopy(IReadOnlyList<StashItem> source, LootDefinitionCatalog catalog)
    {
        var copy = source == null ? new List<StashItem>() : new List<StashItem>(source);
        copy.Sort((left, right) => Compare(left, right, catalog));
        return copy;
    }

    public static int Compare(StashItem left, StashItem right, LootDefinitionCatalog catalog) =>
        CompareDefinitions(Resolve(left, catalog), left.LootId.Value, left.Slot,
            Resolve(right, catalog), right.LootId.Value, right.Slot);

    /// <summary>
    /// Shared category/name/id/slot comparator used by Town Stash/Loadout Sort and authoritative Raid Sort.
    /// </summary>
    public static int CompareDefinitions(
        LootDefinition leftDefinition, string leftId, int leftSlot,
        LootDefinition rightDefinition, string rightId, int rightSlot)
    {
        int order = Rank(leftDefinition).CompareTo(Rank(rightDefinition));
        if (order != 0) return order;
        order = StringComparer.OrdinalIgnoreCase.Compare(Name(leftId, leftDefinition), Name(rightId, rightDefinition));
        if (order != 0) return order;
        order = StringComparer.Ordinal.Compare(leftId ?? string.Empty, rightId ?? string.Empty);
        return order != 0 ? order : leftSlot.CompareTo(rightSlot);
    }

    private static LootDefinition Resolve(StashItem item, LootDefinitionCatalog catalog)
    {
        LootDefinition definition = null;
        if (catalog != null) catalog.TryGet(item.LootId.Value, out definition);
        return definition;
    }

    private static int Rank(LootDefinition definition)
    {
        // The necklace is equipment: it sorts right after the shield, closing the weapon and armor group. Its enum value (12) lies
        // outside the contiguous Resource..Shield range, so it is ranked explicitly rather than falling in with the unranked items.
        if (definition != null && definition.Category == LootCategory.Necklace) return (int)LootCategory.Shield + 1;
        int category = definition == null ? 0 : (int)definition.Category;
        return category >= (int)LootCategory.Resource && category <= (int)LootCategory.Shield
            ? category : int.MaxValue;
    }

    private static string Name(string id, LootDefinition definition) =>
        definition == null || string.IsNullOrWhiteSpace(definition.DisplayName)
            ? (id ?? string.Empty) : definition.DisplayName;
}
