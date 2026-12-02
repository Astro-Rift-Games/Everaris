using System;
using Grimhold.Backend;

/// <summary>One admission projection for both ticket decoding and backend verification responses.</summary>
public static class RaidAdmissionSnapshotMapper
{
    /// <param name="catalog">When present, every modifier block is checked against its piece: only weapons carry weapon
    /// modifiers (and at most two sockets, the Raid cap until TASK-344 T6), only armor pieces carry an armor level, and a
    /// shield or any other item carries no modifiers. Without it, only what the slot itself tells is checked.</param>
    public static bool TryProject(in AuthoritativeRaidAdmissionSnapshotDto snapshot,
        out CharacterAttributeState attributes, out PreparedAbilityLoadout abilities,
        out LootEntry[] items, out PreparedEquipmentLoadout equipment, LootDefinitionCatalog catalog = null)
    {
        attributes = default; abilities = default; items = Array.Empty<LootEntry>(); equipment = default;
        var state = snapshot.characterAttributes;
        if (!CharacterAttributeState.TryCreate(state.vitality, state.resistance, state.strength, state.dexterity,
            state.intelligence, state.luck, state.availablePoints, out attributes)) return false;
        AbilityId first = default, second = default;
        if (!string.IsNullOrEmpty(snapshot.preparedAbilities.slot1) && !AbilityId.TryCreate(snapshot.preparedAbilities.slot1, out first) ||
            !string.IsNullOrEmpty(snapshot.preparedAbilities.slot2) && !AbilityId.TryCreate(snapshot.preparedAbilities.slot2, out second)) return false;
        abilities = new PreparedAbilityLoadout(first, second);
        if (!PreparedAbilityLoadout.TryValidateTransportShape(abilities, out _)) return false;
        var source = snapshot.items ?? Array.Empty<LootEntryDto>();
        if (source.Length > RaidLoadoutRules.MaximumEntries) return false;
        items = new LootEntry[source.Length];
        for (int index = 0; index < source.Length; index++)
        {
            if (!TryProjectWeaponModifiers(source[index].modifiers, Definition(catalog, source[index].lootId), null, out var modifiers)) return false;
            items[index] = new LootEntry(new LootId(source[index].lootId), source[index].amount, modifiers);
            if (!items[index].IsValid) return false;
        }
        foreach (var slot in EquipmentSlotRules.AllSlots)
        {
            string id = snapshot.preparedEquipment.Definitions.Get(slot);
            if (string.IsNullOrEmpty(id)) continue;
            WeaponInstanceModifiers? modifiers = null;
            bool isUnit = snapshot.preparedEquipment.Units != null && snapshot.preparedEquipment.Units.ContainsKey(slot);
            if (isUnit && !TryProjectWeaponModifiers(snapshot.preparedEquipment.Units[slot], Definition(catalog, id), slot, out modifiers)) return false;
            equipment = equipment.With(slot, new LootId(id), isUnit ? new EquipmentInstance(null, modifiers) : null);
        }
        return true;
    }

    private static LootDefinition Definition(LootDefinitionCatalog catalog, string lootId) =>
        catalog != null && !string.IsNullOrEmpty(lootId) && catalog.TryGet(lootId, out LootDefinition definition) ? definition : null;

    private static bool IsArmorSlot(EquipmentSlot slot) =>
        slot == EquipmentSlot.Helmet || slot == EquipmentSlot.Armor || slot == EquipmentSlot.Gloves || slot == EquipmentSlot.Boots;

    // Armor upgrade levels are validated but not carried into the Raid yet (TASK-303 L6 follow-up). Gem sockets on armor pieces
    // and shields, and more than two weapon sockets, are not carried either (TASK-344 T6): they are rejected, never dropped.
    private static bool TryProjectWeaponModifiers(WeaponInstanceModifiersData data, LootDefinition definition, EquipmentSlot? slot,
        out WeaponInstanceModifiers? modifiers)
    {
        modifiers = null;
        if (data == null) return true;
        bool weapon = definition != null && definition.Category == LootCategory.Weapon;
        bool armor = definition != null ? EquipmentInstance.IsArmorPiece(definition) : slot.HasValue && IsArmorSlot(slot.Value);
        // A known shield, resource or other non-weapon, non-armor entry carries no modifiers at all.
        if (definition != null && !weapon && !armor) return false;
        // An armor piece carries the armor shape only and a weapon never does, so a weapon-shaped socket block is not read as armor's.
        if (weapon && data.IsArmorShape || armor && !data.IsArmorShape) return false;
        if (data.IsArmorShape) return data.TryToArmorLevel(out _, out _);
        if (!data.TryToTransportModifiers(out var parsed, out _)) return false;
        modifiers = parsed;
        return true;
    }
}
