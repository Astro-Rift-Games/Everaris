using System.Collections.Generic;

/// <summary>
/// Capacity projection of gem units (TASK-350): every gem is its own inventory entry, so N gems need N free slots, the same rule the
/// backend answers with INVENTORY_FULL. The units built here are placeholders to count slots in a preview or a local dry run; they are
/// never persisted, sent or shown: the identity of a real gem (id, Origin, secondary effect) is always the server's.
/// </summary>
public static class MerchantGemShopRules
{
    /// <summary>True for a gem of the 43-definition catalog (the unit that is never stacked).</summary>
    public static bool IsGem(LootId lootId) => lootId.IsValid && GemCatalogRules.TryGetEntry(lootId.Value, out _);

    /// <summary>Appends <paramref name="amount"/> one-slot placeholder units of the gem <paramref name="lootId"/>.</summary>
    public static void AddProjectedUnits(List<StashItem> target, LootId lootId, int amount)
    {
        for (int i = 0; i < amount; i++)
        {
            // A 24-hex id makes the unit a unique instance, which is what keeps it from stacking.
            GemInstance.TryCreate((target.Count + i + 1).ToString("x24"), GemOrigin.Town, GemType.None, out GemInstance unit, out _);
            target.Add(new StashItem(lootId, 1, -1, null, string.Empty, string.Empty, unit));
        }
    }
}
