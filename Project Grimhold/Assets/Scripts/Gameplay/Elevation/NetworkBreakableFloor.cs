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
public sealed class NetworkBreakableFloor : NetworkBehaviour, IInteractable
{
    private static readonly List<NetworkBreakableFloor> ActiveFloors = new List<NetworkBreakableFloor>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        ActiveFloors.Clear();
        AnyFloorBrokenAuthoritative = null;
    }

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
    private Collider2D[] _interactColliders;
    private EntityId _registeredInteractId;
    private bool _isRegisteredAsInteractable;

    public new EntityId Id => Object != null && Object.IsValid
        ? new EntityId(unchecked((int)Object.Id.Raw))
        : default;

    /// <summary>Raised on State Authority when this floor irreversibly breaks.</summary>
    public event Action<NetworkBreakableFloor> FloorBrokenAuthoritative;

    /// <summary>Raised on State Authority whenever any breakable floor irreversibly breaks.</summary>
    public static event Action<NetworkBreakableFloor> AnyFloorBrokenAuthoritative;

    public static IReadOnlyList<NetworkBreakableFloor> Active => ActiveFloors;

    public int SiteIndex => _siteIndex;
    public byte FloorIndex => HasNetworkState ? ReplicatedFloorIndex : _floorIndex;
    public ElevationBand UpperBand => HasNetworkState ? ElevationMath.ClampBand(ReplicatedUpperBandValue) : ElevationMath.ClampBand((int)_upperBand);
    public ElevationBand LowerBand => HasNetworkState ? ElevationMath.ClampBand(ReplicatedLowerBandValue) : ElevationMath.ClampBand((int)_lowerBand);
    public Vector2 ReceptorPosition => HasNetworkState
        ? ReplicatedReceptorPosition
        : (_receptor != null ? _receptor.WorldPosition : (Vector2)transform.position);
    public string DescribeReceptor() =>
        $"{name} (Site {_siteIndex}, Receptor '{(_receptor != null ? _receptor.name : "self")}')";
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
        UnregisterInteractable();
        ActiveFloors.Remove(this);
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        UnregisterInteractable();
    }

    public bool CanInteract(in InteractionRequest request)
    {
        if (!_blockWalkInWhenBroken || FloorState != BreakableFloorState.Broken ||
            !HasNetworkState || request.TargetId != Id || request.InteractorId.Value == 0 ||
            _registry == null)
        {
            return false;
        }

        if (!_registry.TryGetElevationProvider(request.InteractorId, out IElevationProvider provider) ||
            !(provider is EntityElevationNetworkController actorElevation))
        {
            return false;
        }

        if (actorElevation.FloorIndex != FloorIndex ||
            actorElevation.EffectiveBand != UpperBand ||
            actorElevation.VerticalState != VerticalMovementState.Grounded)
        {
            return false;
        }

        if (actorElevation.TryGetComponent(out PlayerCharacter player) && (!player.IsAlive || player.IsDowned))
        {
            return false;
        }

        return true;
    }

    public InteractionResult Interact(in InteractionRequest request)
    {
        if (!HasStateAuthority)
        {
            return InteractionResult.Rejected(InteractionFailureReason.MissingStateAuthority);
        }

        if (!CanInteract(request) ||
            !_registry.TryGetElevationProvider(request.InteractorId, out IElevationProvider provider) ||
            !(provider is EntityElevationNetworkController actorElevation))
        {
            return InteractionResult.Rejected(InteractionFailureReason.TargetUnavailable);
        }

        return TryVoluntaryDescentAuthoritative(actorElevation)
            ? InteractionResult.Succeeded(isConsumed: false)
            : InteractionResult.Rejected(InteractionFailureReason.TargetUnavailable);
    }

    private void SyncInteractableRegistration()
    {
        bool shouldRegister = _blockWalkInWhenBroken && FloorState == BreakableFloorState.Broken && HasNetworkState && _registry != null;
        if (shouldRegister && !_isRegisteredAsInteractable)
        {
            _interactColliders ??= GetComponentsInChildren<Collider2D>(true);
            _registeredInteractId = Id;
            if (_registeredInteractId.Value != 0 && _interactColliders != null && _interactColliders.Length > 0)
            {
                _isRegisteredAsInteractable = _registry.TryRegisterEntity(_registeredInteractId, this, _interactColliders);
            }
        }
        else if (!shouldRegister && _isRegisteredAsInteractable)
        {
            UnregisterInteractable();
        }
    }

    private void UnregisterInteractable()
    {
        if (_isRegisteredAsInteractable && _registry != null)
        {
            _registry.TryUnregisterEntity(_registeredInteractId, this);
        }

        _isRegisteredAsInteractable = false;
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

        else if (HasStateAuthority && FloorState == BreakableFloorState.Broken)
        {
            // Host Migration restore: re-register already-broken apertures in local pathfinding and layered nav graph.
            if (_pathfindingGrid != null && _pathfindingGrid.IsBuilt)
            {
                _pathfindingGrid.RefreshRegion(WorldBounds);
                _pathfindingGrid.LayeredGraph?.NotifyFloorRuptured(FloorIndex, UpperBand, WorldBounds);
            }
            else
            {
                LayeredNavigationGraph.Active?.NotifyFloorRuptured(FloorIndex, UpperBand, WorldBounds);
            }
        }

        SyncEdgeBlocker();
        SyncInteractableRegistration();
    }

    public override void FixedUpdateNetwork()
    {
        SyncEdgeBlocker();
        SyncInteractableRegistration();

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
        return TryApplyIntegrityDamageAuthoritative(BreakableFloorRules.ResolveWearCost(source, _config));
    }

    /// <summary>
    /// Applies explicit authoritative integrity damage (e.g. GD-28 Seismic Slam = 3 points once per surface).
    /// Respects the standard 0.5s warning window before irreversible rupture.
    /// </summary>
    public bool TryApplyIntegrityDamageAuthoritative(int integrityDamage)
    {
        if (!HasStateAuthority || !HasNetworkState || Runner == null || integrityDamage <= 0)
        {
            return false;
        }

        BreakableFloorState state = FloorState;
        int integrity = CurrentIntegrity;
        int beforeIntegrity = integrity;

        bool enteredWarning = BreakableFloorRules.TryApplyIntegrityDamage(ref state, ref integrity, integrityDamage);
        CurrentIntegrity = integrity;
        FloorState = state;

        if (enteredWarning)
        {
            int warningTicks = BreakableFloorRules.ComputeWarningDurationTicks(Runner.DeltaTime, _config);
            WarningEndTick = Runner.Tick + warningTicks;
        }

        return integrity != beforeIntegrity;
    }

    public Vector2 ClosestPointOnFootprint(Vector2 worldPos)
    {
        Vector2 pos = transform.position;
        Vector2 half = _footprintHalfExtents;
        return new Vector2(
            Mathf.Clamp(worldPos.x, pos.x - half.x, pos.x + half.x),
            Mathf.Clamp(worldPos.y, pos.y - half.y, pos.y + half.y));
    }

    public bool IntersectsCircle(Vector2 center, float radius)
    {
        float clampedRadius = Mathf.Max(0f, radius);
        Vector2 closest = ClosestPointOnFootprint(center);
        return (center - closest).sqrMagnitude <= clampedRadius * clampedRadius;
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

        return actorElevation.TryBeginFallAuthoritative(LowerBand, ResolveFallTargetPosition(actorElevation.transform.position), default, DescribeReceptor());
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

        return actorElevation.TryBeginFallAuthoritative(LowerBand, ResolveFallTargetPosition(actorPos), default, DescribeReceptor());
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

    /// <summary>
    /// Selects active breakable floor sites for a fresh expedition (Doc 24 §3.1: e.g. 6 active of 12 potential).
    /// Must only be invoked on fresh Raid bootstrap, never during Host Migration restore.
    /// </summary>
    public static int SelectExpeditionActiveSitesAuthoritative(int raidSeed, ElevationConfig configOverride = null)
    {
        if (ActiveFloors.Count == 0)
        {
            return 0;
        }

        // Collect valid State-Authority floors sorted deterministically by SiteIndex then position.
        var candidates = new List<NetworkBreakableFloor>(ActiveFloors.Count);
        ElevationConfig resolvedConfig = configOverride;
        for (int i = 0; i < ActiveFloors.Count; i++)
        {
            NetworkBreakableFloor bf = ActiveFloors[i];
            if (bf == null || !bf.HasNetworkState || !bf.HasStateAuthority) continue;
            candidates.Add(bf);
            if (resolvedConfig == null && bf._config != null) resolvedConfig = bf._config;
        }

        if (candidates.Count == 0)
        {
            return 0;
        }

        candidates.Sort((a, b) =>
        {
            int idxCmp = a._siteIndex.CompareTo(b._siteIndex);
            if (idxCmp != 0) return idxCmp;
            int xCmp = a.transform.position.x.CompareTo(b.transform.position.x);
            return xCmp != 0 ? xCmp : a.transform.position.y.CompareTo(b.transform.position.y);
        });

        int desiredActive = resolvedConfig != null
            ? resolvedConfig.ActiveRupturesPerMap
            : 6;

        // If the scene has fewer or equal potential sites than desiredActive (e.g., small test scenes),
        // activate all of them; if more (e.g., 12 potential in Catacombs), deterministically pick desiredActive.
        var selectedIndices = new List<int>(Mathf.Min(candidates.Count, desiredActive));
        BreakableFloorRules.SelectActiveSiteIndices(candidates.Count, desiredActive, raidSeed, selectedIndices);
        var activeSet = new HashSet<int>(selectedIndices);
        int activated = 0;
        for (int i = 0; i < candidates.Count; i++)
        {
            bool isActive = activeSet.Contains(i);
            candidates[i].SetExpeditionActiveAuthoritative(isActive);
            if (isActive) activated++;
        }

        return activated;
    }

    /// <summary>
    /// Applies authoritative wear to all active breakable floors on (<paramref name="floorIndex"/>, <paramref name="band"/>)
    /// whose footprint intersects the circle (<paramref name="center"/>, <paramref name="radius"/>)
    /// (Doc 24 §3.1: HeavyAttack = 3, GroundImpactAbility = 6).
    /// </summary>
    public static int ApplyWearInAreaAuthoritative(
        byte floorIndex,
        ElevationBand band,
        Vector2 center,
        float radius,
        BreakableFloorWearSource source)
    {
        if (source == BreakableFloorWearSource.OtherAttackOrProjectile || ActiveFloors.Count == 0)
        {
            return 0;
        }

        float clampedRadius = Mathf.Max(0f, radius);
        int affected = 0;
        for (int i = 0; i < ActiveFloors.Count; i++)
        {
            NetworkBreakableFloor bf = ActiveFloors[i];
            if (bf == null || !bf.HasNetworkState || !bf.HasStateAuthority) continue;
            if (bf.FloorState != BreakableFloorState.Intact) continue;
            if (bf.FloorIndex != floorIndex || bf.UpperBand != band) continue;

            Vector2 pos = bf.transform.position;
            Vector2 half = bf._footprintHalfExtents;
            float closestX = Mathf.Clamp(center.x, pos.x - half.x, pos.x + half.x);
            float closestY = Mathf.Clamp(center.y, pos.y - half.y, pos.y + half.y);
            float dx = center.x - closestX;
            float dy = center.y - closestY;
            if (dx * dx + dy * dy <= clampedRadius * clampedRadius)
            {
                if (bf.TryApplyWearAuthoritative(source))
                {
                    affected++;
                }
            }
        }

        return affected;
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
                string receptorLabel = DescribeReceptor();
                if (provider is EntityElevationNetworkController entityElevation)
                {
                    // Defeated player corpses drop directly to the lower receptor without live fall states (Doc 24 §11).
                    if (entityElevation.TryGetComponent(out CharacterBase character) && !character.IsAlive)
                    {
                        entityElevation.RelocateCorpseToReceptorAuthoritative(FloorIndex, LowerBand, landingPos, receptorLabel);
                    }
                    else
                    {
                        entityElevation.TryBeginFallAuthoritative(LowerBand, landingPos, default, receptorLabel);
                    }
                }
                else if (provider is WorldObjectElevation worldObject)
                {
                    worldObject.ApplyDropToReceptorAuthoritative(FloorIndex, LowerBand, landingPos, receptorLabel);
                }
            }
        }

        // 2. Notify navigation so upper cells become non-walkable immediately (CA-05).
        if (_pathfindingGrid != null && _pathfindingGrid.IsBuilt)
        {
            _pathfindingGrid.RefreshRegion(WorldBounds);
            _pathfindingGrid.LayeredGraph?.NotifyFloorRuptured(FloorIndex, UpperBand, WorldBounds);
        }
        else
        {
            LayeredNavigationGraph.Active?.NotifyFloorRuptured(FloorIndex, UpperBand, WorldBounds);
        }

        // 3. Emit gameplay noise event (intensity 100) independent of client volume (Doc 24 §9.1, CA-11).
        float ruptureIntensity = _config != null ? _config.NoiseIntensityFloorRupture : 100f;
        NoisePerceptionRegistry noiseReg = _registry != null ? _registry.NoiseRegistry : NoisePerceptionRegistry.Active;
        noiseReg.EmitNoise(new NoiseEvent(
            FloorIndex,
            UpperBand,
            transform.position,
            ruptureIntensity,
            NoiseEventKind.FloorRupture,
            Runner != null ? (int)Runner.Tick : 0));

        FloorBrokenAuthoritative?.Invoke(this);
        AnyFloorBrokenAuthoritative?.Invoke(this);
    }

    private void SyncEdgeBlocker()
    {
        if (_openEdgeBlockerCollider != null)
        {
            _openEdgeBlockerCollider.enabled = _blockWalkInWhenBroken && FloorState == BreakableFloorState.Broken;
        }
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    /// <summary>
    /// Dev-only sandbox reset restoring the breakable floor to its initial state without replacing the scene object.
    /// </summary>
    public void SandboxResetAuthoritative()
    {
        if (!HasStateAuthority || !HasNetworkState)
        {
            return;
        }

        FloorState = _startActiveByDefault ? BreakableFloorState.Intact : BreakableFloorState.Inactive;
        CurrentIntegrity = _config != null ? _config.BreakableFloorInitialIntegrity : BreakableFloorRules.DefaultInitialIntegrity;
        WarningEndTick = 0;
        SyncEdgeBlocker();
        SyncInteractableRegistration();

        if (_pathfindingGrid != null && _pathfindingGrid.IsBuilt)
        {
            _pathfindingGrid.RefreshRegion(WorldBounds);
        }
    }
#endif
}
