using System;
using Grimhold.Backend;

/// <summary>One admission projection for both ticket decoding and backend verification responses.</summary>
public static class RaidAdmissionSnapshotMapper
{
    /// <param name="catalog">When present, every modifier block is checked against its piece: only weapons carry weapon
    /// scaling, only armor pieces carry an armor level, a shield carries sockets only, and any other item carries no
    /// modifiers. Without it, only what the slot itself tells is checked and the kind binds later (<see cref="LootEntry.TryToUnitRecord"/>).</param>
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
            if (!TryProjectUnit(source[index].modifiers, Definition(catalog, source[index].lootId), null, catalog,
                out var modifiers, out var sockets, out int level, out EquipmentImbue imbue, out GemSocketPieceKind? shape)) return false;
            items[index] = new LootEntry(new LootId(source[index].lootId), source[index].amount, modifiers,
                gemSockets: sockets, armorUpgradeLevel: level, imbue: imbue, pieceKind: shape);
            if (!items[index].IsValid) return false;
        }
        foreach (var slot in EquipmentSlotRules.AllSlots)
        {
            string id = snapshot.preparedEquipment.Definitions.Get(slot);
            if (string.IsNullOrEmpty(id)) continue;
            WeaponInstanceModifiers? modifiers = null;
            GemSocketSet sockets = default;
            int level = 0;
            EquipmentImbue imbue = default;
            GemSocketPieceKind? shape = null;
            bool isUnit = snapshot.preparedEquipment.Units != null && snapshot.preparedEquipment.Units.ContainsKey(slot);
            if (isUnit && !TryProjectUnit(snapshot.preparedEquipment.Units[slot], Definition(catalog, id), slot, catalog,
                out modifiers, out sockets, out level, out imbue, out shape)) return false;
            // An imbued piece without sockets names its piece kind (the constructor needs it); sockets and modifiers already carry it.
            equipment = equipment.With(slot, new LootId(id), isUnit
                ? new EquipmentInstance(null, modifiers, level, sockets, imbue, shape)
                : null);
        }
        return true;
    }

    /// <summary>
    /// The provenance each carried stackable was admitted with (schema 7). Entries without provenance fields (equipment, older
    /// snapshots) produce nothing, and a provenance that is not a complete dungeon one is Town, so the result can never grant eligibility.
    /// </summary>
    public static AdmittedProvenanceEntry[] ProjectCarriedProvenance(in AuthoritativeRaidAdmissionSnapshotDto snapshot)
    {
        LootEntryDto[] source = snapshot.items;
        if (source == null || source.Length == 0) return Array.Empty<AdmittedProvenanceEntry>();
        var entries = new System.Collections.Generic.List<AdmittedProvenanceEntry>(source.Length);
        for (int index = 0; index < source.Length; index++)
        {
            LootEntryDto item = source[index];
            if (string.IsNullOrEmpty(item.lootId) || item.amount <= 0 || (item.origin == null && item.expeditionId == null)) continue;
            ItemProvenance.FromWire(item.origin, item.expeditionId, out string origin, out string expeditionId);
            entries.Add(new AdmittedProvenanceEntry(new LootId(item.lootId), origin, expeditionId, item.amount));
        }

        return entries.ToArray();
    }

    private static LootDefinition Definition(LootDefinitionCatalog catalog, string lootId) =>
        catalog != null && !string.IsNullOrEmpty(lootId) && catalog.TryGet(lootId, out LootDefinition definition) ? definition : null;

    private static bool IsArmorSlot(EquipmentSlot slot) =>
        slot == EquipmentSlot.Helmet || slot == EquipmentSlot.Armor || slot == EquipmentSlot.Gloves || slot == EquipmentSlot.Boots;

    // The ticket carries every socket, the armor upgrade level and the elemental imbuing of a unit (TASK-344 T6a-4, TASK-348 T3).
    // Without a catalog the piece kind is unknown: a shield stays weapon-shaped modifiers and armor a Chest-sized set, and
    // LootEntry.TryToUnitRecord binds the kind and its maximum at the first catalog-aware step. An imbued piece without sockets
    // reports its wire shape (pieceShape: Shield for { imbue }, Chest for the armor shape), which that bind checks against the
    // template. Whatever cannot be represented is rejected, never dropped.
    private static bool TryProjectUnit(WeaponInstanceModifiersData data, LootDefinition definition, EquipmentSlot? slot,
        LootDefinitionCatalog catalog, out WeaponInstanceModifiers? modifiers, out GemSocketSet sockets, out int level,
        out EquipmentImbue imbue, out GemSocketPieceKind? pieceShape)
    {
        modifiers = null;
        sockets = default;
        level = 0;
        imbue = default;
        pieceShape = null;
        if (data == null) return true;
        bool weapon = definition != null && definition.Category == LootCategory.Weapon;
        bool shield = definition != null && definition.Category == LootCategory.Shield;
        bool armor = definition != null ? EquipmentInstance.IsArmorPiece(definition) : slot.HasValue && IsArmorSlot(slot.Value);
        bool necklace = definition != null ? definition.Category == LootCategory.Necklace : slot == EquipmentSlot.Necklace;
        // A known resource or any other non-equipment entry carries no modifiers at all.
        if (definition != null && !weapon && !armor && !shield && !necklace) return false;
        // A necklace (known by its template or by its slot) carries sockets and its imbuing only, bound to its own kind and its
        // one-socket maximum: never a Chest-shaped set, an armor level or scaling. Without sockets an imbued necklace is { imbue } alone.
        // A backpack necklace parsed without a catalog arrives shield-shaped or weapon-shaped and is bound by LootEntry.TryToUnitRecord.
        if (necklace)
        {
            if (!data.TryToNecklaceSockets(catalog, false, out sockets, out imbue, out _, allowImbue: true)) return false;
            if (imbue.IsPresent && sockets.Count == 0) pieceShape = GemSocketPieceKind.Necklace;
            return true;
        }
        // An armor piece carries the armor shape only and a weapon or shield never does.
        if ((weapon || shield) && data.IsArmorShape || armor && !data.IsArmorShape) return false;
        if (data.IsArmorShape)
        {
            GemSocketPieceKind kind = GemSocketPieceKind.Chest;
            if (definition != null) GemSocketRules.TryGetPieceKind(definition.Category, out kind);
            if (!data.TryToArmorShape(kind, catalog, requireGemIdentity: false, out level, out sockets, out imbue, out _, allowImbue: true))
                return false;
            if (imbue.IsPresent && sockets.Count == 0) pieceShape = GemSocketPieceKind.Chest;
            return true;
        }
        if (shield || definition == null && data.IsShieldImbueShape && !(slot.HasValue && IsArmorSlot(slot.Value)))
        {
            if (!data.TryToShieldSockets(catalog, false, out sockets, out imbue, out _, allowImbue: true)) return false;
            if (imbue.IsPresent && sockets.Count == 0) pieceShape = GemSocketPieceKind.Shield;
            return true;
        }
        if (!data.TryToTransportModifiers(out var parsed, out _, extendedSockets: true, allowImbue: true)) return false;
        if (parsed.HasImbue && definition != null && !GemImbuingRules.IsEligible(definition)) return false;
        modifiers = parsed;
        return true;
    }
}
