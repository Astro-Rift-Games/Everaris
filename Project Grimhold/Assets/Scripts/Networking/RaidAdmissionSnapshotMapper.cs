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
            LootTraceability unitTrace = default;
            if (snapshot.preparedEquipment.Traceabilities != null &&
                snapshot.preparedEquipment.Traceabilities.TryGetValue(slot, out LootTraceabilityData traceData) &&
                traceData != null && !traceData.TryToTraceability(out unitTrace, out _))
            {
                return false;
            }

            LootTraceability[] gemTraces = null;
            if (snapshot.preparedEquipment.GemTraceabilities != null &&
                snapshot.preparedEquipment.GemTraceabilities.TryGetValue(slot, out LootTraceabilityData[] gemTraceDatas) &&
                gemTraceDatas != null && gemTraceDatas.Length > 0)
            {
                gemTraces = new LootTraceability[gemTraceDatas.Length];
                for (int g = 0; g < gemTraceDatas.Length; g++)
                {
                    if (gemTraceDatas[g] != null && !gemTraceDatas[g].TryToTraceability(out gemTraces[g], out _))
                        return false;
                }
            }

            // An imbued piece without sockets names its piece kind (the constructor needs it); sockets and modifiers already carry it.
            EquipmentInstance builtInstance = isUnit
                ? new EquipmentInstance(null, modifiers, level, sockets, imbue, shape, unitTrace)
                : (unitTrace.IsPresent || gemTraces != null
                    ? new EquipmentInstance(null, null, traceability: unitTrace)
                    : null);
            if (builtInstance != null && gemTraces != null)
            {
                builtInstance = builtInstance.WithGemTraceabilities(gemTraces);
            }

            equipment = equipment.With(slot, new LootId(id), builtInstance);
        }
        return true;
    }

    /// <summary>
    /// Extracts Schema 8 per-unit traceability from the verified admission snapshot (stackable lots, equipment/gem
    /// traceabilities, installed gem traceabilities, and prepared equipment slots), falling back to v7 provenance.
    /// </summary>
    public static AdmittedTraceabilityEntry[] ProjectCarriedTraceability(in AuthoritativeRaidAdmissionSnapshotDto snapshot)
    {
        var entries = new System.Collections.Generic.List<AdmittedTraceabilityEntry>();
        LootEntryDto[] source = snapshot.items;
        if (source != null)
        {
            for (int index = 0; index < source.Length; index++)
            {
                LootEntryDto item = source[index];
                if (string.IsNullOrEmpty(item.lootId) || item.amount <= 0) continue;
                var lootId = new LootId(item.lootId);

                if (item.lots != null && item.lots.Length > 0)
                {
                    var lots = new LootTraceabilityLot[item.lots.Length];
                    bool validLots = true;
                    for (int k = 0; k < item.lots.Length; k++)
                    {
                        if (item.lots[k] == null || !item.lots[k].TryToLot(out lots[k], out _))
                        {
                            validLots = false;
                            break;
                        }
                    }

                    if (validLots)
                    {
                        entries.Add(new AdmittedTraceabilityEntry(lootId, lots: lots));
                        continue;
                    }
                }

                LootTraceability? unitTrace = null;
                if (item.traceability != null && item.traceability.TryToTraceability(out LootTraceability parsedUnit, out _))
                {
                    unitTrace = parsedUnit;
                }

                LootTraceability[] gemTraces = null;
                if (item.gemTraceabilities != null && item.gemTraceabilities.Length > 0)
                {
                    gemTraces = new LootTraceability[item.gemTraceabilities.Length];
                    for (int g = 0; g < item.gemTraceabilities.Length; g++)
                    {
                        if (item.gemTraceabilities[g] != null)
                            item.gemTraceabilities[g].TryToTraceability(out gemTraces[g], out _);
                    }
                }

                if (unitTrace.HasValue || gemTraces != null)
                {
                    entries.Add(new AdmittedTraceabilityEntry(lootId, unitTraceability: unitTrace, gemTraceabilities: gemTraces));
                    continue;
                }

                if (item.origin != null || item.expeditionId != null)
                {
                    ItemProvenance.FromWire(item.origin, item.expeditionId, out string origin, out string expeditionId);
                    LootTraceabilityLot[] legacyLots = LootTraceabilityLotRules.LegacyFromV7Provenance(item.amount, origin, expeditionId);
                    if (legacyLots.Length > 0)
                    {
                        entries.Add(new AdmittedTraceabilityEntry(lootId, lots: legacyLots));
                    }
                }
            }
        }

        foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
        {
            string eqId = snapshot.preparedEquipment.Definitions.Get(slot);
            if (string.IsNullOrEmpty(eqId)) continue;
            LootTraceability? unitTrace = null;
            if (snapshot.preparedEquipment.Traceabilities != null &&
                snapshot.preparedEquipment.Traceabilities.TryGetValue(slot, out LootTraceabilityData traceData) &&
                traceData != null && traceData.TryToTraceability(out LootTraceability parsedEq, out _))
            {
                unitTrace = parsedEq;
            }

            LootTraceability[] gemTraces = null;
            if (snapshot.preparedEquipment.GemTraceabilities != null &&
                snapshot.preparedEquipment.GemTraceabilities.TryGetValue(slot, out LootTraceabilityData[] gemTraceDatas) &&
                gemTraceDatas != null && gemTraceDatas.Length > 0)
            {
                gemTraces = new LootTraceability[gemTraceDatas.Length];
                for (int g = 0; g < gemTraceDatas.Length; g++)
                {
                    if (gemTraceDatas[g] != null) gemTraceDatas[g].TryToTraceability(out gemTraces[g], out _);
                }
            }

            if (unitTrace.HasValue || gemTraces != null)
            {
                entries.Add(new AdmittedTraceabilityEntry(new LootId(eqId), unitTraceability: unitTrace, gemTraceabilities: gemTraces, preparedSlot: slot));
            }
        }

        return entries.ToArray();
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
