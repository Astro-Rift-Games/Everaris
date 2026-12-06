using System;

/// <summary>
/// Pure rules of the Dungeon socket Altar (Doc 25 section 7, TASK-349 S4 and S5). The cost row is chosen by the ordinal of the
/// socket being unlocked (the current socket count plus one); a piece never exceeds <see cref="GemSocketRules.MaxSockets"/>; the
/// payment is either Rune Fragments and Attunement Gems taken from the backpack (summed across its stacks) or one backpack
/// equipment piece destroyed whole, worth at least the threshold of the ordinal. Nothing here reads Fusion, a clock or a
/// component: the backpack and the request go in and either one atomic commit or an explicit rejection comes out.
/// <see cref="Evaluate"/> is the single validation; <see cref="TryApply"/> runs it and only then commits.
/// </summary>
public static class SocketAltarRules
{
    /// <summary>Seconds the ritual lasts before the cost is consumed and the socket is unlocked.</summary>
    public const int RitualDurationSeconds = 5;

    public const string FragmentLootId = "RES_RUNE_FRAGMENT";
    public const string AttunementGemLootId = "RES_ATTUNEMENT_GEM";

    private static readonly LootId FragmentId = new(FragmentLootId);
    private static readonly LootId AttunementGemId = new(AttunementGemLootId);

    // Doc 25 section 7 table; index 0 is the first socket ordinal.
    private static readonly SocketAltarCost[] CostTable =
    {
        new(1, 2, 1, 200),
        new(2, 3, 1, 300),
        new(3, 5, 1, 500),
        new(4, 10, 2, 1000),
        new(5, 15, 3, 1500)
    };

    /// <summary>The cost row of a 1-based socket ordinal; false (and an unresolved cost) outside the five rows.</summary>
    public static bool TryGetCost(int ordinal, out SocketAltarCost cost)
    {
        if (ordinal < 1 || ordinal > CostTable.Length)
        {
            cost = default;
            return false;
        }

        cost = CostTable[ordinal - 1];
        return true;
    }

    /// <summary>
    /// Validates the whole request against the backpack without touching it: the failure, the resolved cost row and the record
    /// the target would hold. Every rule lives here; <see cref="TryApply"/> reuses it so there is no second copy of the checks.
    /// </summary>
    public static SocketAltarEvaluation Evaluate(ReadOnlySpan<LootInventorySlot> slots, ReadOnlySpan<EquipmentUnitNetworkData> records,
        in SocketAltarRequest request, LootDefinitionCatalog catalog)
    {
        if (catalog == null || slots.Length != LootInventoryRules.PhysicalSlotCount || records.Length != slots.Length ||
            request.Payment != SocketAltarPaymentKind.Materials && request.Payment != SocketAltarPaymentKind.Sacrifice ||
            !request.TargetIsEquipped && !IsSlot(request.TargetSlot, slots.Length) ||
            request.Payment == SocketAltarPaymentKind.Sacrifice && !IsSlot(request.SacrificeSlot, slots.Length))
            return Reject(SocketAltarFailure.InvalidRequest, default);

        int targetCatalogIndex;
        EquipmentUnitNetworkData targetRecord;
        if (request.TargetIsEquipped)
        {
            targetCatalogIndex = request.EquippedCatalogIndex;
            targetRecord = request.EquippedRecord;
        }
        else
        {
            LootInventorySlot targetSlot = slots[request.TargetSlot];
            if (!targetSlot.IsValid || targetSlot.Quantity != 1) return Reject(SocketAltarFailure.InvalidTarget, default);
            targetCatalogIndex = targetSlot.CatalogIndex;
            targetRecord = records[request.TargetSlot];
        }

        if (!catalog.TryGetByIndex(targetCatalogIndex, out LootDefinition target) || !EquipmentInstance.IsEquipment(target) ||
            !GemSocketRules.TryGetPieceKind(target.Category, out GemSocketPieceKind kind) ||
            kind == GemSocketPieceKind.Weapon && target.WeaponDefinition == null)
            return Reject(SocketAltarFailure.InvalidTarget, default);

        SocketAltarFailure growth = TryAddSocket(target, kind, targetRecord, catalog, out int currentCount,
            out EquipmentUnitNetworkData upgraded);
        if (growth != SocketAltarFailure.None) return Reject(growth, default);
        if (!TryGetCost(currentCount + 1, out SocketAltarCost cost)) return Reject(SocketAltarFailure.NotRepresentable, default);

        SocketAltarFailure payment = request.Payment == SocketAltarPaymentKind.Materials
            ? CheckMaterials(slots, catalog, cost)
            : CheckSacrifice(slots, records, request, catalog, cost);
        return payment == SocketAltarFailure.None
            ? new SocketAltarEvaluation(SocketAltarFailure.None, cost, upgraded)
            : Reject(payment, cost);
    }

