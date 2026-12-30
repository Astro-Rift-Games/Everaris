using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Authoritative reusable loot endpoint whose stack contents and availability are replicated by Fusion.
/// It exposes reception, extraction and read capabilities without knowing players or interaction UI.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
public sealed class NetworkLootContainer : NetworkBehaviour,
    ILootReceiver,
    ILootExtractor,
    ILootFirstAcquisitionSource,
    ILootQuantityReader,
    ILootContentReader,
    ILootSlotCapacityReader,
    IRaidLootOriginSource,
    IRaidLootOriginReceiver,
    IUtilityCooldownProvider,
    IUtilityCooldownReceiver
{
    public const int DefaultWorldSlotCapacity = 6;

    private enum InitialContentOverrideState
    {
        NotRequested,
        Applied,
        RandomGenerationApplied,
        Rejected
    }

    public const int MaxCatalogEntries = RaidLootOriginPackedBuffer.MaximumCatalogEntries;
    public const int MaxDistinctLootTypes = RaidLootOriginPackedBuffer.MaximumStacks;

    /// <summary>
    /// Every equipment unit a defeated player carried: 30 Inventory slots plus one unit per Equipment slot (TASK-344 T6a-3; nine
    /// since the Necklace, US-95), derived from the slot rules. The constant keeps its original name; it counts units of every
    /// equipment kind, plain ones included.
    /// </summary>
    public const int MaxWeaponUnits = LootInventoryRules.PhysicalSlotCount + EquipmentSlotRules.SlotCount;

    [SerializeField]
    private LootDefinitionCatalog _lootCatalog;

    [SerializeField, Range(1, MaxDistinctLootTypes)]
    private int _slotCapacity = DefaultWorldSlotCapacity;

    [Tooltip("Extra reserved slots beyond the base world capacity (e.g. 3 for Goblin Raider 9-slot corpse: 6 own + 3 stolen).")]
    [SerializeField, Min(0)]
    private int _reservedBonusSlotCapacity;

    [SerializeField]
    private bool _startsAvailable = true;

    [SerializeField]
    private bool _startsLocked;

    [Tooltip("Allows this container to preserve the complete 30-slot player inventory after defeat.")]
    [SerializeField]
    private bool _supportsFullPlayerInventory;

    [SerializeField]
    private LootContainerInitialEntry[] _initialContent = Array.Empty<LootContainerInitialEntry>();

    [Networked, Capacity(MaxDistinctLootTypes)]
    private NetworkDictionary<int, int> LootInventory => default;

    [Networked, Capacity(MaxDistinctLootTypes)]
    private NetworkDictionary<int, int> FirstAcquisitionEligibleInventory => default;

    /// <summary>
    /// One unit per held equipment piece of every kind, plain ones included (S13), each with its origin and its two-word
    /// record (ItemInstanceArchitecture section 6.4). The per-template counters of <see cref="LootInventory"/> and the origin
    /// state are derived accounting: each equals the number of units of its template and is written together with them.
    /// Restored by the state copy; <see cref="Spawned"/> never rebuilds a unit from a counter.
    /// </summary>
    [Networked, Capacity(MaxWeaponUnits)]
    private NetworkArray<ContainerWeaponUnit> EquipmentUnits => default;

    [Networked]
    public NetworkBool IsInitialized { get; private set; }

    [Networked]
    public NetworkBool IsAvailable { get; private set; }

    [Networked]
    public NetworkBool IsLocked { get; private set; }

    [Networked]
    public int LootChangeSequence { get; private set; }

    [Networked]
    public LootSourceGenerationState GenerationState { get; private set; }

    [Networked]
    private long RandomGenerationSeedBits { get; set; }

    [Networked]
    private int AdditionalLootChanceBasisPoints { get; set; }

    [Networked]
    private TickTimer RuneCompassCooldown { get; set; }

    [Networked]
    private TickTimer ArcaneDetectorCooldown { get; set; }

    private Collider2D[] _cachedColliders;
    private ContainerRaidLootOriginState _raidOriginState;

    [SerializeField]
    private Collider2D[] _interactionColliders;

    private LootEntry[] _initialContentOverride;
    private ulong _randomGenerationSeedOverride;
    private ulong _initialContentVariantSeed;
    private bool _initialContentGenerateVariants;
    private int _additionalLootChanceOverride;
    private InitialContentOverrideState _initialContentOverrideState;
    private bool _spawnedStarted;
    private EntityRegistry _registry;
    private EntityId _registeredId;
    private bool _isRegistered;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
    private bool _hasQueuedDebugAvailability;
    private bool _queuedDebugAvailability;
#endif

    public new EntityId Id => Object != null ? new EntityId(unchecked((int)Object.Id.Raw)) : default;
    public int SlotCapacity => _slotCapacity;
    public int ReservedBonusSlotCapacity => _reservedBonusSlotCapacity;
    public int OwnLootSlotCapacity => Mathf.Max(1, _slotCapacity - _reservedBonusSlotCapacity);
    public LootDefinitionCatalog LootCatalog => _lootCatalog;
    public bool StartsAvailable => _startsAvailable;
    public bool StartsLocked => _startsLocked;
    public bool SupportsFullPlayerInventory => _supportsFullPlayerInventory;
    /// <summary>World containers count every equipment unit as one entry; full-inventory containers count types.</summary>
    public int OccupiedSlotCount => CountOccupiedEntries();
    public int WeaponUnitCapacity => MaxWeaponUnits;

    /// <summary>Reads one stable equipment unit address, including an empty one, without authority.</summary>
    public bool TryGetWeaponUnit(int unitIndex, out ContainerWeaponUnit unit)
    {
        unit = default;
        if (unitIndex < 0 || unitIndex >= MaxWeaponUnits) return false;
        unit = EquipmentUnits[unitIndex];
        return true;
    }
    public bool IsEmpty => LootInventory.Count == 0;
    public bool IsRaidLootOriginAware => _raidOriginState != null;

    private void Awake()
    {
        _raidOriginState = GetComponent<ContainerRaidLootOriginState>();
        _cachedColliders = _interactionColliders != null && _interactionColliders.Length > 0
            ? _interactionColliders
            : GetComponentsInChildren<Collider2D>(true);
    }

    public override void Spawned()
    {
        _spawnedStarted = true;

        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            if (_initialContentOverrideState == InitialContentOverrideState.Rejected)
            {
                Debug.LogError(
                    $"{nameof(NetworkLootContainer)}: The requested initial-content override was rejected for '{name}'. Manual content will not be used as a fallback.",
                    this);
                return;
            }

            bool isPendingRandomGeneration =
                _initialContentOverrideState == InitialContentOverrideState.RandomGenerationApplied;
            IReadOnlyList<KeyValuePair<int, int>> resolvedEntries;
            string error;
            bool initialized;
            if (isPendingRandomGeneration)
            {
                initialized = LootContainerInitializationRules.TryBuild(
                    Array.Empty<LootEntry>(),
                    _lootCatalog,
                    _slotCapacity,
                    MaximumConfiguredSlotCapacity,
                    out resolvedEntries,
                    out error);
            }
            else if (_initialContentOverrideState == InitialContentOverrideState.Applied)
            {
                initialized = LootContainerInitializationRules.TryBuild(
                    _initialContentOverride,
                    _lootCatalog,
                    _slotCapacity,
                    MaximumConfiguredSlotCapacity,
                    out resolvedEntries,
                    out error);
            }
            else
            {
                initialized = LootContainerInitializationRules.TryBuild(
                    _initialContent,
                    _lootCatalog,
                    _slotCapacity,
                    MaximumConfiguredSlotCapacity,
                    out resolvedEntries,
                    out error);
            }

            _initialContentOverride = null;
            if (!initialized)
            {
                Debug.LogError($"{nameof(NetworkLootContainer)}: Invalid initial configuration on {name}. {error}", this);
                return;
            }

            if (!TryCommitNaturalContent(
                    resolvedEntries, out string commitError,
                    _initialContentGenerateVariants, _initialContentVariantSeed))
            {
                Debug.LogError(
                    $"{nameof(NetworkLootContainer)}: Natural content and provenance initialization failed atomically for '{name}'. {commitError}",
                    this);
                return;
            }

            RandomGenerationSeedBits = isPendingRandomGeneration
                ? unchecked((long)_randomGenerationSeedOverride)
                : 0;
            AdditionalLootChanceBasisPoints = isPendingRandomGeneration
                ? _additionalLootChanceOverride
                : 0;
            GenerationState = isPendingRandomGeneration
                ? LootSourceGenerationState.Pending
                : LootSourceGenerationState.NotApplicable;
            IsInitialized = true;
            IsAvailable = false;
            IsLocked = _startsLocked;
            RuneCompassCooldown = TickTimer.None;
            ArcaneDetectorCooldown = TickTimer.None;
        }

        _registry = Runner.GetComponent<EntityRegistry>();
        _registeredId = Id;
        if (_registry == null || !_registry.TryRegisterLootSource(_registeredId, this, this, _cachedColliders))
        {
            Debug.LogError(
                $"{nameof(NetworkLootContainer)}: Failed to register initialized container '{name}' with ID {_registeredId}. Contents were preserved and the source remains unavailable.",
                this);
            return;
        }

        _isRegistered = true;
        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            IsAvailable = _startsAvailable;
        }
    }

    /// <summary>
    /// Materializes a validated initial-content override during Fusion's server-only pre-spawn callback.
    /// The caller guarantees callback timing; this method independently verifies the runner, expected instance
    /// and local lifecycle without consulting authority properties that are not yet initialized.
    /// </summary>
    /// <summary>
    /// Pre-spawn content rolled from a table (enemy drops): every weapon unit rolls its own Dungeon
    /// variant from <paramref name="variantSeed"/> when the container commits it.
    /// </summary>
    internal bool TrySetInitialContentOverride(
        NetworkRunner runner,
        NetworkObject expectedObject,
        IReadOnlyList<LootEntry> entries,
        ulong variantSeed)
    {
        if (!TrySetInitialContentOverride(runner, expectedObject, entries))
        {
            return false;
        }

        _initialContentVariantSeed = variantSeed;
        _initialContentGenerateVariants = true;
        return true;
    }

    internal bool TrySetInitialContentOverride(
        NetworkRunner runner,
        NetworkObject expectedObject,
        IReadOnlyList<LootEntry> entries)
    {
        if (_spawnedStarted || _initialContentOverrideState != InitialContentOverrideState.NotRequested)
        {
            return false;
        }

        if (runner == null || !runner.IsServer || expectedObject == null ||
            expectedObject.gameObject != gameObject ||
            expectedObject.GetComponent<NetworkLootContainer>() != this || entries == null)
        {
            _initialContentOverrideState = InitialContentOverrideState.Rejected;
            return false;
        }

        var materialized = new LootEntry[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            LootEntry entry = entries[i];
            if (!entry.IsValid)
            {
                _initialContentOverrideState = InitialContentOverrideState.Rejected;
                return false;
            }

            materialized[i] = entry;
        }

        _initialContentOverride = materialized;
        _initialContentOverrideState = InitialContentOverrideState.Applied;
        return true;
    }

    /// <summary>
    /// Configures a table-backed source during the authoritative pre-spawn callback.
    /// Content remains unresolved until the first valid interaction.
    /// </summary>
    internal bool TrySetRandomGenerationOverride(
        NetworkRunner runner,
        NetworkObject expectedObject,
        ulong seed,
        int additionalLootChanceBasisPoints)
    {
        if (_spawnedStarted || _initialContentOverrideState != InitialContentOverrideState.NotRequested)
        {
            return false;
        }

        LootContainerRandomContentConfig randomConfig =
            GetComponent<LootContainerRandomContentConfig>();
        if (runner == null || !runner.IsServer || expectedObject == null ||
            expectedObject.gameObject != gameObject ||
            expectedObject.GetComponent<NetworkLootContainer>() != this ||
            randomConfig == null || !randomConfig.enabled || randomConfig.Table == null ||
            additionalLootChanceBasisPoints < 0 ||
            additionalLootChanceBasisPoints > CharacterDerivedStatisticsCalculator.BasisPointsDenominator)
        {
            _initialContentOverrideState = InitialContentOverrideState.Rejected;
            return false;
        }

        _randomGenerationSeedOverride = seed;
        _additionalLootChanceOverride = additionalLootChanceBasisPoints;
        _initialContentOverrideState = InitialContentOverrideState.RandomGenerationApplied;
        return true;
    }

    /// <summary>
    /// Consumes the pending table-backed generation exactly once. Failure is terminal
    /// and leaves the container empty but otherwise available for normal interaction.
    /// </summary>
    internal bool TryResolveRandomContent(out string error)
    {
        return TryResolveRandomContent(default, out error);
    }

    /// <summary>
    /// Explicit alias matching the Doc 07 / Doc 14 architecture contract for resolving loot source content.
    /// </summary>
    internal bool TryResolveLootSourceContent(EntityId interactorId, out string error)
    {
        return TryResolveRandomContent(interactorId, out error);
    }

    /// <summary>
    /// Consumes the pending table-backed generation exactly once, consulting the interactor
    /// and their team for active modifiers such as Chaos Coin (TRE_CHAOS_COIN).
    /// </summary>
    internal bool TryResolveRandomContent(EntityId interactorId, out string error)
    {
        error = null;
        if (!HasStateAuthority || Runner == null || !Runner.IsSimulationUpdating ||
            !IsInitialized || !IsAvailable || IsLocked || !_isRegistered ||
            GenerationState != LootSourceGenerationState.Pending)
        {
            error = "A pending, available State Authority Loot source is required.";
            return false;
        }

        GenerationState = LootSourceGenerationState.Failed;
        try
        {
            if (LootInventory.Count != 0 || FirstAcquisitionEligibleInventory.Count != 0 ||
                CountEquipmentUnits() != 0 || _raidOriginState == null ||
                !_raidOriginState.TryGetEntries(_lootCatalog, out IReadOnlyList<RaidLootOriginEntry> origins) ||
                origins.Count != 0)
            {
                error = "Pending random generation requires an empty content and provenance state.";
                return false;
            }

            bool hasChaosCoin = false;
            if (interactorId.Value != 0 && _registry != null &&
                _registry.TryGetDamageable(interactorId, out IDamageable damageable) &&
                damageable is PlayerCharacter player)
            {
                hasChaosCoin = ChaosCoinCarrierEvaluator.HasActiveChaosCoinCarrier(player);
            }

            LootContainerRandomContentConfig randomConfig =
                GetComponent<LootContainerRandomContentConfig>();
            if (randomConfig == null || !randomConfig.enabled ||
                !LootContainerContentTableValidation.TryCreateSnapshot(
                    randomConfig.Table,
                    _lootCatalog,
                    _slotCapacity,
                    MaximumConfiguredSlotCapacity,
                    randomConfig.GemProfile,
                    out ValidatedLootContainerContentSnapshot snapshot,
                    out GemLootSnapshot gemSnapshot,
                    out error) ||
                !LootContainerContentTableValidation.HasAdditionalStackCapacity(snapshot, out error) ||
                !LootContainerContentRoller.TryRoll(
                    snapshot,
                    gemSnapshot,
                    unchecked((ulong)RandomGenerationSeedBits),
                    AdditionalLootChanceBasisPoints,
                    hasChaosCoin,
                    out IReadOnlyList<LootEntry> rolledContent,
                    out error) ||
                !LootContainerInitializationRules.TryBuild(
                    rolledContent,
                    _lootCatalog,
                    _slotCapacity,
                    MaximumConfiguredSlotCapacity,
                    out IReadOnlyList<KeyValuePair<int, int>> resolvedEntries,
                    out error) ||
                !TryCommitNaturalContent(
                    resolvedEntries, out error, generateVariants: true,
                    variantSeed: unchecked((ulong)RandomGenerationSeedBits)))
            {
                return false;
            }

            if (resolvedEntries.Count > 0)
            {
                LootChangeSequence++;
            }

            GenerationState = LootSourceGenerationState.Resolved;
            return true;
        }
        catch (Exception exception)
        {
            error = $"Unexpected Loot resolution failure: {exception.Message}";
            return false;
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        if (_isRegistered && _registry != null)
        {
            _registry.TryUnregisterLootSource(_registeredId, this, this);
        }

        _isRegistered = false;
        _registry = null;
        _initialContentOverride = null;
        _randomGenerationSeedOverride = 0;
        _initialContentVariantSeed = 0;
        _initialContentGenerateVariants = false;
        _additionalLootChanceOverride = 0;
        _initialContentOverrideState = InitialContentOverrideState.NotRequested;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        _hasQueuedDebugAvailability = false;
#endif
    }

    /// <summary>
    /// Commits natural content. Table-rolled chests pass <paramref name="generateVariants"/> so every
    /// weapon unit rolls its own Dungeon variant; explicit content stays plain. Every equipment piece of every kind becomes
    /// its own unit: an authored amount of N pieces expands into N units (S13).
    /// </summary>
    private bool TryCommitNaturalContent(
        IReadOnlyList<KeyValuePair<int, int>> resolvedEntries,
        out string error,
        bool generateVariants = false,
        ulong variantSeed = 0)
    {
        error = null;
        if (_raidOriginState == null || resolvedEntries == null)
        {
            error = $"Missing {nameof(ContainerRaidLootOriginState)} or resolved entries.";
            return false;
        }

        if (!CanHoldEquipmentUnits(resolvedEntries, out error))
        {
            return false;
        }

        NetworkDictionary<int, int> inventory = LootInventory;
        NetworkDictionary<int, int> eligibleInventory = FirstAcquisitionEligibleInventory;
        inventory.Clear();
        eligibleInventory.Clear();
        ClearEquipmentUnits();
        try
        {
            for (int index = 0; index < resolvedEntries.Count; index++)
            {
                KeyValuePair<int, int> entry = resolvedEntries[index];
                inventory.Set(entry.Key, entry.Value);
                eligibleInventory.Set(entry.Key, entry.Value);
            }

            if (!_raidOriginState.TryInitializeDungeon(resolvedEntries, out error))
            {
                inventory.Clear();
                eligibleInventory.Clear();
                return false;
            }

            RaidLootTraceabilityLedger ledger = HasStateAuthority && Runner != null ? RaidLootTraceabilityLedger.GetOrCreate(Runner) : null;
            RaidTraceabilityOwnerKey containerKey = RaidTraceabilityOwnerKey.Container(Id);

            bool hasRules = WeaponInstanceGenerationDefaults.TryGetRules(
                _lootCatalog, out WeaponInstanceGenerationRules rules);
            for (int index = 0; index < resolvedEntries.Count; index++)
            {
                KeyValuePair<int, int> entry = resolvedEntries[index];
                if (!IsEquipment(entry.Key))
                {
                    ledger?.RecordDungeonStackableSpawn(containerKey, entry.Key, entry.Value);
                    continue;
                }

                if (generateVariants && hasRules && IsWeapon(entry.Key))
                {
                    for (int unit = 0; unit < entry.Value; unit++)
                    {
                        if (!WeaponInstanceGenerationDefaults.TryGenerateUnit(
                                _lootCatalog, rules, entry.Key, variantSeed, unit,
                                out WeaponInstanceModifiersNetworkData variant, out string variantError))
                        {
                            throw new InvalidOperationException($"Weapon variant generation failed. {variantError}");
                        }

                        RaidLootOriginTransfer unitTransfer = RaidLootOriginTransfer.Dungeon(1).WithModifiers(variant);
                        if (!TryAddEquipmentUnits(entry.Key, unitTransfer))
                        {
                            throw new InvalidOperationException("Validated natural equipment units could not be committed.");
                        }

                        ledger?.RecordDungeonUnitSpawn(containerKey, entry.Key, unitTransfer.Record, _lootCatalog);
                    }
                }
                else
                {
                    if (!TryAddEquipmentUnits(entry.Key, RaidLootOriginTransfer.Dungeon(entry.Value)))
                    {
                        throw new InvalidOperationException("Validated natural equipment units could not be committed.");
                    }

                    if (ledger != null)
                    {
                        for (int unit = 0; unit < entry.Value; unit++)
                            ledger.RecordDungeonUnitSpawn(containerKey, entry.Key, default, _lootCatalog);
                    }
                }
            }
        }
        catch (Exception exception)
        {
            inventory.Clear();
            eligibleInventory.Clear();
            ClearEquipmentUnits();
            error = exception.Message;
            return false;
        }

        return true;
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || !_hasQueuedDebugAvailability)
        {
            return;
        }

        bool availability = _queuedDebugAvailability;
        _hasQueuedDebugAvailability = false;
        SetAvailability(availability);
        Debug.Log($"{nameof(NetworkLootContainer)}: Debug availability changed to {availability} for '{name}'.", this);
    }

    /// <summary>
    /// Queues a development-only availability change for the next authoritative simulation tick.
    /// </summary>
    public bool DebugTryQueueAvailability(bool isAvailable)
    {
        if (!HasStateAuthority)
        {
            return false;
        }

        _queuedDebugAvailability = isAvailable;
        _hasQueuedDebugAvailability = true;
        return true;
    }
