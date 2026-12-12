using System;
using System.Collections.Generic;

/// <summary>
/// Captures complete Raid loot ownership split between Inventory and the nine Equipment slots (the Necklace included),
/// while exposing an aggregated snapshot to persistence and corpse flows.
/// </summary>
public sealed class PlayerExpeditionLootSnapshot
{
    private PlayerExpeditionLootSnapshot(
        IReadOnlyList<LootEntry> inventory,
        LootEntry? weaponSetAMainHand,
        LootEntry? weaponSetBMainHand,
        LootEntry? helmet,
        LootEntry? armor,
        LootEntry? gloves,
        LootEntry? boots,
        LootEntry? weaponSetAOffHand,
        LootEntry? weaponSetBOffHand,
        LootEntry? necklace,
        IReadOnlyList<LootEntry> combined,
        IReadOnlyList<RaidLootOriginEntry> inventoryOrigins,
        RaidLootOrigin? weaponSetAMainHandOrigin,
        RaidLootOrigin? weaponSetBMainHandOrigin,
        RaidLootOrigin? helmetOrigin,
        RaidLootOrigin? armorOrigin,
        RaidLootOrigin? glovesOrigin,
        RaidLootOrigin? bootsOrigin,
        RaidLootOrigin? weaponSetAOffHandOrigin,
        RaidLootOrigin? weaponSetBOffHandOrigin,
        RaidLootOrigin? necklaceOrigin,
        IReadOnlyList<RaidLootOriginEntry> combinedOrigins,
        IReadOnlyList<ExpeditionEquipmentUnit> equipmentUnits,
        IReadOnlyList<ExpeditionWeaponUnit> modifiedWeaponUnits,
        string corpseContainerError)
    {
        Inventory = inventory;
        WeaponSetAMainHand = weaponSetAMainHand;
        WeaponSetBMainHand = weaponSetBMainHand;
        Helmet = helmet;
        Armor = armor;
        Gloves = gloves;
        Boots = boots;
        WeaponSetAOffHand = weaponSetAOffHand;
        WeaponSetBOffHand = weaponSetBOffHand;
        Necklace = necklace;
        Combined = combined;
        InventoryOrigins = inventoryOrigins;
        WeaponSetAMainHandOrigin = weaponSetAMainHandOrigin;
        WeaponSetBMainHandOrigin = weaponSetBMainHandOrigin;
        HelmetOrigin = helmetOrigin;
        ArmorOrigin = armorOrigin;
        GlovesOrigin = glovesOrigin;
        BootsOrigin = bootsOrigin;
        WeaponSetAOffHandOrigin = weaponSetAOffHandOrigin;
        WeaponSetBOffHandOrigin = weaponSetBOffHandOrigin;
        NecklaceOrigin = necklaceOrigin;
        CombinedOrigins = combinedOrigins;
        EquipmentUnits = equipmentUnits;
        ModifiedWeaponUnits = modifiedWeaponUnits;
        _corpseContainerError = corpseContainerError;
    }

    private readonly string _corpseContainerError;

    public IReadOnlyList<LootEntry> Inventory { get; }
    public LootEntry? WeaponSetAMainHand { get; }
    public LootEntry? WeaponSetBMainHand { get; }
    public LootEntry? Helmet { get; }
    public LootEntry? Armor { get; }
    public LootEntry? Gloves { get; }
    public LootEntry? Boots { get; }
    public LootEntry? WeaponSetAOffHand { get; }
    public LootEntry? WeaponSetBOffHand { get; }
    public LootEntry? Necklace { get; }
    public IReadOnlyList<LootEntry> Combined { get; }
    public IReadOnlyList<RaidLootOriginEntry> InventoryOrigins { get; }
    public RaidLootOrigin? WeaponSetAMainHandOrigin { get; }
    public RaidLootOrigin? WeaponSetBMainHandOrigin { get; }
    public RaidLootOrigin? HelmetOrigin { get; }
    public RaidLootOrigin? ArmorOrigin { get; }
    public RaidLootOrigin? GlovesOrigin { get; }
    public RaidLootOrigin? BootsOrigin { get; }
    public RaidLootOrigin? WeaponSetAOffHandOrigin { get; }
    public RaidLootOrigin? WeaponSetBOffHandOrigin { get; }
    public RaidLootOrigin? NecklaceOrigin { get; }
    public IReadOnlyList<RaidLootOriginEntry> CombinedOrigins { get; }