    /// <summary>
    /// Validates the request through <see cref="Evaluate"/> and, only when every rule passes, commits it in place: the exact
    /// materials leave the lowest slots first (an emptied slot is cleared with its record, as the inventory rules do) or the
    /// sacrificed slot and its record are cleared, and the target gains one empty socket with every other field untouched. A
    /// backpack target is rewritten in <paramref name="records"/>; an equipped target is returned in
    /// <paramref name="equippedRecord"/> for the caller to store (the zero record in every other case). A rejection leaves both
    /// spans and the output exactly as they were.
    /// </summary>
    public static SocketAltarFailure TryApply(Span<LootInventorySlot> slots, Span<EquipmentUnitNetworkData> records,
        in SocketAltarRequest request, LootDefinitionCatalog catalog, out EquipmentUnitNetworkData equippedRecord)
    {
        equippedRecord = default;
        SocketAltarEvaluation evaluation = Evaluate(slots, records, request, catalog);
        if (evaluation.Failure != SocketAltarFailure.None) return evaluation.Failure;

        // Validation proved the quantities exist, so these extractions cannot fail; the target is written last.
        if (request.Payment == SocketAltarPaymentKind.Materials)
        {
            Remove(slots, records, catalog, FragmentId, evaluation.Cost.FragmentQuantity);
            Remove(slots, records, catalog, AttunementGemId, evaluation.Cost.AttunementGemQuantity);
        }
        else LootInventoryRules.TryExtract(slots, records, request.SacrificeSlot, 1);

        if (request.TargetIsEquipped) equippedRecord = evaluation.UpgradedRecord;
        else records[request.TargetSlot] = evaluation.UpgradedRecord;
        return SocketAltarFailure.None;
    }

    private static SocketAltarEvaluation Reject(SocketAltarFailure failure, in SocketAltarCost cost) =>
        new(failure, cost, default);

    private static bool IsSlot(int slot, int length) => slot >= 0 && slot < length;

    private static SocketAltarFailure CheckMaterials(ReadOnlySpan<LootInventorySlot> slots, LootDefinitionCatalog catalog,
        in SocketAltarCost cost) =>
        Count(slots, catalog, FragmentId) >= cost.FragmentQuantity && Count(slots, catalog, AttunementGemId) >= cost.AttunementGemQuantity
            ? SocketAltarFailure.None
            : SocketAltarFailure.InsufficientMaterials;

    private static SocketAltarFailure CheckSacrifice(ReadOnlySpan<LootInventorySlot> slots,
        ReadOnlySpan<EquipmentUnitNetworkData> records, in SocketAltarRequest request, LootDefinitionCatalog catalog,
        in SocketAltarCost cost)
    {
        if (!request.TargetIsEquipped && request.SacrificeSlot == request.TargetSlot) return SocketAltarFailure.SacrificeIsTarget;
        LootInventorySlot offered = slots[request.SacrificeSlot];
        if (!offered.IsValid || offered.Quantity != 1 || !catalog.TryGetByIndex(offered.CatalogIndex, out LootDefinition sacrifice) ||
            !NpcUpgradeRules.TryGetInstanceObjectValue(sacrifice, records[request.SacrificeSlot], catalog, out int value))
            return SocketAltarFailure.InvalidSacrifice;
        return value >= cost.MinimumSacrificeValue ? SocketAltarFailure.None : SocketAltarFailure.InsufficientSacrificeValue;
    }