#endif

    /// <summary>
    /// Changes runtime availability on State Authority without changing contents, registration or change sequence.
    /// Enabling requires completed initialization and a successful grouped registry registration.
    /// </summary>
    public void SetAvailability(bool isAvailable)
    {
        if (!HasStateAuthority)
        {
            throw new InvalidOperationException($"{nameof(SetAvailability)} requires State Authority.");
        }

        if (Runner == null || (!Runner.IsSimulationUpdating && !Runner.IsServer))
        {
            throw new InvalidOperationException($"{nameof(SetAvailability)} must be called from authoritative simulation flow.");
        }

        if (isAvailable && (!IsInitialized || !_isRegistered))
        {
            throw new InvalidOperationException("An uninitialized or unregistered loot container cannot be made available.");
        }

        if (IsAvailable == isAvailable)
        {
            return;
        }

        IsAvailable = isAvailable;
    }

    /// <summary>
    /// Opens the lock once from forward authoritative simulation without resolving or changing Loot.
    /// Caller-owned interaction rules must validate the actor and lockpick before this transition.
    /// </summary>
    public bool TryUnlock()
    {
        if (Object == null || !Object.IsValid || !HasStateAuthority || Runner == null ||
            !Runner.IsSimulationUpdating || !Runner.IsForward ||
            !IsInitialized || !IsAvailable || !_isRegistered || !IsLocked)
        {
            return false;
        }

        IsLocked = false;
        return true;
    }

    public LootTransferFailureReason ValidateExtraction(in LootTransferRequest request)
    {
        if (!HasStateAuthority)
        {
            return LootTransferFailureReason.MissingAuthority;
        }

        if (!IsInitialized || !IsAvailable || IsLocked || !_isRegistered ||
            GenerationState == LootSourceGenerationState.Pending)
        {
            return LootTransferFailureReason.ContainerUnavailable;
        }

        if (request.SourceId != Id)
        {
            return LootTransferFailureReason.SourceNotFound;
        }

        if (request.DestinationId.Value == 0)
        {
            return LootTransferFailureReason.DestinationNotFound;
        }

        if (!request.LootId.IsValid || _lootCatalog == null || !_lootCatalog.TryGetIndex(request.LootId, out int index))
        {
            return LootTransferFailureReason.InvalidLoot;
        }

        if (request.RequestedAmount <= 0)
        {
            return LootTransferFailureReason.InvalidAmount;
        }

        bool hasStack = LootInventory.TryGet(index, out int currentAmount);
        if (!TryValidateEligibility(index, currentAmount, hasStack))
        {
            Debug.LogError($"{nameof(NetworkLootContainer)} has inconsistent first-acquisition state for '{name}'.", this);
            return LootTransferFailureReason.ContainerUnavailable;
        }
        if (_raidOriginState == null || !hasStack ||
            !_raidOriginState.HasExactTotal(index, currentAmount))
        {
            Debug.LogError($"{nameof(NetworkLootContainer)} has inconsistent Raid origin state for '{name}'.", this);
            return LootTransferFailureReason.ContainerUnavailable;
        }

        bool isEquipment = IsEquipment(index);
        if (isEquipment && CountEquipmentUnits(index) != currentAmount)
        {
            Debug.LogError($"{nameof(NetworkLootContainer)} has inconsistent equipment units for '{name}'.", this);
            return LootTransferFailureReason.ContainerUnavailable;
        }

        LootTransferFailureReason failure =
            LootInventoryRules.ValidateExtraction(hasStack, currentAmount, request.RequestedAmount);
        // Equipment never moves as a quantity: each unit leaves alone with its own record (S13).
        if (failure == LootTransferFailureReason.None && isEquipment && request.RequestedAmount != 1)
            return LootTransferFailureReason.InvalidAmount;
        if (failure == LootTransferFailureReason.None && request.HasSourceUnitAddress)
        {
            if (!isEquipment || !request.IsValid) return LootTransferFailureReason.InvalidLoot;
            // A stale address (taken or replaced unit) never substitutes another unit: the full record must still match.
            if (!TryGetAddressedUnit(request, index, out _)) return LootTransferFailureReason.ContainerUnavailable;
        }

        return failure;
    }

    /// <summary>
    /// Validates a complete reception into this available container without mutating replicated state.
    /// State Authority must commit immediately after a successful validation.
    /// </summary>
    public LootTransferFailureReason ValidateReceive(in LootTransferRequest request)
    {
        if (!HasStateAuthority)
        {
            return LootTransferFailureReason.MissingAuthority;
        }

        if (!IsInitialized || !IsAvailable || IsLocked || !_isRegistered ||
            GenerationState == LootSourceGenerationState.Pending)
        {
            return LootTransferFailureReason.ContainerUnavailable;
        }

        if (request.SourceId.Value == 0)
        {
            return LootTransferFailureReason.SourceNotFound;
        }

        if (request.DestinationId.Value == 0 || request.DestinationId != Id)
        {
            return LootTransferFailureReason.DestinationNotFound;
        }

        if (!request.LootId.IsValid)
        {
            return LootTransferFailureReason.InvalidLoot;
        }

        if (_lootCatalog == null)
        {
            return LootTransferFailureReason.ContainerUnavailable;
        }

        if (!_lootCatalog.TryGetIndex(request.LootId, out int index) ||
            !_lootCatalog.TryGetByIndex(index, out LootDefinition definition))
        {
            return LootTransferFailureReason.InvalidLoot;
        }

        // Every Inventory-to-container deposit converges here; forced corpse conversion does not.
        if (!LootInventoryRules.CanTransferItem(definition))
        {
            return LootTransferFailureReason.NotTransferable;
        }

        if (request.RequestedAmount <= 0)
        {
            return LootTransferFailureReason.InvalidAmount;
        }

        if (!LootInventoryRules.IsValidSlotCapacity(_slotCapacity, MaximumConfiguredSlotCapacity) ||
            index < 0 || index >= MaxCatalogEntries)
        {
            return LootTransferFailureReason.ContainerUnavailable;
        }

        NetworkDictionary<int, int> inventory = LootInventory;
        bool alreadyHeld = inventory.TryGet(index, out int currentAmount);
        if (!TryValidateEligibility(index, currentAmount, alreadyHeld))
        {
            Debug.LogError($"{nameof(NetworkLootContainer)} has inconsistent first-acquisition state for '{name}'.", this);
            return LootTransferFailureReason.ContainerUnavailable;
        }
        if (_raidOriginState == null || alreadyHeld &&
            !_raidOriginState.HasExactTotal(index, currentAmount))
        {
            Debug.LogError($"{nameof(NetworkLootContainer)} has inconsistent Raid origin state for '{name}'.", this);
            return LootTransferFailureReason.ContainerUnavailable;
        }

        LootTransferFailureReason failure;
        if (EquipmentInstance.IsEquipment(definition))
        {
            failure = ValidateEquipmentUnitReceive(alreadyHeld, currentAmount, request.RequestedAmount);
        }
        else
        {
            failure = LootInventoryRules.ValidateReceive(
                alreadyHeld,
                currentAmount,
                CountOccupiedEntries(),
                _slotCapacity,
                request.RequestedAmount,
                definition.MaxTransportable);
        }

        if (failure != LootTransferFailureReason.None)
        {
            return failure;
        }

        if (!alreadyHeld && inventory.Count >= inventory.Capacity)
        {
            Debug.LogError(
                $"{nameof(NetworkLootContainer)}: Network inventory capacity was exhausted despite validated catalog configuration.",
                this);
            return LootTransferFailureReason.ContainerUnavailable;
        }

        return LootTransferFailureReason.None;
    }

    /// <summary>
    /// Commits a previously validated complete reception and advances the replicated change sequence.
    /// </summary>
    public void CommitReceive(in LootTransferRequest request)
    {
        if (_raidOriginState != null)
        {
            FailReceiveCommitContract();
            return;
        }

        CommitReceiveQuantity(request);
    }

    private void CommitReceiveQuantity(in LootTransferRequest request)
    {
        EnsureReceiveCommitContract(request, out int index, out int currentAmount);
        LootInventory.Set(
            index,
            LootInventoryRules.CalculateReceivedAmount(currentAmount, request.RequestedAmount));
        if (_raidOriginState == null && IsEquipment(index) &&
            !TryAddEquipmentUnits(index, RaidLootOriginTransfer.Dungeon(request.RequestedAmount)))
        {
            FailReceiveCommitContract();
        }

        LootChangeSequence++;
    }

    public void CommitExtraction(in LootTransferRequest request)
    {
        if (_raidOriginState != null)
        {
            FailExtractionCommitContract();
            return;
        }

        CommitExtractionQuantity(request);
    }

    private void CommitExtractionQuantity(in LootTransferRequest request)
    {
        EnsureCommitContract(request, out int index, out int currentAmount);

        if (!LootFirstAcquisitionRules.TryResolveExtraction(
                currentAmount,
                GetEligibleAmount(index),
                request.RequestedAmount,
                out int consumedEligibleAmount,
                out int remainingAmount,
                out int remainingEligibleAmount))
        {
            FailExtractionCommitContract();
        }

        if (consumedEligibleAmount > 0 && _registry != null && _registry.IsPlayerEntity(request.DestinationId) &&
            _lootCatalog != null && _lootCatalog.TryGet(request.LootId.Value, out LootDefinition extractedDef) &&
            extractedDef.Category == LootCategory.Treasure &&
            _registry.TryGetDungeonInstabilitySink(out IDungeonInstabilitySink containerInstabilitySink))
        {
            containerInstabilitySink.TryRecordTreasureFirstAcquisition(extractedDef.Family);
        }

        if (_raidOriginState == null && IsEquipment(index) &&
            !TryRemoveEquipmentUnits(index, RaidLootOriginTransfer.Dungeon(request.RequestedAmount)))
        {
            FailExtractionCommitContract();
        }

        if (remainingAmount == 0)
        {
            LootInventory.Remove(index);
            FirstAcquisitionEligibleInventory.Remove(index);
        }
        else
        {
            LootInventory.Set(index, remainingAmount);
            if (remainingEligibleAmount > 0)
            {
                FirstAcquisitionEligibleInventory.Set(index, remainingEligibleAmount);
            }
            else
            {
                FirstAcquisitionEligibleInventory.Remove(index);
            }
        }

        LootChangeSequence++;
    }

    /// <summary>
    /// Resolves natural units for a request that has already passed source validation.
    /// This query never mutates total or provenance state.
    /// </summary>
    public LootFirstAcquisitionResult ResolveFirstAcquisition(in LootTransferRequest request)
    {
        if (request.SourceId != Id || request.RequestedAmount <= 0 || _lootCatalog == null ||
            !_lootCatalog.TryGetIndex(request.LootId, out int index) ||
            !LootInventory.TryGet(index, out int totalAmount) || totalAmount < request.RequestedAmount ||
            !TryValidateEligibility(index, totalAmount, true))
        {
            throw new InvalidOperationException(
                $"{nameof(ResolveFirstAcquisition)} requires a request already validated by this source.");
        }

        if (!LootFirstAcquisitionRules.TryResolveExtraction(
                totalAmount,
                GetEligibleAmount(index),
                request.RequestedAmount,
                out int eligibleAmount,
                out _,
                out _))
        {
            throw new InvalidOperationException(
                $"{nameof(ResolveFirstAcquisition)} detected inconsistent validated provenance state.");
        }

        return new LootFirstAcquisitionResult(eligibleAmount);
    }

    public bool TryResolveRaidLootOriginTransfer(
        in LootTransferRequest request,
        out RaidLootOriginTransfer transfer)
    {
        transfer = null;
        if (_raidOriginState == null || request.SourceId != Id || _lootCatalog == null ||
            !_lootCatalog.TryGetIndex(request.LootId, out int catalogIndex))
            return false;
        if (request.HasSourceUnitAddress)
        {
            if (!IsEquipment(catalogIndex) || !TryGetAddressedUnit(request, catalogIndex, out ContainerWeaponUnit unit) ||
                !RaidLootOriginTransfer.TryCreate(unit.Origin, 1, out transfer)) return false;
            transfer = transfer.WithRecord(unit.Record);
            return true;
        }

        return IsEquipment(catalogIndex)
            ? TryResolveEquipmentTransfer(catalogIndex, request.RequestedAmount, out transfer)
            : _raidOriginState.TryResolveTransfer(catalogIndex, request.RequestedAmount, out transfer);
    }

    public LootTransferFailureReason ValidateRaidLootOriginReceive(
        in LootTransferRequest request,
        RaidLootOriginTransfer transfer)
    {
        if (!HasStateAuthority)
        {
            return LootTransferFailureReason.MissingAuthority;
        }

        if (_raidOriginState == null || request.DestinationId != Id || _lootCatalog == null ||
            !_lootCatalog.TryGetIndex(request.LootId, out int catalogIndex) ||
            transfer == null || !transfer.TryGetTotal(out int total) || total != request.RequestedAmount)
            return LootTransferFailureReason.ContainerUnavailable;
        // A record belongs to exactly one equipment unit and must decode for its template: it is never stored under
        // another kind, truncated or reread as plain (S8).
        if (!transfer.Record.IsEmpty && (!IsEquipment(catalogIndex) || total != 1 ||
                !_lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition) ||
                !transfer.Record.TryValidateFor(definition, _lootCatalog, out _)))
            return LootTransferFailureReason.InvalidLoot;
        return _raidOriginState.CanReceive(catalogIndex, transfer)
            ? LootTransferFailureReason.None
            : LootTransferFailureReason.ContainerUnavailable;
    }

    public void CommitRaidLootExtraction(
        in LootTransferRequest request,
        RaidLootOriginTransfer transfer)
    {
        if (_raidOriginState == null || _lootCatalog == null ||
            !_lootCatalog.TryGetIndex(request.LootId, out int catalogIndex))
        {
            FailExtractionCommitContract();
            return;
        }

        CommitExtractionQuantity(request);
        _raidOriginState.CommitExtraction(catalogIndex, transfer);
        if (IsEquipment(catalogIndex) && !TryRemoveEquipmentUnits(catalogIndex, transfer,
                request.HasSourceUnitAddress ? request.SourceUnitIndex : -1))
        {
            FailExtractionCommitContract();
        }
    }

    public void CommitRaidLootReceive(
        in LootTransferRequest request,
        RaidLootOriginTransfer transfer)
    {
        if (_raidOriginState == null || _lootCatalog == null ||
            !_lootCatalog.TryGetIndex(request.LootId, out int catalogIndex))
        {
            FailReceiveCommitContract();
            return;
        }

        CommitReceiveQuantity(request);
        _raidOriginState.CommitReceive(catalogIndex, transfer);
        if (IsEquipment(catalogIndex) && !TryAddEquipmentUnits(catalogIndex, transfer))
        {
            FailReceiveCommitContract();
        }
    }

    internal bool TryGetRaidLootOriginEntries(out IReadOnlyList<RaidLootOriginEntry> entries)
    {
        entries = Array.Empty<RaidLootOriginEntry>();
        return _raidOriginState != null && _raidOriginState.TryGetEntries(_lootCatalog, out entries);
    }

    public int GetLootAmount(LootId lootId)
    {
        return _lootCatalog != null &&
            _lootCatalog.TryGetIndex(lootId, out int index) &&
            LootInventory.TryGet(index, out int amount) && amount > 0
                ? amount
                : 0;
    }

    public bool TryGetLootContent(out IReadOnlyList<LootEntry> content)
    {
        content = Array.Empty<LootEntry>();
        if (_lootCatalog == null || !TryValidateEligibilityState())
        {
            return false;
        }

        var entries = new List<LootEntry>(LootInventory.Count);
        for (int index = 0; index < _lootCatalog.DefinitionCount; index++)
        {
            if (!LootInventory.TryGet(index, out int amount))
            {
                continue;
            }

            if (amount <= 0 || !_lootCatalog.TryGetByIndex(index, out LootDefinition definition))
            {
                return false;
            }

            entries.Add(new LootEntry(definition.LootId, amount));
        }

        if (entries.Count != LootInventory.Count)
        {
            return false;
        }

        content = entries.AsReadOnly();
        return true;
    }

    /// <summary>
    /// Loads one complete validated snapshot into an initialized, unavailable and empty
    /// container. This is an internal lifecycle operation, not a loot-transfer route.
    /// </summary>
    internal bool TryLoadExactContent(
        IReadOnlyList<LootEntry> entries,
        IReadOnlyList<RaidLootOriginEntry> origins,
        out string error) =>
        TryLoadExactContent(entries, origins, (IReadOnlyList<ExpeditionEquipmentUnit>)null, out error);

    /// <summary>
    /// Loads an exact snapshot whose <paramref name="units"/> keep their exact two-word record (sockets, scaling, armor level);
    /// every other equipment unit of an origin bucket is created plain. The corpse lists every unit, plain ones included.
    /// </summary>
    internal bool TryLoadExactContent(
        IReadOnlyList<LootEntry> entries,
        IReadOnlyList<RaidLootOriginEntry> origins,
        IReadOnlyList<ExpeditionEquipmentUnit> units,
        out string error)
    {
        error = null;
        if (!HasStateAuthority || Runner == null || (!Runner.IsSimulationUpdating && !Runner.IsServer))
        {
            error = "State Authority simulation is required.";
            return false;
        }

        if (!IsInitialized || IsAvailable || !_isRegistered || _raidOriginState == null ||
            LootInventory.Count != 0 || FirstAcquisitionEligibleInventory.Count != 0)
        {
            error = "Container must be initialized, registered, unavailable, and empty.";
            return false;
        }

        if (!LootContainerInitializationRules.TryBuild(
                entries,
                _lootCatalog,
                _slotCapacity,
                MaximumConfiguredSlotCapacity,
                out IReadOnlyList<KeyValuePair<int, int>> resolvedEntries,
                out error))
        {
            return false;
        }

        if (!TryValidateExactOriginTotals(resolvedEntries, origins, out error) ||
            !CanHoldEquipmentUnits(resolvedEntries, out error) ||
            !TryValidateEquipmentUnits(units, origins, out error))
        {
            return false;
        }

        NetworkDictionary<int, int> inventory = LootInventory;
        try
        {
            for (int index = 0; index < resolvedEntries.Count; index++)
            {
                KeyValuePair<int, int> entry = resolvedEntries[index];
                inventory.Set(entry.Key, entry.Value);
            }

            if (!_raidOriginState.TryLoadExact(origins, _lootCatalog, out error))
            {
                inventory.Clear();
                return false;
            }

            for (int index = 0; index < origins.Count; index++)
            {
                RaidLootOriginEntry origin = origins[index];
                _lootCatalog.TryGetIndex(origin.LootId, out int catalogIndex);
                if (IsEquipment(catalogIndex) && !TryCommitExactEquipmentUnits(catalogIndex, origin, units))
                {
                    throw new InvalidOperationException("Validated exact equipment units could not be committed.");
                }
            }
        }
        catch (Exception exception)
        {
            inventory.Clear();
            ClearEquipmentUnits();
            error = $"Exact content could not be committed before provenance. {exception.Message}";
            return false;
        }

        if (resolvedEntries.Count > 0)
        {
            LootChangeSequence++;
        }

        return true;
    }

    /// <summary>One unit per listed entry with its exact record; the rest of the origin bucket is created plain.</summary>
    private bool TryCommitExactEquipmentUnits(
        int catalogIndex,
        RaidLootOriginEntry origin,
        IReadOnlyList<ExpeditionEquipmentUnit> units)
    {
        int listedCount = 0;
        for (int index = 0; units != null && index < units.Count; index++)
        {
            ExpeditionEquipmentUnit unit = units[index];
            if (unit.LootId != origin.LootId || unit.Origin != origin.Origin)
            {
                continue;
            }

            if (!RaidLootOriginTransfer.TryCreate(origin.Origin, 1, out RaidLootOriginTransfer single) ||
                !TryAddEquipmentUnits(catalogIndex, single.WithRecord(unit.Record), unit.EquippedSlot))
            {
                return false;
            }

            listedCount++;
        }

        int plain = origin.Amount - listedCount;
        return plain == 0 ||
            (RaidLootOriginTransfer.TryCreate(origin.Origin, plain, out RaidLootOriginTransfer plainUnits) &&
             TryAddEquipmentUnits(catalogIndex, plainUnits));
    }

    /// <summary>
    /// Every listed unit must be an equipment piece whose record decodes for its template, and no origin bucket may
    /// list more units than it holds (a unit never appears without its provenance).
    /// </summary>
    private bool TryValidateEquipmentUnits(
        IReadOnlyList<ExpeditionEquipmentUnit> units,
        IReadOnlyList<RaidLootOriginEntry> origins,
        out string error)
    {
        error = null;
        if (units == null || units.Count == 0)
        {
            return true;
        }

        var counts = new Dictionary<(LootId LootId, RaidLootOrigin Origin), int>();
        var usedEquippedSlots = new HashSet<EquipmentSlot>();
        for (int index = 0; index < units.Count; index++)
        {
            ExpeditionEquipmentUnit unit = units[index];
            if (!_lootCatalog.TryGet(unit.LootId.Value, out LootDefinition definition) ||
                !EquipmentInstance.IsEquipment(definition) ||
                !_lootCatalog.TryGetIndex(unit.LootId, out int unitCatalogIndex) ||
                !ContainerWeaponUnit.TryCreate(unitCatalogIndex, unit.Origin, unit.Record, unit.EquippedSlot, out _) ||
                !unit.Record.TryValidateFor(definition, _lootCatalog, out _))
            {
                error = "Equipment units must be equipment pieces carrying a record that decodes for their template and fits " +
                    "a container unit.";
                return false;
            }

            if (unit.EquippedSlot != EquipmentSlot.None && !usedEquippedSlots.Add(unit.EquippedSlot))
            {
                error = "Equipment units cannot assign more than one unit to the same equipped slot.";
                return false;
            }

            counts.TryGetValue((unit.LootId, unit.Origin), out int current);
            counts[(unit.LootId, unit.Origin)] = current + 1;
        }

        for (int index = 0; index < origins.Count; index++)
        {
            RaidLootOriginEntry origin = origins[index];
            if (counts.TryGetValue((origin.LootId, origin.Origin), out int listed))
            {
                if (listed > origin.Amount)
                {
                    error = "More equipment units than units in the provenance bucket.";
                    return false;
                }

                counts.Remove((origin.LootId, origin.Origin));
            }
        }

        if (counts.Count != 0)
        {
            error = "Equipment units reference a bucket missing from the provenance.";
            return false;
        }

        return true;
    }

    private bool TryValidateExactOriginTotals(
        IReadOnlyList<KeyValuePair<int, int>> resolvedEntries,
        IReadOnlyList<RaidLootOriginEntry> origins,
        out string error)
    {
        error = null;
        if (origins == null)
        {
            error = "Exact provenance is required.";
            return false;
        }

        var expectedTotals = new Dictionary<int, int>(resolvedEntries.Count);
        for (int index = 0; index < resolvedEntries.Count; index++)
        {
            KeyValuePair<int, int> entry = resolvedEntries[index];
            expectedTotals.Add(entry.Key, entry.Value);
        }

        var actualTotals = new Dictionary<int, int>(resolvedEntries.Count);
        var distinctOrigins = new HashSet<(int CatalogIndex, RaidLootOrigin Origin)>();
        try
        {
            for (int index = 0; index < origins.Count; index++)
            {
                RaidLootOriginEntry originEntry = origins[index];
                if (!originEntry.IsValid ||
                    !_lootCatalog.TryGetIndex(originEntry.LootId, out int catalogIndex) ||
                    !expectedTotals.ContainsKey(catalogIndex) ||
                    !distinctOrigins.Add((catalogIndex, originEntry.Origin)))
                {
                    error = "Exact provenance contains an invalid, duplicate, or unexpected bucket.";
                    return false;
                }

                actualTotals.TryGetValue(catalogIndex, out int current);
                actualTotals[catalogIndex] = checked(current + originEntry.Amount);
            }
        }
        catch (OverflowException)
        {
            error = "Exact provenance quantity overflowed.";
            return false;
        }

        if (actualTotals.Count != expectedTotals.Count)
        {
            error = "Exact provenance does not cover every Loot entry.";
            return false;
        }

        foreach (KeyValuePair<int, int> expected in expectedTotals)
        {
            if (!actualTotals.TryGetValue(expected.Key, out int actual) || actual != expected.Value)
            {
                error = "Exact provenance quantities do not match Loot quantities.";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Removes a previously loaded snapshot before the container becomes available.
    /// The method refuses to clear a different or partially changed inventory.
    /// </summary>
    internal bool TryClearExactContent(
        IReadOnlyList<LootEntry> expected,
        IReadOnlyList<RaidLootOriginEntry> expectedOrigins,
        out string error) =>
        TryClearExactContent(expected, expectedOrigins, (IReadOnlyList<ExpeditionEquipmentUnit>)null, out error);

    internal bool TryClearExactContent(
        IReadOnlyList<LootEntry> expected,
        IReadOnlyList<RaidLootOriginEntry> expectedOrigins,
        IReadOnlyList<ExpeditionEquipmentUnit> expectedUnits,
        out string error)
    {
        error = null;
        if (!HasStateAuthority || Runner == null || (!Runner.IsSimulationUpdating && !Runner.IsServer) || IsAvailable)
        {
            error = "An unavailable State Authority container is required.";
            return false;
        }

        if (!HasExactContent(expected, expectedOrigins, expectedUnits))
        {
            error = "Container content differs from the expected snapshot.";
            return false;
        }

        if (LootInventory.Count == 0)
        {
            return true;
        }

        if (_raidOriginState == null ||
            !_raidOriginState.TryClearExact(expectedOrigins, _lootCatalog, out error))
        {
            return false;
        }

        LootInventory.Clear();
        FirstAcquisitionEligibleInventory.Clear();
        ClearEquipmentUnits();
        RuneCompassCooldown = TickTimer.None;
        ArcaneDetectorCooldown = TickTimer.None;
        LootChangeSequence++;
        return true;
    }

    internal bool HasExactContent(
        IReadOnlyList<LootEntry> expected,
        IReadOnlyList<RaidLootOriginEntry> expectedOrigins) =>
        HasExactContent(expected, expectedOrigins, (IReadOnlyList<ExpeditionEquipmentUnit>)null);

    /// <summary>Compares the whole content: entries, provenance, and the unit records, with every counter equal to its units.</summary>
    internal bool HasExactContent(
        IReadOnlyList<LootEntry> expected,
        IReadOnlyList<RaidLootOriginEntry> expectedOrigins,
        IReadOnlyList<ExpeditionEquipmentUnit> expectedUnits)
    {
        if (expected == null || !HasExactEquipmentUnits(expectedUnits) || !TryValidateEligibilityState() ||
            FirstAcquisitionEligibleInventory.Count != 0 ||
            _raidOriginState == null || !_raidOriginState.HasExactEntries(expectedOrigins, _lootCatalog) ||
            !TryGetLootContent(out IReadOnlyList<LootEntry> actual) ||
            actual.Count != expected.Count)
        {
            return false;
        }

        for (int index = 0; index < expected.Count; index++)
        {
            LootEntry entry = expected[index];
            bool found = false;
            for (int actualIndex = 0; actualIndex < actual.Count; actualIndex++)
            {
                if (actual[actualIndex].Equals(entry))
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Compares the stored units that carry a record with the expected ones, ignoring order, and checks that every equipment
    /// counter equals the number of units of its template (a plain unit is never implied by a count alone).
    /// </summary>
    private bool HasExactEquipmentUnits(IReadOnlyList<ExpeditionEquipmentUnit> expected)
    {
        var actual = new List<ExpeditionEquipmentUnit>();
        for (int index = 0; index < MaxWeaponUnits; index++)
        {
            ContainerWeaponUnit unit = EquipmentUnits[index];
            if (unit.IsEmpty || (unit.Record.IsEmpty && unit.EquippedSlot == EquipmentSlot.None)) continue;
            if (!_lootCatalog.TryGetByIndex(unit.CatalogIndex, out LootDefinition definition)) return false;
            actual.Add(new ExpeditionEquipmentUnit(definition.LootId, unit.Origin, unit.Record, unit.EquippedSlot));
        }

        var recorded = new List<ExpeditionEquipmentUnit>();
        for (int index = 0; expected != null && index < expected.Count; index++)
            if (!expected[index].Record.IsEmpty || expected[index].EquippedSlot != EquipmentSlot.None) recorded.Add(expected[index]);

        if (!ExpeditionEquipmentUnit.SequenceEquivalent(recorded, actual)) return false;
        foreach (KeyValuePair<int, int> pair in LootInventory)
            if (IsEquipment(pair.Key) && CountEquipmentUnits(pair.Key) != pair.Value) return false;
        return true;
    }

    /// <summary>
    /// Legacy view of the exact-content API for callers that still list weapon units by their one-word modifiers: the words
    /// widen into records; a word that cannot widen is rejected, never read as plain.
    /// </summary>
    private static bool TryWidenWeaponUnits(IReadOnlyList<ExpeditionWeaponUnit> weaponUnits,
        out IReadOnlyList<ExpeditionEquipmentUnit> units)
    {
        units = null;
        if (weaponUnits == null) return true;
        var widened = new List<ExpeditionEquipmentUnit>(weaponUnits.Count);
        for (int index = 0; index < weaponUnits.Count; index++)
        {
            ExpeditionWeaponUnit unit = weaponUnits[index];
            if (!unit.Modifiers.TryWiden(out EquipmentUnitNetworkData record, out _)) return false;
            widened.Add(new ExpeditionEquipmentUnit(unit.LootId, unit.Origin, record));
        }

        units = widened;
        return true;
    }

    [Obsolete("Pass the ExpeditionEquipmentUnit records of the snapshot.")]
    internal bool TryLoadExactContent(
        IReadOnlyList<LootEntry> entries,
        IReadOnlyList<RaidLootOriginEntry> origins,
        IReadOnlyList<ExpeditionWeaponUnit> modifiedUnits,
        out string error)
    {
        if (TryWidenWeaponUnits(modifiedUnits, out IReadOnlyList<ExpeditionEquipmentUnit> units))
            return TryLoadExactContent(entries, origins, units, out error);
        error = "A weapon unit word with reserved bits cannot be loaded.";
        return false;
    }

    [Obsolete("Pass the ExpeditionEquipmentUnit records of the snapshot.")]
    internal bool TryClearExactContent(
        IReadOnlyList<LootEntry> expected,
        IReadOnlyList<RaidLootOriginEntry> expectedOrigins,
        IReadOnlyList<ExpeditionWeaponUnit> expectedModifiedUnits,
        out string error)
    {
        if (TryWidenWeaponUnits(expectedModifiedUnits, out IReadOnlyList<ExpeditionEquipmentUnit> units))
            return TryClearExactContent(expected, expectedOrigins, units, out error);
        error = "A weapon unit word with reserved bits cannot match the content.";
        return false;
    }

    [Obsolete("Pass the ExpeditionEquipmentUnit records of the snapshot.")]
    internal bool HasExactContent(
        IReadOnlyList<LootEntry> expected,
        IReadOnlyList<RaidLootOriginEntry> expectedOrigins,
        IReadOnlyList<ExpeditionWeaponUnit> expectedModifiedUnits) =>
        TryWidenWeaponUnits(expectedModifiedUnits, out IReadOnlyList<ExpeditionEquipmentUnit> units) &&
        HasExactContent(expected, expectedOrigins, units);

    private void EnsureCommitContract(
        in LootTransferRequest request,
        out int index,
        out int currentAmount)
    {
        index = default;
        currentAmount = default;
        if (!HasStateAuthority || !IsInitialized || !IsAvailable || IsLocked || !_isRegistered ||
            request.SourceId != Id || request.DestinationId.Value == 0 ||
            request.RequestedAmount <= 0 || _lootCatalog == null ||
            !_lootCatalog.TryGetIndex(request.LootId, out index) ||
            !LootInventory.TryGet(index, out currentAmount) || currentAmount < request.RequestedAmount)
        {
            FailExtractionCommitContract();
        }

        if (!TryValidateEligibility(index, currentAmount, true))
        {
            FailExtractionCommitContract();
        }
    }

    private bool IsWeapon(int catalogIndex) =>
        _lootCatalog != null && _lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition) &&
        definition != null && definition.Category == LootCategory.Weapon;

    /// <summary>Every Weapon, Shield, Helmet, Armor, Gloves and Boots piece: one unit each, never a stack (S13).</summary>
    private bool IsEquipment(int catalogIndex) =>
        _lootCatalog != null && _lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition) &&
        EquipmentInstance.IsEquipment(definition);

    private int CountEquipmentUnits()
    {
        int count = 0;
        for (int index = 0; index < MaxWeaponUnits; index++)
            if (!EquipmentUnits[index].IsEmpty) count++;
        return count;
    }

    private int CountEquipmentUnits(int catalogIndex)
    {
        int count = 0;
        for (int index = 0; index < MaxWeaponUnits; index++)
        {
            ContainerWeaponUnit unit = EquipmentUnits[index];
            if (!unit.IsEmpty && unit.CatalogIndex == catalogIndex) count++;
        }
        return count;
    }

    /// <summary>
    /// Entries occupied for capacity. Full-inventory containers keep counting distinct types; world
    /// containers count every equipment unit as one entry (ItemInstanceArchitecture section 6.4): N identical pieces take N
    /// entries, never one.
    /// </summary>
    private int CountOccupiedEntries()
    {
        if (_supportsFullPlayerInventory) return LootInventory.Count;
        int entries = 0;
        foreach (KeyValuePair<int, int> pair in LootInventory)
            entries += IsEquipment(pair.Key) ? 0 : 1;
        return entries + CountEquipmentUnits();
    }

    private LootTransferFailureReason ValidateEquipmentUnitReceive(bool alreadyHeld, int currentAmount, int amount)
    {
        if (amount <= 0) return LootTransferFailureReason.InvalidAmount;
        // Equipment never arrives as a quantity: each piece is received alone with its own record (S13).
        if (amount != 1) return LootTransferFailureReason.InvalidAmount;
        if (CountEquipmentUnits() > MaxWeaponUnits - amount) return LootTransferFailureReason.InventoryFull;
        if (_supportsFullPlayerInventory)
            return LootInventoryRules.ValidateReceive(alreadyHeld, currentAmount, LootInventory.Count, _slotCapacity, amount);
        if (CountOccupiedEntries() > _slotCapacity - amount) return LootTransferFailureReason.InventoryFull;
        return currentAmount > int.MaxValue - amount ? LootTransferFailureReason.Overflow : LootTransferFailureReason.None;
    }

    /// <summary>Validates that resolved content fits the equipment unit storage and the entry capacity.</summary>
    private bool CanHoldEquipmentUnits(IReadOnlyList<KeyValuePair<int, int>> resolvedEntries, out string error)
    {
        error = null;
        long units = 0;
        int otherTypes = 0;
        for (int index = 0; index < resolvedEntries.Count; index++)
        {
            if (IsEquipment(resolvedEntries[index].Key)) units += resolvedEntries[index].Value;
            else otherTypes++;
        }

        if (units > MaxWeaponUnits || (!_supportsFullPlayerInventory && otherTypes + units > _slotCapacity))
        {
            error = "Content exceeds the container's equipment unit or entry capacity.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Resolves the one equipment unit an extraction removes when the request names no unit address: the lowest-address unit of
    /// the canonical (lowest) origin, carrying its exact record. Equipment never moves as a quantity (S13), so any other
    /// amount does not resolve.
    /// </summary>
    private bool TryResolveEquipmentTransfer(int catalogIndex, int amount, out RaidLootOriginTransfer transfer)
    {
        transfer = null;
        if (amount != 1) return false;
        int selected = -1;
        for (int index = 0; index < MaxWeaponUnits; index++)
        {
            ContainerWeaponUnit unit = EquipmentUnits[index];
            if (unit.IsEmpty || unit.CatalogIndex != catalogIndex) continue;
            if (selected < 0 || unit.Origin.CompareTo(EquipmentUnits[selected].Origin) < 0) selected = index;
        }

        if (selected < 0 || !RaidLootOriginTransfer.TryCreate(EquipmentUnits[selected].Origin, 1, out transfer))
            return false;
        transfer = transfer.WithRecord(EquipmentUnits[selected].Record);
        return true;
    }

    /// <summary>Adds one unit per transferred quantity into the lowest free addresses; a record goes to exactly one unit.</summary>
    private bool TryAddEquipmentUnits(
        int catalogIndex,
        RaidLootOriginTransfer transfer,
        EquipmentSlot equippedSlot = EquipmentSlot.None)
    {
        if (transfer == null || !transfer.TryGetTotal(out int total) ||
            ((!transfer.Record.IsEmpty || equippedSlot != EquipmentSlot.None) && total != 1) ||
            CountEquipmentUnits() > MaxWeaponUnits - total)
            return false;
        NetworkArray<ContainerWeaponUnit> units = EquipmentUnits;
        int address = 0;
        for (int bucketIndex = 0; bucketIndex < transfer.Count; bucketIndex++)
        {
            RaidLootOriginBucket bucket = transfer.Buckets[bucketIndex];
            for (int unitIndex = 0; unitIndex < bucket.Amount; unitIndex++)
            {
                while (!units[address].IsEmpty) address++;
                if (!ContainerWeaponUnit.TryCreate(catalogIndex, bucket.Origin, transfer.Record, equippedSlot,
                        out ContainerWeaponUnit unit)) return false;
                units.Set(address, unit);
            }
        }

        return true;
    }

    /// <summary>
    /// The addressed unit, only while it is still the observed one: same template and exactly the same two-word record. A
    /// taken, replaced or re-socketed unit never answers for another (Risk: transfer guard, S8).
    /// </summary>
    private bool TryGetAddressedUnit(in LootTransferRequest request, int catalogIndex, out ContainerWeaponUnit unit)
    {
        unit = default;
        if (!LootTransferRequest.IsValidSourceUnitAddress(request.SourceUnitIndex)) return false;
        unit = EquipmentUnits[request.SourceUnitIndex];
        return !unit.IsEmpty && unit.CatalogIndex == catalogIndex && unit.Record.Equals(request.SourceUnitRecord);
    }

    /// <summary>
    /// Removes units matching each bucket's origin and the transfer's record: the addressed unit
    /// first when <paramref name="preferredIndex"/> holds a match, then the lowest addresses.
    /// </summary>
    private bool TryRemoveEquipmentUnits(int catalogIndex, RaidLootOriginTransfer transfer, int preferredIndex = -1)
    {
        if (transfer == null) return false;
        NetworkArray<ContainerWeaponUnit> units = EquipmentUnits;
        for (int bucketIndex = 0; bucketIndex < transfer.Count; bucketIndex++)
        {
            RaidLootOriginBucket bucket = transfer.Buckets[bucketIndex];
            int remaining = bucket.Amount;
            if (preferredIndex >= 0 && preferredIndex < MaxWeaponUnits && remaining > 0)
            {
                ContainerWeaponUnit preferred = units[preferredIndex];
                if (!preferred.IsEmpty && preferred.CatalogIndex == catalogIndex && preferred.Origin == bucket.Origin &&
                    preferred.Record.Equals(transfer.Record))
                {
                    units.Set(preferredIndex, default);
                    remaining--;
                }
            }

            for (int index = 0; index < MaxWeaponUnits && remaining > 0; index++)
            {
                ContainerWeaponUnit unit = units[index];
                if (unit.IsEmpty || unit.CatalogIndex != catalogIndex || unit.Origin != bucket.Origin ||
                    !unit.Record.Equals(transfer.Record)) continue;
                units.Set(index, default);
                remaining--;
            }

            if (remaining > 0) return false;
        }

        return true;
    }

    private void ClearEquipmentUnits()
    {
        NetworkArray<ContainerWeaponUnit> units = EquipmentUnits;
        for (int index = 0; index < MaxWeaponUnits; index++)
            if (!units[index].IsEmpty) units.Set(index, default);
    }

    private int GetEligibleAmount(int index)
    {
        return FirstAcquisitionEligibleInventory.TryGet(index, out int amount) ? amount : 0;
    }

    private bool TryValidateEligibility(int index, int totalAmount, bool hasStack)
    {
        bool hasEligible = FirstAcquisitionEligibleInventory.TryGet(index, out int eligibleAmount);
        if (!hasStack)
        {
            return !hasEligible;
        }

        return totalAmount > 0 && (!hasEligible || eligibleAmount > 0 && eligibleAmount <= totalAmount);
    }

    private bool TryValidateEligibilityState()
    {
        foreach (KeyValuePair<int, int> pair in FirstAcquisitionEligibleInventory)
        {
            if (pair.Value <= 0 || !LootInventory.TryGet(pair.Key, out int totalAmount) ||
                totalAmount <= 0 || pair.Value > totalAmount)
            {
                return false;
            }
        }

        return true;
    }

    private void FailExtractionCommitContract()
    {
        Debug.LogError($"{nameof(NetworkLootContainer)}: {nameof(CommitExtraction)} contract was violated for '{name}'.", this);
        throw new InvalidOperationException("Loot extraction commit preconditions changed after successful validation.");
    }

    private void EnsureReceiveCommitContract(
        in LootTransferRequest request,
        out int index,
        out int currentAmount)
    {
        index = default;
        currentAmount = default;
        if (!HasStateAuthority || !IsInitialized || !IsAvailable || IsLocked || !_isRegistered ||
            request.SourceId.Value == 0 || request.DestinationId != Id ||
            request.RequestedAmount <= 0 || _lootCatalog == null ||
            !_lootCatalog.TryGetIndex(request.LootId, out index) ||
            index < 0 || index >= MaxCatalogEntries)
        {
            FailReceiveCommitContract();
        }

        NetworkDictionary<int, int> inventory = LootInventory;
        bool alreadyHeld = inventory.TryGet(index, out currentAmount);
        if ((!alreadyHeld && (inventory.Count >= _slotCapacity || inventory.Count >= inventory.Capacity)) ||
            (alreadyHeld && currentAmount <= 0) || currentAmount > int.MaxValue - request.RequestedAmount)
        {
            FailReceiveCommitContract();
        }
    }

    private void FailReceiveCommitContract()
    {
        Debug.LogError(
            $"{nameof(NetworkLootContainer)}: {nameof(CommitReceive)} contract was violated for '{name}'.",
            this);
        throw new InvalidOperationException("Loot reception commit preconditions changed after successful validation.");
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        _slotCapacity = Mathf.Clamp(_slotCapacity, 1, MaximumConfiguredSlotCapacity);
    }
#endif

    public TickTimer GetUtilityCooldown(LootId lootId)
    {
        if (Object == null || !Object.IsValid)
        {
            return default;
        }

        if (lootId == PlayerConsumableNetworkController.RuneCompassId)
        {
            return RuneCompassCooldown;
        }

        if (lootId == PlayerConsumableNetworkController.ArcaneDetectorId)
        {
            return ArcaneDetectorCooldown;
        }

        return default;
    }

    public void ClearUtilityCooldown(LootId lootId)
    {
        if (Object == null || !Object.IsValid || !HasStateAuthority)
        {
            return;
        }

        if (lootId == PlayerConsumableNetworkController.RuneCompassId)
        {
            RuneCompassCooldown = TickTimer.None;
        }
        else if (lootId == PlayerConsumableNetworkController.ArcaneDetectorId)
        {
            ArcaneDetectorCooldown = TickTimer.None;
        }
    }

    public void SetUtilityCooldown(LootId lootId, TickTimer timer)
    {
        if (Object == null || !Object.IsValid || !HasStateAuthority)
        {
            return;
        }

        if (lootId == PlayerConsumableNetworkController.RuneCompassId)
        {
            if (RuneCompassCooldown.ExpiredOrNotRunning(Runner) || timer.TargetTick > RuneCompassCooldown.TargetTick)
            {
                RuneCompassCooldown = timer;
            }
        }
        else if (lootId == PlayerConsumableNetworkController.ArcaneDetectorId)
        {
            if (ArcaneDetectorCooldown.ExpiredOrNotRunning(Runner) || timer.TargetTick > ArcaneDetectorCooldown.TargetTick)
            {
                ArcaneDetectorCooldown = timer;
            }
        }
    }

    /// <summary>
    /// State-Authority deposit of an item transferred intact from an enemy's internal bag (e.g. Goblin Raider's
    /// 3 stolen slots into the 9-slot corpse). Never rerolls loot and never applies Luck or Chaos Coin modifiers.
    /// </summary>
    internal bool TryDepositTransferredBagEntryAuthoritative(
        LootId lootId,
        int amount,
        RaidLootOriginTransfer originTransfer,
        TickTimer utilityCooldown,
        EntityId sourceEnemyId)
    {
        if (!HasStateAuthority || !IsInitialized || !IsAvailable || !_isRegistered ||
            _raidOriginState == null || _lootCatalog == null || amount <= 0 ||
            originTransfer == null || !lootId.IsValid || sourceEnemyId.Value == 0 ||
            !_lootCatalog.TryGetIndex(lootId, out int catalogIndex) ||
            !_lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition))
        {
            return false;
        }

        var request = new LootTransferRequest(sourceEnemyId, Id, lootId, amount, Runner != null ? Runner.Tick : 0);
        if (ValidateReceive(request) != LootTransferFailureReason.None ||
            ValidateRaidLootOriginReceive(request, originTransfer) != LootTransferFailureReason.None)
        {
            return false;
        }

        CommitRaidLootReceive(request, originTransfer);

        if (Runner != null && !utilityCooldown.ExpiredOrNotRunning(Runner))
        {
            SetUtilityCooldown(lootId, utilityCooldown);
        }

        if (Runner != null && RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger))
        {
            RaidTraceabilityOwnerKey sourceKey = RaidTraceabilityOwnerKey.GoblinLootBag(sourceEnemyId);
            RaidTraceabilityOwnerKey destKey = RaidTraceabilityOwnerKey.Container(Id);
            if (EquipmentInstance.IsEquipment(definition))
            {
                ledger.TransferUnit(sourceKey, destKey, catalogIndex, originTransfer.Record, originTransfer.Record);
            }
            else
            {
                ledger.TransferStackable(sourceKey, destKey, catalogIndex, amount, isGem: definition.GemDefinition != null);
            }
        }

        return true;
    }

    private int MaximumConfiguredSlotCapacity =>
        _supportsFullPlayerInventory
            ? MaxDistinctLootTypes
            : Mathf.Min(MaxDistinctLootTypes, DefaultWorldSlotCapacity + _reservedBonusSlotCapacity);
}