    /// <summary>
    /// Every equipment unit with its two-word record, plain ones included (TASK-344 S13): the Inventory slots in address
    /// order first (at most 30), then the nine Equipment slots in slot order. Never an aggregate and never implied by an amount.
    /// </summary>
    public IReadOnlyList<ExpeditionEquipmentUnit> EquipmentUnits { get; }

    /// <summary>
    /// One-word weapon projection kept for the admission loadout matcher (T6a-4 moves it to <see cref="EquipmentUnits"/>): the
    /// weapon units that carry modifiers, Inventory slots first, then the four hands. A record the word cannot hold is absent
    /// here. The corpse container does not read it: it stores the records of <see cref="EquipmentUnits"/>.
    /// </summary>
    public IReadOnlyList<ExpeditionWeaponUnit> ModifiedWeaponUnits { get; }

    /// <summary>
    /// The corpse container stores every equipment unit with its two-word record since TASK-344 T6a-3. False, with the
    /// reason, only for a snapshot it still cannot represent (more units than container addresses, a unit whose template or
    /// origin does not fit a container unit): corpse generation then fails explicitly before anything is loaded or cleared
    /// instead of dropping a unit or its sockets (S8).
    /// </summary>
    public bool TryEnsureCorpseContainerCanCarry(out string error)
    {
        error = _corpseContainerError;
        return error == null;
    }

