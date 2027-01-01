using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Owns the player's temporary physical inventory. Quantity and Raid origin live together
/// in each replicated slot; aggregate snapshots are detached projections, never a second store.
/// State Authority is the only writer. Proxies may read slots and aggregate quantities.
/// </summary>
[DisallowMultipleComponent]
public sealed class PlayerLootReceiver : NetworkBehaviour,
    IInventoryReadSource, ILootReceiver, ILootExtractor, ILootContentReader,
    ILootQuantityReader, ILootSlotCapacityReader, ILootPickupFeedbackSink,
    IRaidLootOriginSource, IRaidLootOriginReceiver
{
    public const int MaxCatalogEntries = RaidLootOriginPackedBuffer.MaximumCatalogEntries;
    public const int MaxDistinctLootTypes = LootInventoryRules.PhysicalSlotCount;
    public const int PhysicalSlotCount = LootInventoryRules.PhysicalSlotCount;
    private const int OriginCount = RaidLootOriginPackedBuffer.MaximumPlayerOrigins + 1;

    [SerializeField] private LootDefinitionCatalog _lootCatalog;
    [SerializeField, Range(1, PhysicalSlotCount)] private int _slotCapacity = PhysicalSlotCount;

    [Networked, Capacity(PhysicalSlotCount)]
    private NetworkArray<LootInventorySlot> LootInventory => default;

    /// <summary>
    /// The two-word equipment unit record per physical slot (ItemInstanceArchitecture section 6.4: sockets, weapon scaling
    /// and armor level). Written only together with <see cref="LootInventory"/>; every equipment piece, plain ones
    /// included, is one unit of quantity 1 with its record (the zero record when plain); empty for non-equipment and holes.
    /// Host Migration restores it with <c>CopyStateFrom</c>; <c>Spawned()</c> never rebuilds it.
    /// </summary>
    [Networked, Capacity(PhysicalSlotCount)]
    private NetworkArray<EquipmentUnitNetworkData> LootModifiers => default;

    [Networked] public int LootChangeSequence { get; private set; }

    private EntityRegistry _registry;
    private ICharacter _character;
    private PlayerExtractionController _extractionController;
    private PlayerRaidLootOriginState _raidOriginState;
    private PlayerCharacter _player;
    private PlayerMovementNetworkController _movement;
    private PlayerCombatNetworkController _combat;
    private PlayerAbilityRuntimeNetworkController _abilityRuntime;
    private PlayerInteractionNetworkController _interaction;
    private NetworkMatchController _matchController;
    private bool _isRegistered;
    private EntityId _registeredId;
    private readonly Queue<LootGrantPresentationEvent> _pendingPresentationEvents = new();
    private int _lastNotifiedLootRevision;

    public LootDefinitionCatalog LootCatalog => _lootCatalog;
    public event Action<LootGrantPresentationEvent> LootGranted;
    public event Action Changed;
    public int Revision => LootChangeSequence;
    public bool IsRaidLootOriginAware => _raidOriginState != null;

    /// <summary>
    /// Production capacity is 30. A lower serialized/test limit restricts occupied slots,
    /// not addresses or storage length. Lowering it never compacts or discards existing state.
    /// </summary>
    public int SlotCapacity => _slotCapacity;
    public int OccupiedSlotCount
    {
        get
        {
            int count = 0;
            for (int index = 0; index < PhysicalSlotCount; index++)
                if (!LootInventory[index].IsEmpty) count++;
            return count;
        }
    }

    public int DistinctLootCount
    {
        get
        {
            // Seven-bit catalog indices; no allocation or secondary mutable count.
            Span<bool> seen = stackalloc bool[MaxCatalogEntries];
            seen.Clear();
            int count = 0;
            for (int index = 0; index < PhysicalSlotCount; index++)
            {
                LootInventorySlot slot = LootInventory[index];
                if (!slot.IsValid || seen[slot.CatalogIndex]) continue;
                seen[slot.CatalogIndex] = true;
                count++;
            }
            return count;
        }
    }

    public new EntityId Id => _character != null ? _character.Id : default;

    /// <summary>Reads one stable physical address, including an empty slot, without authority.</summary>
    public bool TryGetInventorySlot(int slotIndex, out LootInventorySlot slot)
    {
        slot = default;
        if (slotIndex < 0 || slotIndex >= PhysicalSlotCount) return false;
        slot = LootInventory[slotIndex];
        return slot.IsEmpty || slot.IsValid;
    }

    /// <summary>Reads the unit record of one physical address without authority (zero for holes and non-equipment).</summary>
    public bool TryGetInventorySlotRecord(int slotIndex, out EquipmentUnitNetworkData record)
    {
        record = default;
        if (slotIndex < 0 || slotIndex >= PhysicalSlotCount) return false;
        record = LootModifiers[slotIndex];
        return true;
    }

    /// <summary>
    /// One-word view of <see cref="TryGetInventorySlotRecord"/> for owners that still carry the weapon word (container,
    /// pickup, extraction until T6a-3 and T6a-5). Returns false, with an empty word, when the record cannot be represented
    /// there (sockets or a level on a non-weapon, more than two weapon sockets): it never truncates.
    /// </summary>
    public bool TryGetInventorySlotModifiers(int slotIndex, out WeaponInstanceModifiersNetworkData modifiers)
    {
        modifiers = default;
        if (!TryGetInventorySlotRecord(slotIndex, out EquipmentUnitNetworkData record)) return false;
        if (record.IsEmpty) return true;
        LootInventorySlot slot = LootInventory[slotIndex];
        return slot.IsValid && TryNarrowUnit(slot.CatalogIndex, record, out modifiers);
    }

    private void Awake()
    {
        _character = GetComponent<ICharacter>();
        _extractionController = GetComponent<PlayerExtractionController>();
        _raidOriginState = GetComponent<PlayerRaidLootOriginState>();
        _player = GetComponent<PlayerCharacter>();
        _movement = GetComponent<PlayerMovementNetworkController>();
        _combat = GetComponent<PlayerCombatNetworkController>();
        _abilityRuntime = GetComponent<PlayerAbilityRuntimeNetworkController>();
        _interaction = GetComponent<PlayerInteractionNetworkController>();
    }

    public override void Spawned()
    {
        // Never initialize or repack slots here: CopyStateFrom owns restore storage.
        ResetSortState();
        _lastNotifiedLootRevision = LootChangeSequence;
        if (!ValidateDependencies() || !HasStateAuthority) return;
        _registry = Runner.GetComponent<EntityRegistry>();
        if (_registry == null)
        {
            Debug.LogError($"{nameof(PlayerLootReceiver)}: EntityRegistry was not found on the NetworkRunner.", this);
            return;
        }
        _registeredId = Id;
        _isRegistered = _registry.TryRegisterLootReceiver(_registeredId, this);
        if (_isRegistered && _admittedParticipantId.IsValid && Runner != null &&
            RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger))
        {
            ledger.BindParticipantEntity(_admittedParticipantId, _registeredId);
        }
        if (!_isRegistered)
            Debug.LogError($"{nameof(PlayerLootReceiver)}: Failed to register to {nameof(EntityRegistry)} with ID {_registeredId}.", this);
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        if (_isRegistered && _registry != null)
            _registry.TryUnregisterLootReceiver(_registeredId, this);
        _isRegistered = false;
        _pendingPresentationEvents.Clear();
        ResetSortState();
    }

    public override void Render()
    {
        if (_lastNotifiedLootRevision != LootChangeSequence)
        {
            _lastNotifiedLootRevision = LootChangeSequence;
            Changed?.Invoke();
        }
        // Dequeue before the null-conditional invoke: without a subscriber, `?.` would skip
        // evaluating the argument and this loop would never drain.
        while (_pendingPresentationEvents.Count > 0)
        {
            LootGrantPresentationEvent grantEvent = _pendingPresentationEvents.Dequeue();
            LootGranted?.Invoke(grantEvent);
        }
    }

    public LootTransferFailureReason ValidateReceive(in LootTransferRequest request)
    {
        LootTransferFailureReason failure = ValidateRequest(request, receiving: true, out int catalogIndex);
        if (failure != LootTransferFailureReason.None) return failure;
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        if (!TryReadSlots(slots)) return LootTransferFailureReason.ContainerUnavailable;
        if (!_lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition) ||
            definition.StackMax <= 0 || definition.MaxTransportable < 0)
            return LootTransferFailureReason.ContainerUnavailable;
        if (!TryGetTotal(slots, catalogIndex, out int current)) return LootTransferFailureReason.Overflow;
        if (current > int.MaxValue - request.RequestedAmount) return LootTransferFailureReason.Overflow;
        if (definition.MaxTransportable > 0 && request.RequestedAmount > definition.MaxTransportable - current)
            return LootTransferFailureReason.MaxTransportableExceeded;
        if (!IsRaidLootOriginAware)
            return LootInventoryRules.ValidateReceive(slots, catalogIndex, RaidLootOrigin.Dungeon,
                definition.StackMax, definition.MaxTransportable, request.RequestedAmount, _slotCapacity);

        // The ordinary request has no origin. This necessary upper bound must not reject a
        // full inventory's compatible Player partial stack by assuming Dungeon. Exact joint
        // capacity (including competition for holes) is checked with the resolved payload below.
        int occupied = 0;
        long capacity = 0;
        foreach (LootInventorySlot slot in slots)
        {
            if (slot.IsEmpty) continue;
            occupied++;
            if (slot.CatalogIndex == catalogIndex) capacity += definition.StackMax - slot.Quantity;
        }
        capacity += (long)Math.Max(0, _slotCapacity - occupied) * definition.StackMax;
        return request.RequestedAmount > capacity ? LootTransferFailureReason.InventoryFull : LootTransferFailureReason.None;
    }

    /// <summary>Builds an exact-address request without substituting another stack or revision.</summary>
    public LootTransferFailureReason ResolveInventorySlotExtraction(EntityId destinationId, LootId lootId,
        LootTransferQuantityMode quantityMode, int sourceInventorySlotIndex, int expectedInventoryRevision,
        int simulationTick, out LootTransferRequest request) =>
        ResolveInventorySlotExtraction(destinationId, lootId, quantityMode, sourceInventorySlotIndex,
            expectedInventoryRevision, 0, simulationTick, out request);

    /// <summary>Same exact-address resolution, also accepting a validated exact partial amount.</summary>
    public LootTransferFailureReason ResolveInventorySlotExtraction(EntityId destinationId, LootId lootId,
        LootTransferQuantityMode quantityMode, int sourceInventorySlotIndex, int expectedInventoryRevision,
        int exactAmount, int simulationTick, out LootTransferRequest request)
    {
        request = default;
        if (!LootTransferRequest.IsValidInventorySlotAddress(sourceInventorySlotIndex, expectedInventoryRevision))
            return LootTransferFailureReason.InvalidLoot;
        var unit = new LootTransferRequest(Id, destinationId, lootId, 1, simulationTick,
            sourceInventorySlotIndex, expectedInventoryRevision);
        LootTransferFailureReason failure = ValidateExtraction(unit);
        if (failure != LootTransferFailureReason.None) return failure;
        failure = LootTransferQuantityResolver.Resolve(quantityMode,
            LootInventory[sourceInventorySlotIndex].Quantity, exactAmount, out int amount);
        if (failure != LootTransferFailureReason.None) return failure;
        request = new LootTransferRequest(Id, destinationId, lootId, amount, simulationTick,
            sourceInventorySlotIndex, expectedInventoryRevision);
        return LootTransferFailureReason.None;
    }

    public LootTransferFailureReason ValidateExtraction(in LootTransferRequest request)
    {
        LootTransferFailureReason failure = ValidateRequest(request, receiving: false, out int catalogIndex);
        if (failure != LootTransferFailureReason.None) return failure;
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        if (!TryReadSlots(slots)) return LootTransferFailureReason.ContainerUnavailable;
        if (request.HasInventorySlotAddress)
        {
            return ValidateAddressedSlot(slots, catalogIndex, request);
        }
        if (!TryGetTotal(slots, catalogIndex, out int amount)) return LootTransferFailureReason.Overflow;
        if (amount < request.RequestedAmount) return LootTransferFailureReason.InsufficientAmount;
        return LootTransferFailureReason.None;
    }

    public void CommitReceive(in LootTransferRequest request)
    {
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        Span<EquipmentUnitNetworkData> modifiers = stackalloc EquipmentUnitNetworkData[PhysicalSlotCount];
        if (IsRaidLootOriginAware || ValidateReceive(request) != LootTransferFailureReason.None ||
            !TryReadState(slots, modifiers) || !_lootCatalog.TryGetIndex(request.LootId, out int catalogIndex) ||
            TryReceiveOrigin(slots, modifiers, catalogIndex, RaidLootOrigin.Dungeon, request.RequestedAmount, default) !=
            LootTransferFailureReason.None)
        {
            FailCommitContract(nameof(CommitReceive));
            return;
        }
        WriteSlots(slots, modifiers);
    }

    public void CommitExtraction(in LootTransferRequest request)
    {
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        Span<EquipmentUnitNetworkData> modifiers = stackalloc EquipmentUnitNetworkData[PhysicalSlotCount];
        if (IsRaidLootOriginAware || ValidateExtraction(request) != LootTransferFailureReason.None ||
            !TryReadState(slots, modifiers) || !_lootCatalog.TryGetIndex(request.LootId, out int catalogIndex) ||
            !TryExtractInventoryRequest(slots, modifiers, catalogIndex, request, null, default))
        {
            FailCommitContract(nameof(CommitExtraction));
            return;
        }
        WriteSlots(slots, modifiers);
    }

    public LootTransferFailureReason ValidateRaidLootOriginReceive(in LootTransferRequest request, RaidLootOriginTransfer transfer)
    {
        LootTransferFailureReason failure = ValidateReceive(request);
        if (failure != LootTransferFailureReason.None) return failure;
        if (!IsRaidLootOriginAware || !IsExactTransfer(transfer, request.RequestedAmount))
            return LootTransferFailureReason.ContainerUnavailable;
        return TryGetCarriedUnit(request.LootId, transfer, out EquipmentUnitNetworkData unit)
            ? ValidateRaidReceiveCore(request, transfer, unit)
            : LootTransferFailureReason.InvalidLoot;
    }

    /// <summary>
    /// Same validation for a unit that travels as its two-word record instead of the one-word carrier of
    /// <paramref name="transfer"/> (an equipment move inside the player: Inventory to slot and back). The transfer
    /// supplies only the origin; its modifiers are ignored.
    /// </summary>
    internal LootTransferFailureReason ValidateRaidLootOriginReceive(in LootTransferRequest request,
        RaidLootOriginTransfer transfer, in EquipmentUnitNetworkData unit)
    {
        LootTransferFailureReason failure = ValidateReceive(request);
        if (failure != LootTransferFailureReason.None) return failure;
        if (!IsRaidLootOriginAware || !IsExactTransfer(transfer, request.RequestedAmount))
            return LootTransferFailureReason.ContainerUnavailable;
        return ValidateRaidReceiveCore(request, transfer, unit);
    }

    private LootTransferFailureReason ValidateRaidReceiveCore(in LootTransferRequest request,
        RaidLootOriginTransfer transfer, in EquipmentUnitNetworkData unit)
    {
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        Span<EquipmentUnitNetworkData> modifiers = stackalloc EquipmentUnitNetworkData[PhysicalSlotCount];
        if (!TryReadState(slots, modifiers) || !_lootCatalog.TryGetIndex(request.LootId, out int catalogIndex))
            return LootTransferFailureReason.ContainerUnavailable;
        return TryReceiveTransfer(slots, modifiers, catalogIndex, transfer, unit);
    }

    public void CommitRaidLootReceive(in LootTransferRequest request, RaidLootOriginTransfer transfer)
    {
        if (!TryGetCarriedUnit(request.LootId, transfer, out EquipmentUnitNetworkData unit))
        {
            FailCommitContract(nameof(CommitRaidLootReceive));
            return;
        }
        CommitRaidLootReceive(request, transfer, unit);
    }

    internal void CommitRaidLootReceive(in LootTransferRequest request, RaidLootOriginTransfer transfer,
        in EquipmentUnitNetworkData unit)
    {
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        Span<EquipmentUnitNetworkData> modifiers = stackalloc EquipmentUnitNetworkData[PhysicalSlotCount];
        if (ValidateRaidLootOriginReceive(request, transfer, unit) != LootTransferFailureReason.None ||
            !TryReadState(slots, modifiers) || !_lootCatalog.TryGetIndex(request.LootId, out int catalogIndex) ||
            TryReceiveTransfer(slots, modifiers, catalogIndex, transfer, unit) != LootTransferFailureReason.None)
        {
            FailCommitContract(nameof(CommitRaidLootReceive));
            return;
        }
        WriteSlots(slots, modifiers);
    }

    public void CommitRaidLootExtraction(in LootTransferRequest request, RaidLootOriginTransfer transfer)
    {
        if (!TryGetCarriedUnit(request.LootId, transfer, out EquipmentUnitNetworkData unit))
        {
            FailCommitContract(nameof(CommitRaidLootExtraction));
            return;
        }
        CommitRaidLootExtraction(request, transfer, unit);
    }

    internal void CommitRaidLootExtraction(in LootTransferRequest request, RaidLootOriginTransfer transfer,
        in EquipmentUnitNetworkData unit)
    {
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        Span<EquipmentUnitNetworkData> modifiers = stackalloc EquipmentUnitNetworkData[PhysicalSlotCount];
        if (!IsRaidLootOriginAware || ValidateExtraction(request) != LootTransferFailureReason.None ||
            !IsExactTransfer(transfer, request.RequestedAmount) || !TryReadState(slots, modifiers) ||
            !_lootCatalog.TryGetIndex(request.LootId, out int catalogIndex) ||
            !TryExtractInventoryRequest(slots, modifiers, catalogIndex, request, transfer, unit))
        {
            FailCommitContract(nameof(CommitRaidLootExtraction));
            return;
        }
        WriteSlots(slots, modifiers);
    }

    /// <summary>
    /// Splits part of one addressed physical stack into an empty addressed slot on State Authority.
    /// The captured revision rejects stale selections. The new stack keeps the source's item and
    /// Origin, so the aggregate quantity and every Raid Origin bucket are unchanged. All-or-nothing.
    /// </summary>
    public LootTransferFailureReason TrySplitStack(int sourceSlotIndex, int splitAmount,
        int destinationSlotIndex, int expectedInventoryRevision)
    {
        if (!HasStateAuthority) return LootTransferFailureReason.MissingAuthority;
        if (IsExtractionLocked() || expectedInventoryRevision != Revision)
            return LootTransferFailureReason.ContainerUnavailable;
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        Span<EquipmentUnitNetworkData> modifiers = stackalloc EquipmentUnitNetworkData[PhysicalSlotCount];
        if (!TryReadState(slots, modifiers)) return LootTransferFailureReason.ContainerUnavailable;
        LootTransferFailureReason failure = LootInventoryRules.TrySplit(
            slots, modifiers, sourceSlotIndex, splitAmount, destinationSlotIndex, _slotCapacity);
        if (failure != LootTransferFailureReason.None) return failure;
        WriteSlots(slots, modifiers);
        return LootTransferFailureReason.None;
    }

    public bool TryResolveRaidLootOriginTransfer(in LootTransferRequest request, out RaidLootOriginTransfer transfer) =>
        TryResolveRaidLootOriginTransfer(request, RaidLootOriginSelectionOrder.Canonical, out transfer);

    /// <summary>
    /// Resolves the origin transfer of the addressed or selected unit with its exact two-word record. Containers and ground
    /// pickups store the record since TASK-344 T6a-3, so every kind of unit, socketed or leveled, travels whole.
    /// </summary>
    public bool TryResolveRaidLootOriginTransfer(in LootTransferRequest request,
        RaidLootOriginSelectionOrder selectionOrder, out RaidLootOriginTransfer transfer)
    {
        transfer = null;
        if (!TryResolveInventoryUnitTransfer(request, selectionOrder, out RaidLootOriginTransfer origins,
                out EquipmentUnitNetworkData unit)) return false;
        transfer = origins.WithRecord(unit);
        return true;
    }

    /// <summary>
    /// Resolves the origin transfer and, apart from it, the exact two-word record of the addressed unit. The transfer carries
    /// no record: it is for the unit-aware commit methods of this receiver (moves inside the player), where the unit travels
    /// beside it.
    /// </summary>
    internal bool TryResolveInventoryUnitTransfer(in LootTransferRequest request, out RaidLootOriginTransfer transfer,
        out EquipmentUnitNetworkData unit) =>
        TryResolveInventoryUnitTransfer(request, RaidLootOriginSelectionOrder.Canonical, out transfer, out unit);

    private bool TryResolveInventoryUnitTransfer(in LootTransferRequest request,
        RaidLootOriginSelectionOrder selectionOrder, out RaidLootOriginTransfer transfer, out EquipmentUnitNetworkData unit)
    {
        transfer = null;
        unit = default;
        if (!IsRaidLootOriginAware || request.SourceId != Id || _lootCatalog == null ||
            (selectionOrder != RaidLootOriginSelectionOrder.Canonical && selectionOrder != RaidLootOriginSelectionOrder.PlayerFirst) ||
            !LootTransferRequest.IsValidInventorySource(request.SourceInventorySlotIndex, request.ExpectedInventoryRevision) ||
            !_lootCatalog.TryGetIndex(request.LootId, out int catalogIndex)) return false;
        if (request.HasInventorySlotAddress)
        {
            Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
            if (!request.IsValid || request.ExpectedInventoryRevision != Revision || !TryReadSlots(slots) ||
                ValidateAddressedSlot(slots, catalogIndex, request) != LootTransferFailureReason.None) return false;
            if (!RaidLootOriginTransfer.TryCreate(slots[request.SourceInventorySlotIndex].Origin,
                request.RequestedAmount, out transfer)) return false;
            unit = LootModifiers[request.SourceInventorySlotIndex];
            return true;
        }
        return TryResolveAggregateUnitTransfer(catalogIndex, request.RequestedAmount, selectionOrder, out transfer, out unit);
    }

    internal bool TryResolveInventoryTransfer(int catalogIndex, int amount,
        RaidLootOriginSelectionOrder selectionOrder, out RaidLootOriginTransfer transfer)
    {
        transfer = null;
        if (!TryResolveAggregateUnitTransfer(catalogIndex, amount, selectionOrder, out RaidLootOriginTransfer origins,
                out EquipmentUnitNetworkData unit)) return false;
        transfer = origins.WithRecord(unit);
        return true;
    }

    private bool TryResolveAggregateUnitTransfer(int catalogIndex, int amount,
        RaidLootOriginSelectionOrder selectionOrder, out RaidLootOriginTransfer transfer, out EquipmentUnitNetworkData unit)
    {
        transfer = null;
        unit = default;
        if (amount <= 0 || (selectionOrder != RaidLootOriginSelectionOrder.Canonical &&
            selectionOrder != RaidLootOriginSelectionOrder.PlayerFirst)) return false;
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        Span<int> quantities = stackalloc int[OriginCount];
        quantities.Clear();
        if (!TryReadSlots(slots) || !TryGetTotal(slots, catalogIndex, out int total) || total < amount) return false;
        bool isEquipment = IsEquipment(catalogIndex);
        for (int index = 0; index < PhysicalSlotCount; index++)
        {
            LootInventorySlot slot = slots[index];
            // Several equipment units can only move as plain units; one unit carries its own record.
            if (!slot.IsValid || slot.CatalogIndex != catalogIndex ||
                (isEquipment && amount > 1 && !LootModifiers[index].IsEmpty)) continue;
            quantities[OriginIndex(slot.Origin)] += slot.Quantity;
        }
        Span<int> selected = stackalloc int[OriginCount];
        selected.Clear();
        int remaining = amount;
        int count = 0;
        for (int step = 0; step < OriginCount && remaining > 0; step++)
        {
            int originIndex = selectionOrder == RaidLootOriginSelectionOrder.PlayerFirst
                ? (step + 1) % OriginCount : step;
            int taken = Math.Min(remaining, quantities[originIndex]);
            selected[originIndex] = taken;
            remaining -= taken;
            if (taken > 0) count++;
        }
        if (remaining > 0) return false;
        var buckets = new RaidLootOriginBucket[count];
        int destination = 0;
        for (int index = 0; index < OriginCount; index++)
            if (selected[index] > 0) buckets[destination++] = new RaidLootOriginBucket(OriginAt(index), selected[index]);
        if (isEquipment && amount == 1)
        {
            // The first unit of the selected origin is the one extraction removes.
            for (int index = 0; index < PhysicalSlotCount; index++)
            {
                LootInventorySlot slot = slots[index];
                if (!slot.IsValid || slot.CatalogIndex != catalogIndex || slot.Origin != buckets[0].Origin) continue;
                unit = LootModifiers[index];
                break;
            }
        }
        transfer = new RaidLootOriginTransfer(buckets);
        return true;
    }

    /// <summary>Finds the origin of the first unit of a template that carries exactly this record.</summary>
    internal bool TryFindInventoryUnit(int catalogIndex, in EquipmentUnitNetworkData unit, out RaidLootOrigin origin)
    {
        origin = default;
        for (int index = 0; index < PhysicalSlotCount; index++)
        {
            LootInventorySlot slot = LootInventory[index];
            if (!slot.IsValid || slot.CatalogIndex != catalogIndex || !LootModifiers[index].Equals(unit)) continue;
            origin = slot.Origin;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Preflights the complete equipment exchange on stack-local storage. Container equip
    /// passes no outgoing Inventory item; addressed equip removes only its selected physical unit.
    /// This writes nothing, including on a later displaced-item failure.
    /// </summary>
    internal bool CanApplyInventoryExchange(LootId? outgoingLootId, RaidLootOriginTransfer outgoing,
        IReadOnlyList<LootEntry?> incoming, IReadOnlyList<RaidLootOrigin> origins)
    {
        if (!HasStateAuthority) return false;
        LootTransferRequest? request = null;
        EquipmentUnitNetworkData outgoingUnit = default;
        if (outgoingLootId.HasValue)
        {
            if (!TryGetTransferTotal(outgoing, out int amount) ||
                !TryGetCarriedUnit(outgoingLootId.Value, outgoing, out outgoingUnit)) return false;
            request = new LootTransferRequest(Id, Id, outgoingLootId.Value, amount, 0);
        }
        return CanApplyInventoryExchangeCore(request, outgoing, outgoingUnit, incoming, origins, null);
    }

    internal bool CanApplyInventoryExchange(in LootTransferRequest outgoing, RaidLootOriginTransfer transfer,
        IReadOnlyList<LootEntry?> incoming, IReadOnlyList<RaidLootOrigin> origins) =>
        TryGetCarriedUnit(outgoing.LootId, transfer, out EquipmentUnitNetworkData unit) &&
        CanApplyInventoryExchangeCore(outgoing, transfer, unit, incoming, origins, null);

    /// <summary>
    /// Equipment exchange of two-word units: the removed Inventory unit and every displaced slot unit keep their record.
    /// <paramref name="incomingUnits"/> holds one record per incoming entry.
    /// </summary>
    internal bool CanApplyInventoryExchange(in LootTransferRequest outgoing, RaidLootOriginTransfer transfer,
        in EquipmentUnitNetworkData outgoingUnit, IReadOnlyList<LootEntry?> incoming,
        IReadOnlyList<RaidLootOrigin> origins, IReadOnlyList<EquipmentUnitNetworkData> incomingUnits) =>
        CanApplyInventoryExchangeCore(outgoing, transfer, outgoingUnit, incoming, origins, incomingUnits);

    /// <summary>Equipment exchange that removes nothing from Inventory (container equip) and receives displaced units.</summary>
    internal bool CanApplyInventoryExchange(IReadOnlyList<LootEntry?> incoming, IReadOnlyList<RaidLootOrigin> origins,
        IReadOnlyList<EquipmentUnitNetworkData> incomingUnits) =>
        HasStateAuthority && CanApplyInventoryExchangeCore(null, null, default, incoming, origins, incomingUnits);

    private bool CanApplyInventoryExchangeCore(LootTransferRequest? outgoing, RaidLootOriginTransfer transfer,
        in EquipmentUnitNetworkData outgoingUnit, IReadOnlyList<LootEntry?> incoming,
        IReadOnlyList<RaidLootOrigin> origins, IReadOnlyList<EquipmentUnitNetworkData> incomingUnits)
    {
        if (!HasStateAuthority || IsExtractionLocked() || !IsRaidLootOriginAware || incoming == null ||
            origins == null || incoming.Count != origins.Count ||
            (incomingUnits != null && incomingUnits.Count != incoming.Count)) return false;
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        Span<EquipmentUnitNetworkData> modifiers = stackalloc EquipmentUnitNetworkData[PhysicalSlotCount];
        if (!TryReadState(slots, modifiers)) return false;
        if (outgoing.HasValue)
        {
            LootTransferRequest request = outgoing.Value;
            if (ValidateExtraction(request) != LootTransferFailureReason.None ||
                !IsExactTransfer(transfer, request.RequestedAmount) ||
                !_lootCatalog.TryGetIndex(request.LootId, out int catalogIndex) ||
                !TryExtractInventoryRequest(slots, modifiers, catalogIndex, request, transfer, outgoingUnit)) return false;
        }
        for (int index = 0; index < incoming.Count; index++)
        {
            if (!incoming[index].HasValue) continue;
            LootEntry entry = incoming[index].Value;
            if (!entry.IsValid || !_lootCatalog.TryGetIndex(entry.LootId, out int incomingIndex)) return false;
            EquipmentUnitNetworkData incomingUnit = default;
            if (incomingUnits != null) incomingUnit = incomingUnits[index];
            else if (!TryEncodeModifiers(entry, out incomingUnit)) return false;
            if (TryReceiveOrigin(slots, modifiers, incomingIndex, origins[index], entry.Amount, incomingUnit) !=
                LootTransferFailureReason.None)
                return false;
        }
        return true;
    }

    public int GetLootAmount(LootId lootId)
    {
        if (_lootCatalog == null || !_lootCatalog.TryGetIndex(lootId, out int catalogIndex)) return 0;
        long total = 0;
        for (int index = 0; index < PhysicalSlotCount; index++)
        {
            LootInventorySlot slot = LootInventory[index];
            if (slot.IsValid && slot.CatalogIndex == catalogIndex) total += slot.Quantity;
        }
        return total <= int.MaxValue ? (int)total : 0;
    }

    /// <summary>
    /// The provenance this participant's carried units were admitted with (FIX-104). Host-side, non-networked data written once when the
    /// admission is materialized under State Authority: it adds no <c>[Networked]</c> state. A Host Migration restores the avatar
    /// without it, so every carried unit then resolves to Town (fail closed; the backend never upgrades a unit it did not admit).
    /// </summary>
    public IReadOnlyList<AdmittedProvenanceEntry> AdmittedProvenance => _admittedProvenance;

    private AdmittedProvenanceEntry[] _admittedProvenance = Array.Empty<AdmittedProvenanceEntry>();
    private RaidParticipantId _admittedParticipantId;

    /// <summary>Records the admitted provenance of the participant owning this avatar. Only State Authority writes it.</summary>
    public bool TrySetAdmittedProvenance(RaidParticipantId participantId, IReadOnlyList<AdmittedProvenanceEntry> entries)
    {
        if (!HasStateAuthority || !IsRaidLootOriginAware || !participantId.IsValid) return false;
        var copy = new List<AdmittedProvenanceEntry>(entries?.Count ?? 0);
        if (entries != null)
        {
            for (int index = 0; index < entries.Count; index++)
                if (entries[index].IsValid) copy.Add(entries[index]);
        }

        _admittedParticipantId = participantId;
        _admittedProvenance = copy.ToArray();
        if (_isRegistered && _registeredId.Value != 0 && Runner != null &&
            RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger))
        {
            ledger.BindParticipantEntity(participantId, _registeredId);
        }
        return true;
    }

    /// <summary>
    /// Units of <paramref name="lootId"/> held as Dungeon for the live mission counters: Raid Dungeon units plus carried units whose
    /// admitted provenance is Dungeon (CON_E_005, any expedition). <paramref name="sameExpedition"/> is the most units of one expedition
    /// (CON_E_006). Allocation free: it runs on every pickup, drop and transfer.
    /// </summary>
    internal bool TryGetRaidDungeonPossession(LootId lootId, out int anyExpedition, out int sameExpedition)
    {
        anyExpedition = 0;
        sameExpedition = 0;
        if (!lootId.IsValid || !IsRaidLootOriginAware || _lootCatalog == null ||
            !_lootCatalog.TryGetIndex(lootId, out int catalogIndex))
        {
            return false;
        }

        long dungeon = 0, own = 0;
        for (int index = 0; index < PhysicalSlotCount; index++)
        {
            LootInventorySlot slot = LootInventory[index];
            if (!slot.IsValid || slot.CatalogIndex != catalogIndex) continue;
            if (slot.Origin.IsDungeon) dungeon += slot.Quantity;
            else if (slot.Origin.IsPlayer && slot.Origin.PlayerParticipantId == _admittedParticipantId) own += slot.Quantity;
        }

        int raid = dungeon <= int.MaxValue ? (int)dungeon : int.MaxValue;
        ExtractionProvenanceResolver.CountCarriedDungeon(
            _admittedProvenance, lootId, own <= int.MaxValue ? (int)own : int.MaxValue, out int carried, out int bestCarried);
        long total = (long)raid + carried;
        anyExpedition = total <= int.MaxValue ? (int)total : int.MaxValue;
        sameExpedition = Math.Max(raid, bestCarried);
        return true;
    }

    public int GetDungeonOriginLootAmount(LootId lootId) =>
        TryGetRaidDungeonPossession(lootId, out int anyExpedition, out _) ? anyExpedition : 0;

    public IReadOnlyList<LootEntry> GetLootContent()
    {
        if (!TryGetLootContent(out IReadOnlyList<LootEntry> entries))
            throw new InvalidOperationException($"{nameof(PlayerLootReceiver)} cannot resolve the complete loot contents from its catalog.");
        return entries;
    }

    public bool TryGetLootContent(out IReadOnlyList<LootEntry> content)
    {
        content = Array.Empty<LootEntry>();
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        if (!TryReadSlots(slots)) return false;
        var entries = new List<LootEntry>();
        for (int index = 0; index < _lootCatalog.DefinitionCount; index++)
        {
            if (!TryGetTotal(slots, index, out int amount)) return false;
            if (amount == 0) continue;
            if (!_lootCatalog.TryGetByIndex(index, out LootDefinition definition)) return false;
            entries.Add(new LootEntry(definition.LootId, amount));
        }
        content = entries.AsReadOnly();
        return true;
    }

    internal bool TryGetRaidLootOriginEntries(out IReadOnlyList<RaidLootOriginEntry> entries)
    {
        entries = Array.Empty<RaidLootOriginEntry>();
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        if (!IsRaidLootOriginAware || !TryReadSlots(slots)) return false;
        var result = new List<RaidLootOriginEntry>();
        Span<int> quantities = stackalloc int[OriginCount];
        for (int catalogIndex = 0; catalogIndex < _lootCatalog.DefinitionCount; catalogIndex++)
        {
            quantities.Clear();
            if (!TryGetTotal(slots, catalogIndex, out _)) return false;
            foreach (LootInventorySlot slot in slots)
                if (slot.IsValid && slot.CatalogIndex == catalogIndex) quantities[OriginIndex(slot.Origin)] += slot.Quantity;
            for (int originIndex = 0; originIndex < OriginCount; originIndex++)
            {
                if (quantities[originIndex] == 0) continue;
                if (!_lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition)) return false;
                result.Add(new RaidLootOriginEntry(definition.LootId, OriginAt(originIndex), quantities[originIndex]));
            }
        }
        entries = result.AsReadOnly();
        return true;
    }

    internal bool TryGetCatalogIndex(LootId lootId, out int catalogIndex)
    {
        catalogIndex = -1;
        return _lootCatalog != null && _lootCatalog.TryGetIndex(lootId, out catalogIndex);
    }

    internal bool TryMatchesExactContent(IReadOnlyList<LootEntry> expected, out string error)
    {
        error = null;
        if (!TryGetLootContent(out IReadOnlyList<LootEntry> current))
        {
            error = "Current inventory cannot be resolved completely.";
            return false;
        }
        return TryCompareExactContent(expected, current, out error);
    }

    internal bool TryMatchesExactRaidContent(IReadOnlyList<LootEntry> expectedLoot,
        IReadOnlyList<RaidLootOriginEntry> expectedOrigins, out string error)
    {
        if (!TryMatchesExactContent(expectedLoot, out error) ||
            !TryGetRaidLootOriginEntries(out IReadOnlyList<RaidLootOriginEntry> currentOrigins) ||
            !RaidOriginEntriesEqual(expectedOrigins, currentOrigins))
        {
            error ??= "Raid inventory provenance differs from the expected snapshot.";
            return false;
        }
        return true;
    }

    internal bool TryClearExactContent(IReadOnlyList<LootEntry> expected, out string error)
    {
        error = null;
        if (!HasStateAuthority || IsRaidLootOriginAware)
        {
            error = "State Authority and a non-Raid inventory are required for quantity-only clear.";
            return false;
        }
        if (!TryMatchesExactContent(expected, out error)) return false;
        ClearSlots();
        return true;
    }

    internal bool TryClearExactRaidContent(IReadOnlyList<LootEntry> expectedLoot,
        IReadOnlyList<RaidLootOriginEntry> expectedOrigins, out string error)
    {
        error = null;
        if (!HasStateAuthority || !IsRaidLootOriginAware)
        {
            error = "Raid inventory clear requires State Authority and Raid origin composition.";
            return false;
        }
        if (!TryMatchesExactRaidContent(expectedLoot, expectedOrigins, out error)) return false;
        ClearSlots();
        return true;
    }

    public bool TryInitializeLoadout(IReadOnlyList<LootEntry> loadoutItems, out string error) =>
        TrySetLoadout(loadoutItems, RaidLootOrigin.Dungeon, raid: false, replace: false, out error);

    public bool TryInitializeRaidLoadout(IReadOnlyList<LootEntry> loadoutItems,
        RaidParticipantId participantId, out string error)
    {
        if (!RaidLootOrigin.TryCreatePlayer(participantId, out RaidLootOrigin origin))
        {
            error = "Raid loadout requires a valid admitted RaidParticipantId.";
            return false;
        }
        return TrySetLoadout(loadoutItems, origin, raid: true, replace: false, out error);
    }

    public bool TryForceSyncLoadout(IReadOnlyList<LootEntry> loadoutItems, out string error) =>
        TrySetLoadout(loadoutItems, RaidLootOrigin.Dungeon, raid: false, replace: true, out error);

    private bool TrySetLoadout(IReadOnlyList<LootEntry> entries, RaidLootOrigin origin,
        bool raid, bool replace, out string error)
    {
        error = null;
        if (!HasStateAuthority || IsExtractionLocked() || IsRaidLootOriginAware != raid ||
            !LootInventoryRules.IsValidSlotCapacity(_slotCapacity, PhysicalSlotCount))
        {
            error = "Loadout requires available State Authority, valid capacity and the matching Raid origin composition.";
            return false;
        }
        if (!RaidLoadoutRules.TryValidate(entries, _lootCatalog, _slotCapacity, out error)) return false;
        Span<LootInventorySlot> planned = stackalloc LootInventorySlot[PhysicalSlotCount];
        Span<EquipmentUnitNetworkData> plannedModifiers = stackalloc EquipmentUnitNetworkData[PhysicalSlotCount];
        planned.Clear();
        plannedModifiers.Clear();
        // Build and validate the complete physical loadout before writing any quantity/origin.
        for (int index = 0; index < entries.Count; index++)
        {
            LootEntry entry = entries[index];
            if (!_lootCatalog.TryGetIndex(entry.LootId, out int catalogIndex) ||
                !TryEncodeModifiers(entry, out EquipmentUnitNetworkData entryModifiers) ||
                TryReceiveOrigin(planned, plannedModifiers, catalogIndex, origin, entry.Amount, entryModifiers) !=
                LootTransferFailureReason.None)
            {
                error = "Loadout exceeds physical stack capacity or item transport limits.";
                return false;
            }
        }
        if (!replace && OccupiedSlotCount > 0)
        {
            // Preserve the non-Raid initialization's existing idempotent aggregate contract;
            // Raid admission is one-shot and never reconstructs origins on restored storage.
            if (!raid && TryMatchesExactContent(entries, out _)) return true;
            error = "Player loot inventory was already initialized.";
            return false;
        }
        WriteSlots(planned, plannedModifiers, advanceIfUnchanged: replace);
        return true;
    }

    public long CalculateTotalValue()
    {
        if (!TryCalculateTotalValue(out long total))
            throw new InvalidOperationException($"{nameof(PlayerLootReceiver)} cannot calculate a complete value from its catalog.");
        return total;
    }

    public bool TryCalculateTotalValue(out long total)
    {
        total = 0;
        return TryGetLootContent(out IReadOnlyList<LootEntry> content) &&
            LootInventoryValueCalculator.TryCalculate(content, _lootCatalog, out total);
    }

    public bool TryResolveDefinition(LootId lootId, out LootDefinition definition)
    {
        definition = null;
        return _lootCatalog != null && _lootCatalog.TryGet(lootId.Value, out definition);
    }

    public void PublishPickupGrant(in LootTransferRequest request)
    {
        if (!HasStateAuthority || request.DestinationId != Id || request.SourceId.Value == 0 ||
            request.RequestedAmount <= 0 || _lootCatalog == null ||
            !_lootCatalog.TryGetIndex(request.LootId, out int definitionIndex))
        {
            Debug.LogError($"{nameof(PlayerLootReceiver)}: Invalid pickup feedback contract.", this);
            throw new InvalidOperationException("Pickup feedback requires a successfully committed request on State Authority.");
        }
        RPC_ReceiveLootGrant(LootChangeSequence, request.SourceId.Value, definitionIndex, request.RequestedAmount, request.SimulationTick);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_ReceiveLootGrant(int sequence, int sourceIdValue, int definitionIndex, int amount, int simulationTick)
    {
        if (_lootCatalog == null || !_lootCatalog.TryGetByIndex(definitionIndex, out LootDefinition definition))
        {
            Debug.LogError($"{nameof(PlayerLootReceiver)}: Cannot resolve loot grant index {definitionIndex} for local presentation.", this);
            return;
        }
        _pendingPresentationEvents.Enqueue(new LootGrantPresentationEvent(
            sequence, new EntityId(sourceIdValue), Id, definition.LootId, amount, simulationTick));
    }

    // ---- Raid socketing from the backpack (TASK-344 T6b) ---------------------------------------------------------------

    private uint _socketNextSequence;
    private uint _socketInFlight;
    private uint _socketLastProcessed;
    private uint _socketPendingSequence;
    private RaidGemSocketRequest _socketPending;

    /// <summary>Raised on Input Authority when State Authority answers a socketing request (None means it was installed).</summary>
    public event Action<RaidGemSocketFailure> GemSocketResolved;

    private uint _sortNextSequence;
    private uint _sortInFlight;
    private uint _sortPendingSequence;
    private uint _sortLastProcessed;
    private int _sortPendingRevision;
    private int _activeAltarRitualCount;

    public bool HasSocketRequestInFlight => _socketInFlight != 0;
    public bool HasSortRequestInFlight => _sortInFlight != 0;
    internal bool HasActiveAltarRitual => _activeAltarRitualCount > 0;
    internal void NotifyAltarRitualStarted() => _activeAltarRitualCount++;
    internal void NotifyAltarRitualEnded() => _activeAltarRitualCount = Math.Max(0, _activeAltarRitualCount - 1);
    public event Action<LootTransferFailureReason> SortResolved;

    private void ResetSortState()
    {
        _sortNextSequence = 0;
        _sortInFlight = 0;
        _sortPendingSequence = 0;
        _sortLastProcessed = 0;
        _sortPendingRevision = -1;
        _activeAltarRitualCount = 0;
    }

    private bool CanActForSort()
    {
        if (_matchController == null && Runner != null) _matchController = Runner.GetComponent<NetworkMatchController>();
        return _character != null && _character.IsAlive &&
            !HostMigrationLootGate.IsSuspended(Runner) &&
            !PlayerDownedGate.IsDowned(_character) &&
            !PlayerConsumptionGate.IsConsuming(_character) &&
            !PlayerStunGate.IsStunned(_character) &&
            !IsExtractionLocked() &&
            (_matchController == null || _matchController.Phase == NetworkMatchController.MatchPhase.InProgress);
    }

    /// <summary>
    /// Input Authority entry: asks State Authority to sort and compact the Raid backpack using the shared
    /// <see cref="StashDisplayOrder"/> comparator. Nothing changes locally; State Authority validates and commits in one write.
    /// </summary>
    public bool TryRequestSort(int expectedInventoryRevision)
    {
        if (!HasInputAuthority || HasSortRequestInFlight || HasSocketRequestInFlight || _lootCatalog == null ||
            expectedInventoryRevision < 0 || !CanActForSort()) return false;
        uint sequence = unchecked(++_sortNextSequence);
        if (sequence == 0) sequence = ++_sortNextSequence;
        _sortInFlight = sequence;
        RpcInvokeInfo result = RPC_RequestSort(sequence, expectedInventoryRevision);
        bool accepted = result.SendMessageResult == RpcSendMessageResult.Sent ||
            HasStateAuthority && result.LocalInvokeResult == RpcLocalInvokeResult.Invoked;
        if (!accepted)
        {
            _sortInFlight = 0;
            return false;
        }
        return true;
    }

    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority, InvokeLocal = true, HostMode = RpcHostMode.SourceIsHostPlayer)]
    private RpcInvokeInfo RPC_RequestSort(uint sequence, int expectedInventoryRevision, RpcInfo info = default)
    {
        if (!HasStateAuthority || info.Source != Object.InputAuthority || sequence == 0) return default;
        if (_sortPendingSequence == sequence) return default;
        if (sequence <= _sortLastProcessed || _sortPendingSequence != 0)
        {
            RPC_ReceiveSortConfirmation(sequence, (int)LootTransferFailureReason.ContainerUnavailable, _sortLastProcessed);
            return default;
        }

        _sortPendingSequence = sequence;
        _sortPendingRevision = expectedInventoryRevision;
        return default;
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_ReceiveSortConfirmation(uint sequence, int reason, uint hostLastProcessed)
    {
        if (sequence != _sortInFlight) return;
        _sortInFlight = 0;
        if (hostLastProcessed > _sortNextSequence) _sortNextSequence = hostLastProcessed;
        LootTransferFailureReason resolved = Enum.IsDefined(typeof(LootTransferFailureReason), reason)
            ? (LootTransferFailureReason)reason
            : LootTransferFailureReason.ContainerUnavailable;
        SortResolved?.Invoke(resolved);
    }

    private LootTransferFailureReason ProcessSortRequest(int expectedInventoryRevision)
    {
        if (!HasStateAuthority || !CanActForSort()) return LootTransferFailureReason.PlayerUnavailable;
        if (_lootCatalog == null || _socketPendingSequence != 0 || HasActiveAltarRitual ||
            expectedInventoryRevision < 0 || expectedInventoryRevision != Revision)
            return LootTransferFailureReason.ContainerUnavailable;

        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        Span<EquipmentUnitNetworkData> modifiers = stackalloc EquipmentUnitNetworkData[PhysicalSlotCount];
        if (!TryReadState(slots, modifiers)) return LootTransferFailureReason.ContainerUnavailable;

        PlayerReviveGate.InterruptIfReviving(_character);
        LootTransferFailureReason failure = LootInventoryRules.TrySort(slots, modifiers, _lootCatalog, out bool changed);
        if (failure == LootTransferFailureReason.None && changed) WriteSlots(slots, modifiers);
        return failure;
    }

    /// <summary>Socketing requests this peer dispatched (a diagnostic counter: a cancelled or closed preview never raises it).</summary>
    public int SocketRequestsSent { get; private set; }

    /// <summary>
    /// Replicated tick of the last damage the player received, plus one (zero: none yet). A confirm window opened before this
    /// value changes is closed by the presenter, on every peer, because the value replicates.
    /// </summary>
    public int LastDamageTickPlusOne => _player != null && _player.Object != null && _player.Object.IsValid
        ? _player.LastDamageTickPlusOne : 0;

    /// <summary>
    /// Input Authority entry: asks State Authority to socket one gem of the backpack into one equipment piece of the backpack.
    /// Nothing changes here; State Authority validates on a simulation tick and answers with <see cref="GemSocketResolved"/>.
    /// </summary>
    public bool TryRequestSocketGem(in RaidGemSocketRequest request)
    {
        if (!HasInputAuthority || HasSocketRequestInFlight || _lootCatalog == null) return false;
        uint sequence = unchecked(++_socketNextSequence);
        if (sequence == 0) sequence = ++_socketNextSequence;
        // In flight BEFORE the send: on the host that is also the client, the answer can come back inside the call itself.
        _socketInFlight = sequence;
        int expectedRevision = request.ExpectedInventoryRevision >= 0 ? request.ExpectedInventoryRevision : Revision;
        RpcInvokeInfo result = RPC_RequestSocketGem(sequence, request.GemSlot, request.TargetSlot, request.GemCatalogIndex,
            request.TargetCatalogIndex, request.TargetRecord.Word0, request.TargetRecord.Word1, expectedRevision);
        bool accepted = result.SendMessageResult == RpcSendMessageResult.Sent ||
            HasStateAuthority && result.LocalInvokeResult == RpcLocalInvokeResult.Invoked;
        if (!accepted)
        {
            _socketInFlight = 0;
            return false;
        }

        SocketRequestsSent++;
        return true;
    }

    /// <summary>
    /// State Authority: drops a request that was accepted but not yet processed. Called when the player takes damage
    /// (<c>PlayerCharacter.OnDamageApplied</c>), next to the consumption and lockpicking cancels: "el daño cancela una acción
    /// pendiente". A request that already committed is not undone.
    /// </summary>
    internal void CancelPendingSocketing()
    {
        if (!HasStateAuthority || _socketPendingSequence == 0) return;
        uint sequence = _socketPendingSequence;
        _socketPendingSequence = 0;
        _socketLastProcessed = sequence;
        RPC_ReceiveSocketResult(sequence, (int)RaidGemSocketFailure.InterruptedByDamage, _socketLastProcessed);
    }

    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority, InvokeLocal = true, HostMode = RpcHostMode.SourceIsHostPlayer)]
    private RpcInvokeInfo RPC_RequestSocketGem(uint sequence, int gemSlot, int targetSlot, int gemCatalogIndex,
        int targetCatalogIndex, int targetWord0, int targetWord1, int expectedInventoryRevision, RpcInfo info = default)
    {
        if (!HasStateAuthority || info.Source != Object.InputAuthority || sequence == 0) return default;
        // The same request delivered twice: the first one is queued and will be answered, so the copy is dropped.
        if (_socketPendingSequence == sequence) return default;
        // Every other request is answered exactly once. A sequence at or below the last one processed is a replay, or a client
        // whose counter restarted (a reconnect keeps this host avatar but gives the client a fresh receiver): it is rejected, never
        // installed, and the answer carries the host's counter so the client resumes above it and is never left waiting.
        if (sequence <= _socketLastProcessed)
        {
            RPC_ReceiveSocketResult(sequence, (int)RaidGemSocketFailure.StaleRequest, _socketLastProcessed);
            return default;
        }

        // Never overwrite an accepted request; a second one in the same tick is answered as busy.
        if (_socketPendingSequence != 0)
        {
            RPC_ReceiveSocketResult(sequence, (int)RaidGemSocketFailure.Unavailable, _socketLastProcessed);
            return default;
        }

        _socketPendingSequence = sequence;
        _socketPending = new RaidGemSocketRequest(gemSlot, targetSlot, gemCatalogIndex, targetCatalogIndex,
            EquipmentUnitNetworkData.FromWords(targetWord0, targetWord1), expectedInventoryRevision);
        return default;
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || Runner == null || !Runner.IsForward) return;
        if (_socketPendingSequence != 0)
        {
            uint sequence = _socketPendingSequence;
            RaidGemSocketRequest request = _socketPending;
            _socketPendingSequence = 0;
            _socketLastProcessed = sequence;
            RPC_ReceiveSocketResult(sequence, (int)ProcessSocketRequest(request), sequence);
        }
        if (_sortPendingSequence != 0)
        {
            uint sortSeq = _sortPendingSequence;
            int sortRev = _sortPendingRevision;
            _sortPendingSequence = 0;
            _sortLastProcessed = sortSeq;
            RPC_ReceiveSortConfirmation(sortSeq, (int)ProcessSortRequest(sortRev), sortSeq);
        }
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_ReceiveSocketResult(uint sequence, int failure, uint hostLastProcessed)
    {
        if (sequence != _socketInFlight) return;
        _socketInFlight = 0;
        // Resume above the host's counter (a no-op in the normal flow, where it equals the sequence just answered).
        if (hostLastProcessed > _socketNextSequence) _socketNextSequence = hostLastProcessed;
        GemSocketResolved?.Invoke((RaidGemSocketFailure)failure);
    }

    /// <summary>
    /// State Authority, on a forward tick: reads the backpack, applies the pure rules and, only on success, writes the two
    /// slots and the record in one commit (<see cref="WriteSlots"/>), so no tick ever shows the gem gone with the socket empty.
    /// </summary>
    private RaidGemSocketFailure ProcessSocketRequest(in RaidGemSocketRequest request)
    {
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        Span<EquipmentUnitNetworkData> records = stackalloc EquipmentUnitNetworkData[PhysicalSlotCount];
        if (request.ExpectedInventoryRevision < 0 || request.ExpectedInventoryRevision != Revision)
            return RaidGemSocketFailure.StaleRequest;
        if (!HasStateAuthority || _lootCatalog == null || HostMigrationLootGate.IsSuspended(Runner) ||
            !TryReadState(slots, records))
            return RaidGemSocketFailure.Unavailable;
        EquipmentUnitNetworkData oldRecord = records[request.TargetSlot];
        int installedSocketIndex = FindFirstEmptySocketIndex(_lootCatalog, request.TargetCatalogIndex, oldRecord);
        RaidGemSocketFailure failure = RaidGemSocketRules.TryApply(slots, records, request, CaptureSocketActor(), _lootCatalog);
        if (failure == RaidGemSocketFailure.None)
        {
            WriteSlots(slots, records);
            if (Runner != null && installedSocketIndex >= 0 &&
                RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger))
            {
                ledger.RecordSocketGem(Id, request.GemCatalogIndex, request.TargetCatalogIndex,
                    oldRecord, records[request.TargetSlot], installedSocketIndex);
            }
        }
        return failure;
    }

    private static int FindFirstEmptySocketIndex(LootDefinitionCatalog catalog, int targetCatalogIndex, in EquipmentUnitNetworkData record)
    {
        if (catalog == null || !catalog.TryGetByIndex(targetCatalogIndex, out LootDefinition target) || target == null)
            return -1;
        if (target.Category == LootCategory.Weapon && target.WeaponDefinition != null &&
            record.TryResolveWeapon(target.WeaponDefinition.NaturalScalingAttribute, catalog, out WeaponInstanceModifiers mods, out _))
        {
            for (int i = 0; i < mods.GemSocketCount; i++)
                if (mods.TryGetGemSocket(i, out WeaponGemSocket sock) && !sock.IsOccupied) return i;
            return -1;
        }
        if (GemSocketRules.TryGetPieceKind(target.Category, out GemSocketPieceKind kind) &&
            record.TryResolve(kind, catalog, out GemSocketSet sockets, out _, out _, out _))
        {
            for (int i = 0; i < sockets.Count; i++)
                if (sockets.TryGetSocket(i, out WeaponGemSocket sock) && !sock.IsOccupied) return i;
        }
        return -1;
    }

    // ---- Dungeon socket Altar (TASK-349 T2) ---------------------------------------------------------------------------

    /// <summary>
    /// State Authority only: validates, and with <paramref name="commit"/> true applies, one socket Altar unlock against the
    /// authoritative backpack. The pure <see cref="SocketAltarRules.TryApply"/> runs on copies of the slots and records; only when
    /// it succeeds and <paramref name="commit"/> is set are they written, in one <see cref="WriteSlots"/>, the same path Raid gem
    /// socketing uses, so the per-slot Raid loot origin stays consistent and no tick shows the cost gone with the socket missing.
    /// For an equipped target the grown record comes back in <paramref name="equippedRecord"/> and the caller stores it; this
    /// receiver never writes equipment. Refuses while the player is extracted or the stored state is corrupted.
    /// </summary>
    internal SocketAltarFailure TryApplySocketAltar(in SocketAltarRequest request, bool commit, out EquipmentUnitNetworkData equippedRecord)
    {
        equippedRecord = default;
        if (!HasStateAuthority || _lootCatalog == null || IsExtractionLocked()) return SocketAltarFailure.InvalidRequest;
        Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
        Span<EquipmentUnitNetworkData> records = stackalloc EquipmentUnitNetworkData[PhysicalSlotCount];
        if (!TryReadState(slots, records)) return SocketAltarFailure.InvalidRequest;
        SocketAltarFailure failure = SocketAltarRules.TryApply(slots, records, request, _lootCatalog, out equippedRecord);
        if (failure == SocketAltarFailure.None && commit) WriteSlots(slots, records);
        return failure;
    }

    private RaidGemSocketActor CaptureSocketActor()
    {
        if (_matchController == null) _matchController = Runner.GetComponent<NetworkMatchController>();
        bool canAct = _character != null && _character.IsAlive && !IsExtractionLocked() &&
            !PlayerDownedGate.IsDowned(_character) && !PlayerStunGate.IsStunned(_character) &&
            !PlayerConsumptionGate.IsConsuming(_character) && !PlayerElevationActionGate.IsFalling(_character) &&
            (_matchController == null || _matchController.Phase == NetworkMatchController.MatchPhase.InProgress) &&
            (_abilityRuntime == null || !_abilityRuntime.HasActiveExecution) &&
            (_combat == null || !_combat.IsExecutingWeaponAttack && !_combat.HasPendingAttackRelease) &&
            (_interaction == null || !_interaction.HasActiveChanneledInteraction);
        bool moving = _movement != null && _movement.IsMoving ||
            GetInput(out PlayerNetworkInput input) && input.MoveDirection.sqrMagnitude > 0.0001f;
        return new RaidGemSocketActor(canAct, moving, Runner.Tick.Raw, _player != null ? _player.LastDamageTickPlusOne : 0,
            _combat != null ? _combat.LastOffensiveActionTick : -1, Runner.TickRate);
    }

    private LootTransferFailureReason ValidateRequest(in LootTransferRequest request, bool receiving, out int catalogIndex)
    {
        catalogIndex = -1;
        if (!HasStateAuthority) return LootTransferFailureReason.MissingAuthority;
        if (IsExtractionLocked()) return LootTransferFailureReason.ContainerUnavailable;
        if (request.SourceId.Value == 0 || (!receiving && request.SourceId != Id)) return LootTransferFailureReason.SourceNotFound;
        if (request.DestinationId.Value == 0 || (receiving && request.DestinationId != Id)) return LootTransferFailureReason.DestinationNotFound;
        if (!request.LootId.IsValid || !LootTransferRequest.IsValidInventorySource(
            request.SourceInventorySlotIndex, request.ExpectedInventoryRevision)) return LootTransferFailureReason.InvalidLoot;
        if (!receiving && request.HasSourceUnitAddress) return LootTransferFailureReason.InvalidLoot;
        // The token always belongs to SourceId, never to an incoming receiver.
        if (!receiving && request.HasInventorySlotAddress && request.ExpectedInventoryRevision != Revision)
            return LootTransferFailureReason.ContainerUnavailable;
        if (request.RequestedAmount <= 0) return LootTransferFailureReason.InvalidAmount;
        if (_lootCatalog == null || !LootInventoryRules.IsValidSlotCapacity(_slotCapacity, PhysicalSlotCount))
            return LootTransferFailureReason.ContainerUnavailable;
        if (!_lootCatalog.TryGetIndex(request.LootId, out catalogIndex)) return LootTransferFailureReason.InvalidLoot;
        return catalogIndex < 0 || catalogIndex >= MaxCatalogEntries
            ? LootTransferFailureReason.ContainerUnavailable : LootTransferFailureReason.None;
    }

    private bool TryReadSlots(Span<LootInventorySlot> slots)
    {
        if (_lootCatalog == null || _lootCatalog.DefinitionCount > MaxCatalogEntries ||
            !LootInventoryRules.IsValidSlotCapacity(_slotCapacity, PhysicalSlotCount)) return false;
        for (int index = 0; index < PhysicalSlotCount; index++)
        {
            LootInventorySlot slot = LootInventory[index];
            if (!slot.IsEmpty && (!slot.IsValid || !_lootCatalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition definition) ||
                definition.StackMax < slot.Quantity || definition.MaxTransportable < 0)) return false;
            slots[index] = slot;
        }
        return true;
    }

    /// <summary>
    /// State Authority entry for one equipment unit that carries its two-word record (the admission, container and pickup
    /// owners of TASK-344 T6a-3 and T6a-4 use it once they carry the record; tests use it today). The unit takes one free
    /// slot with quantity 1 whatever its template's StackMax says. Rejects without writing when no slot is free, the
    /// template is not equipment, or the record does not decode against the template kind (a level on a weapon, scaling on
    /// a shield, more sockets than the kind holds).
    /// </summary>
    internal bool TryReceiveEquipmentUnit(LootId lootId, RaidLootOrigin origin, in EquipmentUnitNetworkData unit,
        out LootTransferFailureReason failure)
    {
        failure = LootTransferFailureReason.None;
        if (!HasStateAuthority) failure = LootTransferFailureReason.MissingAuthority;
        else if (IsExtractionLocked() || _lootCatalog == null ||
            !LootInventoryRules.IsValidSlotCapacity(_slotCapacity, PhysicalSlotCount))
            failure = LootTransferFailureReason.ContainerUnavailable;
        else if (!_lootCatalog.TryGetIndex(lootId, out int catalogIndex) ||
            !_lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition) ||
            !EquipmentInstance.IsEquipment(definition)) failure = LootTransferFailureReason.InvalidLoot;
        else
        {
            Span<LootInventorySlot> slots = stackalloc LootInventorySlot[PhysicalSlotCount];
            Span<EquipmentUnitNetworkData> modifiers = stackalloc EquipmentUnitNetworkData[PhysicalSlotCount];
            if (!TryReadState(slots, modifiers)) failure = LootTransferFailureReason.ContainerUnavailable;
            else
            {
                failure = TryReceiveOrigin(slots, modifiers, catalogIndex, origin, 1, unit);
                if (failure == LootTransferFailureReason.None) WriteSlots(slots, modifiers);
            }
        }
        return failure == LootTransferFailureReason.None;
    }

    /// <summary>
    /// Receives one quantity with its record. Every equipment piece is an individual unit (TASK-344 S13): N plain pieces
    /// arrive as N units of one slot each, one unit carries its own record, and a record on a non-equipment item is rejected.
    /// A record must decode against the destination template's kind, so it is never stored under another kind.
    /// </summary>
    private LootTransferFailureReason TryReceiveOrigin(Span<LootInventorySlot> slots,
        Span<EquipmentUnitNetworkData> modifiers, int catalogIndex, RaidLootOrigin origin, int amount,
        EquipmentUnitNetworkData incoming)
    {
        if (catalogIndex < 0 || catalogIndex >= MaxCatalogEntries ||
            !_lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition)) return LootTransferFailureReason.InvalidLoot;
        bool isEquipment = EquipmentInstance.IsEquipment(definition);
        if (!isEquipment)
            return LootInventoryRules.TryReceive(slots, modifiers, catalogIndex, origin, definition.StackMax,
                definition.MaxTransportable, amount, false, incoming, _slotCapacity);
        if (!incoming.TryValidateFor(definition, _lootCatalog, out _)) return LootTransferFailureReason.InvalidLoot;
        if (amount <= 1)
            return LootInventoryRules.TryReceive(slots, modifiers, catalogIndex, origin, definition.StackMax,
                definition.MaxTransportable, amount, true, incoming, _slotCapacity);
        if (!incoming.IsEmpty) return LootTransferFailureReason.InvalidLoot;
        for (int unit = 0; unit < amount; unit++)
        {
            LootTransferFailureReason failure = LootInventoryRules.TryReceive(slots, modifiers, catalogIndex, origin,
                definition.StackMax, definition.MaxTransportable, 1, true, default, _slotCapacity);
            if (failure != LootTransferFailureReason.None) return failure;
        }
        return LootTransferFailureReason.None;
    }

    private LootTransferFailureReason TryReceiveTransfer(Span<LootInventorySlot> slots,
        Span<EquipmentUnitNetworkData> modifiers, int catalogIndex, RaidLootOriginTransfer transfer,
        in EquipmentUnitNetworkData unit)
    {
        if (!unit.IsEmpty && (transfer.Count != 1 || transfer.Buckets[0].Amount != 1))
            return LootTransferFailureReason.InvalidLoot;
        for (int index = 0; index < transfer.Count; index++)
        {
            RaidLootOriginBucket bucket = transfer.Buckets[index];
            LootTransferFailureReason failure = TryReceiveOrigin(slots, modifiers, catalogIndex, bucket.Origin,
                bucket.Amount, unit);
            if (failure != LootTransferFailureReason.None) return failure;
        }
        return LootTransferFailureReason.None;
    }

    private bool TryEncodeModifiers(in LootEntry entry, out EquipmentUnitNetworkData data)
    {
        data = default;
        // An imbued piece without sockets or level is not a plain unit (TASK-348): it must reach the bind below.
        if (!entry.CarriesUnitData) return true;
        // Binds the sockets, level and imbuing of the unit to the kind and maximum of its template (TASK-344 T6a-4, TASK-348).
        return _lootCatalog.TryGet(entry.LootId.Value, out LootDefinition definition) &&
            entry.TryToUnitRecord(definition, _lootCatalog, out data, out _);
    }

    /// <summary>
    /// The unit a transfer stands for: the exact record it carries. A non-empty record is valid for an equipment template
    /// only; whether it decodes for that template's kind is checked where it is stored.
    /// </summary>
    private bool TryGetCarriedUnit(LootId lootId, RaidLootOriginTransfer transfer, out EquipmentUnitNetworkData unit)
    {
        unit = default;
        if (transfer == null) return false;
        unit = transfer.Record;
        if (unit.IsEmpty) return true;
        return _lootCatalog != null && _lootCatalog.TryGetIndex(lootId, out int catalogIndex) && IsEquipment(catalogIndex);
    }

    /// <summary>
    /// The one-word view of a unit of this template for the readers that still hold a word (extraction, see
    /// <see cref="WeaponInstanceModifiersNetworkData.TryFromUnit"/>); a unit the word cannot hold does not answer.
    /// </summary>
    private bool TryNarrowUnit(int catalogIndex, in EquipmentUnitNetworkData unit, out WeaponInstanceModifiersNetworkData word)
    {
        word = default;
        if (unit.IsEmpty) return true;
        return _lootCatalog != null && _lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition) &&
            GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind) &&
            WeaponInstanceModifiersNetworkData.TryFromUnit(unit, kind, out word, out _);
    }

    private bool IsWeapon(int catalogIndex) =>
        _lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition) &&
        definition.Category == LootCategory.Weapon;

    private bool IsEquipment(int catalogIndex) =>
        _lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition) && EquipmentInstance.IsEquipment(definition);

    private static LootTransferFailureReason ValidateAddressedSlot(ReadOnlySpan<LootInventorySlot> slots,
        int catalogIndex, in LootTransferRequest request)
    {
        LootInventorySlot slot = slots[request.SourceInventorySlotIndex];
        if (slot.IsEmpty) return LootTransferFailureReason.InsufficientAmount;
        if (!slot.IsValid) return LootTransferFailureReason.ContainerUnavailable;
        if (slot.CatalogIndex != catalogIndex) return LootTransferFailureReason.InvalidLoot;
        return slot.Quantity < request.RequestedAmount
            ? LootTransferFailureReason.InsufficientAmount : LootTransferFailureReason.None;
    }

    private bool TryExtractInventoryRequest(Span<LootInventorySlot> slots,
        Span<EquipmentUnitNetworkData> modifiers, int catalogIndex,
        in LootTransferRequest request, RaidLootOriginTransfer transfer, in EquipmentUnitNetworkData unit)
    {
        if (!request.HasInventorySlotAddress)
            return transfer == null
                ? TryExtractOrigin(slots, modifiers, catalogIndex, RaidLootOrigin.Dungeon, request.RequestedAmount, default)
                : TryExtractTransfer(slots, modifiers, catalogIndex, transfer, unit);
        if (!LootTransferRequest.IsValidInventorySlotAddress(request.SourceInventorySlotIndex, request.ExpectedInventoryRevision) ||
            ValidateAddressedSlot(slots, catalogIndex, request) != LootTransferFailureReason.None) return false;
        LootInventorySlot selected = slots[request.SourceInventorySlotIndex];
        if (transfer != null && (transfer.Count != 1 || transfer.Buckets[0].Origin != selected.Origin ||
            transfer.Buckets[0].Amount != request.RequestedAmount ||
            !unit.Equals(modifiers[request.SourceInventorySlotIndex]))) return false;
        return LootInventoryRules.TryExtract(slots, modifiers, request.SourceInventorySlotIndex, request.RequestedAmount) ==
            LootTransferFailureReason.None;
    }

    /// <summary>
    /// Removes an origin's quantity in address order. For equipment, only units whose record matches
    /// the resolved unit are removed, so a modified unit is never consumed in place of another.
    /// </summary>
    private bool TryExtractOrigin(Span<LootInventorySlot> slots, Span<EquipmentUnitNetworkData> modifiers,
        int catalogIndex, RaidLootOrigin origin, int amount, in EquipmentUnitNetworkData unit)
    {
        bool isEquipment = IsEquipment(catalogIndex);
        if (!isEquipment && !unit.IsEmpty) return false;
        int remaining = amount;
        for (int index = 0; index < slots.Length && remaining > 0; index++)
        {
            LootInventorySlot slot = slots[index];
            if (!slot.IsValid || slot.CatalogIndex != catalogIndex || slot.Origin != origin ||
                (isEquipment && !modifiers[index].Equals(unit))) continue;
            int taken = Math.Min(remaining, slot.Quantity);
            if (LootInventoryRules.TryExtract(slots, modifiers, index, taken) != LootTransferFailureReason.None) return false;
            remaining -= taken;
        }
        return remaining == 0;
    }

    private bool TryExtractTransfer(Span<LootInventorySlot> slots, Span<EquipmentUnitNetworkData> modifiers,
        int catalogIndex, RaidLootOriginTransfer transfer, in EquipmentUnitNetworkData unit)
    {
        for (int index = 0; index < transfer.Count; index++)
        {
            RaidLootOriginBucket bucket = transfer.Buckets[index];
            if (!TryExtractOrigin(slots, modifiers, catalogIndex, bucket.Origin, bucket.Amount, unit))
                return false;
        }
        return true;
    }

    private static bool TryGetTransferTotal(RaidLootOriginTransfer transfer, out int total)
    {
        // Canonical strict ordering proves uniqueness without TryGetTotal's HashSet allocation.
        total = 0;
        if (transfer == null || transfer.Count == 0) return false;
        for (int index = 0; index < transfer.Count; index++)
        {
            RaidLootOriginBucket bucket = transfer.Buckets[index];
            if (!bucket.IsValid || (index > 0 && transfer.Buckets[index - 1].Origin.CompareTo(bucket.Origin) >= 0) ||
                total > int.MaxValue - bucket.Amount) return false;
            total += bucket.Amount;
        }
        return true;
    }

    private static bool IsExactTransfer(RaidLootOriginTransfer transfer, int amount) =>
        TryGetTransferTotal(transfer, out int total) && total == amount;

    private static bool TryGetTotal(ReadOnlySpan<LootInventorySlot> slots, int catalogIndex, out int total)
    {
        long sum = 0;
        foreach (LootInventorySlot slot in slots)
            if (slot.IsValid && slot.CatalogIndex == catalogIndex) sum += slot.Quantity;
        total = sum <= int.MaxValue ? (int)sum : 0;
        return sum <= int.MaxValue;
    }

    private bool TryReadState(Span<LootInventorySlot> slots, Span<EquipmentUnitNetworkData> modifiers)
    {
        if (!TryReadSlots(slots)) return false;
        for (int index = 0; index < PhysicalSlotCount; index++)
        {
            EquipmentUnitNetworkData unit = LootModifiers[index];
            // An equipment slot holds exactly one unit, and a record belongs to one equipment unit; anything else is
            // corrupted lockstep.
            if (slots[index].IsValid && IsEquipment(slots[index].CatalogIndex) && slots[index].Quantity != 1) return false;
            if (!unit.IsEmpty && (!slots[index].IsValid || slots[index].Quantity != 1 ||
                !IsEquipment(slots[index].CatalogIndex))) return false;
            modifiers[index] = unit;
        }
        return true;
    }

    private void WriteSlots(ReadOnlySpan<LootInventorySlot> slots, ReadOnlySpan<EquipmentUnitNetworkData> modifiers,
        bool advanceIfUnchanged = false)
    {
        bool changed = false;
        NetworkArray<LootInventorySlot> inventory = LootInventory;
        NetworkArray<EquipmentUnitNetworkData> slotModifiers = LootModifiers;
        for (int index = 0; index < PhysicalSlotCount; index++)
        {
            if (inventory[index] != slots[index])
            {
                inventory.Set(index, slots[index]);
                changed = true;
            }
            if (!slotModifiers[index].Equals(modifiers[index]))
            {
                slotModifiers.Set(index, modifiers[index]);
                changed = true;
            }
        }
        if (changed || advanceIfUnchanged) LootChangeSequence++;
    }

    private void ClearSlots()
    {
        Span<LootInventorySlot> empty = stackalloc LootInventorySlot[PhysicalSlotCount];
        Span<EquipmentUnitNetworkData> emptyModifiers = stackalloc EquipmentUnitNetworkData[PhysicalSlotCount];
        empty.Clear();
        emptyModifiers.Clear();
        WriteSlots(empty, emptyModifiers);
    }

    private static int OriginIndex(RaidLootOrigin origin) => origin.IsDungeon ? 0 : origin.PlayerParticipantId.Value;
    private static RaidLootOrigin OriginAt(int index)
    {
        if (index == 0) return RaidLootOrigin.Dungeon;
        RaidParticipantId.TryCreate(index, out RaidParticipantId participantId);
        RaidLootOrigin.TryCreatePlayer(participantId, out RaidLootOrigin origin);
        return origin;
    }

    private static bool TryCompareExactContent(IReadOnlyList<LootEntry> expected, IReadOnlyList<LootEntry> current, out string error)
    {
        error = null;
        if (expected == null || current == null || expected.Count != current.Count)
        {
            error = "Snapshot count differs from the current inventory.";
            return false;
        }
        var expectedIds = new HashSet<LootId>();
        for (int index = 0; index < expected.Count; index++)
        {
            LootEntry entry = expected[index];
            if (!entry.IsValid || !expectedIds.Add(entry.LootId))
            {
                error = "Snapshot contains an invalid or duplicate stack.";
                return false;
            }
            bool found = false;
            for (int currentIndex = 0; currentIndex < current.Count; currentIndex++)
                if (current[currentIndex].Equals(entry)) { found = true; break; }
            if (found) continue;
            error = "Snapshot content differs from the current inventory.";
            return false;
        }
        return true;
    }

    private static bool RaidOriginEntriesEqual(IReadOnlyList<RaidLootOriginEntry> expected, IReadOnlyList<RaidLootOriginEntry> current)
    {
        if (expected == null || current == null || expected.Count != current.Count) return false;
        for (int index = 0; index < expected.Count; index++)
            if (!expected[index].Equals(current[index])) return false;
        return true;
    }

    private bool ValidateDependencies()
    {
        if (_character == null || _lootCatalog == null ||
            !LootInventoryRules.IsValidSlotCapacity(_slotCapacity, PhysicalSlotCount))
        {
            Debug.LogError($"{nameof(PlayerLootReceiver)}: Character, loot catalog and physical slot capacity (1..30) are required.", this);
            return false;
        }
        if (!_lootCatalog.TryValidate(out string error) || _lootCatalog.DefinitionCount > MaxCatalogEntries)
        {
            Debug.LogError($"{nameof(PlayerLootReceiver)}: Invalid or oversized loot catalog. {error}", this);
            return false;
        }
        return true;
    }

    private bool IsExtractionLocked() => _extractionController != null && _extractionController.State == ExtractionState.Extracted;

    private void FailCommitContract(string commitName)
    {
        Debug.LogError($"{nameof(PlayerLootReceiver)}: {commitName} contract was violated after successful validation.", this);
        throw new InvalidOperationException($"{commitName} preconditions changed after successful validation.");
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        if (_lootCatalog != null) return;
        string[] catalogGuids = UnityEditor.AssetDatabase.FindAssets("t:LootDefinitionCatalog");
        if (catalogGuids.Length != 1) return;
        _lootCatalog = UnityEditor.AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            UnityEditor.AssetDatabase.GUIDToAssetPath(catalogGuids[0]));
    }
#endif
}
