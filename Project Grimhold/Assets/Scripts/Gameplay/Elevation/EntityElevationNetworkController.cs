using System;
using Fusion;
using UnityEngine;

/// <summary>
/// Authoritative replicated elevation and vertical traversal state controller for characters
/// (Players and Enemies). Runs at execution order -11, immediately before movement (-10)
/// and combat (-7), so both read the current tick's vertical state and speed multipliers.
///
/// Covers TASK-352 (cota & spatial identity), TASK-353 (structural stairs & Grounded/Climbing/Falling/Landing),
/// and TASK-354 (fall damage via TrueDamage, Landing + post-slow recovery, knockback falls & attribution).
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(-11)]
public sealed class EntityElevationNetworkController : NetworkBehaviour, IElevationProvider
{
    [SerializeField] private ElevationConfig _config;
    [SerializeField] private byte _initialFloorIndex;
    [SerializeField] private ElevationBand _initialBand = ElevationBand.Base;
    [SerializeField] private bool _takesFallDamage = true;

    [Networked] public byte ReplicatedFloorIndex { get; private set; }
    [Networked] public sbyte ReplicatedBandValue { get; private set; }
    [Networked] public float ReplicatedLogicalHeight { get; private set; }
    [Networked] public VerticalMovementState ReplicatedVerticalState { get; private set; }
    [Networked] public ElevationConnectionType ActiveConnectionType { get; private set; }
    [Networked] public int ActiveConnectionNetworkIdValue { get; private set; }
    [Networked] public sbyte ClimbDirection { get; private set; }
    [Networked] public float ClimbProgress { get; private set; }
    [Networked] public sbyte ClimbLowerBandValue { get; private set; }
    [Networked] public sbyte ClimbUpperBandValue { get; private set; }
    [Networked] public Vector2 ClimbLowerAnchor { get; private set; }
    [Networked] public Vector2 ClimbUpperAnchor { get; private set; }

    [Networked] public float FallStartHeight { get; private set; }
    [Networked] public sbyte FallTargetBandValue { get; private set; }
    [Networked] public int FallStartTick { get; private set; }
    [Networked] public int FallDurationTicks { get; private set; }
    [Networked] public Vector2 FallOriginPosition { get; private set; }
    [Networked] public Vector2 FallTargetPosition { get; private set; }
    [Networked] public int FallCauseAttackerIdValue { get; private set; }

    [Networked] public int LandingEndTick { get; private set; }
    [Networked] public int LandingSlowEndTick { get; private set; }
    [Networked] public float LandingFallDistance { get; private set; }
    /// <summary>Only for Host Migration: the simulation uses <see cref="_stepDistance"/>.</summary>
    [Networked] private float SavedStepDistance { get; set; }
    private float _stepDistance;

    private CharacterBase _character;
    private EnemyMovementAIController _enemyMovement;
    private Kinematic2DMovementMotor _motor;
    private Rigidbody2D _rigidbody;
    private EntityRegistry _registry;
    private IDamageResolver _damageResolver;
    private EntityId _registeredId;
    private bool _isRegistered;
    private Vector2 _lastRecordedPosition;
    private int _recentKnockbackAttackerIdValue;
    private int _recentKnockbackTick;
    private string _activeFallReceptorContext;
    private const int KnockbackEdgeCreditWindowTicks = 180; // ~3s window to attribute edge fall to pusher

    /// <summary>Raised on State Authority when a fall completes on the target cota (victim, distance, damage).</summary>
    public event Action<EntityId, float, float> FallLandedAuthoritative;

    public ElevationConfig Config => _config;
    public bool TakesFallDamage => _takesFallDamage;
    public ElevationBand FallTargetBand => HasNetworkState
        ? ElevationMath.ClampBand(FallTargetBandValue)
        : CurrentBand;

    private bool HasNetworkState => Object != null && Object.IsValid;