    public static bool TryCapture(
        PlayerLootReceiver lootReceiver,
        PlayerWeaponEquipmentNetworkController equipment,
        out PlayerExpeditionLootSnapshot snapshot,
        out string error)
    {
        snapshot = null;
        error = null;
        if (lootReceiver == null || equipment == null ||
            !lootReceiver.TryGetLootContent(out IReadOnlyList<LootEntry> inventory) ||
            !lootReceiver.TryGetRaidLootOriginEntries(out IReadOnlyList<RaidLootOriginEntry> inventoryOrigins))
        {
            error = "Inventory or equipment dependencies are unavailable.";
            return false;
        }

        LootEntry? weaponSetAMainHand = CaptureSlot(equipment, EquipmentSlot.WeaponSetAMainHand);
        LootEntry? weaponSetBMainHand = CaptureSlot(equipment, EquipmentSlot.WeaponSetBMainHand);
        LootEntry? helmet = CaptureSlot(equipment, EquipmentSlot.Helmet);
        LootEntry? armor = CaptureSlot(equipment, EquipmentSlot.Armor);
        LootEntry? gloves = CaptureSlot(equipment, EquipmentSlot.Gloves);
        LootEntry? boots = CaptureSlot(equipment, EquipmentSlot.Boots);
        LootEntry? weaponSetAOffHand = CaptureSlot(equipment, EquipmentSlot.WeaponSetAOffHand);
        LootEntry? weaponSetBOffHand = CaptureSlot(equipment, EquipmentSlot.WeaponSetBOffHand);
        LootEntry? necklace = CaptureSlot(equipment, EquipmentSlot.Necklace);
        RaidLootOrigin? weaponSetAMainHandOrigin = CaptureSlotOrigin(equipment, EquipmentSlot.WeaponSetAMainHand);
        RaidLootOrigin? weaponSetBMainHandOrigin = CaptureSlotOrigin(equipment, EquipmentSlot.WeaponSetBMainHand);
        RaidLootOrigin? helmetOrigin = CaptureSlotOrigin(equipment, EquipmentSlot.Helmet);
        RaidLootOrigin? armorOrigin = CaptureSlotOrigin(equipment, EquipmentSlot.Armor);
        RaidLootOrigin? glovesOrigin = CaptureSlotOrigin(equipment, EquipmentSlot.Gloves);
        RaidLootOrigin? bootsOrigin = CaptureSlotOrigin(equipment, EquipmentSlot.Boots);
        RaidLootOrigin? weaponSetAOffHandOrigin = CaptureSlotOrigin(equipment, EquipmentSlot.WeaponSetAOffHand);
        RaidLootOrigin? weaponSetBOffHandOrigin = CaptureSlotOrigin(equipment, EquipmentSlot.WeaponSetBOffHand);
        RaidLootOrigin? necklaceOrigin = CaptureSlotOrigin(equipment, EquipmentSlot.Necklace);

        var combined = new List<LootEntry>(inventory.Count + PlayerWeaponEquipmentNetworkController.AllSlots.Length);
        combined.AddRange(inventory);

        if (!TryMerge(combined, weaponSetAMainHand, out error) ||
            !TryMerge(combined, weaponSetBMainHand, out error) ||
            !TryMerge(combined, helmet, out error) ||
            !TryMerge(combined, armor, out error) ||
            !TryMerge(combined, gloves, out error) ||
            !TryMerge(combined, boots, out error) ||
            !TryMerge(combined, weaponSetAOffHand, out error) ||
            !TryMerge(combined, weaponSetBOffHand, out error) ||
            !TryMerge(combined, necklace, out error))
        {
            return false;
        }

        if (!TryValidateOriginTotals(inventory, inventoryOrigins, out error))
        {
            return false;
        }

        var combinedOrigins = new List<RaidLootOriginEntry>(
            inventoryOrigins.Count + PlayerWeaponEquipmentNetworkController.AllSlots.Length);
        combinedOrigins.AddRange(inventoryOrigins);
        if (!TryMergeOrigin(combinedOrigins, weaponSetAMainHand, weaponSetAMainHandOrigin, out error) ||
            !TryMergeOrigin(combinedOrigins, weaponSetBMainHand, weaponSetBMainHandOrigin, out error) ||
            !TryMergeOrigin(combinedOrigins, helmet, helmetOrigin, out error) ||
            !TryMergeOrigin(combinedOrigins, armor, armorOrigin, out error) ||
            !TryMergeOrigin(combinedOrigins, gloves, glovesOrigin, out error) ||
            !TryMergeOrigin(combinedOrigins, boots, bootsOrigin, out error) ||
            !TryMergeOrigin(combinedOrigins, weaponSetAOffHand, weaponSetAOffHandOrigin, out error) ||
            !TryMergeOrigin(combinedOrigins, weaponSetBOffHand, weaponSetBOffHandOrigin, out error) ||
            !TryMergeOrigin(combinedOrigins, necklace, necklaceOrigin, out error))
        {
            return false;
        }

        combinedOrigins.Sort((left, right) =>
        {
            if (!lootReceiver.TryGetCatalogIndex(left.LootId, out int leftIndex) ||
                !lootReceiver.TryGetCatalogIndex(right.LootId, out int rightIndex))
            {
                return string.CompareOrdinal(left.LootId.Value, right.LootId.Value);
            }

            int catalogOrder = leftIndex.CompareTo(rightIndex);
            return catalogOrder != 0 ? catalogOrder : left.Origin.CompareTo(right.Origin);
        });

        if (!TryCaptureEquipmentUnits(lootReceiver, equipment, out List<ExpeditionEquipmentUnit> equipmentUnits, out error))
        {
            return false;
        }

        List<ExpeditionWeaponUnit> modifiedUnits = ProjectWeaponUnits(equipmentUnits, lootReceiver.LootCatalog);
        string corpseContainerError = CheckCorpseContainerCanCarry(equipmentUnits, lootReceiver.LootCatalog);

        snapshot = new PlayerExpeditionLootSnapshot(
            inventory,
            weaponSetAMainHand,
            weaponSetBMainHand,
            helmet,
            armor,
            gloves,
            boots,
            weaponSetAOffHand,
            weaponSetBOffHand,
            necklace,
            combined.AsReadOnly(),
            inventoryOrigins,
            weaponSetAMainHandOrigin,
            weaponSetBMainHandOrigin,
            helmetOrigin,
            armorOrigin,
            glovesOrigin,
            bootsOrigin,
            weaponSetAOffHandOrigin,
            weaponSetBOffHandOrigin,
            necklaceOrigin,
            combinedOrigins.AsReadOnly(),
            equipmentUnits.AsReadOnly(),
            modifiedUnits.AsReadOnly(),
            corpseContainerError);
        return true;
    }

