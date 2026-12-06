using System;

/// <summary>
/// What the merchant preview predicts an NPC pays for the unit of inventory the sale will send (TASK-350, S4/S5): a loose gem by its
/// table value with the secondary effect of its instance, a piece by the total ObjectValue of its Town instance (installed gems
/// included), anything else by the template sell value. The weekly demand bonus (+20%) applies over that listed value, like the
/// server. This is a prediction: the
/// applied result is always the server's.
/// </summary>
public static class MerchantSalePricing
{
    /// <summary>The entry a sale of <paramref name="lootId"/> will send: the lowest slot, like the remote service resolves it.</summary>
    public static bool TryFindSaleEntry(System.Collections.Generic.IReadOnlyList<LootEntry> inventory, LootId lootId, out StashItem entry)
    {
        entry = default;
        if (inventory is not TownInventoryProjection town) return false;
        int index = ProfileInventoryRules.FindIndex(town.PhysicalItems, lootId);
        if (index < 0) return false;
        entry = town.PhysicalItems[index];
        return true;
    }

    public static int UnitSellValue(LootDefinition definition, in StashItem entry, bool isDemand)
    {
        // The server (unitSaleValue) pays the weekly demand bonus over the LISTED sale value of each kind of item, not over the
        // ObjectValue: they differ for the two gem materials (Rune Fragment 12 and 15, Attunement Gem 75 and 100).
        int listed = ListedSellValue(definition, entry);
        return isDemand ? (int)Math.Floor(listed * 1.2f) : listed;
    }

    private static int ListedSellValue(LootDefinition definition, in StashItem entry)
    {
        if (entry.LootId.IsValid && GemEconomyRules.TryGetSellValue(entry.LootId.Value, entry.GemInstance, out int gemValue))
            return gemValue;

        if (entry.Instance != null && EquipmentInstance.IsEquipment(definition))
            return NpcUpgradeRules.GetObjectValue(NpcUpgradeSubject.From(definition, entry.Instance,
                ApplicationStashServiceBootstrapper.GemSocketsSchemaVersion));

        return definition.SellValuePerUnit;
    }

    /// <summary>The previous formula, for an item whose instance is unknown to the caller.</summary>
    public static int UnitSellValue(LootDefinition definition, bool isDemand) =>
        UnitSellValue(definition, new StashItem(new LootId(definition.Id), 1), isDemand);
}
