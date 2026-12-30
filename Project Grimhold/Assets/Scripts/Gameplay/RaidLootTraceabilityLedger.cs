using System;
using System.Collections.Generic;
using Fusion;

public enum RaidTraceabilityOwnerKind
{
    PlayerBackpack = 0,
    PlayerEquipment = 1,
    Container = 2,
    Pickup = 3,
    PendingParticipantBackpack = 4,
    PendingParticipantEquipment = 5,
    GoblinLootBag = 6
}

/// <summary>Identifies a State Authority holder of Raid traceability without expanding any Fusion networked struct.</summary>
public readonly struct RaidTraceabilityOwnerKey : IEquatable<RaidTraceabilityOwnerKey>
{
    public RaidTraceabilityOwnerKind Kind { get; }
    public uint RawId { get; }

    public bool IsPlayerOwner =>
        Kind == RaidTraceabilityOwnerKind.PlayerBackpack ||
        Kind == RaidTraceabilityOwnerKind.PlayerEquipment ||
        Kind == RaidTraceabilityOwnerKind.PendingParticipantBackpack ||
        Kind == RaidTraceabilityOwnerKind.PendingParticipantEquipment;

    public RaidTraceabilityOwnerKey(RaidTraceabilityOwnerKind kind, uint rawId)
    {
        Kind = kind;
        RawId = rawId;
    }

    public static RaidTraceabilityOwnerKey PlayerBackpack(EntityId entityId) => new(RaidTraceabilityOwnerKind.PlayerBackpack, unchecked((uint)entityId.Value));
    public static RaidTraceabilityOwnerKey PlayerEquipment(EntityId entityId) => new(RaidTraceabilityOwnerKind.PlayerEquipment, unchecked((uint)entityId.Value));
    public static RaidTraceabilityOwnerKey Container(EntityId entityId) => new(RaidTraceabilityOwnerKind.Container, unchecked((uint)entityId.Value));
    public static RaidTraceabilityOwnerKey Pickup(EntityId entityId) => new(RaidTraceabilityOwnerKind.Pickup, unchecked((uint)entityId.Value));
    public static RaidTraceabilityOwnerKey GoblinLootBag(EntityId entityId) => new(RaidTraceabilityOwnerKind.GoblinLootBag, unchecked((uint)entityId.Value));
    internal static RaidTraceabilityOwnerKey PendingBackpack(RaidParticipantId participantId) => new(RaidTraceabilityOwnerKind.PendingParticipantBackpack, unchecked((uint)participantId.Value));
    internal static RaidTraceabilityOwnerKey PendingEquipment(RaidParticipantId participantId) => new(RaidTraceabilityOwnerKind.PendingParticipantEquipment, unchecked((uint)participantId.Value));

    public bool Equals(RaidTraceabilityOwnerKey other) => Kind == other.Kind && RawId == other.RawId;
    public override bool Equals(object obj) => obj is RaidTraceabilityOwnerKey other && Equals(other);
    public override int GetHashCode() => HashCode.Combine((int)Kind, RawId);
}

/// <summary>
/// Runner-scoped, State Authority-only per-unit loot traceability ledger (US-102 / TASK-383, Doc 07 §§6-7).
/// Holds zero Fusion <c>[Networked]</c> state; resets fail-closed on Host Migration (D4).
/// </summary>
public sealed class RaidLootTraceabilityLedger
{
    public sealed class UnitTraceabilityEntry
    {
        public int CatalogIndex;
        public EquipmentUnitNetworkData Record;
        public LootTraceability UnitTraceability;
        public LootTraceability[] GemTraceabilities;
    }