    public byte FloorIndex => HasNetworkState ? ReplicatedFloorIndex : _initialFloorIndex;
    public ElevationBand CurrentBand => HasNetworkState
        ? ElevationMath.ClampBand(ReplicatedBandValue)
        : ElevationMath.ClampBand((int)_initialBand);
    public float LogicalHeight => HasNetworkState ? ReplicatedLogicalHeight : (float)CurrentBand;
    public ElevationBand EffectiveBand => ElevationMath.ToEffectiveBand(LogicalHeight);
    public VerticalMovementState VerticalState => HasNetworkState ? ReplicatedVerticalState : VerticalMovementState.Grounded;
    public SpatialIdentity SpatialIdentity => new SpatialIdentity(FloorIndex, transform.position, CurrentBand, LogicalHeight);
    public bool IsAerialFlying =>
        _enemyMovement != null &&
        _enemyMovement.VerticalCapabilities.CanFlyOverOpenings &&
        (_character == null || _character.IsAlive);

    public bool IsPostLandingSlowActive
    {
        get
        {
            if (!HasNetworkState || Runner == null) return false;
            return VerticalState == VerticalMovementState.Grounded && (int)Runner.Tick < LandingSlowEndTick;
        }
    }

    public float CurrentMovementSpeedMultiplier => VerticalMovementRules.ResolveMovementSpeedMultiplier(
        VerticalState,
        ActiveConnectionType,
        LandingFallDistance,
        IsPostLandingSlowActive,
        _config);

    public bool CanPerformOffensiveActions => VerticalMovementRules.CanPerformOffensiveActions(VerticalState);
    public bool CanSprint => VerticalMovementRules.CanSprint(VerticalState);

    private void Awake()
    {
        CacheDependencies();
    }

    public override void Spawned()
    {
        CacheDependencies();
        _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        _damageResolver = GetComponent<IDamageResolver>()
            ?? GetComponentInChildren<IDamageResolver>()
            ?? GetComponentInParent<IDamageResolver>()
            ?? (Runner != null ? Runner.GetComponent<DamageResolver>() : null);

        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            ElevationBand clamped = ElevationMath.ClampBand((int)_initialBand);
            ReplicatedFloorIndex = _initialFloorIndex;
            ReplicatedBandValue = (sbyte)clamped;
            ReplicatedLogicalHeight = (float)clamped;
            ReplicatedVerticalState = VerticalMovementState.Grounded;
            ActiveConnectionType = ElevationConnectionType.None;
            ActiveConnectionNetworkIdValue = 0;
            ClimbDirection = 0;
            ClimbProgress = 0f;
            FallCauseAttackerIdValue = 0;
            LandingEndTick = 0;
            LandingSlowEndTick = 0;
            LandingFallDistance = 0f;
            SavedStepDistance = 0f;
        }

        _stepDistance = SavedStepDistance;

        if (_motor != null)
        {
            _motor.ConfigureElevationContext(this, ElevationColliderRegistry.Active, _config, _registry);
        }

        if (_registry != null && Object != null && Object.IsValid)
        {
            _registeredId = new EntityId(unchecked((int)Object.Id.Raw));
            _registry.RegisterElevationProvider(_registeredId, this);
            _isRegistered = true;
        }

        _lastRecordedPosition = transform.position;
        _activeFallReceptorContext = null;
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        // Always release deployed ladder/rope occupancy if the climber disconnects or despawns (TASK-356).
        ReleaseActiveConnectionOccupancy();

