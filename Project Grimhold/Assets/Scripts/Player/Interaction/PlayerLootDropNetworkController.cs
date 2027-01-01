using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Adapts local inventory-drop intentions to one bounded Fusion request and materializes
/// the selected loot under State Authority during network simulation.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
[RequireComponent(typeof(PlayerLootReceiver))]
public sealed class PlayerLootDropNetworkController : NetworkBehaviour
{
    [Header("Dependencies")]
    [SerializeField]
    private LootDefinitionCatalog _lootCatalog;

    [SerializeField]
    private NetworkPrefabRef _pickupPrefab;

    [SerializeField]
    private MonoBehaviour _characterSource;

    [SerializeField]
    private MonoBehaviour _movementStateSource;

    [SerializeField]
    private Transform _dropOrigin;

    [Header("Placement")]
    [SerializeField, Min(0f)]
    private float _dropDistance = 0.75f;

    [SerializeField, Min(0.01f)]
    private float _clearanceRadius = 0.27f;

    [SerializeField]
    private LayerMask _worldCollisionMask;

    private readonly LootDropClientRequestState _clientRequest = new();
    private readonly LootDropRequestState _authoritativeRequests = new();
    private readonly Queue<PresentationNotification> _presentationNotifications = new(8);
    private readonly Collider2D[] _placementHits = new Collider2D[8];

    private ICharacter _character;
    private IMovementState _movementState;
    private PlayerLootReceiver _lootReceiver;
    private PlayerConsumableNetworkController _consumableController;
    private PlayerAbilityRuntimeNetworkController _abilityRuntime;
    private PlayerInteractionNetworkController _interaction;
    private PlayerExtractionController _extractionController;
    private NetworkMatchController _matchController;
    private bool _dependenciesValid;

    public event Action<LootDropConfirmation> DropConfirmed;
    public event Action<bool> RequestInFlightChanged;
    public event Action<LootTransferTransportRejectionReason> TransportRejected;
    public event Action<string> ItemsDislodgedNotice;

    public bool HasRequestInFlight => _clientRequest.HasInFlight;

    private void Awake()
    {
        CacheDependencies();
    }

    public override void Spawned()
    {
        CacheDependencies();
        _dependenciesValid = ValidateDependencies();
        _matchController = Runner.GetComponent<NetworkMatchController>();
        ResetLocalState();
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || !_dependenciesValid || !IsGameplayPhaseActive() ||
            !_authoritativeRequests.TryConsume(out LootDropRequestIdentity identity))
        {
            return;
        }