    public bool MatchesCurrent(
        PlayerLootReceiver lootReceiver,
        PlayerWeaponEquipmentNetworkController equipment,
        out string error)
    {
        if (!lootReceiver.TryMatchesExactRaidContent(Inventory, InventoryOrigins, out error))
        {
            return false;
        }

        if (!TryCaptureEquipmentUnits(lootReceiver, equipment, out List<ExpeditionEquipmentUnit> current, out error))
        {
            return false;
        }

        if (!ExpeditionEquipmentUnit.SequenceEquivalent(EquipmentUnits, current))
        {
            error = "Equipment unit records differ from the expected snapshot.";
            return false;
        }

        return equipment.TryMatchesExactEquipment(
                WeaponSetAMainHand, WeaponSetBMainHand, Helmet, Armor, Gloves, Boots,
                WeaponSetAOffHand, WeaponSetBOffHand, Necklace, out error) &&
            equipment.TryMatchesExactEquipmentOrigins(
                WeaponSetAMainHandOrigin, WeaponSetBMainHandOrigin, HelmetOrigin,
                ArmorOrigin, GlovesOrigin, BootsOrigin,
                WeaponSetAOffHandOrigin, WeaponSetBOffHandOrigin, NecklaceOrigin, out error);
    }

    public bool TryClearExact(
        PlayerLootReceiver lootReceiver,
        PlayerWeaponEquipmentNetworkController equipment,
        out string error)
    {
        if (!MatchesCurrent(lootReceiver, equipment, out error))
        {
            return false;
        }

        if (!lootReceiver.TryClearExactRaidContent(Inventory, InventoryOrigins, out error))
        {
            return false;
        }

        if (!equipment.TryClearExactEquipmentOrigins(
                WeaponSetAMainHandOrigin, WeaponSetBMainHandOrigin, HelmetOrigin,
                ArmorOrigin, GlovesOrigin, BootsOrigin,
                WeaponSetAOffHandOrigin, WeaponSetBOffHandOrigin, NecklaceOrigin, out error))
        {
            throw new InvalidOperationException(error ?? "Validated Equipment provenance could not be cleared.");
        }

        return equipment.TryClearExactEquipment(
            WeaponSetAMainHand, WeaponSetBMainHand, Helmet, Armor, Gloves, Boots,
            WeaponSetAOffHand, WeaponSetBOffHand, Necklace, out error);
    }

    private static bool TryCaptureEquipmentUnits(
        PlayerLootReceiver lootReceiver,
        PlayerWeaponEquipmentNetworkController equipment,
        out List<ExpeditionEquipmentUnit> units,
        out string error)
    {
        error = null;
        units = new List<ExpeditionEquipmentUnit>(PlayerLootReceiver.PhysicalSlotCount + EquipmentSlotRules.AllSlots.Length);
        LootDefinitionCatalog catalog = lootReceiver.LootCatalog;
        for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
        {
            if (!lootReceiver.TryGetInventorySlot(index, out LootInventorySlot slot) ||
                !lootReceiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record))
            {
                error = "Inventory slot unit records cannot be read.";
                return false;
            }

            if (slot.IsEmpty)
            {
                if (record.IsEmpty) continue;
                error = "An empty Inventory slot holds a unit record.";
                return false;
            }

            if (!slot.IsValid || catalog == null || !catalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition definition))
            {
                error = "Inventory slot does not resolve to a loot definition.";
                return false;
            }

