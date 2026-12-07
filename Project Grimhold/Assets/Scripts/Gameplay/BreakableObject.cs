using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Authoritative world obstacle that receives regular combat damage and releases
/// table-backed network pickups when destroyed.
///
/// It owns no interaction or container capability. State Authority is the only
/// peer allowed to change health, confirm destruction, or spawn drops.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
public sealed class BreakableObject : NetworkBehaviour, IDamageable
{
    private enum DropOverrideState
    {
        NotRequested,
        ExactApplied,
        RandomGenerationApplied,
        Rejected
    }

    [Header("Health")]
    [SerializeField, Min(0.1f)]
    private float _maximumHealth = 25f;

    [Header("Drop Configuration")]
    [SerializeField]
    private LootContainerContentTable _lootTable;

    [SerializeField]
    [Tooltip("Gem loot profile of this source (Doc 25 section 4). Null means the source never drops a gem.")]
    private GemLootSourceProfile _gemProfile;

    [SerializeField]
    private LootDefinitionCatalog _lootCatalog;

    [SerializeField]
    private NetworkPrefabRef _pickupPrefab;

    [SerializeField]
    private Vector2[] _dropOffsets = Array.Empty<Vector2>();

    [Header("Presentation")]
    [SerializeField]
    private SpriteRenderer[] _intactRenderers = Array.Empty<SpriteRenderer>();

    [SerializeField, Tooltip("Remains shown once the object is destroyed. Never part of the intact look.")]
    private SpriteRenderer[] _destroyedRenderers = Array.Empty<SpriteRenderer>();

    private Collider2D[] _cachedColliders;
    private EntityRegistry _registry;
    private EntityId _registeredId;
    private bool _isRegistered;
    private LootEntry[] _initialDrops;
    private bool _dropsFromTable;
    private DropOverrideState _dropOverrideState;
    private ulong _randomGenerationSeedOverride;
    private int _additionalLootChanceOverride;

    /// <summary>Authoritative health replicated through Fusion snapshots.</summary>
    [Networked]
    public float Health { get; private set; }

    /// <summary>Authoritative one-way lifecycle state; destroyed objects never respawn.</summary>
    [Networked]
    public NetworkBool IsDestroyed { get; private set; }

    [Networked]
    public LootSourceGenerationState GenerationState { get; private set; }

    [Networked]
    private long RandomGenerationSeedBits { get; set; }

    [Networked]
    private int AdditionalLootChanceBasisPoints { get; set; }

    /// <summary>Stable gameplay identity derived from the Fusion network object.</summary>
    public new EntityId Id => new(unchecked((int)Object.Id.Raw));

    /// <summary>Configured full health; read-only reference for presentation of damage.</summary>
    public float MaximumHealth => _maximumHealth;

    /// <summary>Whether authoritative combat may currently damage this obstacle.</summary>
    public bool CanReceiveDamage => !IsDestroyed && Health > 0f;

    /// <summary>Weighted static configuration used during authoritative map spawning.</summary>
    public LootContainerContentTable LootTable => _lootTable;

    /// <summary>Gem loot profile of this source, or null when it never drops a gem.</summary>
    public GemLootSourceProfile GemProfile => _gemProfile;

    /// <summary>Catalog that defines every loot identity representable by this obstacle.</summary>
    public LootDefinitionCatalog LootCatalog => _lootCatalog;

    /// <summary>Generic network pickup spawned for each rolled stack.</summary>
    public NetworkPrefabRef PickupPrefab => _pickupPrefab;

    /// <summary>Maximum number of distinct stacks that can be placed around this obstacle.</summary>
    public int DropCapacity => _dropOffsets?.Length ?? 0;

    /// <summary>Whether State Authority has a materialized terminal drop result.</summary>
    public bool HasInitialDrops =>
        GenerationState == LootSourceGenerationState.Resolved && _initialDrops != null;

    private void Awake()
    {
        _cachedColliders = GetComponentsInChildren<Collider2D>(true);
        if (_intactRenderers == null || _intactRenderers.Length == 0)
        {
            _intactRenderers = GetComponentsInChildren<SpriteRenderer>(true);
        }
        for (int i = 0; i < _intactRenderers.Length; i++)
        {
            if (_intactRenderers[i] != null &&
                (_intactRenderers[i].sortingLayerName == "Default" || string.IsNullOrEmpty(_intactRenderers[i].sortingLayerName)))
            {
                _intactRenderers[i].sortingLayerName = "Characters";
            }
        }
    }

