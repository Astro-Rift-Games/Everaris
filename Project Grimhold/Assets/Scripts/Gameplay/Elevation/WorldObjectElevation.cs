using Fusion;
using UnityEngine;

/// <summary>
/// Replicated elevation identity for non-character world objects (loot pickups, loot containers,
/// corpses, traps and interactables) so they remain isolated by cota and survive Host Migration
/// (Doc 24 §2, §11, TASK-352).
/// </summary>
[DisallowMultipleComponent]
public sealed class WorldObjectElevation : NetworkBehaviour, IElevationProvider, IPooledNetworkObjectState
{
    [SerializeField] private byte _initialFloorIndex;
    [SerializeField] private ElevationBand _initialBand = ElevationBand.Base;

    [Networked] public byte ReplicatedFloorIndex { get; private set; }
    [Networked] public sbyte ReplicatedBandValue { get; private set; }
    [Networked] public float ReplicatedLogicalHeight { get; private set; }

    private EntityRegistry _registry;
    private EntityId _registeredEntityId;
    private bool _isRegistered;
    private bool _networkedStateInitialized;
    private byte _authoredFloorIndex;
    private ElevationBand _authoredBand;

    public byte FloorIndex => HasValidNetworkState ? ReplicatedFloorIndex : _initialFloorIndex;
    public ElevationBand CurrentBand => HasValidNetworkState
        ? ElevationMath.ClampBand(ReplicatedBandValue)
        : ElevationMath.ClampBand((int)_initialBand);
    public float LogicalHeight => HasValidNetworkState ? ReplicatedLogicalHeight : (float)CurrentBand;
    public ElevationBand EffectiveBand => ElevationMath.ToEffectiveBand(LogicalHeight);
    public VerticalMovementState VerticalState => VerticalMovementState.Grounded;
    public SpatialIdentity SpatialIdentity => new SpatialIdentity(FloorIndex, transform.position, CurrentBand, LogicalHeight);
    public bool IsAerialFlying => false;

    private bool HasValidNetworkState => Object != null && Object.IsValid;

    private void Awake()
    {
        _authoredFloorIndex = _initialFloorIndex;
        _authoredBand = _initialBand;
    }

    void IPooledNetworkObjectState.ResetForReuse()
    {
        _initialFloorIndex = _authoredFloorIndex;
        _initialBand = _authoredBand;
        _networkedStateInitialized = false;
        _registry = null;
    }

    public override void Spawned()
    {
        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this) && !_networkedStateInitialized)
        {
            SetElevationAuthoritative(_initialFloorIndex, _initialBand);
        }

        _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        if (_registry != null && Object != null && Object.IsValid)
        {
            _registeredEntityId = new EntityId(unchecked((int)Object.Id.Raw));
            _registry.RegisterElevationProvider(_registeredEntityId, this);
            _isRegistered = true;
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        if (_isRegistered && _registry != null)
        {
            _registry.UnregisterElevationProvider(_registeredEntityId, this);
            _isRegistered = false;
        }
    }

    /// <summary>
    /// Updates floor and cota authoritatively (e.g., when a pickup or corpse drops through a broken floor).
    /// Safe to invoke both before Fusion finishes spawning (e.g., inside <c>onBeforeSpawned</c>) and post-spawn.
    /// </summary>
    public void SetElevationAuthoritative(byte floorIndex, ElevationBand band)
    {
        ElevationBand clamped = ElevationMath.ClampBand((int)band);
        _initialFloorIndex = floorIndex;
        _initialBand = clamped;
        if (HasValidNetworkState)
        {
            if (!HasStateAuthority)
            {
                return;
            }

            ReplicatedFloorIndex = floorIndex;
            ReplicatedBandValue = (sbyte)clamped;
            ReplicatedLogicalHeight = (float)clamped;
            _networkedStateInitialized = true;
        }
    }

    /// <summary>
    /// Relocates a pickup or corpse onto a lower cota receptor after floor rupture (Doc 24 §11).
    /// </summary>
    public void ApplyDropToReceptorAuthoritative(
        byte floorIndex,
        ElevationBand targetBand,
        Vector2 receptorPosition,
        string receptorContext = null)
    {
        if (HasValidNetworkState && !HasStateAuthority)
        {
            return;
        }

        ElevationBand clamped = ElevationMath.ClampBand((int)targetBand);
        Vector2 settledPos = ReceptorLandingResolver.ResolveLandingPosition(
            receptorPosition,
            floorIndex,
            clamped,
            registry: null,
            selfId: _registeredEntityId,
            receptorContext: receptorContext ?? name,
            logContext: this);
        SetElevationAuthoritative(floorIndex, clamped);
        transform.position = new Vector3(settledPos.x, settledPos.y, transform.position.z);
    }
}