        if (_isRegistered && _registry != null)
        {
            _registry.UnregisterElevationProvider(_registeredId, this);
            _isRegistered = false;
        }
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasNetworkState || Runner == null)
        {
            return;
        }

        int currentTick = Runner.Tick;

        switch (ReplicatedVerticalState)
        {
            case VerticalMovementState.Falling:
                SimulateFallingTick(currentTick);
                break;

            case VerticalMovementState.Landing:
                if (currentTick >= LandingEndTick)
                {
                    ReplicatedVerticalState = VerticalMovementState.Grounded;
                }
                break;

            case VerticalMovementState.Grounded:
                EvaluateStructuralStairs();
                EvaluateOpenBreakableFloorFall();
                break;

            case VerticalMovementState.Climbing:
                if (HasStateAuthority && Runner.IsForward && _character != null &&
                    (!_character.IsAlive || (_character is PlayerCharacter climbingPlayer && climbingPlayer.IsDowned)))
                {
                    ElevationBand dropBand = ElevationMath.ClampBand(ClimbLowerBandValue);
                    if (!TryBeginFallAuthoritative(dropBand, ClimbLowerAnchor, default))
                    {
                        FinishClimb(dropBand, ClimbLowerAnchor);
                    }
                }
                // Climb stepping is driven via TryStepClimbing() from the movement controller
                // so Input Authority predicts and State Authority validates identically.
                break;
        }
    }

    /// <summary>
    /// Updates structural stair logical height and target cota when walking on a StructuralStairZone.
    /// Runs identically on Input Authority (predicted) and State Authority (authoritative).
    /// </summary>
    public void EvaluateStructuralStairs()
    {
        if (!HasNetworkState || ReplicatedVerticalState != VerticalMovementState.Grounded)
        {
            return;
        }

        if (StructuralStairZone.TryFindActiveStair(
                ReplicatedFloorIndex,
                CurrentBand,
                transform.position,
                out StructuralStairZone stair,
                out float progress,
                out float height,
                out ElevationBand resolvedBand))
        {
            ActiveConnectionType = ElevationConnectionType.StructuralStair;
            ReplicatedLogicalHeight = height;
            ReplicatedBandValue = (sbyte)resolvedBand;
        }
        else if (ActiveConnectionType == ElevationConnectionType.StructuralStair)
        {
            ActiveConnectionType = ElevationConnectionType.None;
            ElevationBand settled = ElevationMath.ToEffectiveBand(ReplicatedLogicalHeight);
            ReplicatedBandValue = (sbyte)settled;
            ReplicatedLogicalHeight = (float)settled;
        }
    }

    /// <summary>
    /// Records the attacker that initiated an accepted knockback so a resulting edge fall
    /// attributes PvP kill credit to the pusher (Doc 24 §3, §8, TASK-354).
    /// </summary>
    public void RecordKnockbackAttackerAuthoritative(EntityId attackerId, int simulationTick)
    {
        if (!HasStateAuthority) return;
        _recentKnockbackAttackerIdValue = attackerId.Value;
        _recentKnockbackTick = simulationTick;
    }

    /// <summary>
    /// Evaluates whether an active knockback pushed this entity onto an open floor opening or validated
    /// edge drop zone and initiates a Falling trajectory preserving pusher credit (Doc 24 §3, §8, TASK-354).
    /// </summary>
    public bool EvaluateKnockbackEdgeFallAuthoritative(bool isKnockbackActive)
    {
        if (!HasStateAuthority || !HasNetworkState || Runner == null || !Runner.IsForward ||
            !isKnockbackActive || ReplicatedVerticalState != VerticalMovementState.Grounded || IsAerialFlying)
        {
            return false;
        }

        Vector2 pos = transform.position;
        byte floorIdx = ReplicatedFloorIndex;
        ElevationBand band = EffectiveBand;
        EntityId causalPusher = ResolveRecentKnockbackAttacker((int)Runner.Tick);

        var floors = NetworkBreakableFloor.Active;
        for (int i = 0; i < floors.Count; i++)
        {
            NetworkBreakableFloor bf = floors[i];
            if (bf == null || !bf.IsOpenAperture || bf.FloorIndex != floorIdx || bf.UpperBand != band)
            {
                continue;
            }

            if (!bf.ContainsPoint(pos))
            {
                continue;
            }

            if (KnockbackFallRules.ShouldTriggerEdgeFall(true, band, true, bf.LowerBand))
            {
                return TryBeginFallAuthoritative(bf.LowerBand, bf.ResolveFallTargetPosition(pos), causalPusher, bf.DescribeReceptor());
            }
        }

        // Also evaluate non-breakable open elevated drop edges (balconies, broken railings, Doc 24 §3, TASK-354).
        var edges = ElevationDropEdgeZone.Active;
        for (int i = 0; i < edges.Count; i++)
        {
            ElevationDropEdgeZone edge = edges[i];
            if (edge == null || !edge.HasValidDropSpan || edge.FloorIndex != floorIdx || edge.SourceBand != band)
            {
                continue;
            }

            if (!edge.ContainsPoint(pos))
            {
                continue;
            }

            if (KnockbackFallRules.ShouldTriggerEdgeFall(true, band, true, edge.TargetBand))
            {
                return TryBeginFallAuthoritative(edge.TargetBand, edge.ResolveFallTargetPosition(pos), causalPusher, edge.DescribeReceptor());
            }
        }

        return false;
    }

    private EntityId ResolveRecentKnockbackAttacker(int currentTick)
    {
        if (_recentKnockbackAttackerIdValue != 0 &&
            currentTick - _recentKnockbackTick <= KnockbackEdgeCreditWindowTicks)
        {
            return new EntityId(_recentKnockbackAttackerIdValue);
        }
        return default;
    }

    /// <summary>
    /// Drops any Grounded character on UpperBand who steps onto an already-broken floor opening.
    /// </summary>
    public void EvaluateOpenBreakableFloorFall()
    {
        if (!HasStateAuthority || !HasNetworkState || Runner == null || !Runner.IsForward ||
            ReplicatedVerticalState != VerticalMovementState.Grounded || IsAerialFlying)
        {
            return;
        }

        var floors = NetworkBreakableFloor.Active;
        Vector2 pos = transform.position;
        byte floorIdx = ReplicatedFloorIndex;
        ElevationBand band = EffectiveBand;
        EntityId causalPusher = ResolveRecentKnockbackAttacker((int)Runner.Tick);

        for (int i = 0; i < floors.Count; i++)
        {
            NetworkBreakableFloor bf = floors[i];
            if (bf != null && bf.IsOpenAperture && bf.FloorIndex == floorIdx && bf.UpperBand == band && bf.ContainsPoint(pos))
            {
                TryBeginFallAuthoritative(bf.LowerBand, bf.ResolveFallTargetPosition(pos), causalPusher, bf.DescribeReceptor());
                return;
            }
        }
    }

    /// <summary>
    /// Advances a Climbing entity from movement input on the current tick (0 Stamina cost, reversible).
    /// Returns true if the entity is currently Climbing and movement should not apply normal 2D walking.
    /// </summary>
    public bool TryStepClimbing(Vector2 moveInput, float baseMoveSpeed, float deltaTime)
    {
        if (!HasNetworkState || ReplicatedVerticalState != VerticalMovementState.Climbing)
        {
            return false;
        }

        sbyte dir = VerticalMovementRules.ResolveClimbDirection(moveInput);
        ClimbDirection = dir;

        ElevationBand lower = ElevationMath.ClampBand(ClimbLowerBandValue);
        ElevationBand upper = ElevationMath.ClampBand(ClimbUpperBandValue);
        int span = Mathf.Max(1, (int)upper - (int)lower);

        bool completed = VerticalMovementRules.StepClimbProgress(
            ClimbProgress,
            dir,
            baseMoveSpeed,
            ActiveConnectionType,
            span,
            deltaTime,
            _config,
            out float nextProgress,
            out bool reachedTop,
            out bool reachedBottom);

        ClimbProgress = nextProgress;
        ReplicatedLogicalHeight = Mathf.Lerp((float)lower, (float)upper, nextProgress);
        ReplicatedBandValue = (sbyte)ElevationMath.ToEffectiveBand(ReplicatedLogicalHeight);
        Vector2 interpPos = Vector2.Lerp(ClimbLowerAnchor, ClimbUpperAnchor, nextProgress);
        transform.position = new Vector3(interpPos.x, interpPos.y, transform.position.z);
        if (_rigidbody != null)
        {
            _rigidbody.position = interpPos;
        }

        if (completed)
        {
            ElevationBand arrivedBand = reachedTop ? upper : lower;
            Vector2 arrivedPos = reachedTop ? ClimbUpperAnchor : ClimbLowerAnchor;
            FinishClimb(arrivedBand, arrivedPos);
        }

        return true;
    }

    /// <summary>
    /// Begins Climbing on an installed Portable Ladder or Rope (State Authority).
    /// </summary>
    public bool TryBeginClimbAuthoritative(
        ElevationConnectionType connectionType,
        int connectionNetworkId,
        ElevationBand lowerBand,
        ElevationBand upperBand,
        Vector2 lowerAnchor,
        Vector2 upperAnchor,
        bool startingAtTop)
    {
        if (!HasStateAuthority || !HasNetworkState)
        {
            return false;
        }

        if (connectionType != ElevationConnectionType.PortableLadder && connectionType != ElevationConnectionType.Rope)
        {
            return false;
        }

        if (ReplicatedVerticalState != VerticalMovementState.Grounded)
        {
            return false;
        }

        if (_character is PlayerCharacter player && player.IsDowned)
        {
            return false;
        }

        ReplicatedVerticalState = VerticalMovementState.Climbing;
        ActiveConnectionType = connectionType;
        ActiveConnectionNetworkIdValue = connectionNetworkId;
        ClimbLowerBandValue = (sbyte)ElevationMath.ClampBand((int)lowerBand);
        ClimbUpperBandValue = (sbyte)ElevationMath.ClampBand((int)upperBand);
        ClimbLowerAnchor = lowerAnchor;
        ClimbUpperAnchor = upperAnchor;
        // Slight inset (0.96 / 0.04) prevents 1-tick accidental exit while keeping W=Up (+Y) and S=Down (-Y).
        ClimbProgress = startingAtTop ? 0.96f : 0.04f;
        ClimbDirection = 0;
        ReplicatedLogicalHeight = startingAtTop ? (float)upperBand : (float)lowerBand;
        ReplicatedBandValue = (sbyte)(startingAtTop ? upperBand : lowerBand);
        Vector2 startPos = Vector2.Lerp(lowerAnchor, upperAnchor, ClimbProgress);
        transform.position = new Vector3(startPos.x, startPos.y, transform.position.z);
        if (_rigidbody != null)
        {
            _rigidbody.position = startPos;
        }
        return true;
    }

    /// <summary>
    /// Initiates an authoritative Falling trajectory to a validated lower receptor (Doc 24 §3.1, §7, §8).
    /// Interrupts active actions as forced interruption and preserves causal knockback attacker credit.
    /// </summary>
    public bool TryBeginFallAuthoritative(
        ElevationBand targetBand,
        Vector2 receptorWorldPosition,
        EntityId causalAttackerId = default,
        string receptorContext = null)
    {
        if (!HasStateAuthority || !HasNetworkState || Runner == null)
        {
            return false;
        }

        ElevationBand clampedTarget = ElevationMath.ClampBand((int)targetBand);
        float startHeight = ReplicatedLogicalHeight;
        float dropDistance = startHeight - (float)clampedTarget;
        if (dropDistance <= 0.05f)
        {
            return false;
        }

        // Release any deployed connection occupancy if detaching from a climb.
        ReleaseActiveConnectionOccupancy();

        // Forced interruption of active consumables/channels/attacks/abilities (Doc 24 §7, §11, TASK-353).
        if (_character is PlayerCharacter player)
        {
            player.InterruptActionsOnIncapacitation();
        }

        if (TryGetComponent(out PlayerCombatNetworkController combatController))
        {
            combatController.InterruptActiveAttacksAuthoritative();
        }

        if (TryGetComponent(out EnemyCombatAIController enemyCombatController))
        {
            enemyCombatController.CancelAttackForFall();
        }

        if (TryGetComponent(out PlayerAbilityRuntimeNetworkController abilityRuntime))
        {
            abilityRuntime.InterruptActiveExecutions(AbilityExecutionStopReason.Fall);
        }

        FallStartHeight = startHeight;
        FallTargetBandValue = (sbyte)clampedTarget;
        FallStartTick = Runner.Tick;
        FallDurationTicks = VerticalMovementRules.ComputeFallDurationTicks(dropDistance, Runner.DeltaTime, _config);
        FallOriginPosition = transform.position;
        FallTargetPosition = receptorWorldPosition;
        FallCauseAttackerIdValue = causalAttackerId.Value;
        _activeFallReceptorContext = receptorContext;

        ReplicatedVerticalState = VerticalMovementState.Falling;
        ActiveConnectionType = ElevationConnectionType.None;
        ActiveConnectionNetworkIdValue = 0;
        ClimbDirection = 0;
        ClimbProgress = 0f;
        return true;
    }

    /// <summary>
    /// Relocates a defeated player's corpse directly onto a lower cota receptor when a breakable floor
    /// ruptures beneath it (Doc 24 §11, TASK-355) without running live fall/landing movement states.
    /// </summary>
    public void RelocateCorpseToReceptorAuthoritative(
        byte floorIndex,
        ElevationBand targetBand,
        Vector2 receptorWorldPosition,
        string receptorContext = null)
    {
        if (!HasStateAuthority || !HasNetworkState)
        {
            return;
        }

        ElevationBand clamped = ElevationMath.ClampBand((int)targetBand);
        Vector2 settledPos = ReceptorLandingResolver.ResolveLandingPosition(
            receptorWorldPosition,
            floorIndex,
            clamped,
            _registry,
            _registeredId,
            receptorContext: receptorContext ?? name,
            logContext: this);
        ReplicatedFloorIndex = floorIndex;
        ReplicatedBandValue = (sbyte)clamped;
        ReplicatedLogicalHeight = (float)clamped;
        ReplicatedVerticalState = VerticalMovementState.Grounded;
        ActiveConnectionType = ElevationConnectionType.None;
        ActiveConnectionNetworkIdValue = 0;
        transform.position = new Vector3(settledPos.x, settledPos.y, transform.position.z);
        if (_rigidbody != null)
        {
            _rigidbody.position = settledPos;
        }
        if (TryGetComponent(out NetworkTransform netTransform))
        {
            netTransform.Teleport(transform.position);
        }
    }

    /// <summary>
    /// Called on authoritative enemy death: if an aerial enemy dies while suspended over an open
    /// broken floor or drop edge on its current floor/band, drops its corpse onto the validated lower receptor.
    /// </summary>
    public bool TryDropCorpseIfOverOpeningAuthoritative(
        out byte landedFloor,
        out ElevationBand landedBand,
        out Vector2 landedPos,
        out string receptorContext)
    {
        landedFloor = FloorIndex;
        landedBand = EffectiveBand;
        landedPos = transform.position;
        receptorContext = null;

        if (!HasStateAuthority || !HasNetworkState)
        {
            return false;
        }

        Vector2 pos = transform.position;
        byte floorIdx = ReplicatedFloorIndex;
        ElevationBand band = EffectiveBand;

        var floors = NetworkBreakableFloor.Active;
        for (int i = 0; i < floors.Count; i++)
        {
            NetworkBreakableFloor bf = floors[i];
            if (bf == null || !bf.IsOpenAperture || bf.FloorIndex != floorIdx || bf.UpperBand != band)
            {
                continue;
            }

            if (!bf.ContainsPoint(pos))
            {
                continue;
            }

            Vector2 targetPos = bf.ResolveFallTargetPosition(pos);
            receptorContext = bf.DescribeReceptor();
            RelocateCorpseToReceptorAuthoritative(floorIdx, bf.LowerBand, targetPos, receptorContext);
            landedFloor = FloorIndex;
            landedBand = EffectiveBand;
            landedPos = transform.position;
            return true;
        }

        var edges = ElevationDropEdgeZone.Active;
        for (int i = 0; i < edges.Count; i++)
        {
            ElevationDropEdgeZone edge = edges[i];
            if (edge == null || !edge.HasValidDropSpan || edge.FloorIndex != floorIdx || edge.SourceBand != band)
            {
                continue;
            }

            if (!edge.ContainsPoint(pos))
            {
                continue;
            }

            Vector2 targetPos = edge.ResolveFallTargetPosition(pos);
            receptorContext = edge.DescribeReceptor();
            RelocateCorpseToReceptorAuthoritative(floorIdx, edge.TargetBand, targetPos, receptorContext);
            landedFloor = FloorIndex;
            landedBand = EffectiveBand;
            landedPos = transform.position;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Evaluates whether an accepted knockback impulse detaches this entity from Climbing (Doc 24 §7, TASK-354).
    /// </summary>
    public bool TryHandleKnockbackWhileClimbingAuthoritative(
        float effectiveKnockbackPower,
        EntityId attackerId)
    {
        if (!HasStateAuthority || !HasNetworkState || ReplicatedVerticalState != VerticalMovementState.Climbing)
        {
            return false;
        }

        if (!KnockbackFallRules.ShouldDetachFromClimb(
                ReplicatedVerticalState,
                ActiveConnectionType,
                effectiveKnockbackPower,
                _config,
                out _))
        {
            return false;
        }

        ElevationBand targetBand = ElevationMath.ClampBand(ClimbLowerBandValue);
        return TryBeginFallAuthoritative(targetBand, ClimbLowerAnchor, attackerId);
    }

    /// <summary>
    /// Accumulates distance walked on a surface and returns the discrete step-equivalent wear ticks
    /// consumed this simulation tick (Doc 24 §3.1: distance traveled, never animation frames).
    /// </summary>
    public int AccumulateWalkDistanceForWear(float stepDistanceUnits)
    {
        if (!HasNetworkState || stepDistanceUnits <= 0.0001f || ReplicatedVerticalState != VerticalMovementState.Grounded)
        {
            return 0;
        }

        float threshold = _config != null ? _config.StepWearDistanceUnits : 1.0f;
        _stepDistance += stepDistanceUnits;
        int steps = Mathf.FloorToInt(_stepDistance / threshold);
        if (steps > 0)
        {
            _stepDistance -= steps * threshold;
        }

        if (ReplicationThrottle.ShouldSaveHostOnlyValue(Runner.Tick, (int)Object.Id.Raw)) SavedStepDistance = _stepDistance;

        return steps;
    }

    /// <summary>Sets initial or authoritative elevation directly (for spawns/tests).</summary>
    public void SetElevationAuthoritative(byte floorIndex, ElevationBand band)
    {
        ElevationBand clamped = ElevationMath.ClampBand((int)band);
        if (HasNetworkState)
        {
            if (!HasStateAuthority) return;
            ReplicatedFloorIndex = floorIndex;
            ReplicatedBandValue = (sbyte)clamped;
            ReplicatedLogicalHeight = (float)clamped;
            ReplicatedVerticalState = VerticalMovementState.Grounded;
            ActiveConnectionType = ElevationConnectionType.None;
        }
        else
        {
            _initialFloorIndex = floorIndex;
            _initialBand = clamped;
        }
    }

    // Host Migration EntityId/NetworkId fixup hooks (called by HostMigrationSnapshotRestorer).
    internal int GetRestoredFallCauseAttackerIdValue() => FallCauseAttackerIdValue;
    internal void SetRestoredFallCauseAttackerId(EntityId remapped)
    {
        if (HasStateAuthority)
        {
            FallCauseAttackerIdValue = remapped.Value;
        }
    }

    internal int GetRestoredActiveConnectionNetworkIdValue() => ActiveConnectionNetworkIdValue;
    internal void SetRestoredActiveConnectionNetworkId(NetworkId remapped)
    {
        if (!HasStateAuthority)
        {
            return;
        }

        if (remapped.IsValid)
        {
            ActiveConnectionNetworkIdValue = unchecked((int)remapped.Raw);
        }
        else
        {
            ActiveConnectionNetworkIdValue = 0;
            if (ReplicatedVerticalState == VerticalMovementState.Climbing)
            {
                ElevationBand settled = ElevationMath.ToEffectiveBand(ReplicatedLogicalHeight);
                ReplicatedBandValue = (sbyte)settled;
                ReplicatedLogicalHeight = (float)settled;
                ReplicatedVerticalState = VerticalMovementState.Grounded;
                ActiveConnectionType = ElevationConnectionType.None;
                ClimbDirection = 0;
                ClimbProgress = 0f;
            }
        }
    }

    private void SimulateFallingTick(int currentTick)
    {
        int duration = Mathf.Max(1, FallDurationTicks);
        int elapsed = Mathf.Max(0, currentTick - FallStartTick);
        float t = Mathf.Clamp01((float)elapsed / duration);

        float targetHeight = FallTargetBandValue;
        float gravityT = Mathf.Lerp(t, t * t, 0.65f);
        ReplicatedLogicalHeight = Mathf.Lerp(FallStartHeight, targetHeight, gravityT);
        ReplicatedBandValue = (sbyte)ElevationMath.ToEffectiveBand(ReplicatedLogicalHeight);

        Vector2 pos = Vector2.Lerp(FallOriginPosition, FallTargetPosition, gravityT);
        transform.position = new Vector3(pos.x, pos.y, transform.position.z);
        if (_rigidbody != null)
        {
            _rigidbody.position = pos;
        }

        if (elapsed >= duration)
        {
            CompleteLanding(currentTick);
        }
    }

    private void CompleteLanding(int currentTick)
    {
        ElevationBand landedBand = ElevationMath.ClampBand(FallTargetBandValue);
        float fallDistance = Mathf.Max(0f, FallStartHeight - (float)landedBand);

        ReplicatedBandValue = (sbyte)landedBand;
        ReplicatedLogicalHeight = (float)landedBand;
        LandingFallDistance = fallDistance;

        float dt = Runner.DeltaTime > 0f ? Runner.DeltaTime : (1f / 60f);
        int landingTicks = Mathf.Max(1, Mathf.CeilToInt(
            VerticalMovementRules.ResolveLandingDurationSeconds(fallDistance, _config) / dt));
        int postSlowTicks = Mathf.Max(0, Mathf.CeilToInt(
            VerticalMovementRules.ResolvePostLandingSlowDurationSeconds(fallDistance, _config) / dt));

        LandingEndTick = currentTick + landingTicks;
        LandingSlowEndTick = LandingEndTick + postSlowTicks;
        ReplicatedVerticalState = VerticalMovementState.Landing;

        if (!HasStateAuthority || !Runner.IsForward)
        {
            return;
        }

        // Resolve final occupied-receptor offset on landing (Doc 24 §11).
        string receptorLabel = _activeFallReceptorContext ?? name;
        _activeFallReceptorContext = null;
        Vector2 settledPos = ReceptorLandingResolver.ResolveLandingPosition(
            FallTargetPosition,
            ReplicatedFloorIndex,
            landedBand,
            _registry,
            _registeredId,
            receptorContext: receptorLabel,
            logContext: this);
        transform.position = new Vector3(settledPos.x, settledPos.y, transform.position.z);
        if (_rigidbody != null)
        {
            _rigidbody.position = settledPos;
        }

        // Apply unmitigated percentage-of-MaxHealth fall damage (Doc 24 §8, TASK-354).
        float appliedDamage = 0f;
        if (_takesFallDamage && _character != null && _character.IsAlive)
        {
            float fallDamage = FallDamageRules.ComputeFallDamage(_character.MaxHealth, fallDistance, _config);
            if (fallDamage > 0f)
            {
                EntityId attackerId = new EntityId(FallCauseAttackerIdValue);
                if (attackerId == _character.Id)
                {
                    attackerId = default;
                }

                var request = new DamageRequest(
                    attackerId: attackerId,
                    targetId: _character.Id,
                    amount: fallDamage,
                    damageType: DamageType.TrueDamage,
                    direction: Vector2.down,
                    hitPoint: settledPos,
                    simulationTick: currentTick,
                    bypassFriendlyFire: true);

                if (_damageResolver != null)
                {
                    DamageResult result = _damageResolver.Resolve(in request);
                    appliedDamage = result.AppliedDamage;
                }
                else
                {
                    DamageResult result = _character.ApplyDamage(in request);
                    appliedDamage = result.AppliedDamage;
                }
            }
        }

        // Doc 24 §9.1: Heavy impact landing emits gameplay noise (intensity 80) for enemy sound perception.
        if (_registry != null && fallDistance >= 0.5f)
        {
            float landingNoise = NoisePerceptionRules.ResolveDefaultIntensity(NoiseEventKind.HeavyImpact, _config);
            _registry.NoiseRegistry.EmitNoise(new NoiseEvent(
                ReplicatedFloorIndex,
                landedBand,
                settledPos,
                landingNoise,
                NoiseEventKind.HeavyImpact,
                currentTick));
        }

        FallCauseAttackerIdValue = 0;
        FallLandedAuthoritative?.Invoke(_registeredId, fallDistance, appliedDamage);
    }

    private void FinishClimb(ElevationBand arrivedBand, Vector2 arrivedPos)
    {
        ReleaseActiveConnectionOccupancy();
        ReplicatedBandValue = (sbyte)arrivedBand;
        ReplicatedLogicalHeight = (float)arrivedBand;
        ReplicatedVerticalState = VerticalMovementState.Grounded;
        ActiveConnectionType = ElevationConnectionType.None;
        ActiveConnectionNetworkIdValue = 0;
        ClimbDirection = 0;
        ClimbProgress = 0f;
        transform.position = new Vector3(arrivedPos.x, arrivedPos.y, transform.position.z);
        if (_rigidbody != null)
        {
            _rigidbody.position = arrivedPos;
        }
    }

    private void ReleaseActiveConnectionOccupancy()
    {
        if (!HasStateAuthority || ActiveConnectionNetworkIdValue == 0 || Runner == null)
        {
            return;
        }

        var connNetId = new NetworkId { Raw = (uint)ActiveConnectionNetworkIdValue };
        if (Runner.TryFindObject(connNetId, out NetworkObject connObj) &&
            connObj.TryGetBehaviour(out NetworkDeployableConnection connection))
        {
            connection.ReleaseOccupancyAuthoritative(_registeredId);
        }
    }

    private void CacheDependencies()
    {
        if (_character == null) _character = GetComponent<CharacterBase>();
        if (_enemyMovement == null) _enemyMovement = GetComponent<EnemyMovementAIController>();
        if (_motor == null) _motor = GetComponent<Kinematic2DMovementMotor>();
        if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody2D>();
    }
}