    public override void Spawned()
    {
        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            Health = _maximumHealth;
            IsDestroyed = false;
            if (_dropOverrideState == DropOverrideState.RandomGenerationApplied)
            {
                RandomGenerationSeedBits = unchecked((long)_randomGenerationSeedOverride);
                AdditionalLootChanceBasisPoints = _additionalLootChanceOverride;
                GenerationState = LootSourceGenerationState.Pending;
            }
            else if (_dropOverrideState == DropOverrideState.ExactApplied)
            {
                RandomGenerationSeedBits = 0;
                AdditionalLootChanceBasisPoints = 0;
                GenerationState = LootSourceGenerationState.Resolved;
            }
            else
            {
                RandomGenerationSeedBits = 0;
                AdditionalLootChanceBasisPoints = 0;
                GenerationState = LootSourceGenerationState.NotApplicable;
            }
        }

        _registry = Runner.GetComponent<EntityRegistry>();
        if (_registry == null)
        {
            Debug.LogError(
                $"{nameof(BreakableObject)} requires an {nameof(EntityRegistry)} on the runner.",
                this);
        }
        else
        {
            _registeredId = Id;
            _isRegistered = _registry.TryRegisterEntity(_registeredId, this, _cachedColliders);
            if (!_isRegistered)
            {
                Debug.LogError(
                    $"{nameof(BreakableObject)} could not register entity '{_registeredId}'.",
                    this);
            }
        }