    /// <summary>Units of a material across every backpack stack, whatever their loot origin.</summary>
    private static long Count(ReadOnlySpan<LootInventorySlot> slots, LootDefinitionCatalog catalog, LootId material)
    {
        if (!catalog.TryGetIndex(material, out int catalogIndex)) return 0;
        long total = 0;
        for (int index = 0; index < slots.Length; index++)
            if (slots[index].IsValid && slots[index].CatalogIndex == catalogIndex) total += slots[index].Quantity;
        return total;
    }

    private static void Remove(Span<LootInventorySlot> slots, Span<EquipmentUnitNetworkData> records, LootDefinitionCatalog catalog,
        LootId material, int quantity)
    {
        if (!catalog.TryGetIndex(material, out int catalogIndex)) return;
        int remaining = quantity;
        for (int index = 0; index < slots.Length && remaining > 0; index++)
        {
            if (!slots[index].IsValid || slots[index].CatalogIndex != catalogIndex) continue;
            int taken = Math.Min(remaining, slots[index].Quantity);
            LootInventoryRules.TryExtract(slots, records, index, taken);
            remaining -= taken;
        }
    }

    /// <summary>
    /// Decodes the target, refuses a piece at its maximum and re-encodes it with one more empty socket, keeping its gems, weapon
    /// scaling, armor level and imbuing. Decoding and encoding are the existing record rules, so the grown record is valid for its
    /// template and a record that does not decode is rejected, never truncated.
    /// </summary>
    private static SocketAltarFailure TryAddSocket(LootDefinition target, GemSocketPieceKind kind,
        in EquipmentUnitNetworkData record, LootDefinitionCatalog catalog, out int currentCount, out EquipmentUnitNetworkData grown)
    {
        grown = default;
        currentCount = 0;
        if (kind == GemSocketPieceKind.Weapon)
        {
            CharacterAttribute natural = target.WeaponDefinition.NaturalScalingAttribute;
            if (!record.TryResolveWeapon(natural, catalog, out WeaponInstanceModifiers weapon, out _))
                return SocketAltarFailure.NotRepresentable;
            currentCount = weapon.GemSocketCount;
            if (currentCount >= GemSocketRules.MaxSockets(kind)) return SocketAltarFailure.MaximumReached;
            return TryAppendEmptySocket(kind, weapon.GemSockets, out GemSocketSet weaponSockets) &&
                   WeaponInstanceModifiers.TryCreate(weapon.Primary, weapon.Secondary, natural, weaponSockets, weapon.Imbue,
                       out WeaponInstanceModifiers modifiers, out _) &&
                   EquipmentUnitNetworkData.TryCreateWeapon(modifiers, natural, catalog, out grown, out _)
                ? SocketAltarFailure.None
                : SocketAltarFailure.NotRepresentable;
        }

        if (!record.TryResolve(kind, catalog, out GemSocketSet sockets, out int armorLevel, out EquipmentImbue imbue, out _))
            return SocketAltarFailure.NotRepresentable;
        currentCount = sockets.Count;
        if (currentCount >= GemSocketRules.MaxSockets(kind)) return SocketAltarFailure.MaximumReached;
        return TryAppendEmptySocket(kind, sockets, out GemSocketSet grownSockets) &&
               EquipmentUnitNetworkData.TryCreate(kind, grownSockets, armorLevel, imbue, catalog, out grown, out _)
            ? SocketAltarFailure.None
            : SocketAltarFailure.NotRepresentable;
    }

    private static bool TryAppendEmptySocket(GemSocketPieceKind kind, in GemSocketSet sockets, out GemSocketSet grown)
    {
        grown = default;
        if (sockets.Count >= GemSocketSet.AbsoluteMaxCount) return false;
        // Sockets past the current count read as empty, so the set keeps every gem where it is and adds one empty socket last.
        sockets.TryGetSocket(0, out WeaponGemSocket socket0);
        sockets.TryGetSocket(1, out WeaponGemSocket socket1);
        sockets.TryGetSocket(2, out WeaponGemSocket socket2);
        sockets.TryGetSocket(3, out WeaponGemSocket socket3);
        sockets.TryGetSocket(4, out WeaponGemSocket socket4);
        GemSocketSet candidate = GemSocketSet.CreateUnchecked(kind, sockets.Count + 1, socket0, socket1, socket2, socket3, socket4);
        if (!candidate.TryValidate(out _)) return false;
        grown = candidate;
        return true;
    }
}
