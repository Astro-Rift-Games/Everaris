using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Authoritative breakable floor and resulting floor opening (Doc 24 §3, §3.1, §10, §11, CA-05, TASK-355).
/// - Tracks shared integrity (default 6): step = 1, heavy attack = 3, ground-impact ability = 6, other = 0.
/// - On reaching 0, runs a 0.5s warning window before irreversibly breaking into an open pit.
/// - Drops all remaining characters (including Downed), enemies, pickups and corpses to the validated lower receptor.
/// - Notifies navigation and emits a 100-intensity gameplay noise event on rupture.
/// - Once Broken, blocks ordinary walking via its edge collider and allows explicit voluntary descent (with fall damage)
///   or knockback-induced edge falls (preserving pusher credit).
/// - State is replicated across all peers and preserved across Host Migration.
/// </summary>
[DisallowMultipleComponent]
public sealed class NetworkBreakableFloor : NetworkBehaviour
{
    private static readonly List<NetworkBreakableFloor> ActiveFloors = new List<NetworkBreakableFloor>();

    [SerializeField] private ElevationConfig _config;
    [SerializeField] private int _siteIndex;
    [SerializeField] private byte _floorIndex;
    [SerializeField] private ElevationBand _upperBand = ElevationBand.Upper;
    [SerializeField] private ElevationBand _lowerBand = ElevationBand.Base;
    [SerializeField] private ElevationReceptorMarker _receptor;
    [SerializeField] private Vector2 _footprintHalfExtents = new Vector2(1.0f, 1.0f);
    [SerializeField] private Collider2D _openEdgeBlockerCollider;
    [SerializeField] private bool _blockWalkInWhenBroken = false;
    [SerializeField] private bool _startActiveByDefault = true;

    [Networked] public BreakableFloorState FloorState { get; private set; }
    [Networked] public int CurrentIntegrity { get; private set; }
    [Networked] public int WarningEndTick { get; private set; }
    [Networked] public byte ReplicatedFloorIndex { get; private set; }
    [Networked] public sbyte ReplicatedUpperBandValue { get; private set; }
    [Networked] public sbyte ReplicatedLowerBandValue { get; private set; }
    [Networked] public Vector2 ReplicatedReceptorPosition { get; private set; }

    private EntityRegistry _registry;
    private PathfindingGrid _pathfindingGrid;

    /// <summary>Raised on State Authority when this floor irreversibly breaks.</summary>
    public event Action<NetworkBreakableFloor> FloorBrokenAuthoritative;

    public static IReadOnlyList<NetworkBreakableFloor> Active => ActiveFloors;

    public int SiteIndex => _siteIndex;
    public byte FloorIndex => HasNetworkState ? ReplicatedFloorIndex : _floorIndex;
    public ElevationBand UpperBand => HasNetworkState ? ElevationMath.ClampBand(ReplicatedUpperBandValue) : ElevationMath.ClampBand((int)_upperBand);
    public ElevationBand LowerBand => HasNetworkState ? ElevationMath.ClampBand(ReplicatedLowerBandValue) : ElevationMath.ClampBand((int)_lowerBand);
    public Vector2 ReceptorPosition => HasNetworkState
        ? ReplicatedReceptorPosition
        : (_receptor != null ? _receptor.WorldPosition : (Vector2)transform.position);
    public Vector2 FootprintHalfExtents => _footprintHalfExtents;
    public bool IsOpenAperture => FloorState == BreakableFloorState.Broken;
    public Bounds WorldBounds => new Bounds(transform.position, new Vector3(_footprintHalfExtents.x * 2f, _footprintHalfExtents.y * 2f, 1f));

    private bool HasNetworkState => Object != null && Object.IsValid;

    private void OnEnable()
    {
        if (!ActiveFloors.Contains(this))
        {
            ActiveFloors.Add(this);
        }
    }

    private void OnDisable()
    {
        ActiveFloors.Remove(this);
    }

    private void OnDestroy()
    {
        ActiveFloors.Remove(this);
    }