    private readonly struct OwnerItemKey : IEquatable<OwnerItemKey>
    {
        public readonly RaidTraceabilityOwnerKey Owner;
        public readonly int CatalogIndex;

        public OwnerItemKey(RaidTraceabilityOwnerKey owner, int catalogIndex)
        {
            Owner = owner;
            CatalogIndex = catalogIndex;
        }

        public bool Equals(OwnerItemKey other) => Owner.Equals(other.Owner) && CatalogIndex == other.CatalogIndex;
        public override bool Equals(object obj) => obj is OwnerItemKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Owner, CatalogIndex);
    }

    private readonly struct EquippedSlotKey : IEquatable<EquippedSlotKey>
    {
        public readonly RaidTraceabilityOwnerKey Owner;
        public readonly EquipmentSlot Slot;

        public EquippedSlotKey(RaidTraceabilityOwnerKey owner, EquipmentSlot slot)
        {
            Owner = owner;
            Slot = slot;
        }

        public bool Equals(EquippedSlotKey other) => Owner.Equals(other.Owner) && Slot == other.Slot;
        public override bool Equals(object obj) => obj is EquippedSlotKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Owner, (int)Slot);
    }

    private static readonly Dictionary<NetworkRunner, RaidLootTraceabilityLedger> RunnerLedgers = new();

    private readonly Dictionary<RaidParticipantId, ProfileId> _participantProfiles = new();
    private readonly Dictionary<uint, ProfileId> _playerEntityProfiles = new();
    private readonly Dictionary<OwnerItemKey, List<LootTraceabilityLot>> _stackLots = new();
    private readonly Dictionary<OwnerItemKey, List<UnitTraceabilityEntry>> _ownerUnits = new();
    private readonly Dictionary<EquippedSlotKey, UnitTraceabilityEntry> _equippedUnits = new();
    private readonly HashSet<RaidTraceabilityOwnerKey> _dungeonSpawnedOwners = new();

    public string RaidRunId { get; private set; }
    public bool IsMigratedFailClosed { get; private set; }

    public RaidLootTraceabilityLedger(string raidRunId = null)
    {
        RaidRunId = raidRunId ?? string.Empty;
    }

    public static RaidLootTraceabilityLedger GetOrCreate(NetworkRunner runner, string raidRunId = null)
    {
        if (runner == null) return null;
        if (!RunnerLedgers.TryGetValue(runner, out RaidLootTraceabilityLedger ledger))
        {
            ledger = new RaidLootTraceabilityLedger(raidRunId);
            RunnerLedgers[runner] = ledger;
        }
        else if (!string.IsNullOrEmpty(raidRunId) && string.IsNullOrEmpty(ledger.RaidRunId))
        {
            ledger.RaidRunId = raidRunId;
        }

        return ledger;
    }

    public static bool TryGet(NetworkRunner runner, out RaidLootTraceabilityLedger ledger)
    {
        if (runner != null && RunnerLedgers.TryGetValue(runner, out ledger)) return true;
        ledger = null;
        return false;
    }

    public static void Clear(NetworkRunner runner)
    {
        if (runner != null) RunnerLedgers.Remove(runner);
    }

    public static void ResetForHostMigration(NetworkRunner runner)
    {
        if (runner != null && RunnerLedgers.TryGetValue(runner, out RaidLootTraceabilityLedger ledger))
        {
            ledger.ResetForHostMigration();
        }
    }

    public void SetRaidRunId(string raidRunId)
    {
        if (!string.IsNullOrEmpty(raidRunId)) RaidRunId = raidRunId;
    }

    /// <summary>Fail-closed Host Migration reset: wipes in-memory traceability so carried/looted items never falsely claim Dungeon eligibility.</summary>
    public void ResetForHostMigration()
    {
        _stackLots.Clear();
        _ownerUnits.Clear();
        _equippedUnits.Clear();
        _dungeonSpawnedOwners.Clear();
        IsMigratedFailClosed = true;
    }

    public void RegisterParticipant(RaidParticipantId participantId, ProfileId profileId)
    {
        if (participantId.IsValid && profileId.IsValid) _participantProfiles[participantId] = profileId;
    }

    public void RegisterPlayerEntity(EntityId playerEntityId, ProfileId profileId, RaidParticipantId participantId = default)
    {
        if (participantId.IsValid && profileId.IsValid) _participantProfiles[participantId] = profileId;
        if (playerEntityId.Value == 0) return;
        if (profileId.IsValid) _playerEntityProfiles[unchecked((uint)playerEntityId.Value)] = profileId;
        if (participantId.IsValid) PromotePendingParticipant(participantId, playerEntityId);
    }

    public void BindParticipantEntity(RaidParticipantId participantId, EntityId playerEntityId)
    {
        if (!participantId.IsValid || playerEntityId.Value == 0) return;
        if (_participantProfiles.TryGetValue(participantId, out ProfileId profile) && profile.IsValid)
            _playerEntityProfiles[unchecked((uint)playerEntityId.Value)] = profile;
        PromotePendingParticipant(participantId, playerEntityId);
    }

    public bool TryGetParticipantProfile(RaidParticipantId participantId, out ProfileId profileId) =>
        _participantProfiles.TryGetValue(participantId, out profileId);

    public bool TryGetPlayerProfile(EntityId playerEntityId, out ProfileId profileId) =>
        _playerEntityProfiles.TryGetValue(unchecked((uint)playerEntityId.Value), out profileId);

    public void SeedAdmittedPlayer(
        EntityId playerEntityId,
        ProfileId profileId,
        RaidParticipantId participantId,
        IReadOnlyList<LootEntry> backpackItems,
        in PreparedEquipmentLoadout preparedEquipment,
        IReadOnlyList<AdmittedTraceabilityEntry> carriedTraceability,
        LootDefinitionCatalog catalog)
    {
        if (IsMigratedFailClosed) return;
        RegisterParticipant(participantId, profileId);

        bool hasEntity = playerEntityId.Value != 0;
        RaidTraceabilityOwnerKey backpackOwner = hasEntity
            ? RaidTraceabilityOwnerKey.PlayerBackpack(playerEntityId)
            : RaidTraceabilityOwnerKey.PendingBackpack(participantId);
        RaidTraceabilityOwnerKey equipOwner = hasEntity
            ? RaidTraceabilityOwnerKey.PlayerEquipment(playerEntityId)
            : RaidTraceabilityOwnerKey.PendingEquipment(participantId);

        if (hasEntity && profileId.IsValid)
            _playerEntityProfiles[unchecked((uint)playerEntityId.Value)] = profileId;

        var admittedStacks = new Dictionary<int, Queue<AdmittedTraceabilityEntry>>();
        var admittedUnits = new Dictionary<int, Queue<AdmittedTraceabilityEntry>>();
        var admittedPrepared = new Dictionary<EquipmentSlot, AdmittedTraceabilityEntry>();

        if (carriedTraceability != null && catalog != null)
        {
            for (int i = 0; i < carriedTraceability.Count; i++)
            {
                AdmittedTraceabilityEntry entry = carriedTraceability[i];
                if (!entry.IsValid) continue;
                if (entry.PreparedSlot.HasValue)
                {
                    admittedPrepared[entry.PreparedSlot.Value] = entry;
                    continue;
                }

                if (!catalog.TryGetIndex(entry.LootId, out int catalogIndex)) continue;
                if (entry.HasLots)
                {
                    if (!admittedStacks.TryGetValue(catalogIndex, out var q))
                        admittedStacks[catalogIndex] = q = new Queue<AdmittedTraceabilityEntry>();
                    q.Enqueue(entry);
                }
                else
                {
                    if (!admittedUnits.TryGetValue(catalogIndex, out var q))
                        admittedUnits[catalogIndex] = q = new Queue<AdmittedTraceabilityEntry>();
                    q.Enqueue(entry);
                }
            }
        }

        if (backpackItems != null && catalog != null)
        {
            for (int i = 0; i < backpackItems.Count; i++)
            {
                LootEntry item = backpackItems[i];
                if (!item.IsValid || !catalog.TryGetIndex(item.LootId, out int catalogIndex) ||
                    !catalog.TryGetByIndex(catalogIndex, out LootDefinition def)) continue;

                if (EquipmentInstance.IsEquipment(def))
                {
                    AdmittedTraceabilityEntry? carried = admittedUnits.TryGetValue(catalogIndex, out var q) && q.Count > 0
                        ? q.Dequeue()
                        : null;
                    item.TryToUnitRecord(def, catalog, out EquipmentUnitNetworkData record, out _);
                    int socketCount = item.Modifiers.HasValue ? item.Modifiers.Value.GemSocketCount : item.GemSockets.Count;
                    var gemTraces = new LootTraceability[socketCount];
                    for (int g = 0; g < socketCount; g++)
                    {
                        LootTraceability rawGem = carried.HasValue && g < carried.Value.GemTraceabilities.Count
                            ? carried.Value.GemTraceabilities[g]
                            : default;
                        gemTraces[g] = rawGem.IsValidWire ? rawGem : FailClosedTownExtracted();
                    }

                    LootTraceability eqTrace = carried.HasValue && carried.Value.UnitTraceability.HasValue
                        ? carried.Value.UnitTraceability.Value
                        : FailClosedTownExtracted();

                    AddOwnerUnit(backpackOwner, new UnitTraceabilityEntry
                    {
                        CatalogIndex = catalogIndex,
                        Record = record,
                        UnitTraceability = eqTrace,
                        GemTraceabilities = gemTraces
                    });
                }
                else if (def.GemDefinition != null)
                {
                    var gemLots = new List<LootTraceabilityLot>(item.Amount);
                    for (int u = 0; u < item.Amount; u++)
                    {
                        LootTraceability trace = admittedUnits.TryGetValue(catalogIndex, out var q) && q.Count > 0 &&
                            q.Peek().UnitTraceability.HasValue
                                ? q.Dequeue().UnitTraceability.Value
                                : FailClosedTownExtracted();
                        gemLots.Add(new LootTraceabilityLot(1, trace));
                    }
                    AddStackLots(backpackOwner, catalogIndex, gemLots);
                }
                else
                {
                    if (admittedStacks.TryGetValue(catalogIndex, out var q) && q.Count > 0)
                    {
                        var remainingLots = new List<LootTraceabilityLot>();
                        while (q.Count > 0) remainingLots.AddRange(q.Dequeue().Lots);
                        LootTraceabilityLot[] normalized = NormalizeLotsToAmount(remainingLots, item.Amount);
                        AddStackLots(backpackOwner, catalogIndex, normalized);
                    }
                    else
                    {
                        AddStackLots(backpackOwner, catalogIndex, new[] { new LootTraceabilityLot(item.Amount, FailClosedTownExtracted()) });
                    }
                }
            }
        }

        if (catalog != null)
        {
            foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
            {
                LootId eqId = preparedEquipment.Get(slot);
                if (!eqId.IsValid || !catalog.TryGetIndex(eqId, out int catalogIndex) ||
                    !catalog.TryGetByIndex(catalogIndex, out LootDefinition def) ||
                    !EquipmentInstance.IsEquipment(def)) continue;

                EquipmentInstance eqInstance = preparedEquipment.GetInstance(slot);
                EquipmentUnitNetworkData record = default;
                if (eqInstance != null)
                    LootEntry.ForInstance(eqId, eqInstance).TryToUnitRecord(def, catalog, out record, out _);

                admittedPrepared.TryGetValue(slot, out AdmittedTraceabilityEntry slotEntry);
                LootTraceability unitTrace = eqInstance != null && eqInstance.Traceability.IsValidWire
                    ? eqInstance.Traceability
                    : slotEntry.UnitTraceability ?? FailClosedTownExtracted();

                int socketCount = eqInstance != null
                    ? (eqInstance.Modifiers.HasValue ? eqInstance.Modifiers.Value.GemSocketCount : eqInstance.GemSockets.Count)
                    : 0;
                var gemTraces = new LootTraceability[socketCount];
                for (int g = 0; g < socketCount; g++)
                {
                    LootTraceability fromInstance = eqInstance != null && eqInstance.TryGetGemSocket(g, out WeaponGemSocket sock)
                        ? (sock.Instance.IsPresent && sock.Instance.Traceability.IsValidWire
                            ? sock.Instance.Traceability
                            : sock.TryGetTraceability(out LootTraceability idFree) ? idFree : default)
                        : default;
                    LootTraceability fromAdmitted = g < slotEntry.GemTraceabilities.Count
                        ? slotEntry.GemTraceabilities[g]
                        : default;
                    gemTraces[g] = fromInstance.IsValidWire ? fromInstance
                        : fromAdmitted.IsValidWire ? fromAdmitted
                        : FailClosedTownExtracted();
                }

                _equippedUnits[new EquippedSlotKey(equipOwner, slot)] = new UnitTraceabilityEntry
                {
                    CatalogIndex = catalogIndex,
                    Record = record,
                    UnitTraceability = unitTrace,
                    GemTraceabilities = gemTraces
                };
            }
        }
    }

    public void RecordDungeonStackableSpawn(RaidTraceabilityOwnerKey owner, int catalogIndex, int amount)
    {
        if (IsMigratedFailClosed || amount <= 0) return;
        _dungeonSpawnedOwners.Add(owner);
        AddStackLots(owner, catalogIndex, new[] { new LootTraceabilityLot(amount, UnacquiredDungeon()) });
    }

    public void RecordDungeonUnitSpawn(
        RaidTraceabilityOwnerKey owner,
        int catalogIndex,
        EquipmentUnitNetworkData record,
        LootDefinitionCatalog catalog = null)
    {
        if (IsMigratedFailClosed) return;
        _dungeonSpawnedOwners.Add(owner);
        int gemCount = CountSocketsInRecord(catalog, catalogIndex, record);
        var gemTraces = new LootTraceability[gemCount];
        for (int i = 0; i < gemCount; i++) gemTraces[i] = UnacquiredDungeon();

        AddOwnerUnit(owner, new UnitTraceabilityEntry
        {
            CatalogIndex = catalogIndex,
            Record = record,
            UnitTraceability = UnacquiredDungeon(),
            GemTraceabilities = gemTraces
        });
    }

    public bool TransferStackable(
        RaidTraceabilityOwnerKey source,
        RaidTraceabilityOwnerKey destination,
        int catalogIndex,
        int amount,
        bool isGem = false)
    {
        if (amount <= 0) return false;
        if (IsMigratedFailClosed)
        {
            AddStackLots(destination, catalogIndex, new[] { new LootTraceabilityLot(amount, FailClosedTownExtracted()) });
            return true;
        }

        List<LootTraceabilityLot> takenLots = TakeStackLots(source, catalogIndex, amount);
        if (takenLots == null)
        {
            LootTraceability fallback = _dungeonSpawnedOwners.Contains(source)
                ? UnacquiredDungeon()
                : FailClosedTownExtracted();
            takenLots = new List<LootTraceabilityLot> { new(amount, fallback) };
        }

        if (destination.IsPlayerOwner)
        {
            string acquirerId = ResolvePlayerIdOrEmpty(destination.RawId);
            if (!string.IsNullOrEmpty(acquirerId) && !string.IsNullOrEmpty(RaidRunId))
            {
                for (int i = 0; i < takenLots.Count; i++)
                {
                    LootTraceability t = takenLots[i].Traceability;
                    if (IsUnacquiredDungeon(t))
                    {
                        takenLots[i] = new LootTraceabilityLot(
                            takenLots[i].Amount,
                            LootTraceability.CreateDungeon(RaidRunId, acquirerId));
                    }
                }
            }
        }

        if (isGem)
        {
            var expanded = new List<LootTraceabilityLot>(amount);
            for (int i = 0; i < takenLots.Count; i++)
            {
                for (int u = 0; u < takenLots[i].Amount; u++)
                    expanded.Add(new LootTraceabilityLot(1, takenLots[i].Traceability));
            }
            AddStackLots(destination, catalogIndex, expanded, coalesce: false);
        }
        else
        {
            AddStackLots(destination, catalogIndex, takenLots, coalesce: true);
        }

        return true;
    }

    public bool ConsumeStackable(RaidTraceabilityOwnerKey owner, int catalogIndex, int amount)
    {
        if (amount <= 0) return false;
        if (IsMigratedFailClosed) return true;
        TakeStackLots(owner, catalogIndex, amount);
        return true;
    }

    public bool TransferUnit(
        RaidTraceabilityOwnerKey source,
        RaidTraceabilityOwnerKey destination,
        int catalogIndex,
        EquipmentUnitNetworkData expectedRecord,
        EquipmentUnitNetworkData updatedRecord)
    {
        if (IsMigratedFailClosed) return true;

        if (!TryTakeOwnerUnit(source, catalogIndex, expectedRecord, out UnitTraceabilityEntry entry))
        {
            LootTraceability fallback = _dungeonSpawnedOwners.Contains(source)
                ? UnacquiredDungeon()
                : FailClosedTownExtracted();
            entry = new UnitTraceabilityEntry
            {
                CatalogIndex = catalogIndex,
                Record = expectedRecord,
                UnitTraceability = fallback,
                GemTraceabilities = Array.Empty<LootTraceability>()
            };
        }

        entry.Record = updatedRecord;
        if (destination.IsPlayerOwner)
        {
            StampDungeonAcquirerOnUnit(entry, ResolvePlayerIdOrEmpty(destination.RawId));
        }

        AddOwnerUnit(destination, entry);
        return true;
    }

    public bool RecordSocketGem(
        EntityId playerEntityId,
        int gemCatalogIndex,
        int targetCatalogIndex,
        EquipmentUnitNetworkData oldRecord,
        EquipmentUnitNetworkData newRecord,
        int installedSocketIndex)
    {
        if (IsMigratedFailClosed) return true;
        RaidTraceabilityOwnerKey backpack = RaidTraceabilityOwnerKey.PlayerBackpack(playerEntityId);
        List<LootTraceabilityLot> taken = TakeStackLots(backpack, gemCatalogIndex, 1);
        LootTraceability gemTrace = taken != null && taken.Count > 0
            ? taken[0].Traceability
            : FailClosedTownExtracted();

        if (!TryFindOwnerUnit(backpack, targetCatalogIndex, oldRecord, out UnitTraceabilityEntry unit))
            return false;

        unit.Record = newRecord;
        int requiredLength = Math.Max(installedSocketIndex + 1, unit.GemTraceabilities?.Length ?? 0);
        var nextGems = new LootTraceability[requiredLength];
        if (unit.GemTraceabilities != null)
            Array.Copy(unit.GemTraceabilities, nextGems, unit.GemTraceabilities.Length);
        nextGems[installedSocketIndex] = gemTrace;
        unit.GemTraceabilities = nextGems;
        return true;
    }

    public bool RecordEquipFromBackpack(
        EntityId playerEntityId,
        int catalogIndex,
        EquipmentSlot targetSlot,
        EquipmentUnitNetworkData record,
        EquipmentSlot displacedSlot = EquipmentSlot.None,
        int displacedCatalogIndex = -1,
        EquipmentUnitNetworkData displacedRecord = default,
        EquipmentSlot secondDisplacedSlot = EquipmentSlot.None,
        int secondDisplacedCatalogIndex = -1,
        EquipmentUnitNetworkData secondDisplacedRecord = default)
    {
        if (IsMigratedFailClosed) return true;
        RaidTraceabilityOwnerKey backpack = RaidTraceabilityOwnerKey.PlayerBackpack(playerEntityId);
        RaidTraceabilityOwnerKey equipOwner = RaidTraceabilityOwnerKey.PlayerEquipment(playerEntityId);

        if (!TryTakeOwnerUnit(backpack, catalogIndex, record, out UnitTraceabilityEntry incoming))
        {
            incoming = CreateFailClosedUnit(catalogIndex, record);
        }

        MoveEquippedToBackpackIfOccupied(equipOwner, backpack, displacedSlot, displacedCatalogIndex, displacedRecord);
        MoveEquippedToBackpackIfOccupied(equipOwner, backpack, secondDisplacedSlot, secondDisplacedCatalogIndex, secondDisplacedRecord);
        _equippedUnits[new EquippedSlotKey(equipOwner, targetSlot)] = incoming;
        return true;
    }

    public bool RecordEquipFromContainer(
        EntityId playerEntityId,
        EntityId containerEntityId,
        int catalogIndex,
        EquipmentSlot targetSlot,
        EquipmentUnitNetworkData record,
        EquipmentSlot displacedSlot = EquipmentSlot.None,
        int displacedCatalogIndex = -1,
        EquipmentUnitNetworkData displacedRecord = default,
        EquipmentSlot secondDisplacedSlot = EquipmentSlot.None,
        int secondDisplacedCatalogIndex = -1,
        EquipmentUnitNetworkData secondDisplacedRecord = default)
    {
        if (IsMigratedFailClosed) return true;
        RaidTraceabilityOwnerKey containerOwner = RaidTraceabilityOwnerKey.Container(containerEntityId);
        RaidTraceabilityOwnerKey backpack = RaidTraceabilityOwnerKey.PlayerBackpack(playerEntityId);
        RaidTraceabilityOwnerKey equipOwner = RaidTraceabilityOwnerKey.PlayerEquipment(playerEntityId);

        if (!TryTakeOwnerUnit(containerOwner, catalogIndex, record, out UnitTraceabilityEntry incoming))
        {
            incoming = CreateFailClosedUnit(catalogIndex, record);
        }
        StampDungeonAcquirerOnUnit(incoming, ResolvePlayerIdOrEmpty(unchecked((uint)playerEntityId.Value)));

        MoveEquippedToBackpackIfOccupied(equipOwner, backpack, displacedSlot, displacedCatalogIndex, displacedRecord);
        MoveEquippedToBackpackIfOccupied(equipOwner, backpack, secondDisplacedSlot, secondDisplacedCatalogIndex, secondDisplacedRecord);
        _equippedUnits[new EquippedSlotKey(equipOwner, targetSlot)] = incoming;
        return true;
    }

    public bool RecordUnequipToBackpack(EntityId playerEntityId, EquipmentSlot sourceSlot)
    {
        if (IsMigratedFailClosed) return true;
        RaidTraceabilityOwnerKey equipOwner = RaidTraceabilityOwnerKey.PlayerEquipment(playerEntityId);
        RaidTraceabilityOwnerKey backpack = RaidTraceabilityOwnerKey.PlayerBackpack(playerEntityId);
        var key = new EquippedSlotKey(equipOwner, sourceSlot);
        if (!_equippedUnits.TryGetValue(key, out UnitTraceabilityEntry entry)) return false;
        _equippedUnits.Remove(key);
        AddOwnerUnit(backpack, entry);
        return true;
    }

    public bool TransferCorpse(
        EntityId playerEntityId,
        EntityId corpseContainerId,
        IReadOnlyList<LootEntry> corpseEntries,
        LootDefinitionCatalog catalog)
    {
        if (IsMigratedFailClosed || catalog == null) return true;
        RaidTraceabilityOwnerKey backpack = RaidTraceabilityOwnerKey.PlayerBackpack(playerEntityId);
        RaidTraceabilityOwnerKey equipOwner = RaidTraceabilityOwnerKey.PlayerEquipment(playerEntityId);
        RaidTraceabilityOwnerKey corpse = RaidTraceabilityOwnerKey.Container(corpseContainerId);

        // Move matching corpse entries from player backpack + equipment -> corpse container; training weapons remain excluded.
        if (corpseEntries != null)
        {
            for (int i = 0; i < corpseEntries.Count; i++)
            {
                LootEntry entry = corpseEntries[i];
                if (!entry.IsValid || !catalog.TryGetIndex(entry.LootId, out int catalogIndex) ||
                    !catalog.TryGetByIndex(catalogIndex, out LootDefinition def)) continue;

                if (EquipmentInstance.IsEquipment(def))
                {
                    entry.TryToUnitRecord(def, catalog, out EquipmentUnitNetworkData record, out _);
                    for (int u = 0; u < entry.Amount; u++)
                    {
                        if (TryTakeEquippedMatching(equipOwner, catalogIndex, record, out UnitTraceabilityEntry equippedEntry))
                            AddOwnerUnit(corpse, equippedEntry);
                        else if (TryTakeOwnerUnit(backpack, catalogIndex, record, out UnitTraceabilityEntry bagEntry))
                            AddOwnerUnit(corpse, bagEntry);
                        else
                            AddOwnerUnit(corpse, CreateFailClosedUnit(catalogIndex, record));
                    }
                }
                else
                {
                    TransferStackable(backpack, corpse, catalogIndex, entry.Amount, isGem: def.GemDefinition != null);
                }
            }
        }

        ClearPlayerState(playerEntityId);
        return true;
    }

    public bool ResolveExtractionPayload(
        EntityId playerEntityId,
        ProfileId extractorProfileId,
        LootDefinitionCatalog catalog,
        IReadOnlyList<StashItem> rawItems,
        in PreparedEquipmentLoadout rawPrepared,
        out List<StashItem> enrichedItems,
        out PreparedEquipmentLoadout enrichedPrepared)
    {
        enrichedItems = new List<StashItem>(rawItems?.Count ?? 0);
        enrichedPrepared = rawPrepared;
        if (catalog == null) return false;

        RaidTraceabilityOwnerKey backpack = RaidTraceabilityOwnerKey.PlayerBackpack(playerEntityId);
        RaidTraceabilityOwnerKey equipOwner = RaidTraceabilityOwnerKey.PlayerEquipment(playerEntityId);

        // Clone remaining lists non-destructively so repeated payload builds stay idempotent across retries.
        var tempStacks = CloneOwnerStacks(backpack);
        var tempUnits = CloneOwnerUnits(backpack);

        if (rawItems != null)
        {
            for (int i = 0; i < rawItems.Count; i++)
            {
                StashItem item = rawItems[i];
                if (!item.LootId.IsValid || item.Amount <= 0 ||
                    !catalog.TryGetIndex(item.LootId, out int catalogIndex) ||
                    !catalog.TryGetByIndex(catalogIndex, out LootDefinition def))
                {
                    continue;
                }

                if (EquipmentInstance.IsEquipment(def) && item.Instance != null)
                {
                    LootEntry.ForInstance(item.LootId, item.Instance).TryToUnitRecord(def, catalog, out EquipmentUnitNetworkData record, out _);
                    UnitTraceabilityEntry unit = !IsMigratedFailClosed &&
                        TryPopTempUnit(tempUnits, catalogIndex, record, out UnitTraceabilityEntry found)
                            ? found
                            : CreateFailClosedUnit(catalogIndex, record);
                    EquipmentInstance enrichedEq = item.Instance
                        .WithTraceability(unit.UnitTraceability)
                        .WithGemTraceabilities(unit.GemTraceabilities);
                    enrichedItems.Add(new StashItem(item.LootId, 1, item.Slot, enrichedEq));
                }
                else if (def.GemDefinition != null)
                {
                    List<LootTraceabilityLot> lots = !IsMigratedFailClosed
                        ? TakeTempStackLots(tempStacks, catalogIndex, item.Amount)
                        : null;
                    if (lots == null || lots.Count == 0)
                    {
                        for (int u = 0; u < item.Amount; u++)
                            enrichedItems.Add(new StashItem(item.LootId, 1, -1, unitTraceability: FailClosedTownExtracted()));
                    }
                    else
                    {
                        int emitted = 0;
                        for (int k = 0; k < lots.Count; k++)
                        {
                            for (int u = 0; u < lots[k].Amount; u++)
                            {
                                enrichedItems.Add(new StashItem(item.LootId, 1, -1, unitTraceability: lots[k].Traceability));
                                emitted++;
                            }
                        }
                        while (emitted < item.Amount)
                        {
                            enrichedItems.Add(new StashItem(item.LootId, 1, -1, unitTraceability: FailClosedTownExtracted()));
                            emitted++;
                        }
                    }
                }
                else
                {
                    LootTraceabilityLot[] lots = !IsMigratedFailClosed &&
                        TakeTempStackLots(tempStacks, catalogIndex, item.Amount) is List<LootTraceabilityLot> foundLots
                            ? NormalizeLotsToAmount(foundLots, item.Amount)
                            : new[] { new LootTraceabilityLot(item.Amount, FailClosedTownExtracted()) };
                    enrichedItems.Add(new StashItem(item.LootId, item.Amount, item.Slot, traceabilityLots: lots));
                }
            }
        }

        foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
        {
            LootId eqId = rawPrepared.Get(slot);
            if (!eqId.IsValid) continue;
            EquipmentInstance rawInst = rawPrepared.GetInstance(slot) ?? new EquipmentInstance(null, null);
            LootTraceability unitTrace = FailClosedTownExtracted();
            LootTraceability[] gemTraces = null;

            if (!IsMigratedFailClosed &&
                _equippedUnits.TryGetValue(new EquippedSlotKey(equipOwner, slot), out UnitTraceabilityEntry eqEntry))
            {
                unitTrace = eqEntry.UnitTraceability.IsValidWire ? eqEntry.UnitTraceability : FailClosedTownExtracted();
                gemTraces = eqEntry.GemTraceabilities;
            }

            EquipmentInstance updated = rawInst.WithTraceability(unitTrace).WithGemTraceabilities(gemTraces);
            enrichedPrepared = enrichedPrepared.With(slot, eqId, updated);
        }

        return true;
    }

    private void MoveEquippedToBackpackIfOccupied(
        RaidTraceabilityOwnerKey equipOwner,
        RaidTraceabilityOwnerKey backpack,
        EquipmentSlot slot,
        int expectedCatalogIndex,
        EquipmentUnitNetworkData expectedRecord)
    {
        if (slot == EquipmentSlot.None) return;
        var key = new EquippedSlotKey(equipOwner, slot);
        if (_equippedUnits.TryGetValue(key, out UnitTraceabilityEntry existing))
        {
            _equippedUnits.Remove(key);
            AddOwnerUnit(backpack, existing);
        }
        else if (expectedCatalogIndex >= 0)
        {
            AddOwnerUnit(backpack, CreateFailClosedUnit(expectedCatalogIndex, expectedRecord));
        }
    }

    private void PromotePendingParticipant(RaidParticipantId participantId, EntityId playerEntityId)
    {
        RaidTraceabilityOwnerKey pendingBag = RaidTraceabilityOwnerKey.PendingBackpack(participantId);
        RaidTraceabilityOwnerKey liveBag = RaidTraceabilityOwnerKey.PlayerBackpack(playerEntityId);
        MoveOwnerStacks(pendingBag, liveBag);
        MoveOwnerUnits(pendingBag, liveBag);

        RaidTraceabilityOwnerKey pendingEq = RaidTraceabilityOwnerKey.PendingEquipment(participantId);
        RaidTraceabilityOwnerKey liveEq = RaidTraceabilityOwnerKey.PlayerEquipment(playerEntityId);
        foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
        {
            var oldKey = new EquippedSlotKey(pendingEq, slot);
            if (_equippedUnits.TryGetValue(oldKey, out UnitTraceabilityEntry entry))
            {
                _equippedUnits.Remove(oldKey);
                _equippedUnits[new EquippedSlotKey(liveEq, slot)] = entry;
            }
        }
    }

    private void MoveOwnerStacks(RaidTraceabilityOwnerKey fromOwner, RaidTraceabilityOwnerKey toOwner)
    {
        var keys = new List<OwnerItemKey>();
        foreach (OwnerItemKey k in _stackLots.Keys)
            if (k.Owner.Equals(fromOwner)) keys.Add(k);
        for (int i = 0; i < keys.Count; i++)
        {
            OwnerItemKey oldKey = keys[i];
            List<LootTraceabilityLot> lots = _stackLots[oldKey];
            _stackLots.Remove(oldKey);
            AddStackLots(toOwner, oldKey.CatalogIndex, lots);
        }
    }

    private void MoveOwnerUnits(RaidTraceabilityOwnerKey fromOwner, RaidTraceabilityOwnerKey toOwner)
    {
        var keys = new List<OwnerItemKey>();
        foreach (OwnerItemKey k in _ownerUnits.Keys)
            if (k.Owner.Equals(fromOwner)) keys.Add(k);
        for (int i = 0; i < keys.Count; i++)
        {
            OwnerItemKey oldKey = keys[i];
            List<UnitTraceabilityEntry> units = _ownerUnits[oldKey];
            _ownerUnits.Remove(oldKey);
            for (int u = 0; u < units.Count; u++) AddOwnerUnit(toOwner, units[u]);
        }
    }

    private void ClearPlayerState(EntityId playerEntityId)
    {
        RaidTraceabilityOwnerKey backpack = RaidTraceabilityOwnerKey.PlayerBackpack(playerEntityId);
        RaidTraceabilityOwnerKey equipOwner = RaidTraceabilityOwnerKey.PlayerEquipment(playerEntityId);
        var stackKeys = new List<OwnerItemKey>();
        foreach (OwnerItemKey k in _stackLots.Keys)
            if (k.Owner.Equals(backpack)) stackKeys.Add(k);
        foreach (OwnerItemKey k in stackKeys) _stackLots.Remove(k);

        var unitKeys = new List<OwnerItemKey>();
        foreach (OwnerItemKey k in _ownerUnits.Keys)
            if (k.Owner.Equals(backpack)) unitKeys.Add(k);
        foreach (OwnerItemKey k in unitKeys) _ownerUnits.Remove(k);

        foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
            _equippedUnits.Remove(new EquippedSlotKey(equipOwner, slot));
    }

    private string ResolvePlayerIdOrEmpty(uint rawEntityId) =>
        _playerEntityProfiles.TryGetValue(rawEntityId, out ProfileId profile) && profile.IsValid
            ? profile.Value
            : string.Empty;

    private static bool IsUnacquiredDungeon(in LootTraceability trace) =>
        string.Equals(trace.Origin, ItemProvenance.WireDungeon, StringComparison.Ordinal) &&
        string.IsNullOrEmpty(trace.AcquisitionRunId) &&
        string.IsNullOrEmpty(trace.AcquiredByPlayerId);

    private void StampDungeonAcquirerOnUnit(UnitTraceabilityEntry entry, string acquirerPlayerId)
    {
        if (string.IsNullOrEmpty(acquirerPlayerId) || string.IsNullOrEmpty(RaidRunId)) return;
        if (IsUnacquiredDungeon(entry.UnitTraceability))
        {
            entry.UnitTraceability = LootTraceability.CreateDungeon(RaidRunId, acquirerPlayerId);
        }

        if (entry.GemTraceabilities == null) return;
        for (int i = 0; i < entry.GemTraceabilities.Length; i++)
        {
            if (IsUnacquiredDungeon(entry.GemTraceabilities[i]))
            {
                entry.GemTraceabilities[i] = LootTraceability.CreateDungeon(RaidRunId, acquirerPlayerId);
            }
        }
    }

    private void AddStackLots(RaidTraceabilityOwnerKey owner, int catalogIndex, IReadOnlyList<LootTraceabilityLot> incoming, bool coalesce = true)
    {
        if (incoming == null || incoming.Count == 0) return;
        var key = new OwnerItemKey(owner, catalogIndex);
        if (!_stackLots.TryGetValue(key, out List<LootTraceabilityLot> existing))
        {
            existing = new List<LootTraceabilityLot>();
            _stackLots[key] = existing;
        }

        if (coalesce)
        {
            LootTraceabilityLot[] merged = LootTraceabilityLotRules.Merge(existing, incoming);
            existing.Clear();
            existing.AddRange(merged);
        }
        else
        {
            existing.AddRange(incoming);
        }
    }

    private List<LootTraceabilityLot> TakeStackLots(RaidTraceabilityOwnerKey owner, int catalogIndex, int amount)
    {
        var key = new OwnerItemKey(owner, catalogIndex);
        if (!_stackLots.TryGetValue(key, out List<LootTraceabilityLot> existing) || existing.Count == 0)
            return null;

        int available = LootTraceabilityLotRules.TotalAmount(existing);
        if (available < amount)
        {
            var all = new List<LootTraceabilityLot>(existing);
            _stackLots.Remove(key);
            LootTraceability fallback = _dungeonSpawnedOwners.Contains(owner)
                ? UnacquiredDungeon()
                : FailClosedTownExtracted();
            all.Add(new LootTraceabilityLot(amount - available, fallback));
            return all;
        }

        if (!LootTraceabilityLotRules.TryTakeByPriority(existing, amount, out LootTraceabilityLot[] taken, out LootTraceabilityLot[] remaining))
            return null;

        if (remaining.Length == 0) _stackLots.Remove(key);
        else
        {
            existing.Clear();
            existing.AddRange(remaining);
        }

        return new List<LootTraceabilityLot>(taken);
    }

    private void AddOwnerUnit(RaidTraceabilityOwnerKey owner, UnitTraceabilityEntry entry)
    {
        var key = new OwnerItemKey(owner, entry.CatalogIndex);
        if (!_ownerUnits.TryGetValue(key, out List<UnitTraceabilityEntry> list))
        {
            list = new List<UnitTraceabilityEntry>();
            _ownerUnits[key] = list;
        }

        list.Add(entry);
    }

    private bool TryFindOwnerUnit(RaidTraceabilityOwnerKey owner, int catalogIndex, EquipmentUnitNetworkData record, out UnitTraceabilityEntry entry)
    {
        entry = null;
        var key = new OwnerItemKey(owner, catalogIndex);
        if (!_ownerUnits.TryGetValue(key, out List<UnitTraceabilityEntry> list)) return false;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Record.Equals(record))
            {
                entry = list[i];
                return true;
            }
        }
        return false;
    }

    private bool TryTakeOwnerUnit(RaidTraceabilityOwnerKey owner, int catalogIndex, EquipmentUnitNetworkData record, out UnitTraceabilityEntry entry)
    {
        entry = null;
        var key = new OwnerItemKey(owner, catalogIndex);
        if (!_ownerUnits.TryGetValue(key, out List<UnitTraceabilityEntry> list) || list.Count == 0) return false;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Record.Equals(record))
            {
                entry = list[i];
                list.RemoveAt(i);
                if (list.Count == 0) _ownerUnits.Remove(key);
                return true;
            }
        }
        return false;
    }

    private bool TryTakeEquippedMatching(RaidTraceabilityOwnerKey equipOwner, int catalogIndex, EquipmentUnitNetworkData record, out UnitTraceabilityEntry entry)
    {
        entry = null;
        foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
        {
            var key = new EquippedSlotKey(equipOwner, slot);
            if (_equippedUnits.TryGetValue(key, out UnitTraceabilityEntry current) &&
                current.CatalogIndex == catalogIndex &&
                current.Record.Equals(record))
            {
                entry = current;
                _equippedUnits.Remove(key);
                return true;
            }
        }
        return false;
    }

    private Dictionary<int, List<LootTraceabilityLot>> CloneOwnerStacks(RaidTraceabilityOwnerKey owner)
    {
        var clone = new Dictionary<int, List<LootTraceabilityLot>>();
        foreach (KeyValuePair<OwnerItemKey, List<LootTraceabilityLot>> kvp in _stackLots)
        {
            if (!kvp.Key.Owner.Equals(owner)) continue;
            clone[kvp.Key.CatalogIndex] = new List<LootTraceabilityLot>(kvp.Value);
        }
        return clone;
    }

    private Dictionary<int, List<UnitTraceabilityEntry>> CloneOwnerUnits(RaidTraceabilityOwnerKey owner)
    {
        var clone = new Dictionary<int, List<UnitTraceabilityEntry>>();
        foreach (KeyValuePair<OwnerItemKey, List<UnitTraceabilityEntry>> kvp in _ownerUnits)
        {
            if (!kvp.Key.Owner.Equals(owner)) continue;
            clone[kvp.Key.CatalogIndex] = new List<UnitTraceabilityEntry>(kvp.Value);
        }
        return clone;
    }

    private static List<LootTraceabilityLot> TakeTempStackLots(Dictionary<int, List<LootTraceabilityLot>> map, int catalogIndex, int amount)
    {
        if (!map.TryGetValue(catalogIndex, out List<LootTraceabilityLot> lots) || lots.Count == 0) return null;
        int available = LootTraceabilityLotRules.TotalAmount(lots);
        if (available < amount) return null;
        if (!LootTraceabilityLotRules.TryTakeByPriority(lots, amount, out LootTraceabilityLot[] taken, out LootTraceabilityLot[] remaining))
            return null;
        lots.Clear();
        lots.AddRange(remaining);
        return new List<LootTraceabilityLot>(taken);
    }

    private static bool TryPopTempUnit(Dictionary<int, List<UnitTraceabilityEntry>> map, int catalogIndex, EquipmentUnitNetworkData record, out UnitTraceabilityEntry unit)
    {
        unit = null;
        if (!map.TryGetValue(catalogIndex, out List<UnitTraceabilityEntry> list)) return false;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Record.Equals(record))
            {
                unit = list[i];
                list.RemoveAt(i);
                return true;
            }
        }
        return false;
    }

    private static LootTraceabilityLot[] NormalizeLotsToAmount(IReadOnlyList<LootTraceabilityLot> lots, int amount)
    {
        if (lots == null || lots.Count == 0)
            return new[] { new LootTraceabilityLot(amount, FailClosedTownExtracted()) };

        int total = LootTraceabilityLotRules.TotalAmount(lots);
        if (total == amount)
            return LootTraceabilityLotRules.Coalesce(lots);

        if (total > amount && LootTraceabilityLotRules.TryTakeByPriority(lots, amount, out LootTraceabilityLot[] taken, out _))
            return LootTraceabilityLotRules.Coalesce(taken);

        var padded = new List<LootTraceabilityLot>(lots.Count + 1);
        padded.AddRange(lots);
        padded.Add(new LootTraceabilityLot(amount - total, FailClosedTownExtracted()));
        return LootTraceabilityLotRules.Coalesce(padded);
    }

    private static int CountSocketsInRecord(LootDefinitionCatalog catalog, int catalogIndex, in EquipmentUnitNetworkData record)
    {
        if (catalog == null || record.IsEmpty || !catalog.TryGetByIndex(catalogIndex, out LootDefinition def)) return 0;
        if (def.Category == LootCategory.Weapon && def.WeaponDefinition != null &&
            record.TryResolveWeapon(def.WeaponDefinition.NaturalScalingAttribute, catalog, out WeaponInstanceModifiers mods, out _))
            return mods.GemSocketCount;
        if (GemSocketRules.TryGetPieceKind(def.Category, out GemSocketPieceKind kind) &&
            record.TryResolve(kind, catalog, out GemSocketSet sockets, out _, out _, out _))
            return sockets.Count;
        return 0;
    }

    private static UnitTraceabilityEntry CreateFailClosedUnit(int catalogIndex, in EquipmentUnitNetworkData record) =>
        new()
        {
            CatalogIndex = catalogIndex,
            Record = record,
            UnitTraceability = FailClosedTownExtracted(),
            GemTraceabilities = Array.Empty<LootTraceability>()
        };

    internal static LootTraceability UnacquiredDungeon() =>
        new(ItemProvenance.WireDungeon, string.Empty, string.Empty, false, string.Empty, string.Empty);

    internal static LootTraceability FailClosedTownExtracted() =>
        LootTraceability.CreateTown(string.Empty).MarkFirstExtraction(string.Empty, string.Empty);
}
