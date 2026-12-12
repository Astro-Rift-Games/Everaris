using System;

/// <summary>Why a Raid socketing request was rejected (TASK-344 T6b). <see cref="None"/> is the only success.</summary>
public enum RaidGemSocketFailure
{
    None = 0,
    /// <summary>The player cannot act now: dead, Downed, stunned, busy with another action, extracting or out of the match phase.</summary>
    Unavailable = 1,
    /// <summary>The player is not standing still.</summary>
    Moving = 2,
    /// <summary>Less than five seconds since the last damage received or offensive action.</summary>
    InCombat = 3,
    /// <summary>The request addresses no valid, distinct pair of backpack slots.</summary>
    InvalidRequest = 4,
    /// <summary>A slot no longer holds the template or the record the player previewed.</summary>
    StaleRequest = 5,
    /// <summary>The gem slot does not hold a socketable gem.</summary>
    NotAGem = 6,
    /// <summary>The target slot does not hold an equipment piece that can carry sockets.</summary>
    InvalidTarget = 7,
    /// <summary>The gem's effect category is not accepted by the piece kind (Doc 25 section 6).</summary>
    Incompatible = 8,
    /// <summary>The piece has no empty socket (or no sockets at all).</summary>
    NoFreeSocket = 9,
    /// <summary>The record cannot be decoded or re-encoded for the piece, so nothing is installed or truncated (S8).</summary>
    NotRepresentable = 10,
    /// <summary>Damage arrived while the request was pending: the action is cancelled and nothing is installed.</summary>
    InterruptedByDamage = 11
}

/// <summary>
/// The gameplay state of the socketing player that the rules read, captured by State Authority on one tick: whether the player
/// may act, whether they move, and the replicated timestamps of the last damage received and the last offensive action.
/// </summary>
public readonly struct RaidGemSocketActor
{
    public readonly bool CanAct;
    public readonly bool IsMoving;
    public readonly int CurrentTick;
    /// <summary>Tick of the last damage received plus one; zero means no damage was ever received.</summary>
    public readonly int LastDamageTickPlusOne;
    /// <summary>Tick of the last offensive action, or -1 when there was none.</summary>
    public readonly int LastOffensiveTick;
    public readonly int TickRate;

    public RaidGemSocketActor(bool canAct, bool isMoving, int currentTick, int lastDamageTickPlusOne, int lastOffensiveTick,
        int tickRate)
    {
        CanAct = canAct;
        IsMoving = isMoving;
        CurrentTick = currentTick;
        LastDamageTickPlusOne = lastDamageTickPlusOne;
        LastOffensiveTick = lastOffensiveTick;
        TickRate = tickRate;
    }
}

/// <summary>
/// One socketing intention over the Raid backpack: the gem slot and the target slot with the template each held, and the target
/// record the player previewed. State Authority applies it only while the slots still hold exactly this (the stale guard of the
/// T6a-3 transfer, applied to socketing), so a replaced piece or gem never receives the install of another.
/// </summary>
public readonly struct RaidGemSocketRequest
{
    public readonly int GemSlot;
    public readonly int TargetSlot;
    public readonly int GemCatalogIndex;
    public readonly int TargetCatalogIndex;
    public readonly EquipmentUnitNetworkData TargetRecord;
    public readonly int ExpectedInventoryRevision;

    public RaidGemSocketRequest(int gemSlot, int targetSlot, int gemCatalogIndex, int targetCatalogIndex,
        EquipmentUnitNetworkData targetRecord, int expectedInventoryRevision = -1)
    {
        GemSlot = gemSlot;
        TargetSlot = targetSlot;
        GemCatalogIndex = gemCatalogIndex;
        TargetCatalogIndex = targetCatalogIndex;
        TargetRecord = targetRecord;
        ExpectedInventoryRevision = expectedInventoryRevision;
    }
}

/// <summary>
/// Pure rules of socketing a gem from the Raid backpack (Doc 25 section 6: "El jugador debe estar inmóvil y fuera de combate (al
/// menos 5 s desde daño recibido o acción ofensiva)", no additional cost, immediate once validated; section 12: atomic, no partial
/// result or duplication). Nothing here reads Fusion, a clock or a component: the actor state and the backpack go in, one atomic
/// commit or an explicit rejection comes out. Compatibility is the Town table (<see cref="GemSocketCompatibilityRules"/>) and
/// the encoding is <see cref="EquipmentUnitNetworkData"/>; neither is re-implemented here.
/// </summary>
public static class RaidGemSocketRules
{
    /// <summary>Whole seconds that must pass since the last damage received or offensive action.</summary>
    public const int OutOfCombatSeconds = 5;

    /// <summary>The five seconds as simulation ticks of a runner that ticks at <paramref name="tickRate"/> (never a fixed rate).</summary>
    public static int OutOfCombatTicks(int tickRate) => OutOfCombatSeconds * tickRate;

