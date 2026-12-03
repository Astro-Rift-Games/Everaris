using System.Collections.Generic;

/// <summary>
/// Compares admission units with replicated ownership without losing a socket or a level: every equipment unit and every
/// equipment slot is compared by its two-word record (ItemInstanceArchitecture section 6.4).
/// </summary>
public static class RaidAdmissionLoadoutMatcher
{
    public static bool Matches(RaidAdmissionData expected, PlayerExpeditionLootSnapshot actual,
        PlayerWeaponEquipmentNetworkController equipment, LootDefinitionCatalog catalog)
    {
        if (actual == null || equipment == null) return false;
        var slots = new LootEntry?[EquipmentSlotRules.AllSlots.Length];
        var records = new EquipmentUnitNetworkData[slots.Length];
        for (int index = 0; index < slots.Length; index++)
        {
            EquipmentSlot slot = EquipmentSlotRules.AllSlots[index];
            slots[index] = equipment.TryGetSlotLoot(slot, out LootEntry entry) ? entry : null;
            if (!equipment.TryGetSlotRecord(slot, out records[index])) return false;
        }
        return Matches(expected, actual.Combined, actual.EquipmentUnits, slots, records,
            equipment.ActiveWeaponSetSlot, catalog);
    }

    /// <summary>Detached confirmation interface; slot arrays follow EquipmentSlotRules.AllSlots order.</summary>
    public static bool Matches(RaidAdmissionData admitted, IReadOnlyList<LootEntry> combined,
        IReadOnlyList<ExpeditionEquipmentUnit> equipmentUnits, IReadOnlyList<LootEntry?> slots,
        IReadOnlyList<EquipmentUnitNetworkData> slotRecords, WeaponSetSlot activeSet,
        LootDefinitionCatalog catalog)
    {
        int slotCount = EquipmentSlotRules.AllSlots.Length;
        if (!admitted.TryNormalizeEquipmentUnits(catalog, out RaidAdmissionData expected, out _) || !expected.IsValid ||
            !RaidLoadoutRules.TryValidate(expected.ReservedLoadout, catalog, RaidLoadoutRules.MaximumEntries, out _) ||
            combined == null || equipmentUnits == null || slots == null || slots.Count != slotCount ||
            slotRecords == null || slotRecords.Count != slotCount || activeSet != expected.ActiveWeaponSet)
            return false;

        // The admission owns all units, including separately appended prepared instances. Runtime ownership keeps the
        // per-template counters as derived accounting, while every equipment unit is compared by its own record.
        var totals = new List<StashItem>();
        var expectedUnits = new List<ExpeditionEquipmentUnit>();
        var records = new EquipmentUnitNetworkData[expected.ReservedLoadout.Count];
        // Reserved ids may be legacy aliases (for example "healthpotion"); materialized ownership always
        // carries the catalog's canonical id, so both sides are compared by canonical identity.
        var canonicalIds = new LootId[expected.ReservedLoadout.Count];
        for (int index = 0; index < expected.ReservedLoadout.Count; index++)
        {
            LootEntry entry = expected.ReservedLoadout[index];
            if (!catalog.TryGet(entry.LootId.Value, out LootDefinition definition)) return false;
            canonicalIds[index] = definition.LootId;
            totals.Add(new StashItem(canonicalIds[index], entry.Amount, index));
            if (!EquipmentInstance.IsEquipment(definition)) continue;
            if (entry.Amount != 1 || !entry.TryToUnitRecord(definition, catalog, out records[index], out _)) return false;
            expectedUnits.Add(new ExpeditionEquipmentUnit(canonicalIds[index], RaidLootOrigin.Dungeon, records[index]));
        }
        if (!ProfileInventoryRules.TryAggregate(totals, out List<LootEntry> expectedTotals) ||
            expectedTotals.Count != combined.Count) return false;
        var remaining = new List<LootEntry>(combined);
        foreach (LootEntry entry in expectedTotals)
            if (!remaining.Remove(entry)) return false;

        var currentUnits = new List<ExpeditionEquipmentUnit>(equipmentUnits.Count);
        foreach (ExpeditionEquipmentUnit unit in equipmentUnits)
            currentUnits.Add(new ExpeditionEquipmentUnit(unit.LootId, RaidLootOrigin.Dungeon, unit.Record));
        if (!ExpeditionEquipmentUnit.SequenceEquivalent(expectedUnits, currentUnits)) return false;

        for (int index = 0; index < slotCount; index++)
        {
            int reference = expected.EntryIndicesPlusOne[index];
            if (reference == 0)
            {
                if (slots[index].HasValue || !slotRecords[index].IsEmpty) return false;
                continue;
            }
            if (!slots[index].HasValue || slots[index].Value.LootId != canonicalIds[reference - 1] ||
                slots[index].Value.Amount != 1 || !slotRecords[index].Equals(records[reference - 1]))
                return false;
        }
        return true;
    }
}