        LootDropConfirmation confirmation = ProcessAuthoritativeRequest(identity);
        _authoritativeRequests.RecordProcessed(identity, confirmation);
        SendConfirmation(confirmation);
    }

    public override void Render()
    {
        while (_presentationNotifications.Count > 0)
        {
            PresentationNotification notification = _presentationNotifications.Dequeue();
            switch (notification.Kind)
            {
                case PresentationNotificationKind.RequestInFlightChanged:
                    RequestInFlightChanged?.Invoke(notification.HasRequestInFlight);
                    break;
                case PresentationNotificationKind.TransportRejected:
                    TransportRejected?.Invoke(notification.TransportRejectionReason);
                    break;
                case PresentationNotificationKind.DropConfirmed:
                    DropConfirmed?.Invoke(notification.Confirmation);
                    break;
                case PresentationNotificationKind.ItemsDislodged:
                    ItemsDislodgedNotice?.Invoke(notification.DislodgeMessage);
                    break;
            }
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        ResetLocalState();
    }

    /// <summary>
    /// Sends one single-unit or full-stack inventory drop intention from Input Authority.
    /// State Authority resolves the final quantity from its current inventory snapshot.
    /// </summary>
    public bool TryRequestDrop(LootId lootId, LootTransferQuantityMode quantityMode) =>
        TryRequestDropCore(lootId, quantityMode, -1, -1, 0);

    public bool TryRequestDrop(LootId lootId, LootTransferQuantityMode quantityMode,
        int sourceInventorySlotIndex, int expectedInventoryRevision) =>
        LootTransferRequest.IsValidInventorySlotAddress(sourceInventorySlotIndex, expectedInventoryRevision) &&
        TryRequestDropCore(lootId, quantityMode, sourceInventorySlotIndex, expectedInventoryRevision, 0);

    /// <summary>
    /// Sends an addressed partial drop of a chosen amount. The amount is intention only: State
    /// Authority accepts it when it lies in [1, slot quantity - 1] for the observed slot revision.
    /// </summary>
    public bool TryRequestPartialDrop(LootId lootId, int amount,
        int sourceInventorySlotIndex, int expectedInventoryRevision) =>
        amount >= 1 &&
        LootTransferRequest.IsValidInventorySlotAddress(sourceInventorySlotIndex, expectedInventoryRevision) &&
        TryRequestDropCore(lootId, LootTransferQuantityMode.ExactAmount, sourceInventorySlotIndex,
            expectedInventoryRevision, amount);

    private bool TryRequestDropCore(LootId lootId, LootTransferQuantityMode quantityMode,
        int sourceInventorySlotIndex, int expectedInventoryRevision, int exactAmount)
    {
        bool hasActiveAbility = _abilityRuntime != null && _abilityRuntime.HasActiveExecution;
        bool isLockpicking = _interaction != null && _interaction.HasActiveChanneledInteraction;
        if (!HasInputAuthority || !_dependenciesValid || !IsGameplayPhaseActive() ||
            PlayerDownedGate.IsDowned(_character) ||
            !CombatActionCompatibilityRules.CanStartLootOperation(
                hasActiveAbility, PlayerConsumptionGate.IsConsuming(_character), isLockpicking) ||
            PlayerStunGate.IsStunned(_character) ||
            (_extractionController != null && _extractionController.State == ExtractionState.Extracted) ||
            _lootCatalog == null || !_lootCatalog.TryGetIndex(lootId, out int catalogIndex))
        {
            return false;
        }

        LootDropRequestIdentity identity;
        bool created = quantityMode == LootTransferQuantityMode.ExactAmount
            ? _clientRequest.TryCreateExactAmountCandidate(catalogIndex, exactAmount,
                sourceInventorySlotIndex, expectedInventoryRevision, out identity)
            : sourceInventorySlotIndex == -1
                ? _clientRequest.TryCreateCandidate(catalogIndex, quantityMode, out identity)
                : _clientRequest.TryCreateCandidate(catalogIndex, quantityMode,
                    sourceInventorySlotIndex, expectedInventoryRevision, out identity);
        if (!created) return false;

        RpcInvokeInfo invokeInfo = RPC_RequestDrop(
            catalogIndex,
            (int)quantityMode,
            identity.RequestSequence,
            identity.SourceInventorySlotIndex,
            identity.ExpectedInventoryRevision,
            identity.RequestedAmount);
        if (!WasAccepted(invokeInfo, HasStateAuthority))
        {
            return false;
        }

        _clientRequest.MarkSent(identity);
        Enqueue(PresentationNotification.RequestState(true));
        return true;
    }

    private bool IsGameplayPhaseActive()
    {
        return !HostMigrationLootGate.IsSuspended(Runner) &&
               (_matchController == null ||
                _matchController.Phase == NetworkMatchController.MatchPhase.InProgress);
    }

    [Rpc(
        RpcSources.InputAuthority,
        RpcTargets.StateAuthority,
        InvokeLocal = true,
        HostMode = RpcHostMode.SourceIsHostPlayer)]
    private RpcInvokeInfo RPC_RequestDrop(
        int catalogIndex,
        int quantityModeValue,
        uint requestSequence,
        int sourceInventorySlotIndex,
        int expectedInventoryRevision,
        int requestedAmount,
        RpcInfo info = default)
    {
        if (!HasStateAuthority || info.Source != Object.InputAuthority)
        {
            return default;
        }

        if (!IsGameplayPhaseActive())
        {
            RPC_ReceiveTransportRejection(
                requestSequence,
                (int)LootTransferTransportRejectionReason.DependenciesUnavailable);
            return default;
        }

        if (!_dependenciesValid)
        {
            RPC_ReceiveTransportRejection(
                requestSequence,
                (int)LootTransferTransportRejectionReason.DependenciesUnavailable);
            return default;
        }

        if (requestSequence == 0)
        {
            Debug.LogError($"{nameof(PlayerLootDropNetworkController)} received sequence zero.", this);
            return default;
        }

        var identity = new LootDropRequestIdentity(
            requestSequence,
            catalogIndex,
            (LootTransferQuantityMode)quantityModeValue,
            sourceInventorySlotIndex,
            expectedInventoryRevision,
            requestedAmount);
        LootDropRequestState.Disposition disposition =
            _authoritativeRequests.TryEnqueue(identity, out LootDropConfirmation cached);

        switch (disposition)
        {
            case LootDropRequestState.Disposition.AcceptedPending:
            case LootDropRequestState.Disposition.PendingDuplicate:
                break;
            case LootDropRequestState.Disposition.ProcessedDuplicate:
                SendConfirmation(cached);
                break;
            case LootDropRequestState.Disposition.BusyWithDifferentSequence:
                RPC_ReceiveTransportRejection(
                    requestSequence,
                    (int)LootTransferTransportRejectionReason.BusyWithDifferentSequence);
                break;
            case LootDropRequestState.Disposition.StaleSequence:
                RPC_ReceiveTransportRejection(
                    requestSequence,
                    (int)LootTransferTransportRejectionReason.StaleSequence);
                break;
            case LootDropRequestState.Disposition.PendingPayloadConflict:
            case LootDropRequestState.Disposition.ProcessedPayloadConflict:
                Debug.LogError(
                    $"{nameof(PlayerLootDropNetworkController)} preserved the original payload for conflicting sequence {requestSequence}.",
                    this);
                break;
        }

        return default;
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_ReceiveDropConfirmation(
        uint requestSequence,
        int catalogIndex,
        int droppedAmount,
        bool success,
        int failureReasonValue,
        int simulationTick)
    {
        if (!_clientRequest.TryRelease(requestSequence, out LootDropRequestIdentity expected))
        {
            Debug.LogError(
                $"{nameof(PlayerLootDropNetworkController)} discarded confirmation for unknown sequence {requestSequence}.",
                this);
            return;
        }

        Enqueue(PresentationNotification.RequestState(false));
        if (!LootDropConfirmation.TryReconstruct(
                requestSequence,
                catalogIndex,
                droppedAmount,
                success,
                failureReasonValue,
                simulationTick,
                expected,
                _lootCatalog,
                out LootDropConfirmation confirmation,
                out string error))
        {
            Debug.LogError(
                $"{nameof(PlayerLootDropNetworkController)} received an invalid confirmation. {error}",
                this);
            return;
        }

        Enqueue(PresentationNotification.Drop(confirmation));
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_ReceiveTransportRejection(uint requestSequence, int rejectionReasonValue)
    {
        if (!_clientRequest.TryRelease(requestSequence, out _))
        {
            return;
        }

        Enqueue(PresentationNotification.RequestState(false));
        if (!Enum.IsDefined(typeof(LootTransferTransportRejectionReason), rejectionReasonValue) ||
            rejectionReasonValue == (int)LootTransferTransportRejectionReason.Uninitialized)
        {
            Debug.LogError($"{nameof(PlayerLootDropNetworkController)} received a malformed transport rejection.", this);
            return;
        }

        Enqueue(PresentationNotification.Transport(
            (LootTransferTransportRejectionReason)rejectionReasonValue));
    }

    private LootDropConfirmation ProcessAuthoritativeRequest(in LootDropRequestIdentity identity)
    {
        int tick = Runner.Tick;
        if (!HasStateAuthority)
        {
            return Rejected(identity, tick, LootDropFailureReason.MissingAuthority);
        }

        bool hasActiveAbility = _abilityRuntime != null && _abilityRuntime.HasActiveExecution;
        bool isLockpicking = _interaction != null && _interaction.HasActiveChanneledInteraction;
        if (_character == null || !_character.IsAlive || PlayerDownedGate.IsDowned(_character) ||
            !CombatActionCompatibilityRules.CanStartLootOperation(
                hasActiveAbility, PlayerConsumptionGate.IsConsuming(_character), isLockpicking) ||
            PlayerStunGate.IsStunned(_character) ||
            _lootReceiver == null ||
            _lootReceiver.Id.Value == 0 ||
            (_extractionController != null && _extractionController.State == ExtractionState.Extracted))
        {
            return Rejected(identity, tick, LootDropFailureReason.PlayerUnavailable);
        }

        PlayerReviveGate.InterruptIfReviving(_character);

        if (_lootCatalog == null ||
            !_lootCatalog.TryGetByIndex(identity.CatalogIndex, out LootDefinition definition))
        {
            return Rejected(identity, tick, LootDropFailureReason.InvalidLoot);
        }

        // Non-discardable definitions never reach extraction or provisional spawning.
        if (!LootInventoryRules.CanDiscardItem(definition))
            return Rejected(identity, tick, LootDropFailureReason.NotDiscardable);

        if (!LootTransferRequest.IsValidInventorySource(identity.SourceInventorySlotIndex, identity.ExpectedInventoryRevision))
            return Rejected(identity, tick, LootDropFailureReason.InvalidLoot);

        LootTransferRequest originPlanningRequest;
        LootTransferFailureReason quantityFailure;
        if (identity.HasInventorySlotAddress)
        {
            quantityFailure = _lootReceiver.ResolveInventorySlotExtraction(_lootReceiver.Id, definition.LootId,
                identity.QuantityMode, identity.SourceInventorySlotIndex, identity.ExpectedInventoryRevision,
                identity.RequestedAmount, tick, out originPlanningRequest);
        }
        else
        {
            // Exact partial amounts are slot-addressed only; the mode-only resolver rejects them here.
            quantityFailure = LootTransferQuantityResolver.Resolve(identity.QuantityMode,
                _lootReceiver.GetLootAmount(definition.LootId), out int amount);
            originPlanningRequest = new LootTransferRequest(_lootReceiver.Id, _lootReceiver.Id, definition.LootId, amount, tick);
        }
        if (quantityFailure != LootTransferFailureReason.None)
            return Rejected(identity, tick, ToDropFailure(quantityFailure));
        int requestedAmount = originPlanningRequest.RequestedAmount;
        var entry = new LootEntry(definition.LootId, requestedAmount);
        if (!_lootReceiver.TryResolveRaidLootOriginTransfer(
                originPlanningRequest,
                out RaidLootOriginTransfer originTransfer))
        {
            return Rejected(identity, tick, LootDropFailureReason.PlayerUnavailable);
        }
        // Stale/address/provenance rejection precedes geometry queries and provisional spawning.
        if (!TryResolveDropPosition(out Vector2 dropPosition))
            return Rejected(identity, tick, LootDropFailureReason.NoValidPosition);

        TickTimer utilityCooldown = default;
        IUtilityCooldownProvider cooldownProvider = _consumableController;
        if (cooldownProvider != null)
        {
            utilityCooldown = cooldownProvider.GetUtilityCooldown(definition.LootId);
        }

        bool overrideApplied = false;
        NetworkLootPickup callbackPickup = null;
        IElevationProvider dropperElevation = GetComponent<IElevationProvider>();
        byte dropperFloor = dropperElevation != null ? dropperElevation.FloorIndex : (byte)0;
        ElevationBand dropperBand = dropperElevation != null ? dropperElevation.EffectiveBand : ElevationBand.Base;
        NetworkSpawnStatus spawnStatus = Runner.TrySpawn(
            _pickupPrefab,
            out NetworkObject pickupObject,
            dropPosition,
            rotation: Quaternion.identity,
            inputAuthority: null,
            onBeforeSpawned: (callbackRunner, instance) =>
            {
                if (instance != null && instance.TryGetComponent(out WorldObjectElevation pickupElevation))
                {
                    pickupElevation.SetElevationAuthoritative(dropperFloor, dropperBand);
                }

                callbackPickup = instance != null
                    ? instance.GetComponent<NetworkLootPickup>()
                    : null;
                overrideApplied = callbackPickup != null &&
                    callbackPickup.TrySetSpawnContentOverride(
                        callbackRunner,
                        instance,
                        entry,
                        false,
                        0,
                        originTransfer,
                        utilityCooldown);
            });

        bool validSpawn = spawnStatus == NetworkSpawnStatus.Spawned &&
            pickupObject != null && pickupObject.Id.IsValid && callbackPickup != null &&
            callbackPickup.Object == pickupObject && overrideApplied &&
            callbackPickup.IsInitialized && callbackPickup.Amount == requestedAmount &&
            callbackPickup.LootDefinition == definition &&
            callbackPickup.ValidateDropPublication(Runner, pickupObject);
        if (!validSpawn)
        {
            CompensateFailedSpawn(pickupObject);
            return Rejected(identity, tick, LootDropFailureReason.SpawnFailed);
        }

        var extraction = new LootTransferRequest(
            _lootReceiver.Id,
            callbackPickup.Id,
            definition.LootId,
            requestedAmount,
            tick,
            identity.SourceInventorySlotIndex,
            identity.ExpectedInventoryRevision);
        LootTransferFailureReason extractionFailure = _lootReceiver.ValidateExtraction(extraction);
        if (extractionFailure != LootTransferFailureReason.None)
        {
            CompensateFailedSpawn(pickupObject);
            return Rejected(identity, tick, ToDropFailure(extractionFailure));
        }

        _lootReceiver.CommitRaidLootExtraction(extraction, originTransfer);
        if (Runner != null && RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger))
        {
            RaidTraceabilityOwnerKey sourceKey = RaidTraceabilityOwnerKey.PlayerBackpack(_lootReceiver.Id);
            RaidTraceabilityOwnerKey destKey = RaidTraceabilityOwnerKey.Pickup(callbackPickup.Id);
            if (EquipmentInstance.IsEquipment(definition))
            {
                ledger.TransferUnit(sourceKey, destKey, identity.CatalogIndex, originTransfer.Record, originTransfer.Record);
            }
            else
            {
                ledger.TransferStackable(sourceKey, destKey, identity.CatalogIndex, requestedAmount, isGem: definition.GemDefinition != null);
            }
        }
        PlayerMissionContributionLedger.NotifyPlayerRaidResourcePossession(this, definition.LootId);
        cooldownProvider?.ClearUtilityCooldown(definition.LootId);
        callbackPickup.CommitDropPublication(Runner, pickupObject);
        return new LootDropConfirmation(
            identity.RequestSequence,
            identity.CatalogIndex,
            tick,
            LootDropResult.Succeeded(requestedAmount),
            definition.LootId);
    }

    /// <summary>
    /// State-Authority involuntary dislodging triggered by a Goblin Raider dagger hit (GD-28 §4, Doc 07 §6).
    /// Extracts up to <paramref name="maxSlots"/> distinct eligible backpack slots (1 unit per stack, full piece
    /// if non-stackable), spawns independent world Pickups in divergent directions (1–2 u) with fallback to the
    /// player position, preserves traceability/origins/equipment records/utility cooldowns, and notifies the HUD.
    /// Returns the number of Pickups successfully materialized (shared 15 s cooldown starts only when > 0).
    /// </summary>
    internal int TryAuthoritativeDislodgeByGoblin(
        EntityId attackerGoblinId,
        int maxSlots,
        float minDistance,
        float maxDistance,
        ulong seed)
    {
        if (!HasStateAuthority || !_dependenciesValid || _lootReceiver == null || _lootCatalog == null ||
            !_pickupPrefab.IsValid || maxSlots <= 0 || HostMigrationLootGate.IsSuspended(Runner))
        {
            return 0;
        }

        var eligibleSlots = new List<int>(LootInventoryRules.PhysicalSlotCount);
        for (int slotIndex = 0; slotIndex < LootInventoryRules.PhysicalSlotCount; slotIndex++)
        {
            if (!_lootReceiver.TryGetInventorySlot(slotIndex, out LootInventorySlot slot) || slot.IsEmpty || !slot.IsValid)
            {
                continue;
            }

            if (!_lootCatalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition def) ||
                !ProjectGrimhold.Gameplay.Enemies.GoblinRaider.GoblinDislodgeRules.IsDefinitionEligibleForDislodge(def))
            {
                continue;
            }

            eligibleSlots.Add(slotIndex);
        }

        if (eligibleSlots.Count == 0)
        {
            return 0;
        }

        var selectedSlots = new List<int>(maxSlots);
        ProjectGrimhold.Gameplay.Enemies.GoblinRaider.GoblinDislodgeRules.SelectDistinctSlotIndices(
            eligibleSlots, maxSlots, seed, selectedSlots);

        Vector2 origin = _dropOrigin != null ? (Vector2)_dropOrigin.position : (Vector2)transform.position;
        IElevationProvider dropperElev = GetComponent<IElevationProvider>();
        byte dropperFloor = dropperElev != null ? dropperElev.FloorIndex : (byte)0;
        ElevationBand dropperBand = dropperElev != null ? dropperElev.EffectiveBand : ElevationBand.Base;
        IUtilityCooldownProvider cooldownProvider = _consumableController;
        int tick = Runner.Tick;

        int succeeded = 0;
        Span<int> dislodgedCatalogIndices = stackalloc int[3];
        Span<Vector2> candidateOffsets = stackalloc Vector2[5];

        for (int ordinal = 0; ordinal < selectedSlots.Count; ordinal++)
        {
            int slotIndex = selectedSlots[ordinal];
            if (!_lootReceiver.TryGetInventorySlot(slotIndex, out LootInventorySlot slot) || slot.IsEmpty || !slot.IsValid ||
                !_lootCatalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition def))
            {
                continue;
            }

            int revision = _lootReceiver.LootChangeSequence;
            var planningRequest = new LootTransferRequest(
                _lootReceiver.Id,
                _lootReceiver.Id,
                def.LootId,
                1,
                tick,
                slotIndex,
                revision);

            if (!_lootReceiver.TryResolveRaidLootOriginTransfer(
                    planningRequest,
                    RaidLootOriginSelectionOrder.PlayerFirst,
                    out RaidLootOriginTransfer originTransfer))
            {
                continue;
            }

            int candidateCount = ProjectGrimhold.Gameplay.Enemies.GoblinRaider.GoblinDislodgeRules.ComputeSectorCandidateOffsets(
                ordinal, selectedSlots.Count, minDistance, maxDistance, seed, candidateOffsets);

            if (!TryResolveDislodgePosition(origin, dropperFloor, dropperBand, candidateOffsets.Slice(0, candidateCount), out Vector2 spawnPos))
            {
                // Individual failure keeps this item in inventory without cancelling the other slots (CA-10).
                continue;
            }

            TickTimer utilityCooldown = cooldownProvider != null ? cooldownProvider.GetUtilityCooldown(def.LootId) : default;
            var entry = new LootEntry(def.LootId, 1);
            bool overrideApplied = false;
            NetworkLootPickup callbackPickup = null;

            NetworkSpawnStatus spawnStatus = Runner.TrySpawn(
                _pickupPrefab,
                out NetworkObject pickupObject,
                spawnPos,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (callbackRunner, instance) =>
                {
                    if (instance != null && instance.TryGetComponent(out WorldObjectElevation pickupElev))
                    {
                        pickupElev.SetElevationAuthoritative(dropperFloor, dropperBand);
                    }

                    callbackPickup = instance != null ? instance.GetComponent<NetworkLootPickup>() : null;
                    overrideApplied = callbackPickup != null &&
                        callbackPickup.TrySetSpawnContentOverride(
                            callbackRunner,
                            instance,
                            entry,
                            initiallyPublished: false,
                            firstAcquisitionEligibleAmount: 0,
                            originTransfer: originTransfer,
                            cooldownExpiration: utilityCooldown);
                });

            bool validSpawn = spawnStatus == NetworkSpawnStatus.Spawned &&
                pickupObject != null && pickupObject.Id.IsValid && callbackPickup != null &&
                callbackPickup.Object == pickupObject && overrideApplied &&
                callbackPickup.IsInitialized && callbackPickup.Amount == 1 &&
                callbackPickup.LootDefinition == def &&
                callbackPickup.ValidateDropPublication(Runner, pickupObject);

            if (!validSpawn)
            {
                CompensateFailedSpawn(pickupObject);
                continue;
            }

            var extraction = new LootTransferRequest(
                _lootReceiver.Id,
                callbackPickup.Id,
                def.LootId,
                1,
                tick,
                slotIndex,
                revision);

            if (_lootReceiver.ValidateExtraction(extraction) != LootTransferFailureReason.None)
            {
                CompensateFailedSpawn(pickupObject);
                continue;
            }

            _lootReceiver.CommitRaidLootExtraction(extraction, originTransfer);
            if (Runner != null && RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger))
            {
                RaidTraceabilityOwnerKey sourceKey = RaidTraceabilityOwnerKey.PlayerBackpack(_lootReceiver.Id);
                RaidTraceabilityOwnerKey destKey = RaidTraceabilityOwnerKey.Pickup(callbackPickup.Id);
                if (EquipmentInstance.IsEquipment(def))
                {
                    ledger.TransferUnit(sourceKey, destKey, slot.CatalogIndex, originTransfer.Record, originTransfer.Record);
                }
                else
                {
                    ledger.TransferStackable(sourceKey, destKey, slot.CatalogIndex, 1, isGem: def.GemDefinition != null);
                }
            }

            PlayerMissionContributionLedger.NotifyPlayerRaidResourcePossession(this, def.LootId);
            if (cooldownProvider != null && _lootReceiver.GetLootAmount(def.LootId) == 0)
            {
                cooldownProvider.ClearUtilityCooldown(def.LootId);
            }

            callbackPickup.CommitDropPublication(Runner, pickupObject);
            if (succeeded < dislodgedCatalogIndices.Length)
            {
                dislodgedCatalogIndices[succeeded] = slot.CatalogIndex;
            }
            succeeded++;
        }

        if (succeeded > 0)
        {
            RPC_NotifyItemsDislodged(
                succeeded,
                succeeded > 0 ? dislodgedCatalogIndices[0] : -1,
                succeeded > 1 ? dislodgedCatalogIndices[1] : -1,
                succeeded > 2 ? dislodgedCatalogIndices[2] : -1);
        }

        return succeeded;
    }

    private bool TryResolveDislodgePosition(
        Vector2 origin,
        byte floorIndex,
        ElevationBand band,
        ReadOnlySpan<Vector2> candidateOffsets,
        out Vector2 resolvedPosition)
    {
        for (int i = 0; i < candidateOffsets.Length; i++)
        {
            Vector2 target = origin + candidateOffsets[i];
            if (EnemyVisionRules.HasLineOfSightOnBand(floorIndex, band, origin, target, _worldCollisionMask) &&
                IsPlacementClear(target, floorIndex, band))
            {
                resolvedPosition = target;
                return true;
            }
        }

        // Fallback to victim's own position when every radial candidate is blocked (CA-10).
        if (IsPlacementClear(origin, floorIndex, band))
        {
            resolvedPosition = origin;
            return true;
        }

        resolvedPosition = default;
        return false;
    }

    private bool IsPlacementClear(Vector2 candidate, byte floorIndex, ElevationBand band)
    {
        var filter = new ContactFilter2D
        {
            useLayerMask = true,
            useTriggers = false
        };
        filter.SetLayerMask(_worldCollisionMask);

        int hitCount = Physics2D.OverlapCircle(candidate, _clearanceRadius, filter, _placementHits);
        for (int h = 0; h < hitCount; h++)
        {
            Collider2D col = _placementHits[h];
            if (col == null) continue;
            ElevationSurfaceInfo surface = ElevationColliderRegistry.Active.ResolveOrDefault(col);
            if (ElevationCollisionRules.ShouldCollideWithSurface(floorIndex, band, in surface))
            {
                return false;
            }
        }

        return true;
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority, InvokeLocal = true)]
    private void RPC_NotifyItemsDislodged(int count, int idx0, int idx1, int idx2)
    {
        if (count <= 0 || _lootCatalog == null)
        {
            return;
        }

        int[] indices = { idx0, idx1, idx2 };
        var names = new List<string>(Mathf.Clamp(count, 1, 3));
        for (int i = 0; i < count && i < indices.Length; i++)
        {
            if (indices[i] >= 0 && _lootCatalog.TryGetByIndex(indices[i], out LootDefinition def) && def != null)
            {
                names.Add(def.DisplayName);
            }
        }

        if (names.Count == 0)
        {
            return;
        }

        string msg = $"¡Te desprendieron: {string.Join(", ", names)}!";
        Enqueue(PresentationNotification.Dislodged(msg));
    }

    private bool TryResolveDropPosition(out Vector2 position)
    {
        position = default;
        Vector2 origin = _dropOrigin != null
            ? (Vector2)_dropOrigin.position
            : (Vector2)transform.position;
        Vector2 facing = _movementState != null
            ? _movementState.FacingDirection
            : Vector2.down;

        var filter = new ContactFilter2D
        {
            useLayerMask = true,
            useTriggers = false
        };
        filter.SetLayerMask(_worldCollisionMask);

        IElevationProvider dropperElev = GetComponent<IElevationProvider>();
        byte dropperFloor = dropperElev != null ? dropperElev.FloorIndex : (byte)0;
        ElevationBand dropperBand = dropperElev != null ? dropperElev.EffectiveBand : ElevationBand.Base;

        for (int i = 0; i < LootDropPlacementMath.CandidateCount; i++)
        {
            Vector2 candidate = LootDropPlacementMath.GetCandidate(
                origin,
                facing,
                _dropDistance,
                i);
            int hitCount = Physics2D.OverlapCircle(
                candidate,
                _clearanceRadius,
                filter,
                _placementHits);
            bool blocked = false;
            for (int h = 0; h < hitCount; h++)
            {
                Collider2D col = _placementHits[h];
                if (col == null) continue;
                ElevationSurfaceInfo surface = ElevationColliderRegistry.Active.ResolveOrDefault(col);
                if (ElevationCollisionRules.ShouldCollideWithSurface(dropperFloor, dropperBand, in surface))
                {
                    blocked = true;
                    break;
                }
            }
            if (!blocked)
            {
                position = candidate;
                return true;
            }
        }

        return false;
    }

    private void CompensateFailedSpawn(NetworkObject pickupObject)
    {
        if (pickupObject != null && pickupObject.Id.IsValid)
        {
            Runner.Despawn(pickupObject);
        }
    }

    private static LootDropFailureReason ToDropFailure(LootTransferFailureReason reason)
    {
        return reason switch
        {
            LootTransferFailureReason.InvalidLoot => LootDropFailureReason.InvalidLoot,
            LootTransferFailureReason.InvalidAmount => LootDropFailureReason.InvalidAmount,
            LootTransferFailureReason.InsufficientAmount => LootDropFailureReason.InsufficientAmount,
            LootTransferFailureReason.MissingAuthority => LootDropFailureReason.MissingAuthority,
            _ => LootDropFailureReason.PlayerUnavailable
        };
    }

    private static LootDropConfirmation Rejected(
        in LootDropRequestIdentity identity,
        int tick,
        LootDropFailureReason reason)
    {
        return new LootDropConfirmation(
            identity.RequestSequence,
            identity.CatalogIndex,
            tick,
            LootDropResult.Rejected(reason),
            null);
    }

    private void SendConfirmation(in LootDropConfirmation confirmation)
    {
        RPC_ReceiveDropConfirmation(
            confirmation.RequestSequence,
            confirmation.CatalogIndex,
            confirmation.Result.DroppedAmount,
            confirmation.Result.Success,
            (int)confirmation.Result.FailureReason,
            confirmation.SimulationTick);
    }

    private void CacheDependencies()
    {
        _character = _characterSource != null
            ? _characterSource as ICharacter
            : GetComponent<ICharacter>();
        _movementState = _movementStateSource != null
            ? _movementStateSource as IMovementState
            : GetComponent<IMovementState>();
        _lootReceiver = GetComponent<PlayerLootReceiver>();
        _consumableController = GetComponent<PlayerConsumableNetworkController>();
        _abilityRuntime = GetComponent<PlayerAbilityRuntimeNetworkController>();
        _interaction = GetComponent<PlayerInteractionNetworkController>();
        if (_dropOrigin == null)
        {
            _dropOrigin = transform;
        }
        if (_extractionController == null)
        {
            _extractionController = GetComponent<PlayerExtractionController>();
        }
    }

    private bool ValidateDependencies()
    {
        string catalogError = null;
        if (_lootCatalog == null || !_lootCatalog.TryValidate(out catalogError) ||
            !_pickupPrefab.IsValid || _character == null || _movementState == null ||
            _lootReceiver == null || _worldCollisionMask.value == 0 ||
            _dropDistance <= 0f || _clearanceRadius <= 0f)
        {
            Debug.LogError(
                $"{nameof(PlayerLootDropNetworkController)} has invalid drop dependencies. {catalogError}",
                this);
            return false;
        }

        return true;
    }

    private void ResetLocalState()
    {
        _clientRequest.Reset();
        _authoritativeRequests.Reset();
        _presentationNotifications.Clear();
    }

    private void Enqueue(in PresentationNotification notification)
    {
        if (_presentationNotifications.Count >= 8)
        {
            Debug.LogError($"{nameof(PlayerLootDropNetworkController)} notification queue capacity was exceeded.", this);
            return;
        }

        _presentationNotifications.Enqueue(notification);
    }

    private static bool WasAccepted(in RpcInvokeInfo invokeInfo, bool hasStateAuthority) =>
        invokeInfo.SendMessageResult == RpcSendMessageResult.Sent ||
        hasStateAuthority && invokeInfo.LocalInvokeResult == RpcLocalInvokeResult.Invoked;

    private enum PresentationNotificationKind
    {
        RequestInFlightChanged,
        TransportRejected,
        DropConfirmed,
        ItemsDislodged
    }

    private readonly struct PresentationNotification
    {
        public PresentationNotificationKind Kind { get; }
        public bool HasRequestInFlight { get; }
        public LootTransferTransportRejectionReason TransportRejectionReason { get; }
        public LootDropConfirmation Confirmation { get; }
        public string DislodgeMessage { get; }

        private PresentationNotification(
            PresentationNotificationKind kind,
            bool hasRequestInFlight,
            LootTransferTransportRejectionReason transportRejectionReason,
            in LootDropConfirmation confirmation,
            string dislodgeMessage = null)
        {
            Kind = kind;
            HasRequestInFlight = hasRequestInFlight;
            TransportRejectionReason = transportRejectionReason;
            Confirmation = confirmation;
            DislodgeMessage = dislodgeMessage;
        }

        public static PresentationNotification RequestState(bool inFlight) =>
            new(PresentationNotificationKind.RequestInFlightChanged, inFlight, default, default);

        public static PresentationNotification Transport(LootTransferTransportRejectionReason reason) =>
            new(PresentationNotificationKind.TransportRejected, false, reason, default);

        public static PresentationNotification Drop(in LootDropConfirmation confirmation) =>
            new(PresentationNotificationKind.DropConfirmed, false, default, confirmation);

        public static PresentationNotification Dislodged(string message) =>
            new(PresentationNotificationKind.ItemsDislodged, false, default, default, message);
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        _dropDistance = Mathf.Max(0f, _dropDistance);
        _clearanceRadius = Mathf.Max(0.01f, _clearanceRadius);
        CacheDependencies();
    }
#endif
}