    /// <summary>
    /// Validates the whole request against the backpack and, only when every rule passes, commits it in place: one gem leaves
    /// its slot and the target record gains it in its lowest empty socket. A rejection leaves both spans exactly as they were.
    /// </summary>
    public static RaidGemSocketFailure TryApply(Span<LootInventorySlot> slots, Span<EquipmentUnitNetworkData> records,
        in RaidGemSocketRequest request, in RaidGemSocketActor actor, LootDefinitionCatalog catalog)
    {
        if (records.Length != slots.Length || catalog == null || request.GemSlot == request.TargetSlot ||
            request.GemSlot < 0 || request.GemSlot >= slots.Length || request.TargetSlot < 0 || request.TargetSlot >= slots.Length)
            return RaidGemSocketFailure.InvalidRequest;

        RaidGemSocketFailure actorFailure = CheckActor(actor);
        if (actorFailure != RaidGemSocketFailure.None) return actorFailure;

        LootInventorySlot gemSlot = slots[request.GemSlot];
        LootInventorySlot targetSlot = slots[request.TargetSlot];
        if (!gemSlot.IsValid || gemSlot.CatalogIndex != request.GemCatalogIndex || !targetSlot.IsValid ||
            targetSlot.CatalogIndex != request.TargetCatalogIndex || targetSlot.Quantity != 1 ||
            !records[request.TargetSlot].Equals(request.TargetRecord))
            return RaidGemSocketFailure.StaleRequest;

        if (!catalog.TryGetByIndex(gemSlot.CatalogIndex, out LootDefinition gem) ||
            !catalog.TryGetByIndex(targetSlot.CatalogIndex, out LootDefinition target))
            return RaidGemSocketFailure.StaleRequest;

        RaidGemSocketFailure plan = TryPlan(gem, target, records[request.TargetSlot], catalog,
            out EquipmentUnitNetworkData installed);
        if (plan != RaidGemSocketFailure.None) return plan;

        // The one step that can still fail runs first and only mutates on success, so a failure here leaves everything intact.
        if (LootInventoryRules.TryExtract(slots, records, request.GemSlot, 1) != LootTransferFailureReason.None)
            return RaidGemSocketFailure.StaleRequest;
        records[request.TargetSlot] = installed;
        return RaidGemSocketFailure.None;
    }

    /// <summary>
    /// The player-state rules, in the order the player is told about them: unable to act, moving, then in combat. The 5 s window
    /// is closed at exactly five seconds: at <c>elapsed == OutOfCombatTicks</c> the player is already out of combat.
    /// </summary>
    public static RaidGemSocketFailure CheckActor(in RaidGemSocketActor actor)
    {
        if (!actor.CanAct) return RaidGemSocketFailure.Unavailable;
        if (actor.IsMoving) return RaidGemSocketFailure.Moving;
        int required = OutOfCombatTicks(actor.TickRate);
        if (actor.LastDamageTickPlusOne > 0 && actor.CurrentTick - (actor.LastDamageTickPlusOne - 1) < required)
            return RaidGemSocketFailure.InCombat;
        if (actor.LastOffensiveTick >= 0 && actor.CurrentTick - actor.LastOffensiveTick < required)
            return RaidGemSocketFailure.InCombat;
        return RaidGemSocketFailure.None;
    }

    /// <summary>
    /// The item rules alone, with no state touched: the record the target would hold after the install, or the reason it cannot.
    /// It is also the preview the player sees before confirming. <paramref name="installed"/> is the zero record on a rejection.
    /// </summary>
    public static RaidGemSocketFailure TryPlan(LootDefinition gem, LootDefinition target, in EquipmentUnitNetworkData targetRecord,
        LootDefinitionCatalog catalog, out EquipmentUnitNetworkData installed)
    {
        installed = default;
        if (gem == null || !gem.IsSocketableGem || !gem.LootId.IsValid) return RaidGemSocketFailure.NotAGem;
        if (target == null || !EquipmentInstance.IsEquipment(target) ||
            !GemSocketRules.TryGetPieceKind(target.Category, out GemSocketPieceKind kind) ||
            kind == GemSocketPieceKind.Weapon && target.WeaponDefinition == null)
            return RaidGemSocketFailure.InvalidTarget;
        if (!GemSocketCompatibilityRules.CanSocket(gem.GemDefinition.Type, kind)) return RaidGemSocketFailure.Incompatible;

        if (kind == GemSocketPieceKind.Weapon)
        {
            CharacterAttribute natural = target.WeaponDefinition.NaturalScalingAttribute;
            if (!targetRecord.TryResolveWeapon(natural, catalog, out WeaponInstanceModifiers modifiers, out _))
                return RaidGemSocketFailure.NotRepresentable;
            if (!modifiers.TryInstallGem(gem, out WeaponInstanceModifiers withGem, out WeaponGemInstallFailure weaponFailure))
                return Map(weaponFailure);
            return EquipmentUnitNetworkData.TryCreateWeapon(withGem, natural, catalog, out installed, out _)
                ? RaidGemSocketFailure.None : RaidGemSocketFailure.NotRepresentable;
        }

        // The imbuing is part of the unit: it is decoded and written back, so socketing never erases it (TASK-348).
        if (!targetRecord.TryResolve(kind, catalog, out GemSocketSet sockets, out int armorLevel, out EquipmentImbue imbue, out _))
            return RaidGemSocketFailure.NotRepresentable;
        if (!sockets.TryInstall(gem, default, out GemSocketSet withSocket, out WeaponGemInstallFailure failure))
            return Map(failure);
        return EquipmentUnitNetworkData.TryCreate(kind, withSocket, armorLevel, imbue, catalog, out installed, out _)
            ? RaidGemSocketFailure.None : RaidGemSocketFailure.NotRepresentable;
    }

    private static RaidGemSocketFailure Map(WeaponGemInstallFailure failure) => failure switch
    {
        WeaponGemInstallFailure.NotAGem => RaidGemSocketFailure.NotAGem,
        WeaponGemInstallFailure.NoGemSockets => RaidGemSocketFailure.NoFreeSocket,
        WeaponGemInstallFailure.NoEmptyGemSocket => RaidGemSocketFailure.NoFreeSocket,
        _ => RaidGemSocketFailure.NotRepresentable
    };
}