    public override void Spawned()
    {
        _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        _pathfindingGrid = FindAnyObjectByType<PathfindingGrid>(FindObjectsInactive.Exclude);

        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            ReplicatedFloorIndex = _floorIndex;
            ReplicatedUpperBandValue = (sbyte)ElevationMath.ClampBand((int)_upperBand);
            ReplicatedLowerBandValue = (sbyte)ElevationMath.ClampBand((int)_lowerBand);
            ReplicatedReceptorPosition = _receptor != null ? _receptor.WorldPosition : (Vector2)transform.position;
            CurrentIntegrity = _config != null ? _config.BreakableFloorInitialIntegrity : BreakableFloorRules.DefaultInitialIntegrity;
            FloorState = _startActiveByDefault ? BreakableFloorState.Intact : BreakableFloorState.Inactive;
            WarningEndTick = 0;
        }

        SyncEdgeBlocker();
    }

    public override void FixedUpdateNetwork()
    {
        SyncEdgeBlocker();

        if (!HasStateAuthority || !HasNetworkState || Runner == null || !Runner.IsForward)
        {
            return;
        }

        if (FloorState == BreakableFloorState.Warning)
        {
            BreakableFloorState state = FloorState;
            if (BreakableFloorRules.TryCompleteWarning(ref state, Runner.Tick, WarningEndTick))
            {
                FloorState = state;
                ExecuteIrreversibleRupture();
            }
        }
    }

    /// <summary>
    /// Selects whether this potential site is active for the current expedition (Doc 24 §3.1).
    /// Must only be called on fresh expedition bootstrap, never during Host Migration restore.
    /// </summary>
    public void SetExpeditionActiveAuthoritative(bool isActive)
    {
        if (!HasStateAuthority || !HasNetworkState || FloorState == BreakableFloorState.Broken)
        {
            return;
        }

        FloorState = isActive ? BreakableFloorState.Intact : BreakableFloorState.Inactive;
        CurrentIntegrity = _config != null ? _config.BreakableFloorInitialIntegrity : BreakableFloorRules.DefaultInitialIntegrity;
        WarningEndTick = 0;
    }

    /// <summary>
    /// Applies authoritative wear (Step=1, HeavyAttack=3, GroundImpactAbility=6, Other=0).
    /// </summary>
    public bool TryApplyWearAuthoritative(BreakableFloorWearSource source)
    {
        if (!HasStateAuthority || !HasNetworkState || Runner == null)
        {
            return false;
        }

        BreakableFloorState state = FloorState;
        int integrity = CurrentIntegrity;
        int beforeIntegrity = integrity;

        bool enteredWarning = BreakableFloorRules.TryApplyWear(ref state, ref integrity, source, _config);
        CurrentIntegrity = integrity;
        FloorState = state;

        if (enteredWarning)
        {
            int warningTicks = BreakableFloorRules.ComputeWarningDurationTicks(Runner.DeltaTime, _config);
            WarningEndTick = Runner.Tick + warningTicks;
        }

        return integrity != beforeIntegrity;
    }

    /// <summary>
    /// Explicit voluntary descent through an open floor pit (Doc 24 §3, §11).
    /// Downed players cannot descend voluntarily. Applies fall damage via EntityElevationNetworkController.
    /// </summary>
    public bool TryVoluntaryDescentAuthoritative(EntityElevationNetworkController actorElevation)
    {
        if (!HasStateAuthority || !HasNetworkState || actorElevation == null || FloorState != BreakableFloorState.Broken)
        {
            return false;
        }

        if (actorElevation.FloorIndex != FloorIndex || actorElevation.EffectiveBand != UpperBand)
        {
            return false;
        }

        if (actorElevation.TryGetComponent(out PlayerCharacter player) && player.IsDowned)
        {
            return false;
        }

        return actorElevation.TryBeginFallAuthoritative(LowerBand, ResolveFallTargetPosition(actorElevation.transform.position), default);
    }

    /// <summary>
    /// Triggers an authoritative fall when a Grounded entity on UpperBand steps into an
    /// already-broken open floor hole. Drops straight down to the same XY underneath the hole.
    /// </summary>
    public bool TryTriggerOpenHoleFallAuthoritative(EntityElevationNetworkController actorElevation)
    {
        if (!HasStateAuthority || !HasNetworkState || actorElevation == null || FloorState != BreakableFloorState.Broken)
        {
            return false;
        }

        if (actorElevation.VerticalState != VerticalMovementState.Grounded)
        {
            return false;
        }

        if (actorElevation.FloorIndex != FloorIndex || actorElevation.EffectiveBand != UpperBand)
        {
            return false;
        }

        Vector2 actorPos = actorElevation.transform.position;
        if (!ContainsPoint(actorPos))
        {
            return false;
        }

        return actorElevation.TryBeginFallAuthoritative(LowerBand, ResolveFallTargetPosition(actorPos), default);
    }

    /// <summary>
    /// Resolves the authoritative landing XY for an entity falling through this hole.
    /// When the receptor is co-located directly underneath the hole (vertical superposition),
    /// keeps the entity's exact XY (gently inset within the hole) so the drop feels vertical.
    /// </summary>
    public Vector2 ResolveFallTargetPosition(Vector2 actorWorldPos)
    {
        return ResolveFallLandingPosition(transform.position, ReceptorPosition, _footprintHalfExtents, actorWorldPos);
    }

    public static Vector2 ResolveFallLandingPosition(
        Vector2 holeCenter,
        Vector2 receptorPosition,
        Vector2 footprintHalfExtents,
        Vector2 actorWorldPos)
    {
        if ((receptorPosition - holeCenter).sqrMagnitude <= 0.25f)
        {
            float maxOffsetX = Mathf.Max(0.1f, footprintHalfExtents.x * 0.65f);
            float maxOffsetY = Mathf.Max(0.1f, footprintHalfExtents.y * 0.85f);
            // Slight downward (-Y) bias so the player visibly drops downward underneath the hole in top-down 2D.
            float targetX = holeCenter.x + Mathf.Clamp(actorWorldPos.x - holeCenter.x, -maxOffsetX, maxOffsetX);
            float targetY = holeCenter.y + Mathf.Clamp((actorWorldPos.y - holeCenter.y) - 0.55f, -maxOffsetY, maxOffsetY);
            return new Vector2(targetX, targetY);
        }

        return receptorPosition;
    }

    public bool ContainsPoint(Vector2 worldPos)
    {
        Vector2 delta = worldPos - (Vector2)transform.position;
        return Mathf.Abs(delta.x) <= _footprintHalfExtents.x && Mathf.Abs(delta.y) <= _footprintHalfExtents.y;
    }

    private void ExecuteIrreversibleRupture()
    {
        SyncEdgeBlocker();

        // 1. Drop all characters and world objects (pickups/corpses) still standing on the upper footprint.
        if (_registry != null)
        {
            foreach (KeyValuePair<EntityId, IElevationProvider> entry in _registry.ElevationProviders)
            {
                IElevationProvider provider = entry.Value;
                if (provider == null) continue;

                SpatialIdentity id = provider.SpatialIdentity;
                if (id.FloorIndex != FloorIndex || id.EffectiveBand != UpperBand || !ContainsPoint(id.Position))
                {
                    continue;
                }

                Vector2 landingPos = ResolveFallTargetPosition(id.Position);
                if (provider is EntityElevationNetworkController entityElevation)
                {
                    entityElevation.TryBeginFallAuthoritative(LowerBand, landingPos, default);
                }
                else if (provider is WorldObjectElevation worldObject)
                {
                    worldObject.ApplyDropToReceptorAuthoritative(FloorIndex, LowerBand, landingPos);
                }
            }
        }

        // 2. Notify navigation so upper cells become non-walkable immediately (CA-05).
        if (_pathfindingGrid != null && _pathfindingGrid.IsBuilt)
        {
            _pathfindingGrid.RefreshRegion(WorldBounds);
        }

        LayeredNavigationGraph.Active?.NotifyFloorRuptured(FloorIndex, UpperBand, WorldBounds);

        // 3. Emit gameplay noise event (intensity 100) independent of client volume (Doc 24 §9.1, CA-11).
        float ruptureIntensity = _config != null ? _config.NoiseIntensityFloorRupture : 100f;
        NoisePerceptionRegistry.Active.EmitNoise(new NoiseEvent(
            FloorIndex,
            UpperBand,
            transform.position,
            ruptureIntensity,
            NoiseEventKind.FloorRupture,
            Runner != null ? (int)Runner.Tick : 0));

        FloorBrokenAuthoritative?.Invoke(this);
    }

    private void SyncEdgeBlocker()
    {
        if (_openEdgeBlockerCollider != null)
        {
            _openEdgeBlockerCollider.enabled = _blockWalkInWhenBroken && FloorState == BreakableFloorState.Broken;
        }
    }
}