            if (!EquipmentInstance.IsEquipment(definition))
            {
                if (record.IsEmpty) continue;
                error = "An Inventory unit record must belong to an equipment unit.";
                return false;
            }

            // Every equipment piece is one unit; a stack of equipment is not a valid expedition state.
            if (slot.Quantity != 1)
            {
                error = "Inventory equipment must be exactly one unit per slot.";
                return false;
            }

            units.Add(new ExpeditionEquipmentUnit(definition.LootId, slot.Origin, record));
        }

        EquipmentSlot[] slots = EquipmentSlotRules.AllSlots;
        for (int index = 0; index < slots.Length; index++)
        {
            EquipmentSlot equipmentSlot = slots[index];
            if (!equipment.TryGetSlotRecord(equipmentSlot, out EquipmentUnitNetworkData record))
            {
                error = "Equipment slot unit records cannot be read.";
                return false;
            }

            if (!equipment.TryGetSlotLoot(equipmentSlot, out LootEntry loot))
            {
                if (record.IsEmpty) continue;
                error = "An empty Equipment slot holds a unit record.";
                return false;
            }

            if (!equipment.TryGetSlotRaidOrigin(equipmentSlot, out RaidLootOrigin origin))
            {
                error = "An occupied Equipment slot must have Raid provenance.";
                return false;
            }

            units.Add(new ExpeditionEquipmentUnit(loot.LootId, origin, record, equipmentSlot));
        }

        return true;
    }

    /// <summary>The weapon units that carry a record the one-word weapon word can hold (what the loadout matcher compares).</summary>
    private static List<ExpeditionWeaponUnit> ProjectWeaponUnits(
        IReadOnlyList<ExpeditionEquipmentUnit> equipmentUnits, LootDefinitionCatalog catalog)
    {
        var weaponUnits = new List<ExpeditionWeaponUnit>();
        for (int index = 0; index < equipmentUnits.Count; index++)
        {
            ExpeditionEquipmentUnit unit = equipmentUnits[index];
            if (unit.Record.IsEmpty) continue;
            bool isWeapon = catalog != null && catalog.TryGet(unit.LootId.Value, out LootDefinition definition) &&
                definition.Category == LootCategory.Weapon;
            if (isWeapon && WeaponInstanceModifiersNetworkData.TryFromUnit(unit.Record, GemSocketPieceKind.Weapon,
                    out WeaponInstanceModifiersNetworkData word, out _))
                weaponUnits.Add(new ExpeditionWeaponUnit(unit.LootId, unit.Origin, word));
        }

        return weaponUnits;
    }

    /// <summary>
    /// The reason the corpse container cannot carry this snapshot, or null. Every unit must fit a container unit (a catalog
    /// index below 256 and an origin slot a unit can hold) and the container has addresses for 30 Inventory units plus the
    /// 9 Equipment slots (the Necklace included).
    /// </summary>
    private static string CheckCorpseContainerCanCarry(
        IReadOnlyList<ExpeditionEquipmentUnit> equipmentUnits, LootDefinitionCatalog catalog)
    {
        if (equipmentUnits.Count > NetworkLootContainer.MaxWeaponUnits)
            return $"The corpse container holds at most {NetworkLootContainer.MaxWeaponUnits} equipment units, not {equipmentUnits.Count}.";
        for (int index = 0; index < equipmentUnits.Count; index++)
        {
            ExpeditionEquipmentUnit unit = equipmentUnits[index];
            if (catalog == null || !catalog.TryGetIndex(unit.LootId, out int catalogIndex) ||
                !ContainerWeaponUnit.TryCreate(catalogIndex, unit.Origin, unit.Record, unit.EquippedSlot, out _))
                return $"The corpse container cannot carry the unit '{unit.LootId.Value}' (catalog index or origin out of range).";
        }

        return null;
    }

    private static LootEntry? CaptureSlot(
        PlayerWeaponEquipmentNetworkController equipment,
        EquipmentSlot slot) =>
        equipment.TryGetSlotLoot(slot, out LootEntry entry) ? entry : null;

    private static RaidLootOrigin? CaptureSlotOrigin(
        PlayerWeaponEquipmentNetworkController equipment,
        EquipmentSlot slot) =>
        equipment.TryGetSlotRaidOrigin(slot, out RaidLootOrigin origin) ? origin : null;

    private static bool TryMergeOrigin(
        List<RaidLootOriginEntry> combined,
        LootEntry? loot,
        RaidLootOrigin? origin,
        out string error)
    {
        error = null;
        if (!loot.HasValue)
        {
            return !origin.HasValue;
        }

        if (!origin.HasValue)
        {
            error = "Occupied Equipment slot has no Raid provenance.";
            return false;
        }

        for (int index = 0; index < combined.Count; index++)
        {
            RaidLootOriginEntry current = combined[index];
            if (current.LootId != loot.Value.LootId || current.Origin != origin.Value)
            {
                continue;
            }

            try
            {
                combined[index] = new RaidLootOriginEntry(
                    current.LootId,
                    current.Origin,
                    checked(current.Amount + loot.Value.Amount));
                return true;
            }
            catch (OverflowException)
            {
                error = "Combined expedition provenance amount overflowed.";
                return false;
            }
        }

        combined.Add(new RaidLootOriginEntry(loot.Value.LootId, origin.Value, loot.Value.Amount));
        return true;
    }

    internal static bool TryValidateOriginTotals(
        IReadOnlyList<LootEntry> loot,
        IReadOnlyList<RaidLootOriginEntry> origins,
        out string error)
    {
        error = null;
        if (loot == null || origins == null)
        {
            error = "Loot and Raid provenance snapshots are required.";
            return false;
        }

        var expected = new Dictionary<LootId, int>(loot.Count);
        for (int index = 0; index < loot.Count; index++)
        {
            LootEntry entry = loot[index];
            if (!entry.IsValid || expected.ContainsKey(entry.LootId))
            {
                error = "Loot snapshot contains an invalid or duplicate entry.";
                return false;
            }
            expected.Add(entry.LootId, entry.Amount);
        }

        var actual = new Dictionary<LootId, int>(loot.Count);
        var distinct = new HashSet<(LootId LootId, RaidLootOrigin Origin)>();
        try
        {
            for (int index = 0; index < origins.Count; index++)
            {
                RaidLootOriginEntry entry = origins[index];
                if (!entry.IsValid || !expected.ContainsKey(entry.LootId) ||
                    !distinct.Add((entry.LootId, entry.Origin)))
                {
                    error = "Raid provenance snapshot contains an invalid, duplicate, or unexpected bucket.";
                    return false;
                }

                actual.TryGetValue(entry.LootId, out int current);
                actual[entry.LootId] = checked(current + entry.Amount);
            }
        }
        catch (OverflowException)
        {
            error = "Raid provenance snapshot quantity overflowed.";
            return false;
        }

        if (actual.Count != expected.Count)
        {
            error = "Raid provenance does not cover every Loot entry.";
            return false;
        }

        foreach (KeyValuePair<LootId, int> expectedEntry in expected)
        {
            if (!actual.TryGetValue(expectedEntry.Key, out int actualAmount) ||
                actualAmount != expectedEntry.Value)
            {
                error = "Raid provenance quantities do not match Loot quantities.";
                return false;
            }
        }

        return true;
    }

    private static bool TryMerge(
        List<LootEntry> combined,
        LootEntry? incoming,
        out string error)
    {
        error = null;
        if (!incoming.HasValue)
        {
            return true;
        }

        for (int index = 0; index < combined.Count; index++)
        {
            if (combined[index].LootId != incoming.Value.LootId)
            {
                continue;
            }

            try
            {
                combined[index] = new LootEntry(
                    combined[index].LootId,
                    checked(combined[index].Amount + incoming.Value.Amount));
                return true;
            }
            catch (OverflowException)
            {
                error = "Combined expedition loot amount overflowed.";
                return false;
            }
        }

        combined.Add(incoming.Value);
        return true;
    }
}