        ApplyDestroyedState();
    }

    public override void FixedUpdateNetwork()
    {
        ApplyDestroyedState();
    }

    public override void Render()
    {
        ApplyDestroyedState();
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        UnregisterDamageable();
        _registry = null;
        _initialDrops = null;
        _dropsFromTable = false;
        _dropOverrideState = DropOverrideState.NotRequested;
        _randomGenerationSeedOverride = 0;
        _additionalLootChanceOverride = 0;
    }

    /// <summary>
    /// Materializes the authoritative drop result during Fusion's pre-spawn callback.
    /// The result remains local to State Authority until destruction creates pickups.
    /// </summary>
    internal bool TrySetInitialDropsOverride(
        NetworkRunner runner,
        NetworkObject expectedObject,
        IReadOnlyList<LootEntry> drops)
    {
        if (_dropOverrideState != DropOverrideState.NotRequested)
        {
            return false;
        }

        if (runner == null || !runner.IsServer ||
            expectedObject == null || expectedObject.gameObject != gameObject ||
            expectedObject.GetComponent<BreakableObject>() != this || drops == null ||
            drops.Count > DropCapacity)
        {
            _dropOverrideState = DropOverrideState.Rejected;
            return false;
        }

        var materialized = new LootEntry[drops.Count];
        for (int i = 0; i < drops.Count; i++)
        {
            if (!drops[i].IsValid)
            {
                _dropOverrideState = DropOverrideState.Rejected;
                return false;
            }

            materialized[i] = drops[i];
        }

        _initialDrops = materialized;
        _dropOverrideState = DropOverrideState.ExactApplied;
        return true;
    }

    /// <summary>Configures delayed authoritative generation during the pre-spawn callback.</summary>
    internal bool TrySetRandomGenerationOverride(
        NetworkRunner runner,
        NetworkObject expectedObject,
        ulong seed,
        int additionalLootChanceBasisPoints)
    {
        if (_dropOverrideState != DropOverrideState.NotRequested)
        {
            return false;
        }

        if (runner == null || !runner.IsServer || expectedObject == null ||
            expectedObject.gameObject != gameObject ||
            expectedObject.GetComponent<BreakableObject>() != this ||
            _lootTable == null || _lootCatalog == null || DropCapacity <= 0 ||
            additionalLootChanceBasisPoints < 0 ||
            additionalLootChanceBasisPoints > CharacterDerivedStatisticsCalculator.BasisPointsDenominator)
        {
            _dropOverrideState = DropOverrideState.Rejected;
            return false;
        }

        _randomGenerationSeedOverride = seed;
        _additionalLootChanceOverride = additionalLootChanceBasisPoints;
        _dropOverrideState = DropOverrideState.RandomGenerationApplied;
        return true;
    }

    /// <summary>
    /// Applies one damage request under State Authority. The destruction flag is
    /// committed before spawning pickups so repeated requests cannot duplicate loot.
    /// </summary>
    public DamageResult ApplyDamage(in DamageRequest request)
    {
        if (!HasStateAuthority)
        {
            return Rejected(DamageFailureReason.MissingAuthority);
        }

        if (IsDestroyed || Health <= 0f)
        {
            return Rejected(DamageFailureReason.TargetDead);
        }

        if ((GenerationState != LootSourceGenerationState.Pending && !HasInitialDrops) ||
            !_isRegistered)
        {
            return Rejected(DamageFailureReason.TargetUnavailable);
        }

        if (request.TargetId != Id)
        {
            return Rejected(DamageFailureReason.InvalidTarget);
        }

        if (request.Amount <= 0f)
        {
            return Rejected(DamageFailureReason.InvalidAmount);
        }

        float previousHealth = Health;
        Health = Mathf.Max(0f, Health - request.Amount);
        float appliedDamage = previousHealth - Health;
        bool isFatal = Health <= 0f;

        if (isFatal)
        {
            if (GenerationState == LootSourceGenerationState.Pending &&
                !TryResolveRandomDrops(out string generationError))
            {
                Debug.LogError(
                    $"{nameof(BreakableObject)} consumed Loot generation for '{name}' as Failed. {generationError}",
                    this);
            }

            IsDestroyed = true;
            ApplyDestroyedState();
            if (GenerationState == LootSourceGenerationState.Resolved)
            {
                SpawnDrops();
            }
        }

        return new DamageResult(
            Id,
            true,
            appliedDamage,
            Health,
            isFatal,
            DamageFailureReason.None);
    }

    private void SpawnDrops()
    {
        if (!HasStateAuthority || Runner == null || _initialDrops == null)
        {
            return;
        }

        for (int i = 0; i < _initialDrops.Length; i++)
        {
            LootEntry drop = _initialDrops[i];
            // Every equipment piece is its own pickup (S13): a drop that names N pieces expands into N single-piece pickups
            // at the same offset. Other items keep their stack in one pickup.
            bool isEquipmentStack = drop.Amount > 1 && _lootCatalog != null &&
                _lootCatalog.TryGet(drop.LootId.Value, out LootDefinition dropDefinition) &&
                EquipmentInstance.IsEquipment(dropDefinition);
            int pieces = isEquipmentStack ? drop.Amount : 1;
            for (int piece = 0; piece < pieces; piece++)
            {
                SpawnDropPickup(i, piece, isEquipmentStack ? new LootEntry(drop.LootId, 1) : drop);
            }
        }
    }

    private void SpawnDropPickup(int dropIndex, int piece, LootEntry entry)
    {
        RaidLootOriginTransfer originTransfer = RaidLootOriginTransfer.Dungeon(entry.Amount);
        if (_dropsFromTable)
        {
            // Table-rolled single weapons roll their own Dungeon variant; exact drops stay plain. The first piece keeps the
            // index of its drop, so the same seed still yields the same variant.
            if (!WeaponInstanceGenerationDefaults.TryRollPickupModifiers(
                    _lootCatalog, entry, unchecked((ulong)RandomGenerationSeedBits),
                    dropIndex + piece * _initialDrops.Length,
                    out WeaponInstanceModifiersNetworkData variant, out string variantError))
            {
                Debug.LogError(
                    $"{nameof(BreakableObject)} could not roll a weapon variant for drop {dropIndex} of '{name}'. " +
                    $"The drop stays plain. {variantError}",
                    this);
            }
            else if (!variant.IsEmpty)
            {
                originTransfer = originTransfer.WithModifiers(variant);
            }
        }

        Vector2 offset = _dropOffsets[dropIndex];
        Vector3 position = transform.TransformPoint(new Vector3(offset.x, offset.y, 0f));
        bool callbackApplied = false;
        NetworkLootPickup callbackPickup = null;
        IElevationProvider propElevation = GetComponent<IElevationProvider>();
        byte propFloor = propElevation != null ? propElevation.FloorIndex : (byte)0;
        ElevationBand propBand = propElevation != null ? propElevation.EffectiveBand : ElevationBand.Base;
        NetworkObject pickupObject;
        try
        {
            pickupObject = Runner.Spawn(
                _pickupPrefab,
                position,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (callbackRunner, instance) =>
                {
                    if (instance != null && instance.TryGetComponent(out WorldObjectElevation pickupElevation))
                    {
                        pickupElevation.SetElevationAuthoritative(propFloor, propBand);
                    }

                    callbackPickup = instance != null
                        ? instance.GetComponent<NetworkLootPickup>()
                        : null;
                    callbackApplied = callbackPickup != null &&
                        callbackPickup.TrySetSpawnContentOverride(
                            callbackRunner, instance, entry, true, entry.Amount, originTransfer);
                });
        }
        catch (Exception exception)
        {
            Debug.LogError(
                $"{nameof(BreakableObject)} failed to materialize drop {dropIndex} for '{name}'. " +
                $"The resolved generation will not be retried. {exception.Message}",
                this);
            return;
        }

        bool initialized = pickupObject != null &&
            pickupObject.Id.IsValid &&
            callbackPickup != null &&
            callbackPickup.Object == pickupObject &&
            callbackApplied &&
            callbackPickup.IsInitialized;
        if (initialized)
        {
            return;
        }

        Debug.LogError(
            $"{nameof(BreakableObject)} failed to initialize drop {dropIndex} for '{name}'.",
            this);
        if (pickupObject != null && pickupObject.Id.IsValid)
        {
            Runner.Despawn(pickupObject);
        }
    }

    private bool TryResolveRandomDrops(out string error)
    {
        error = null;
        if (!HasStateAuthority || Runner == null || !Runner.IsSimulationUpdating ||
            GenerationState != LootSourceGenerationState.Pending)
        {
            error = "A pending State Authority Loot source is required.";
            return false;
        }

        GenerationState = LootSourceGenerationState.Failed;
        try
        {
            if (!LootContainerContentTableValidation.TryCreateSnapshot(
                    _lootTable,
                    _lootCatalog,
                    DropCapacity,
                    NetworkLootContainer.MaxDistinctLootTypes,
                    _gemProfile,
                    out ValidatedLootContainerContentSnapshot snapshot,
                    out GemLootSnapshot gemSnapshot,
                    out error) ||
                !LootContainerContentTableValidation.HasAdditionalStackCapacity(snapshot, out error) ||
                !LootContainerContentRoller.TryRoll(
                    snapshot,
                    gemSnapshot,
                    unchecked((ulong)RandomGenerationSeedBits),
                    AdditionalLootChanceBasisPoints,
                    hasChaosCoin: false,
                    out IReadOnlyList<LootEntry> rolledDrops,
                    out error) ||
                rolledDrops.Count > DropCapacity)
            {
                error ??= "Resolved drops exceed breakable capacity.";
                return false;
            }

            var materialized = new LootEntry[rolledDrops.Count];
            for (int index = 0; index < rolledDrops.Count; index++)
            {
                if (!rolledDrops[index].IsValid)
                {
                    error = $"Resolved drop {index} is invalid.";
                    return false;
                }

                materialized[index] = rolledDrops[index];
            }

            _initialDrops = materialized;
            _dropsFromTable = true;
            GenerationState = LootSourceGenerationState.Resolved;
            return true;
        }
        catch (Exception exception)
        {
            error = $"Unexpected Loot resolution failure: {exception.Message}";
            return false;
        }
    }

    private void ApplyDestroyedState()
    {
        bool destroyed = IsDestroyed;
        if (destroyed)
        {
            UnregisterDamageable();
        }

        if (_cachedColliders != null)
        {
            for (int i = 0; i < _cachedColliders.Length; i++)
            {
                if (_cachedColliders[i] != null)
                {
                    _cachedColliders[i].enabled = !destroyed;
                }
            }
        }

        if (_intactRenderers != null)
        {
            for (int i = 0; i < _intactRenderers.Length; i++)
            {
                if (_intactRenderers[i] != null)
                {
                    _intactRenderers[i].enabled = !destroyed;
                }
            }
        }

        if (_destroyedRenderers != null)
        {
            for (int i = 0; i < _destroyedRenderers.Length; i++)
            {
                if (_destroyedRenderers[i] != null)
                {
                    _destroyedRenderers[i].enabled = destroyed;
                }
            }
        }
    }

    private void UnregisterDamageable()
    {
        if (!_isRegistered || _registry == null)
        {
            return;
        }

        _registry.TryUnregisterEntity(_registeredId, this);
        _isRegistered = false;
    }

    private DamageResult Rejected(DamageFailureReason reason)
    {
        return new DamageResult(Id, false, 0f, Health, false, reason);
    }
}
