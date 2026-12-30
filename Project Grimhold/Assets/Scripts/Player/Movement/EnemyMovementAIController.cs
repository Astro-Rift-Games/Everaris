using Fusion;
using UnityEngine;

/// <summary>
/// Drives enemy AI movement during network simulation ticks and evaluates
/// sensor state (target detection, line-of-sight, attack range) on behalf
/// of the State Authority.
///
/// Responsibilities:
/// - Detect player targets via periodic Physics2D.OverlapCircle scans (Patrol/Idle).
/// - Evaluate distance and line-of-sight against the active target every tick (Chase/Attack).
/// - Compute movement direction for pursuit.
/// - Replicate locomotion state (FacingDirection, IsMoving, IsOnPursuit, IsAttacking)
///   so the FSM and presentation layers can read authoritative output.
///
/// This component does NOT decide FSM transitions. It reports sensor results;
/// EnemyFSM states observe those results and call TransitionTo.
///
/// See Docs/Architecture/EnemyFSMArchitecture.md for the complete flow.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Kinematic2DMovementMotor))]
public sealed class EnemyMovementAIController : NetworkBehaviour, IMovementState, IKnockbackMotor, IAggroReceiver
{
    // ─────────────────────────────────────────────────────────────────────────
    // Serialized configuration
    // ─────────────────────────────────────────────────────────────────────────

    [Header("Movement")]
    [SerializeField, Min(0f)] private float _patrolSpeed = 3f;
    [SerializeField, Min(1f)] private float _pursuitSpeedMultiplier = 1.5f;
    [SerializeField] private Vector2 _defaultFacingDirection = Vector2.down;

    [Header("Locomotion Smoothing")]
    [Tooltip("Acceleration rate in world units/s² when starting or speeding up voluntary movement.")]
    [SerializeField, Min(0.1f)] private float _acceleration = 8.0f;

    [Tooltip("Deceleration rate in world units/s² when stopping or braking into Attack state.")]
    [SerializeField, Min(0.1f)] private float _deceleration = 12.0f;

    [Tooltip("Maximum facing rotation rate in degrees/s to avoid instantaneous orientation snaps.")]
    [SerializeField, Min(1f)] private float _turnSpeedDegreesPerSecond = 420f;

    [Tooltip("When true (GD-28 Bone Golem), moves immediately at target speed with zero acceleration/deceleration ramp.")]
    [SerializeField] private bool _useConstantSpeedWithoutAcceleration = false;

    [Header("Dormant Activation (GD-28)")]
    [Tooltip("When true, enemy starts immobile as a bone pile until detecting or taking damage from a player.")]
    [SerializeField] private bool _startsDormant = false;

    [Tooltip("Seconds spent incorporating from dormant rest before movement/attacks are allowed (vulnerable throughout).")]
    [SerializeField, Min(0.05f)] private float _activationDurationSeconds = 1.0f;

    [Tooltip("When true and _startsDormant is enabled, returns to dormant rest upon reaching Home Area.")]
    [SerializeField] private bool _returnToDormantOnHomeArrival = true;

    [Header("Patrol")]
    [SerializeField] private EnemyPatrolRoute _patrolRoute;
    [SerializeField, Min(0f)] private float _waypointReachRadius = 0.3f;
    
    [Tooltip("Time in seconds the enemy waits at a waypoint before moving to the next one.")]
    [SerializeField, Min(0f)] private float _waypointWaitTime = 1f;

    [Header("Detection")]
    [SerializeField, Min(0f)] private float _detectionRange = 6f;

    [Tooltip("Range at which the enemy stops pursuing. Must be >= Detection Range.")]
    [SerializeField, Min(0f)] private float _disengageRange = 8f;

    [Tooltip("Ticks of continuous LOS loss before pursuit is abandoned (within disengage range).")]
    [SerializeField, Min(0)] private int _pursuitLostGraceTicks = 10;

    [SerializeField] private float _attackRange = 1.5f;

    [Header("Attack Hysteresis")]
    [Tooltip("Extra distance beyond Attack Range required before exiting Attack back to Chase (prevents boundary flicker).")]
    [SerializeField, Min(0f)] private float _attackExitRangeMargin = 0.35f;

    [Tooltip("Minimum seconds to remain in Attack state once entered, provided LOS and target eligibility hold.")]
    [SerializeField, Min(0f)] private float _minAttackStateDurationSeconds = 0.30f;

    [Header("Obstacle Detection")]
    [SerializeField] private bool _enableObstacleAvoidance = true;
    [SerializeField] private LayerMask _obstacleLayer = EnemyVisionRules.DefaultVisionObstacleMask;

    [SerializeField] private EnemyObstacleAvoidanceSettings _avoidanceSettings = new EnemyObstacleAvoidanceSettings
    {
        CastRadius = 0.4f,
        CastDistance = 1.0f,
        AvoidanceStrength = 0.8f
    };

    [Header("Scan")]
    [Tooltip("Interval in seconds between target scans when no target is active.")]
    [SerializeField, Min(0.05f)] private float _scanInterval = 0.1f;

    [Tooltip("Layer mask used to find player colliders during OverlapCircle scans.")]
    [SerializeField] private LayerMask _playerLayer;

    [Header("Knockback")]
    [SerializeField] private KnockbackCurveConfig _knockbackCurveConfig;

    [Header("Aggro")]
    [Tooltip("Duration in seconds the enemy pursues a player attacker without requiring LOS. Set to 0 to disable aggro bypass.")]
    [SerializeField, Min(0f)] private float _aggroAlertDuration = 5f;

    [Header("Leash & Home Area")]
    [Tooltip("Maximum distance from Home Area before abandoning pursuit and returning home (Doc 10 §10.1). Set to 0 to disable.")]
    [SerializeField, Min(0f)] private float _leashRadius = 12f;

    [Tooltip("Distance to Home Area considered arrived when returning home.")]
    [SerializeField, Min(0.1f)] private float _homeArrivalRadius = 1.0f;

    [Tooltip("Seconds during which a leashed player cannot immediately re-aggro this enemy during return.")]
    [SerializeField, Min(0f)] private float _leashReengageCooldownSeconds = 3.0f;

    [Tooltip("Fraction of Leash radius the enemy must re-enter before re-detecting the leashed player.")]
    [SerializeField, Range(0.1f, 1f)] private float _leashReengageInnerFactor = 0.75f;

    [Header("Crowd Separation & Surround")]
    [Tooltip("Applies soft local separation from nearby enemies while preserving single-file flow in narrow corridors.")]
    [SerializeField] private bool _enableCrowdSeparation = true;

    [Tooltip("Minimum comfortable spacing radius between enemy centers in world units.")]
    [SerializeField, Min(0.1f)] private float _separationRadius = 0.95f;

    [Tooltip("Weight of local enemy-enemy separation steering.")]
    [SerializeField, Range(0f, 1.5f)] private float _separationStrength = 0.75f;

    [Tooltip("Distributes multiple melee enemies into distinct walkable slots around a shared target.")]
    [SerializeField] private bool _enableSurroundSlots = true;

    [Tooltip("Distance from the target at which surround slots are placed.")]
    [SerializeField, Min(0.2f)] private float _surroundSlotRadius = 1.05f;

    [Tooltip("Maximum number of distinct surround slots around one player.")]
    [SerializeField, Range(2, 12)] private int _maxSurroundSlots = 6;

    [Header("Ranged Positioning")]
    [Tooltip("Enables preferred combat distance band, kiting retreat, and LOS vantage repositioning for Ranged enemies.")]
    [SerializeField] private bool _useRangedPositioning = false;

    [Tooltip("Distance below which a Ranged enemy retreats when space is available.")]
    [SerializeField, Min(0.5f)] private float _rangedRetreatDistance = 2.5f;

    [Tooltip("Preferred minimum combat distance (retreat hysteresis exit threshold).")]
    [SerializeField, Min(0.5f)] private float _rangedPreferredMinDistance = 3.0f;

    [Tooltip("Step distance evaluated when backing away from a close player.")]
    [SerializeField, Min(0.5f)] private float _rangedRetreatStepDistance = 1.5f;

    [Tooltip("Search radius around the Ranged enemy when looking for a walkable firing vantage point with LOS.")]
    [SerializeField, Min(1.0f)] private float _rangedVantageSearchRadius = 6.0f;

    [Tooltip("When enabled (US-105 Skeleton Ranged), repositions toward _rangedOptimalDistance while attack cooldown is active.")]
    [SerializeField] private bool _positionToOptimalRangeOnCooldown = false;

    [Tooltip("Preferred distance maintained during ranged cooldown when space allows.")]
    [SerializeField, Min(0.5f)] private float _rangedOptimalDistance = 5.0f;

    [Tooltip("When enabled (US-105 Slimes), keeps pursuing the target during melee attack cooldown instead of idling in Attack state.")]
    [SerializeField] private bool _chaseDuringAttackCooldown = false;

    [Header("Targeting & Sight Loss (US-105)")]
    [Tooltip("Interval in seconds to re-evaluate for a closer visible player during pursuit (0 disables periodic switching).")]
    [SerializeField, Min(0f)] private float _targetReevaluationIntervalSeconds = 0f;

    [Tooltip("Seconds to keep moving toward the last known target position after losing line of sight before returning home (0 uses PursuitLostGraceTicks).")]
    [SerializeField, Min(0f)] private float _lostTargetSearchDurationSeconds = 0f;

    [Tooltip("When true, the enemy only enters/holds attack engagement against targets on the same floor and elevation band.")]
    [SerializeField] private bool _requireSameElevationForAttack = false;

    [Header("Aerial / Swarm Options (US-107 — opt-in, false for MVP enemies)")]
    [Tooltip("When true, EnemyAttackState leaves movement enabled so the enemy keeps moving/flying while attacking.")]
    [SerializeField] private bool _keepMovingWhileAttacking = false;

    [Tooltip("When true, external damage from another player does NOT replace an already valid active target.")]
    [SerializeField] private bool _retainActiveTargetOnExternalAggro = false;

    [Tooltip("When true, searches for another visible eligible player before returning home after target loss/death.")]
    [SerializeField] private bool _searchAlternativeTargetBeforeReturn = false;

    [Tooltip("When true, allows entering Patrol state without an authored EnemyPatrolRoute (driven by IEnemySteeringModifier).")]
    [SerializeField] private bool _enableHomeAreaErraticPatrol = false;

    public bool KeepMovingWhileAttacking => _keepMovingWhileAttacking;
    public float LostTargetSearchDurationSeconds => _lostTargetSearchDurationSeconds;
    public float DetectionRange => _detectionRange;
    public float AttackRange => _attackRange;

    public void SetLostTargetSearchDurationForConfig(float seconds)
    {
        _lostTargetSearchDurationSeconds = Mathf.Max(0f, seconds);
    }

    [Header("Dependencies")]
    [SerializeField] private EnemyPathfindingNavigator _pathfindingNavigator;
    [SerializeField] private Kinematic2DMovementMotor _movementMotor;
    [SerializeField] private EnemyCombatAIController _combatAIController;

    [Header("Elevation & Verticality (Doc 24 §9)")]
    [SerializeField] private EnemyVerticalCapabilities _verticalCapabilities = EnemyVerticalCapabilities.TerrestrialStandard;

    public EnemyVerticalCapabilities VerticalCapabilities => _verticalCapabilities;

    // ─────────────────────────────────────────────────────────────────────────
    // Internal constants
    // ─────────────────────────────────────────────────────────────────────────

    private const float ValidDirectionSqrThreshold = 0.0001f;
    private const float ValidMovementSqrThreshold = 0.000001f;
    private const int MaxScanCandidates = 8;

    // ─────────────────────────────────────────────────────────────────────────
    // Private runtime state (non-networked; lives only on State Authority)
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Immutable snapshot of the current target identity and its Unity Transform.
    /// Replaced atomically; never mutated in place.
    /// </summary>
    private readonly struct EnemyTargetReference
    {
        public EntityId Id { get; }
        public Transform Transform { get; }

        public EnemyTargetReference(EntityId id, Transform transform)
        {
            Id = id;
            Transform = transform;
        }
    }

    private EnemyTargetReference _currentTarget;

    /// <summary>
    /// Consecutive ticks the active target has been out of LOS while still within
    /// _disengageRange. Pursuit is dropped when this reaches _pursuitLostGraceTicks.
    /// Not networked: lives on State Authority only.
    /// </summary>
    private int _pursuitLostTickCount;

    /// <summary>
    /// Pre-allocated buffer for OverlapCircleNonAlloc. Avoids per-scan allocation.
    /// </summary>
    private readonly Collider2D[] _overlapBuffer = new Collider2D[MaxScanCandidates];

    private bool _dependenciesValid;
    private CharacterBase _characterBase;
    private EnemyStunNetworkEffect _stun;
    private IShieldDefenseProvider _shieldDefense;
    private IEnemySteeringModifier _steeringModifier;
    private IEnemyTargetAcquisitionListener _targetAcquisitionListener;
    private IEnemyMovementOverride _movementOverride;
    private EntityElevationNetworkController _elevationController;
    private ElevationBand _homeAreaBand = ElevationBand.Base;
    private LayeredAStarSolver _postFallSolver;
    private EntityRegistry _entityRegistry;
    private EnemyObstacleAvoidance _obstacleAvoidance;
    private EnemyCrowdCoordinator _crowdCoordinator;
    private bool _isRangedRetreating;
    private bool _hasActiveRangedDestination;
    private Vector2 _activeRangedDestination;
    private float _targetReevaluationRemainingSeconds;
    private bool _hasLastKnownTargetPosition;
    private Vector2 _lastKnownTargetPosition;
    private bool _isTargetOutOfSight;

    // Host-only sound perception investigation state (Doc 24 §9.1, CA-11, TASK-359).
    private const int NoiseMaxAgeTicks = 120;
    private const int NoiseInvestigationDurationTicks = 240;
    private const float NoiseHearingThreshold = 12f;
    private bool _hasNoiseInvestigation;
    private Vector2 _noiseInvestigatePosition;
    private ElevationBand _noiseInvestigateBand = ElevationBand.Base;
    private int _noiseInvestigateEndTick;

    public bool HasActiveNoiseInvestigation => _hasNoiseInvestigation;
    public Vector2 NoiseInvestigatePosition => _noiseInvestigatePosition;
    public ElevationBand NoiseInvestigateBand => _noiseInvestigateBand;

    // The simulation reads and writes these. PublishLocomotion copies them to the networked state.
    private Vector2 _facing = Vector2.down;
    private Vector2 _previousFacing = Vector2.down;
    private Vector2 _velocity;

    // ─────────────────────────────────────────────────────────────────────────
    // Networked state
    // ─────────────────────────────────────────────────────────────────────────

    [Networked] public NetworkBool IsControlEnabled { get; private set; }
    /// <summary>Exact on State Authority. Everywhere else it is within <see cref="ReplicationThrottle.FacingToleranceDegrees"/>.</summary>
    public Vector2 FacingDirection => HasStateAuthority ? _facing : ReplicatedFacing;
    [Networked] private Vector2 ReplicatedFacing { get; set; }
    [Networked] public NetworkBool IsMoving { get; private set; }
    /// <summary>Only for Host Migration: the simulation uses <see cref="_velocity"/>.</summary>
    [Networked] private Vector2 SavedVelocity { get; set; }
    [Networked] public NetworkBool IsDormant { get; private set; }
    [Networked] public NetworkBool IsActivating { get; private set; }
    [Networked] private TickTimer ActivationTimer { get; set; }
    [Networked] private TickTimer SlowTimer { get; set; }
    [Networked] private float SlowSpeedMultiplier { get; set; }

    /// <summary>
    /// True while an external effect (for example the Trap's immobilize) holds the enemy in place. Independent of
    /// <see cref="IsControlEnabled"/>, which the FSM states rewrite on every transition. It zeroes voluntary
    /// displacement only: knockback, sensing, facing and attacking are unaffected.
    /// </summary>
    [Networked] public NetworkBool IsImmobilized { get; private set; }

    /// <summary>
    /// True when the enemy has an active target within attack range.
    /// Written exclusively by EvaluateActiveTarget; read by EnemyFSM states and EnemyCombatAIController.
    /// </summary>
    [Networked] public NetworkBool IsAttacking { get; private set; }

    /// <summary>
    /// True when the enemy is actively pursuing a detected target.
    /// Written exclusively by EvaluateActiveTarget; read by EnemyFSM states.
    /// </summary>
    [Networked] public NetworkBool IsOnPursuit { get; private set; }

    /// <summary>
    /// Origin position captured on fresh spawn (preserved across Host Migration).
    /// </summary>
    [Networked] public Vector2 HomeAreaPosition { get; private set; }

    /// <summary>
    /// True while navigating back to <see cref="HomeAreaPosition"/> after exceeding Leash or losing target.
    /// </summary>
    [Networked] public NetworkBool IsReturningHome { get; private set; }

    [Networked] private TickTimer LeashReengageLockoutTimer { get; set; }
    [Networked] private int LeashedTargetIdValue { get; set; }
    [Networked] private TickTimer MinAttackStayTimer { get; set; }

    /// <summary>
    /// Throttle timer for periodic OverlapCircle scans when no target is active.
    /// Used only in Idle/Patrol context (no active target).
    /// </summary>
    private TickTimer _scanTimer;

    /// <summary>
    /// Active while the enemy has an aggro alert from a player hit.
    /// During this window, <see cref="EvaluateActiveTarget"/> bypasses the LOS requirement
    /// so the enemy immediately pursues the attacker.
    /// Resets to expired when LOS is naturally established or the timer expires.
    /// </summary>
    [Networked] private TickTimer AggroAlertTimer { get; set; }

    // Written by State Authority; restored with the snapshot in Fusion's resumed tick domain.
    [Networked] private NetworkBool KnockbackActive { get; set; }
    [Networked] private Vector2 KnockbackDirection { get; set; }
    [Networked] private float KnockbackEffectivePower { get; set; }
    [Networked] private float KnockbackDistance { get; set; }
    [Networked] private int KnockbackStartTick { get; set; }
    [Networked] private int KnockbackDurationTicks { get; set; }

    internal bool IsKnockbackActive => KnockbackActive;
    internal float ActiveKnockbackEffectivePower => KnockbackActive ? KnockbackEffectivePower : 0f;

    /// <summary>
    /// Timer for waiting at a patrol waypoint before moving to the next one.
    /// </summary>
    [Networked] private TickTimer PatrolWaitTimer { get; set; }

    // ─────────────────────────────────────────────────────────────────────────
    // IMovementState — derived values (no extra Networked properties needed)
    // ─────────────────────────────────────────────────────────────────────────

    private float PursuitSpeed => _patrolSpeed * _pursuitSpeedMultiplier;

    public float ActivationDurationSeconds => _activationDurationSeconds;

    public bool IsSlowed =>
        Object != null && Object.IsValid && Runner != null && !SlowTimer.ExpiredOrNotRunning(Runner);

    public float ActiveMovementSpeedMultiplier
    {
        get
        {
            float slowMult = IsSlowed ? Mathf.Clamp(SlowSpeedMultiplier, 0.05f, 1f) : 1f;
            float elevMult = _elevationController != null ? _elevationController.CurrentMovementSpeedMultiplier : 1f;
            float shieldMult = _shieldDefense != null ? _shieldDefense.GuardMovementSpeedMultiplier : 1f;
            return slowMult * elevMult * shieldMult;
        }
    }

    /// <summary>
    /// True when a patrol route component is present and has at least one waypoint,
    /// or when erratic Home Area patrol is enabled for archetypes like Catacombs Bat.
    /// </summary>
    public bool HasPatrolRoute =>
        !IsDormant && !IsActivating &&
        (_enableHomeAreaErraticPatrol || (_patrolRoute != null && _patrolRoute.HasWaypoints));

    /// <summary>
    /// Current index in the patrol route. Modified only by the State Authority during patrol.
    /// </summary>
    [Networked] public int PatrolWaypointIndex { get; private set; }

    /// <summary>
    /// Set to true by EnemyPatrolState to indicate that the movement controller should execute patrol movement.
    /// </summary>
    public bool IsPatrolActive { get; set; }

    /// <summary>Canonical entity identity of this enemy for crowd coordination.</summary>
    public EntityId SelfEntityId => _characterBase != null ? _characterBase.Id : default;

    /// <summary>True while this enemy participates in Host crowd separation and surround slots.</summary>
    public bool IsAliveForCrowd => enabled && Object != null && Object.IsValid && (_characterBase == null || _characterBase.IsAlive);

    /// <summary>True when this enemy uses melee surround slots around a shared target.</summary>
    public bool UsesSurroundSlots => _enableSurroundSlots && !_useRangedPositioning;

    // ─────────────────────────────────────────────────────────────────────────
    // Unity lifecycle
    // ─────────────────────────────────────────────────────────────────────────

    private void Awake()
    {
        CacheDependencies();
        _obstacleAvoidance = new EnemyObstacleAvoidance(_obstacleLayer);
    }

    public override void Spawned()
    {
        CacheDependencies();
        _entityRegistry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        _dependenciesValid = ValidateDependencies();
        
        _pathfindingNavigator?.Initialize(Runner, HasStateAuthority);

        if (HasStateAuthority)
        {
            _crowdCoordinator = _pathfindingNavigator != null && _pathfindingNavigator.Grid != null
                ? _pathfindingNavigator.Grid.CrowdCoordinator
                : null;
            _crowdCoordinator?.Register(this);

            if (_elevationController != null)
            {
                _elevationController.FallLandedAuthoritative -= HandleElevationFallLanded;
                _elevationController.FallLandedAuthoritative += HandleElevationFallLanded;
                _homeAreaBand = _elevationController.EffectiveBand;
            }

            NetworkBreakableFloor.AnyFloorBrokenAuthoritative -= HandleAnyBreakableFloorBroken;
            NetworkBreakableFloor.AnyFloorBrokenAuthoritative += HandleAnyBreakableFloorBroken;

            if (!HostMigrationRestoreUtility.IsRestoreSpawn(this))
            {
                IsControlEnabled = true;
                IsImmobilized = false;
                IsDormant = _startsDormant;
                IsActivating = false;
                ActivationTimer = TickTimer.None;
                SlowTimer = TickTimer.None;
                SlowSpeedMultiplier = 1f;

                Vector2 initialFacing = _defaultFacingDirection.sqrMagnitude > 0.001f
                    ? _defaultFacingDirection.normalized
                    : Vector2.down;

                ReplicatedFacing = initialFacing;
                IsMoving = false;
                SavedVelocity = Vector2.zero;
                IsOnPursuit = false;
                IsAttacking = false;
                HomeAreaPosition = transform.position;
                IsReturningHome = false;
                LeashReengageLockoutTimer = default;
                LeashedTargetIdValue = 0;
                MinAttackStayTimer = default;
                _pursuitLostTickCount = 0;
                PatrolWaypointIndex = 0;
                // Fresh spawn only: restore spawns retain the copied knockback and start tick.
                ClearKnockback();
                AggroAlertTimer = default;
                PatrolWaitTimer = default;
            }
            else
            {
                // On Host Migration, the simulation tick is reset.
                // Any active timers from the old runner will be stuck in the future.
                _scanTimer = TickTimer.None;
                AggroAlertTimer = TickTimer.None;
                PatrolWaitTimer = TickTimer.None;
                LeashReengageLockoutTimer = TickTimer.None;
                MinAttackStayTimer = TickTimer.None;
                ActivationTimer = TickTimer.None;
                SlowTimer = TickTimer.None;
                if (SlowSpeedMultiplier <= 0f) SlowSpeedMultiplier = 1f;
                
                // Clear transient local state
                _pursuitLostTickCount = 0;
                _currentTarget = default;

                if (_patrolRoute == null)
                {
                    _patrolRoute = FindClosestPatrolRoute(transform.position, ElevationFloorIndex, ElevationEffectiveBand);
                }
            }

            _facing = _previousFacing = ReplicatedFacing;
            _velocity = SavedVelocity;
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        if (_elevationController != null)
        {
            _elevationController.FallLandedAuthoritative -= HandleElevationFallLanded;
        }
        NetworkBreakableFloor.AnyFloorBrokenAuthoritative -= HandleAnyBreakableFloorBroken;
        _crowdCoordinator?.Unregister(this);
        _crowdCoordinator = null;
        base.Despawned(runner, hasState);
    }

    private void OnDestroy()
    {
        if (_elevationController != null)
        {
            _elevationController.FallLandedAuthoritative -= HandleElevationFallLanded;
        }
        NetworkBreakableFloor.AnyFloorBrokenAuthoritative -= HandleAnyBreakableFloorBroken;
        _crowdCoordinator?.Unregister(this);
        _crowdCoordinator = null;
    }

    private void HandleAnyBreakableFloorBroken(NetworkBreakableFloor brokenFloor)
    {
        if (!HasStateAuthority || brokenFloor == null)
        {
            return;
        }

        if (brokenFloor.FloorIndex == ElevationFloorIndex)
        {
            _pathfindingNavigator?.InvalidatePath(isRouteCut: true);
        }
    }

    private void HandleElevationFallLanded(EntityId entityId, float fallDistance, float appliedDamage)
    {
        if (!HasStateAuthority || _elevationController == null)
        {
            return;
        }

        SpatialIdentity currentIdentity = _elevationController.SpatialIdentity;
        var originalHome = new SpatialIdentity(currentIdentity.FloorIndex, HomeAreaPosition, _homeAreaBand);

        PathfindingGrid grid = _pathfindingNavigator != null ? _pathfindingNavigator.Grid : null;
        LayeredNavigationGraph layeredGraph = grid != null ? grid.LayeredGraph : LayeredNavigationGraph.Active;
        LayeredAStarSolver solver = grid != null ? grid.SharedLayeredSolver : _postFallSolver ??= new LayeredAStarSolver();
        grid?.RequestScheduler?.Charge(1, Runner.Tick);

        if (EnemyVerticalPursuitRules.TryResolvePostFallHomeAnchor(
                layeredGraph,
                solver,
                in _verticalCapabilities,
                in currentIdentity,
                in originalHome,
                out SpatialIdentity resolvedHome))
        {
            SpatialIdentity safeHome = resolvedHome;
            if (_startsDormant && EnemyVerticalPursuitRules.TryResolveSafeAlternativeHomeAnchor(
                    in resolvedHome,
                    pos => IsSafeNonFragileRestPoint(pos, resolvedHome.FloorIndex, resolvedHome.EffectiveBand),
                    out SpatialIdentity nonFragileAnchor))
            {
                safeHome = nonFragileAnchor;
            }

            HomeAreaPosition = safeHome.Position;
            _homeAreaBand = safeHome.EffectiveBand;
            _patrolRoute = FindClosestPatrolRoute(safeHome.Position, safeHome.FloorIndex, safeHome.EffectiveBand);
            PatrolWaypointIndex = 0;
        }

        // The fall cut the route, whether or not the home moved.
        _pathfindingNavigator?.InvalidatePath(isRouteCut: true);
    }

    private EnemyPatrolRoute FindClosestPatrolRoute(Vector2 position, byte floorIndex, ElevationBand band)
    {
        EnemyPatrolRoute[] routes = FindObjectsByType<EnemyPatrolRoute>(FindObjectsSortMode.None);
        EnemyPatrolRoute closest = null;
        float minSqrDist = float.MaxValue;

        foreach (var route in routes)
        {
            if (route == null || !route.HasWaypoints) continue;
            if (route.FloorIndex != floorIndex || route.Band != band) continue;

            for (int i = 0; i < route.Count; i++)
            {
                if (route.TryGetWaypoint(i, out Transform wp))
                {
                    float sqrDist = ((Vector2)wp.position - position).sqrMagnitude;
                    if (sqrDist < minSqrDist)
                    {
                        minSqrDist = sqrDist;
                        closest = route;
                    }
                }
            }
        }

        return minSqrDist <= 400f ? closest : null;
    }

    /// <summary>
    /// Injects the patrol route before the first tick.
    /// Should be called from Fusion's onBeforeSpawned callback.
    /// </summary>
    public void InitializePatrolRoute(EnemyPatrolRoute route)
    {
        if (route != null && route.HasWaypoints)
        {
            _patrolRoute = route;
        }
        else if (route != null && !route.HasWaypoints)
        {
            Debug.LogWarning("[EnemyMovementAIController] InitializePatrolRoute received a route with no waypoints. Defaulting to Idle.", this);
            _patrolRoute = null;
        }
        else
        {
            _patrolRoute = null;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Fusion simulation
    // ─────────────────────────────────────────────────────────────────────────

    public override void FixedUpdateNetwork()
    {
        if (!_dependenciesValid || !HasStateAuthority)
        {
            return;
        }

        if (IsActivating && ActivationTimer.ExpiredOrNotRunning(Runner))
        {
            IsActivating = false;
        }

        if (!IsSlowed && SlowSpeedMultiplier != 1f)
        {
            SlowSpeedMultiplier = 1f;
        }

        if (_elevationController != null && _elevationController.VerticalState == VerticalMovementState.Falling)
        {
            IsMoving = false;
            _velocity = Vector2.zero;
            return;
        }

        IsMoving = false;

        // Update sensor flags exactly once per tick; FSM states read the results.
        EvaluateSensors();
        if (_movementOverride != null && _movementOverride.SuppressAttackInitiation)
        {
            IsAttacking = false;
        }
        bool stunned = _stun != null && _stun.IsActive;

        bool isAlive = _characterBase == null || _characterBase.IsAlive;
        bool blockedByRecovery = _combatAIController != null && (_combatAIController.IsInRecovery || _combatAIController.IsSequentialAttackInProgress);
        bool blockedByAttackSequence = _combatAIController != null && _combatAIController.IsAttackSequenceActive;

        bool usingMovementOverride = false;
        Vector2 moveDirection;
        float overrideSpeed = 0f;
        if (isAlive && !IsImmobilized && !stunned && !IsDormant && !IsActivating && !blockedByRecovery && !blockedByAttackSequence &&
            _movementOverride != null && _movementOverride.IsOverridingMovement &&
            _movementOverride.TryResolveOverrideMove(out Vector2 overrideDir, out float requestedOverrideSpeed))
        {
            usingMovementOverride = true;
            overrideSpeed = Mathf.Max(0f, requestedOverrideSpeed);
            moveDirection = overrideDir;
            if (_enableObstacleAvoidance && moveDirection.sqrMagnitude > ValidDirectionSqrThreshold && _characterBase != null)
            {
                Vector2 lookAheadTarget = (Vector2)transform.position + moveDirection.normalized * 1.5f;
                moveDirection = _obstacleAvoidance.Steer(
                    transform.position,
                    lookAheadTarget,
                    moveDirection,
                    in _avoidanceSettings,
                    (int)_characterBase.Id.Value,
                    ElevationFloorIndex,
                    ElevationEffectiveBand);
            }
        }
        else
        {
            moveDirection = ComputeMoveDirection();
        }

        // IsImmobilized is deliberately separate from IsControlEnabled (rewritten by every FSM state Enter). It
        // zeroes only the voluntary displacement below: the knockback block stays untouched, and attacking never
        // reads this value. Feeding it into canMove also makes an attacking, held enemy keep facing its target
        // (UpdateFacingDirection) and stops pursuit facing from following a path it cannot walk.
        // During Landing, ActiveMovementSpeedMultiplier already applies ElevationConfig 60%/30% speed while
        // EnemyCombatAIController blocks offensive actions via CanPerformOffensiveActions == false.
        bool canMove = (IsControlEnabled || usingMovementOverride) && isAlive && !IsImmobilized && !stunned && !IsDormant && !IsActivating && !blockedByRecovery;

        UpdateFacingDirection(moveDirection, canMove, isAlive);

        float speed = (usingMovementOverride ? overrideSpeed : (IsOnPursuit ? PursuitSpeed : _patrolSpeed)) * ActiveMovementSpeedMultiplier;
        Vector2 displacement;
        if (!isAlive || IsImmobilized || stunned || IsDormant || IsActivating || blockedByRecovery)
        {
            _velocity = Vector2.zero;
            displacement = Vector2.zero;
        }
        else
        {
            Vector2 targetVelocity = canMove && moveDirection.sqrMagnitude > ValidDirectionSqrThreshold
                ? moveDirection.normalized * speed
                : Vector2.zero;

            if (_useConstantSpeedWithoutAcceleration)
            {
                _velocity = targetVelocity;
            }
            else
            {
                _velocity = EnemyLocomotionRules.StepVelocity(
                    _velocity,
                    targetVelocity,
                    _acceleration,
                    _deceleration,
                    Runner.DeltaTime);
            }

            displacement = _velocity * Runner.DeltaTime;
        }

        bool knockbackWasActive = KnockbackActive;
        if (KnockbackActive)
        {
            if (!KnockbackRules.ShouldContinue(isAlive))
            {
                ClearKnockback();
            }
            else
            {
                // First step follows the acceptance tick, identically to player travel.
                int elapsed = (int)Runner.Tick - KnockbackStartTick;
                if (elapsed > 0)
                {
                    displacement += KnockbackRules.ComputeStep(KnockbackDirection, KnockbackDistance,
                        _knockbackCurveConfig.EvaluateProgress((elapsed - 1f) / KnockbackDurationTicks),
                        _knockbackCurveConfig.EvaluateProgress((float)elapsed / KnockbackDurationTicks));
                    if (KnockbackRules.IsComplete(elapsed, KnockbackDurationTicks))
                    {
                        ClearKnockback();
                    }
                }
            }
        }

        Vector2 appliedDisplacement = _movementMotor.Move(displacement);

        if (_elevationController != null)
        {
            _elevationController.EvaluateStructuralStairs();
            if (knockbackWasActive && _elevationController.EvaluateKnockbackEdgeFallAuthoritative(true))
            {
                ClearKnockback();
            }

            _elevationController.EvaluateOpenBreakableFloorFall();

            if (_verticalCapabilities.CanWearAndBreakFloor &&
                HasStateAuthority &&
                Runner != null &&
                Runner.IsForward &&
                appliedDisplacement.sqrMagnitude > ValidMovementSqrThreshold)
            {
                int wearSteps = _elevationController.AccumulateWalkDistanceForWear(appliedDisplacement.magnitude);
                if (wearSteps > 0)
                {
                    var floors = NetworkBreakableFloor.Active;
                    Vector2 pos = transform.position;
                    byte floorIdx = _elevationController.FloorIndex;
                    ElevationBand band = _elevationController.EffectiveBand;
                    for (int i = 0; i < floors.Count; i++)
                    {
                        NetworkBreakableFloor bf = floors[i];
                        if (bf != null && bf.FloorIndex == floorIdx && bf.UpperBand == band && bf.ContainsPoint(pos))
                        {
                            for (int s = 0; s < wearSteps; s++)
                            {
                                bf.TryApplyWearAuthoritative(BreakableFloorWearSource.StepEquivalent);
                            }
                            break;
                        }
                    }
                }
            }
        }

        if (appliedDisplacement.sqrMagnitude > ValidMovementSqrThreshold)
        {
            IsMoving = true;
        }

        PublishLocomotion();
    }

    private void PublishLocomotion()
    {
        if (ReplicationThrottle.ShouldPublishFacing(_facing, _previousFacing, ReplicatedFacing)) ReplicatedFacing = _facing;
        _previousFacing = _facing;
        if (ReplicationThrottle.ShouldSaveHostOnlyValue(Runner.Tick, (int)Object.Id.Raw)) SavedVelocity = _velocity;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Public API (called by FSM states and EnemyCombatAIController)
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Layer mask used for enemy line-of-sight and obstacle checks.
    /// </summary>
    public LayerMask ObstacleLayer => _obstacleLayer;
    public LayerMask PlayerLayer => _playerLayer;
    public float LeashRadius => _leashRadius;
    public ElevationBand HomeAreaBand => _homeAreaBand;
    public EnemyPathfindingNavigator PathfindingNavigator => _pathfindingNavigator;

    /// <summary>Forces an authoritative return to Home Area without healing (e.g., Goblin fleeing beyond Combat Leash).</summary>
    public void ForceReturnHomeAuthoritative()
    {
        if (!HasStateAuthority)
        {
            return;
        }

        ClearCurrentTarget();
        IsOnPursuit = false;
        IsAttacking = false;
        IsReturningHome = true;
        _pathfindingNavigator?.InvalidatePath();
    }

    public byte ElevationFloorIndex => _elevationController != null ? _elevationController.FloorIndex : (byte)0;
    public ElevationBand ElevationEffectiveBand => _elevationController != null ? _elevationController.EffectiveBand : ElevationBand.Base;

    /// <summary>
    /// Evaluates unobstructed line of sight from this enemy to <paramref name="targetPosition"/>
    /// on the enemy's current elevation band (ignoring walls on other floors).
    /// </summary>
    public bool HasLineOfSightTo(Vector2 targetPosition)
    {
        return EnemyVisionRules.HasLineOfSightOnBand(
            ElevationFloorIndex,
            ElevationEffectiveBand,
            transform.position,
            targetPosition,
            _obstacleLayer);
    }

    private bool HasLineOfSightToTarget(EntityId targetId, Vector2 targetPosition)
    {
        if (_elevationController == null || _entityRegistry == null)
        {
            return HasLineOfSightTo(targetPosition);
        }

        SpatialIdentity observer = _elevationController.SpatialIdentity;
        SpatialIdentity target = _entityRegistry.ResolveSpatialIdentityOrDefault(targetId, targetPosition);
        return EnemyVisionRules.HasLineOfSightAtElevation(in observer, in target, _obstacleLayer);
    }

    /// <summary>
    /// Authoritatively enables or disables movement control.
    /// Requires State Authority.
    /// </summary>
    public bool TrySetControlEnabled(bool enabled)
    {
        if (!HasStateAuthority)
        {
            return false;
        }

        IsControlEnabled = enabled;
        return true;
    }

    /// <summary>
    /// Authoritatively holds or releases the enemy in place (see <see cref="IsImmobilized"/>).
    /// Requires State Authority.
    /// </summary>
    public bool TrySetImmobilized(bool immobilized)
    {
        if (!HasStateAuthority)
        {
            return false;
        }

        IsImmobilized = immobilized;
        return true;
    }

    /// <summary>
    /// Applies an authoritative movement speed slow multiplier (e.g. 0.5f for 50% speed) for
    /// <paramref name="durationSeconds"/>. Compatible with enemies immune to stun and knockback (GD-28 §3, CA-15).
    /// </summary>
    public bool TryApplySlowAuthoritative(float speedMultiplier, float durationSeconds)
    {
        if (!HasStateAuthority || Object == null || !Object.IsValid || Runner == null || !Runner.IsForward ||
            (_characterBase != null && !_characterBase.IsAlive) ||
            !(durationSeconds > 0f) || float.IsInfinity(durationSeconds))
        {
            return false;
        }

        float clampedMultiplier = Mathf.Clamp(speedMultiplier, 0.05f, 1f);
        if (IsSlowed)
        {
            SlowSpeedMultiplier = Mathf.Min(SlowSpeedMultiplier, clampedMultiplier);
        }
        else
        {
            SlowSpeedMultiplier = clampedMultiplier;
        }

        SlowTimer = TickTimer.CreateFromSeconds(Runner, durationSeconds);
        return true;
    }

    /// <summary>
    /// Starts or strictly replaces effective-PE travel along positive direction. Without authority,
    /// KeptActive means no mutation (not absorption); only Started/Replaced confirms application.
    /// </summary>
    public KnockbackDecision TryApplyKnockback(Vector2 direction, float effectivePower, bool wasEligibleAtImpact)
    {
        if (!HasStateAuthority)
        {
            return KnockbackDecision.KeptActive;
        }
        if (!PlayerAimMath.TryNormalizeDirection(direction, out Vector2 normalizedDirection))
        {
            return KnockbackDecision.Absorbed;
        }
        KnockbackDecision decision = KnockbackRules.Resolve(
            wasEligibleAtImpact, effectivePower, KnockbackActive, KnockbackEffectivePower);
        if (decision != KnockbackDecision.Started && decision != KnockbackDecision.Replaced)
        {
            return decision;
        }
        if (!_dependenciesValid || _knockbackCurveConfig == null ||
            !_knockbackCurveConfig.TryResolveProfile(effectivePower, Runner.DeltaTime, out float distance, out int durationTicks))
        {
            return KnockbackDecision.KeptActive;
        }
        KnockbackDirection = normalizedDirection;
        KnockbackEffectivePower = effectivePower;
        KnockbackDistance = distance;
        KnockbackStartTick = (int)Runner.Tick;
        KnockbackDurationTicks = durationTicks;
        KnockbackActive = true;
        return decision;
    }

    private void ClearKnockback()
    {
        KnockbackActive = false;
        KnockbackDirection = Vector2.zero;
        KnockbackEffectivePower = 0f;
        KnockbackDistance = 0f;
        KnockbackStartTick = 0;
        KnockbackDurationTicks = 0;
    }

    /// <summary>
    /// Signals this enemy that it was damaged by a player.
    /// Forces immediate target acquisition and starts the aggro alert timer,
    /// allowing pursuit without LOS for <see cref="_aggroAlertDuration"/> seconds.
    ///
    /// <para>Must be called on State Authority only.</para>
    /// </summary>
    public void ReceiveAggroAlert(EntityId attackerId, Transform attackerTransform)
    {
        if (!HasStateAuthority || _aggroAlertDuration <= 0f)
        {
            return;
        }

        if (attackerId.Value == 0 || attackerTransform == null)
        {
            return;
        }

        if (ShouldBlockReengage(attackerId))
        {
            return;
        }

        // Do not switch target mid-attack sequence (GD-28 §4.2, §6, CA-04).
        if (_combatAIController != null && _combatAIController.IsAttackSequenceActive)
        {
            BeginActivationIfDormant();
            return;
        }

        bool hadValidActiveTarget = TryGetCurrentTarget(out EntityId existingTargetId, out _) &&
            TryResolveEligibleTarget(existingTargetId);

        // Opt-in (Catacombs Bat GD-28 §6, CA-04): keep active valid target even when another player deals damage.
        if (_retainActiveTargetOnExternalAggro && hadValidActiveTarget)
        {
            BeginActivationIfDormant();
            return;
        }

        // Immediately acquire the player as the active target so EvaluateActiveTarget
        // takes over next tick and uses the aggro-bypass path.
        IsReturningHome = false;
        LeashedTargetIdValue = 0;
        LeashReengageLockoutTimer = TickTimer.None;
        _currentTarget = new EnemyTargetReference(attackerId, attackerTransform);
        _pursuitLostTickCount = 0;
        AggroAlertTimer = TickTimer.CreateFromSeconds(Runner, _aggroAlertDuration);
        BeginActivationIfDormant();
        if (!hadValidActiveTarget)
        {
            _targetAcquisitionListener?.OnTargetAcquiredFromPassive(attackerId, attackerTransform, fromSharedAlert: false);
        }
    }

    /// <summary>
    /// Receives a shared encounter alert from an ally (GD-28 §6, CA-02).
    /// Wakes only passive enemies with no active valid target; selects the closest valid visible target
    /// or falls back to the alerted attacker within leash without forcing shared targets.
    /// </summary>
    public bool TryReceiveEncounterAlertAuthoritative(EntityId alertedTargetId, Transform alertedTargetTransform)
    {
        if (!HasStateAuthority || !enabled || (_characterBase != null && !_characterBase.IsAlive))
        {
            return false;
        }

        if (TryGetCurrentTarget(out EntityId existingId, out _) && TryResolveEligibleTarget(existingId))
        {
            return false;
        }

        // Prefer this enemy's own closest valid target in detection range.
        if (TryFindVisibleTarget(default, out EntityId ownId, out Transform ownTransform))
        {
            IsReturningHome = false;
            LeashedTargetIdValue = 0;
            LeashReengageLockoutTimer = TickTimer.None;
            _currentTarget = new EnemyTargetReference(ownId, ownTransform);
            _pursuitLostTickCount = 0;
            if (_aggroAlertDuration > 0f && Runner != null)
            {
                AggroAlertTimer = TickTimer.CreateFromSeconds(Runner, _aggroAlertDuration);
            }
            BeginActivationIfDormant();
            _targetAcquisitionListener?.OnTargetAcquiredFromPassive(ownId, ownTransform, fromSharedAlert: true);
            return true;
        }

        if (alertedTargetId.Value == 0 || alertedTargetTransform == null || !TryResolveEligibleTarget(alertedTargetId))
        {
            return false;
        }

        if (ShouldBlockReengage(alertedTargetId) ||
            EnemyLeashRules.IsBeyondLeash(alertedTargetTransform.position, HomeAreaPosition, _leashRadius))
        {
            return false;
        }

        IsReturningHome = false;
        LeashedTargetIdValue = 0;
        LeashReengageLockoutTimer = TickTimer.None;
        _currentTarget = new EnemyTargetReference(alertedTargetId, alertedTargetTransform);
        _pursuitLostTickCount = 0;
        if (_aggroAlertDuration > 0f && Runner != null)
        {
            AggroAlertTimer = TickTimer.CreateFromSeconds(Runner, _aggroAlertDuration);
        }
        BeginActivationIfDormant();
        _targetAcquisitionListener?.OnTargetAcquiredFromPassive(alertedTargetId, alertedTargetTransform, fromSharedAlert: true);
        return true;
    }

    /// <summary>
    /// Attempts to retrieve the current canonical target identity and transform reference.
    /// Returns a snapshot without mutating internal state.
    /// </summary>
    /// <param name="targetId">Outputs the stored target EntityId.</param>
    /// <param name="targetTransform">Outputs the cached Transform (may be null if destroyed).</param>
    /// <returns>
    /// <see langword="true"/> when the stored ID is non-zero and Transform is not null.
    /// </returns>
    public bool TryGetCurrentTarget(out EntityId targetId, out Transform targetTransform)
    {
        targetId = _currentTarget.Id;
        targetTransform = _currentTarget.Transform == null ? null : _currentTarget.Transform;
        return targetId.Value != 0 && targetTransform != null;
    }

    /// <summary>
    /// Clears the current target only when the expected ID matches the stored one.
    /// Protects newly acquired targets from late invalidations triggered by a previous target.
    /// Requires State Authority when the object is valid and in a live session.
    /// </summary>
    /// <param name="expectedTargetId">The entity ID expected to be invalidated.</param>
    /// <returns>
    /// <see langword="true"/> when the stored target matched and was cleared.
    /// </returns>
    public bool TryInvalidateCurrentTarget(EntityId expectedTargetId)
    {
        if (Object != null && Object.IsValid && !HasStateAuthority)
        {
            return false;
        }

        if (expectedTargetId.Value == 0)
        {
            return false;
        }

        if (_currentTarget.Id != expectedTargetId)
        {
            return false;
        }

        ClearCurrentTarget();
        return true;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Sensor evaluation (State Authority only, called once per tick)
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Updates IsOnPursuit and IsAttacking based on the current target state.
    /// Exactly one write to each flag per tick.
    ///
    /// When a target is active, evaluates distance and LOS directly (O(1)).
    /// When no target is active, runs a periodic OverlapCircle scan.
    /// </summary>
    private void EvaluateSensors()
    {
        bool hasActiveTarget = TryGetCurrentTarget(out EntityId currentTargetId, out Transform currentTargetTransform);

        if (hasActiveTarget)
        {
            EvaluateActiveTarget(currentTargetId, currentTargetTransform);
        }
        else
        {
            // currentTargetId may be non-zero with a destroyed Transform (stale reference).
            if (currentTargetId.Value != 0)
            {
                ClearCurrentTarget();
            }

            IsOnPursuit = false;
            IsAttacking = false;

            if (!IsActivating && IsReturningHome && EnemyLeashRules.HasArrivedAtHome(transform.position, HomeAreaPosition, _homeArrivalRadius))
            {
                CompleteReturnHome();
            }

            // Scan for new targets on a throttled interval to avoid OverlapCircle every tick.
            if (_scanTimer.ExpiredOrNotRunning(Runner))
            {
                ScanForTargets();
                if (!TryGetCurrentTarget(out _, out _))
                {
                    EvaluateHeardNoise();
                }
                else
                {
                    _hasNoiseInvestigation = false;
                }
                _scanTimer = TickTimer.CreateFromSeconds(Runner, _scanInterval);
            }
        }
    }

    /// <summary>
    /// Queries the runner-scoped gameplay <see cref="NoisePerceptionRegistry"/> (independent of client audio
    /// volume) so enemies react to nearby footsteps, combat, heavy impacts, and floor ruptures (Doc 24 §9.1, CA-11).
    /// Communicates ONLY event position and cota — never reveals emitter identity.
    /// </summary>
    private void EvaluateHeardNoise()
    {
        if (_entityRegistry == null || Runner == null) return;

        SpatialIdentity listenerIdentity = _elevationController != null
            ? _elevationController.SpatialIdentity
            : SpatialIdentity.DefaultBase(transform.position);
        ElevationConfig elevCfg = _elevationController != null ? _elevationController.Config : null;
        int currentTick = Runner.Tick;

        if (_entityRegistry.NoiseRegistry.TryFindStrongestDetectableNoise(
                in listenerIdentity,
                currentTick,
                NoiseMaxAgeTicks,
                NoiseHearingThreshold,
                barrierCounter: CountElevationNoiseBarriers,
                out NoiseEvent strongestNoise,
                out _,
                elevCfg))
        {
            _hasNoiseInvestigation = true;
            _noiseInvestigatePosition = strongestNoise.Position;
            _noiseInvestigateBand = strongestNoise.Band;
            _noiseInvestigateEndTick = currentTick + NoiseInvestigationDurationTicks;
        }
    }

    /// <summary>
    /// Counts solid elevation barriers between a listener and a noise event (Doc 24 §9.1, TASK-359).
    /// Returns 0 when an open vertical connection (structural stair, open floor aperture, or deployed
    /// ladder/rope) bridges both bands within local proximity; otherwise returns the band delta.
    /// </summary>
    internal static int CountElevationNoiseBarriers(SpatialIdentity listener, NoiseEvent ev)
    {
        if (listener.FloorIndex != ev.FloorIndex)
        {
            return 2;
        }

        int bandDelta = ElevationMath.BandDelta(listener.EffectiveBand, ev.Band);
        if (bandDelta == 0)
        {
            return 0;
        }

        ElevationBand low = listener.EffectiveBand < ev.Band ? listener.EffectiveBand : ev.Band;
        ElevationBand high = listener.EffectiveBand > ev.Band ? listener.EffectiveBand : ev.Band;
        const float MaxConnectionProximitySqr = 64f; // 8m proximity to either listener or noise origin

        var stairs = StructuralStairZone.Active;
        for (int i = 0; i < stairs.Count; i++)
        {
            StructuralStairZone stair = stairs[i];
            if (stair == null || stair.FloorIndex != listener.FloorIndex) continue;
            if (stair.LowerBand <= low && stair.UpperBand >= high)
            {
                Vector2 mid = (stair.LowerAnchorWorld + stair.UpperAnchorWorld) * 0.5f;
                if ((mid - listener.Position).sqrMagnitude <= MaxConnectionProximitySqr ||
                    (mid - ev.Position).sqrMagnitude <= MaxConnectionProximitySqr)
                {
                    return 0;
                }
            }
        }

        var floors = NetworkBreakableFloor.Active;
        for (int i = 0; i < floors.Count; i++)
        {
            NetworkBreakableFloor bf = floors[i];
            if (bf == null || !bf.IsOpenAperture || bf.FloorIndex != listener.FloorIndex) continue;
            if (bf.LowerBand <= low && bf.UpperBand >= high)
            {
                Vector2 pos = bf.transform.position;
                if ((pos - listener.Position).sqrMagnitude <= MaxConnectionProximitySqr ||
                    (pos - ev.Position).sqrMagnitude <= MaxConnectionProximitySqr)
                {
                    return 0;
                }
            }
        }

        var connections = NetworkDeployableConnection.Active;
        for (int i = 0; i < connections.Count; i++)
        {
            NetworkDeployableConnection conn = connections[i];
            if (conn == null || !conn.IsInstalled || conn.FloorIndex != listener.FloorIndex) continue;
            if (conn.LowerBand <= low && conn.UpperBand >= high)
            {
                Vector2 pos = conn.transform.position;
                if ((pos - listener.Position).sqrMagnitude <= MaxConnectionProximitySqr ||
                    (pos - ev.Position).sqrMagnitude <= MaxConnectionProximitySqr)
                {
                    return 0;
                }
            }
        }

        return bandDelta;
    }

    /// <summary>
    /// Validates the active target and updates IsOnPursuit / IsAttacking.
    /// Runs every tick when a target is already acquired (no OverlapCircle needed).
    /// Evaluates Leash with priority over aggro and handles grace period for LOS loss.
    /// </summary>
    private bool IsTargetOnSameElevation(EntityId targetId, Vector2 targetPosition)
    {
        if (_elevationController == null || _entityRegistry == null)
        {
            return true;
        }

        SpatialIdentity observer = _elevationController.SpatialIdentity;
        SpatialIdentity target = _entityRegistry.ResolveSpatialIdentityOrDefault(targetId, targetPosition);
        return observer.FloorIndex == target.FloorIndex && observer.EffectiveBand == target.EffectiveBand;
    }

    private void EvaluateActiveTarget(EntityId targetId, Transform targetTransform)
    {
        // Validate target is still eligible (alive, damageable).
        if (!TryResolveEligibleTarget(targetId))
        {
            if (_searchAlternativeTargetBeforeReturn && TrySwitchToAlternativeTarget(targetId))
            {
                return;
            }

            AbandonTargetAndBeginReturn(leashedTargetId: default);
            return;
        }

        Vector2 enemyPos = transform.position;
        Vector2 targetPos = targetTransform.position;

        // Leash takes absolute priority over aggro to prevent indefinite kiting (Doc 10 §10.1 / TASK-314).
        if (EnemyLeashRules.IsBeyondLeash(enemyPos, HomeAreaPosition, _leashRadius))
        {
            AbandonTargetAndBeginReturn(leashedTargetId: targetId);
            return;
        }

        float distance = Vector2.Distance(enemyPos, targetPos);

        bool isPreparingAttack = _combatAIController != null && _combatAIController.IsPreparingAttack;
        bool isAttackLocked = _combatAIController != null && _combatAIController.IsAttackSequenceActive;
        if (_targetReevaluationIntervalSeconds > 0f && Runner != null && !isAttackLocked)
        {
            _targetReevaluationRemainingSeconds -= Runner.DeltaTime;
            if (_targetReevaluationRemainingSeconds <= 0f)
            {
                _targetReevaluationRemainingSeconds = _targetReevaluationIntervalSeconds;
                if (TryFindCloserVisiblePlayer(targetId, distance, out EntityId closerId, out Transform closerTransform))
                {
                    targetId = closerId;
                    targetTransform = closerTransform;
                    _currentTarget = new EnemyTargetReference(closerId, closerTransform);
                    targetPos = closerTransform.position;
                    distance = Vector2.Distance(enemyPos, targetPos);
                    _pursuitLostTickCount = 0;
                    _pathfindingNavigator?.InvalidatePath();
                }
            }
        }

        bool aggroActive = _aggroAlertDuration > 0f && !AggroAlertTimer.ExpiredOrNotRunning(Runner);
        bool rawHasLOS = HasLineOfSightToTarget(targetId, targetPos);
        if (rawHasLOS)
        {
            _lastKnownTargetPosition = targetPos;
            _hasLastKnownTargetPosition = true;
            _isTargetOutOfSight = false;
        }
        else
        {
            _isTargetOutOfSight = true;
        }

        bool sameElevation = !_requireSameElevationForAttack || IsTargetOnSameElevation(targetId, targetPos);
        bool hasLOS = rawHasLOS && sameElevation;
        bool isStunned = _stun != null && _stun.IsActive;
        bool wasAttacking = IsAttacking;
        bool minStayActive = wasAttacking && _minAttackStateDurationSeconds > 0f && !MinAttackStayTimer.ExpiredOrNotRunning(Runner);

        float effectiveAttackRange = EnemyRangeHysteresisRules.ResolveEffectiveAttackRange(
            wasAttacking,
            _attackRange,
            _attackExitRangeMargin,
            minStayActive,
            _disengageRange);

        // Ranged positioning (TASK-319 / US-105): preferred combat band, cooldown spacing, retreat, and LOS vantage search.
        if (_useRangedPositioning && distance <= _disengageRange)
        {
            if (TryEvaluateRangedPositioning(enemyPos, targetPos, distance, hasLOS, effectiveAttackRange, isStunned, wasAttacking, isPreparingAttack))
            {
                return;
            }
        }
        else
        {
            _isRangedRetreating = false;
            _hasActiveRangedDestination = false;
        }

        if (_chaseDuringAttackCooldown &&
            !_useRangedPositioning &&
            _combatAIController != null &&
            _combatAIController.HasActiveAttackCooldown &&
            !isAttackLocked &&
            hasLOS &&
            distance <= _disengageRange)
        {
            _pursuitLostTickCount = 0;
            IsOnPursuit = true;
            IsAttacking = false;
            MinAttackStayTimer = TickTimer.None;
            return;
        }

        int effectiveGraceTicks = _lostTargetSearchDurationSeconds > 0f && Runner != null
            ? Mathf.Max(_pursuitLostGraceTicks, Mathf.CeilToInt(_lostTargetSearchDurationSeconds * Runner.TickRate))
            : _pursuitLostGraceTicks;

        EnemyTargetEngagementDecision decision = EnemyVisionRules.EvaluateTargetEngagement(
            distance,
            _disengageRange,
            effectiveAttackRange,
            hasLOS,
            aggroActive,
            isStunned,
            _pursuitLostTickCount,
            effectiveGraceTicks);

        if (decision.DropTarget)
        {
            if (_searchAlternativeTargetBeforeReturn && TrySwitchToAlternativeTarget(targetId))
            {
                return;
            }

            AbandonTargetAndBeginReturn(leashedTargetId: default);
            return;
        }

        if (decision.ShouldClearAggro)
        {
            AggroAlertTimer = default;
        }

        if (!wasAttacking && decision.IsAttacking && _minAttackStateDurationSeconds > 0f)
        {
            MinAttackStayTimer = TickTimer.CreateFromSeconds(Runner, _minAttackStateDurationSeconds);
        }
        else if (!decision.IsAttacking)
        {
            MinAttackStayTimer = TickTimer.None;
        }

        _pursuitLostTickCount = decision.NextPursuitLostTickCount;
        if (IsActivating)
        {
            IsOnPursuit = false;
            IsAttacking = false;
            return;
        }

        IsOnPursuit = decision.IsOnPursuit;
        IsAttacking = decision.IsAttacking;
    }

    /// <summary>
    /// Scans for player targets using a non-allocating OverlapCircle.
    /// Selects the best candidate deterministically: closest distance, with EntityId.Value
    /// as a stable tiebreaker. Does not depend on the order OverlapCircleNonAlloc returns colliders.
    /// </summary>
    private void ScanForTargets()
    {
        float maxScanRadius = _detectionRange * 1.5f;
        int hitCount = Physics2D.OverlapCircleNonAlloc(
            transform.position,
            maxScanRadius,
            _overlapBuffer,
            _playerLayer);

        EntityId bestId = default;
        Transform bestTransform = null;
        float bestDistance = float.MaxValue;

        for (int i = 0; i < hitCount; i++)
        {
            Collider2D col = _overlapBuffer[i];
            if (col == null)
            {
                continue;
            }

            if (!_entityRegistry.TryGetEntityId(col, out EntityId candidateId))
            {
                continue;
            }

            // Skip additional colliders belonging to the same entity already selected.
            // Entities register multiple colliders (body + hitboxes); only process each entity once.
            if (candidateId == bestId)
            {
                continue;
            }

            if (!TryResolveEligibleTarget(candidateId))
            {
                continue;
            }

            if (ShouldBlockReengage(candidateId))
            {
                continue;
            }

            // Use the collider's root transform to measure distance from the entity's origin,
            // not from a potentially offset hitbox child.
            Transform candidateTransform = col.attachedRigidbody != null
                ? col.attachedRigidbody.transform
                : col.transform;

            Vector2 candidatePos = candidateTransform.position;
            Vector2 enemyPos = transform.position;

            float distance = Vector2.Distance(enemyPos, candidatePos);

            float effectiveDetectionRange = _detectionRange;
            float evaluatedDistance = distance;
            if (_entityRegistry.TryGetCharacter(candidateId, out ICharacter candidateCharacter) &&
                candidateCharacter is PlayerCharacter playerCandidate &&
                playerCandidate.PassiveEffectsController != null &&
                playerCandidate.PassiveEffectsController.HasFamineIdol)
            {
                float aggroMult = playerCandidate.PassiveEffectsController.AggroRangeMultiplier;
                effectiveDetectionRange *= aggroMult;
                evaluatedDistance /= aggroMult;
            }

            if (distance > effectiveDetectionRange)
            {
                continue;
            }

            // Elevation-aware LOS check: ignores walls on other floors and enforces cross-cota solid-floor occlusion.
            bool hasLOS = HasLineOfSightToTarget(candidateId, candidatePos);
            if (!hasLOS)
            {
                continue;
            }

            // Deterministic selection: prefer closer target; break ties by EntityId.Value.
            bool betterCandidate = evaluatedDistance < bestDistance
                || (Mathf.Approximately(evaluatedDistance, bestDistance) && candidateId.Value < bestId.Value);

            if (betterCandidate)
            {
                bestId = candidateId;
                bestTransform = candidateTransform;
                bestDistance = evaluatedDistance;
            }
        }

        if (bestId.Value != 0 && bestTransform != null)
        {
            bool wasPassive = !TryGetCurrentTarget(out _, out _);
            IsReturningHome = false;
            LeashedTargetIdValue = 0;
            LeashReengageLockoutTimer = TickTimer.None;
            _currentTarget = new EnemyTargetReference(bestId, bestTransform);
            BeginActivationIfDormant();
            if (wasPassive)
            {
                _targetAcquisitionListener?.OnTargetAcquiredFromPassive(bestId, bestTransform, fromSharedAlert: false);
            }
            // ScanTimer will restart on the next EvaluateSensors call with no target;
            // since we now have a target, EvaluateActiveTarget takes over next tick.
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Facing and movement direction computation
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Writes the replicated facing direction for this tick.
    ///
    /// <para>
    /// While attacking, <see cref="EnemyAttackState"/> holds the enemy stationary by disabling
    /// <see cref="IsControlEnabled"/>, so the movement direction stops being a valid facing
    /// source. Facing is then resolved straight toward the target's current position, letting a
    /// stationary enemy keep tracking a moving player. Movement itself stays disabled.
    /// </para>
    /// <para>
    /// The <paramref name="canMove"/> inversion matters: <see cref="IsAttacking"/> is a sensor
    /// written by <see cref="EvaluateActiveTarget"/> as soon as the target enters
    /// <see cref="_attackRange"/>, which happens while the FSM is still in Chase and control is
    /// still enabled. Requiring movement to be disabled keeps pursuit facing under pathfinding
    /// until the enemy actually stops.
    /// </para>
    /// <para>
    /// <paramref name="isAlive"/> is required because sensors keep running after death, so
    /// <see cref="IsAttacking"/> can remain true on a corpse whose killer is still in range.
    /// </para>
    /// </summary>
    private void UpdateFacingDirection(Vector2 moveDirection, bool canMove, bool isAlive)
    {
        bool holdingFixedAim = _combatAIController != null &&
            (_combatAIController.IsHoldingFixedAimDuringPreparation || _combatAIController.IsSequentialAttackInProgress);
        if (isAlive && holdingFixedAim &&
            _combatAIController.PreparedAttackDirection.sqrMagnitude > ValidDirectionSqrThreshold)
        {
            _facing = _combatAIController.PreparedAttackDirection.normalized;
            return;
        }

        if (IsDormant || IsActivating || (_combatAIController != null && _combatAIController.IsInRecovery))
        {
            return;
        }

        if (isAlive &&
            canMove &&
            _shieldDefense != null &&
            _shieldDefense.IsShieldRaised &&
            _shieldDefense.ShouldFaceTargetWhileGuarding &&
            TryGetCurrentTarget(out EntityId guardTargetId, out Transform guardTargetTransform) &&
            HasLineOfSightToTarget(guardTargetId, guardTargetTransform.position) &&
            PlayerAimMath.TryResolveDirection(
                transform.position,
                guardTargetTransform.position,
                out Vector2 guardTargetDirection))
        {
            _facing = EnemyLocomotionRules.RotateDirectionTowards(
                _facing,
                guardTargetDirection,
                _turnSpeedDegreesPerSecond,
                Runner.DeltaTime);
            return;
        }

        if (isAlive &&
            !canMove &&
            IsAttacking &&
            !holdingFixedAim &&
            TryGetCurrentTarget(out _, out Transform targetTransform) &&
            PlayerAimMath.TryResolveDirection(
                transform.position,
                targetTransform.position,
                out Vector2 targetDirection))
        {
            _facing = EnemyLocomotionRules.RotateDirectionTowards(
                _facing,
                targetDirection,
                _turnSpeedDegreesPerSecond,
                Runner.DeltaTime);
            return;
        }

        if (canMove && moveDirection.sqrMagnitude > ValidDirectionSqrThreshold)
        {
            _facing = EnemyLocomotionRules.RotateDirectionTowards(
                _facing,
                moveDirection.normalized,
                _turnSpeedDegreesPerSecond,
                Runner.DeltaTime);
        }
    }

    /// <summary>
    /// Returns the normalized movement direction for this tick.
    /// Pursues the active target when IsOnPursuit is true.
    /// Patrols when IsPatrolActive is true.
    /// Returns zero when neither pursuit nor patrol direction is applicable.
    /// Applies obstacle avoidance steering to the chosen direction.
    /// </summary>
    private Vector2 ComputeMoveDirection()
    {
        Vector2 intendedDir = Vector2.zero;
        Vector2 targetPos = transform.position;
        bool hasTarget = TryGetCurrentTarget(out _, out Transform activeTargetTransform);
        bool isPursuingOrHarassing = (IsOnPursuit || (_keepMovingWhileAttacking && IsAttacking)) && hasTarget;
        bool isPatrolling = false;

        if (isPursuingOrHarassing)
        {
            _hasNoiseInvestigation = false;
            targetPos = activeTargetTransform.position;
            intendedDir = ComputePursuitDirection(activeTargetTransform);
        }
        else if (IsReturningHome)
        {
            targetPos = HomeAreaPosition;
            intendedDir = ComputeReturnHomeDirection();
        }
        else if (_hasNoiseInvestigation)
        {
            intendedDir = ComputeNoiseInvestigationDirection(out targetPos);
        }
        else if (IsPatrolActive)
        {
            isPatrolling = true;
            if (_patrolRoute != null && _patrolRoute.HasWaypoints && _patrolRoute.TryGetWaypoint(PatrolWaypointIndex, out Transform waypoint))
            {
                targetPos = waypoint.position;
                intendedDir = ComputePatrolDirection();
            }
            else if (_enableHomeAreaErraticPatrol)
            {
                targetPos = HomeAreaPosition;
            }
        }

        if (_steeringModifier != null)
        {
            bool isCooldownActive = _combatAIController != null && _combatAIController.HasActiveAttackCooldown;
            int currentTick = Runner != null ? (int)Runner.Tick : 0;
            intendedDir = _steeringModifier.ModifyMoveDirection(
                intendedDir,
                isPatrolling,
                isPursuingOrHarassing,
                IsReturningHome,
                isCooldownActive,
                hasTarget,
                hasTarget ? (Vector2)activeTargetTransform.position : targetPos,
                HomeAreaPosition,
                currentTick);
        }

        if (_enableCrowdSeparation &&
            _crowdCoordinator != null &&
            intendedDir.sqrMagnitude > ValidDirectionSqrThreshold)
        {
            Vector2 separation = _crowdCoordinator.ComputeSeparation(
                this,
                intendedDir,
                _separationRadius,
                _separationStrength,
                _pathfindingNavigator != null ? _pathfindingNavigator.Grid : null);

            intendedDir = EnemyCrowdRules.BlendDirectionWithSeparation(intendedDir, separation);
        }

        if (_enableObstacleAvoidance && intendedDir.sqrMagnitude > ValidDirectionSqrThreshold && _characterBase != null)
        {
            return _obstacleAvoidance.Steer(
                transform.position,
                targetPos,
                intendedDir,
                in _avoidanceSettings,
                (int)_characterBase.Id.Value,
                ElevationFloorIndex,
                ElevationEffectiveBand);
        }

        return intendedDir;
    }

    private Vector2 ComputePatrolDirection()
    {
        if (!HasPatrolRoute)
        {
            return Vector2.zero;
        }

        if (!PatrolWaitTimer.ExpiredOrNotRunning(Runner))
        {
            return Vector2.zero;
        }

        if (_patrolRoute.TryGetWaypoint(PatrolWaypointIndex, out Transform waypoint))
        {
            Vector2 toWaypoint = (Vector2)waypoint.position - (Vector2)transform.position;
            bool reachedByDistance = toWaypoint.sqrMagnitude < _waypointReachRadius * _waypointReachRadius;
            bool reachedOrStuckByNavigator = _pathfindingNavigator != null &&
                (_pathfindingNavigator.HasReachedDestination || _pathfindingNavigator.IsStuck);

            if (reachedByDistance || reachedOrStuckByNavigator)
            {
                PatrolWaypointIndex = (PatrolWaypointIndex + 1) % _patrolRoute.Count;
                _pathfindingNavigator?.InvalidatePath();
                
                if (_waypointWaitTime > 0f && !reachedOrStuckByNavigator)
                {
                    PatrolWaitTimer = TickTimer.CreateFromSeconds(Runner, _waypointWaitTime);
                    return Vector2.zero;
                }
                
                // Recalculate direction towards the new waypoint immediately to avoid a 1-tick stop.
                if (_patrolRoute.TryGetWaypoint(PatrolWaypointIndex, out Transform nextWaypoint))
                {
                    toWaypoint = (Vector2)nextWaypoint.position - (Vector2)transform.position;
                    if (_pathfindingNavigator != null)
                    {
                        return _pathfindingNavigator.GetDirectionToTarget(
                            transform.position, nextWaypoint.position, Runner.Tick);
                    }
                    return toWaypoint.normalized;
                }
            }
            
            if (_pathfindingNavigator != null)
            {
                Vector2 navDir = _pathfindingNavigator.GetDirectionToTarget(
                    transform.position, waypoint.position, Runner.Tick);

                // If the query itself immediately marked arrival or stuck, advance on the next tick cleanly.
                if (_pathfindingNavigator.HasReachedDestination || _pathfindingNavigator.IsStuck)
                {
                    PatrolWaypointIndex = (PatrolWaypointIndex + 1) % _patrolRoute.Count;
                    _pathfindingNavigator.InvalidatePath();
                    return Vector2.zero;
                }

                return navDir;
            }

            return toWaypoint.normalized;
        }

        return Vector2.zero;
    }

    /// <summary>
    /// Returns the normalized direction from the enemy toward the active target (or its assigned
    /// surround slot / Ranged tactical position).
    /// </summary>
    private Vector2 ComputePursuitDirection(Transform target)
    {
        Vector2 navigationGoal = _isTargetOutOfSight &&
            _hasLastKnownTargetPosition &&
            _lostTargetSearchDurationSeconds > 0f
                ? _lastKnownTargetPosition
                : (Vector2)target.position;

        if (_useRangedPositioning && _hasActiveRangedDestination)
        {
            navigationGoal = _activeRangedDestination;
        }
        else if (UsesSurroundSlots && _crowdCoordinator != null && _currentTarget.Id.Value != 0)
        {
            if (_crowdCoordinator.TryResolveSurroundSlot(
                this,
                _currentTarget.Id,
                target.position,
                _surroundSlotRadius,
                _maxSurroundSlots,
                _pathfindingNavigator != null ? _pathfindingNavigator.Grid : null,
                _obstacleLayer,
                out Vector2 slotPosition))
            {
                navigationGoal = slotPosition;
            }
        }

        Vector2 toGoal = navigationGoal - (Vector2)transform.position;
        if (toGoal.sqrMagnitude < ValidDirectionSqrThreshold)
        {
            return Vector2.zero;
        }

        if (_pathfindingNavigator != null)
        {
            ElevationBand targetBand = _entityRegistry != null && _currentTarget.Id.Value != 0
                ? _entityRegistry.ResolveSpatialIdentityOrDefault(_currentTarget.Id, navigationGoal).EffectiveBand
                : ElevationEffectiveBand;
            Vector2 dir = _pathfindingNavigator.GetDirectionToTarget(
                transform.position, navigationGoal, Runner.Tick, targetBand, _verticalCapabilities,
                PathRequestActivity.Pursuit);

            if (_pathfindingNavigator.IsStuck && !IsAttacking)
            {
                if (_useRangedPositioning && _hasActiveRangedDestination)
                {
                    _hasActiveRangedDestination = false;
                    _isRangedRetreating = false;
                    _pathfindingNavigator.InvalidatePath();
                    return Vector2.zero;
                }

                AbandonTargetAndBeginReturn(leashedTargetId: _currentTarget.Id);
                return Vector2.zero;
            }

            return dir;
        }

        return toGoal.normalized;
    }

    private bool TryEvaluateRangedPositioning(
        Vector2 enemyPos,
        Vector2 targetPos,
        float distance,
        bool hasLOS,
        float effectiveAttackRange,
        bool isStunned,
        bool wasAttacking,
        bool isPreparingAttack)
    {
        if (isPreparingAttack)
        {
            _hasActiveRangedDestination = false;
            return false;
        }

        PathfindingGrid grid = _pathfindingNavigator != null ? _pathfindingNavigator.Grid : null;
        byte enemyFloor = ElevationFloorIndex;
        ElevationBand enemyBand = ElevationEffectiveBand;
        bool IsWalkable(Vector2 pos) => grid == null || !grid.IsBuilt || grid.IsWalkableWorldPosition(pos, enemyBand);
        bool HasLos(Vector2 from, Vector2 to) => EnemyVisionRules.HasLineOfSightOnBand(enemyFloor, enemyBand, from, to, _obstacleLayer);

        EnemyRangedMovementIntent intent = EnemyRangedPositioningRules.EvaluateIntent(
            distance,
            hasLOS,
            _rangedRetreatDistance,
            _rangedPreferredMinDistance,
            effectiveAttackRange,
            _isRangedRetreating);

        if (intent == EnemyRangedMovementIntent.Retreat)
        {
            if (EnemyRangedPositioningRules.ShouldKeepActiveDestination(
                    _hasActiveRangedDestination, enemyPos, _activeRangedDestination,
                    _waypointReachRadius, HomeAreaPosition, _leashRadius, IsWalkable))
            {
                return ApplyRangedMovementOverride(isRetreating: true, hasDestination: true, _activeRangedDestination);
            }

            if (EnemyRangedPositioningRules.TryComputeRetreatDestination(
                enemyPos,
                targetPos,
                HomeAreaPosition,
                _leashRadius,
                _rangedRetreatStepDistance,
                IsWalkable,
                HasLos,
                out Vector2 retreatPos))
            {
                return ApplyRangedMovementOverride(isRetreating: true, hasDestination: true, retreatPos);
            }

            // Cornered against wall/leash with clear LOS: hold position and fire back.
            _isRangedRetreating = false;
            _hasActiveRangedDestination = false;
            return false;
        }

        if (intent == EnemyRangedMovementIntent.RepositionForLos)
        {
            if (EnemyRangedPositioningRules.ShouldKeepActiveDestination(
                    _hasActiveRangedDestination, enemyPos, _activeRangedDestination,
                    _waypointReachRadius, HomeAreaPosition, _leashRadius, IsWalkable) &&
                HasLos(_activeRangedDestination, targetPos))
            {
                return ApplyRangedMovementOverride(isRetreating: false, hasDestination: true, _activeRangedDestination);
            }

            if (EnemyRangedPositioningRules.TryFindVantagePointWithLos(
                enemyPos,
                targetPos,
                HomeAreaPosition,
                _leashRadius,
                _rangedPreferredMinDistance,
                _attackRange,
                _rangedVantageSearchRadius,
                IsWalkable,
                HasLos,
                out Vector2 vantagePos))
            {
                return ApplyRangedMovementOverride(isRetreating: false, hasDestination: true, vantagePos);
            }

            // No vantage point found around cover: fall through to standard LOS grace/disengage.
            _isRangedRetreating = false;
            _hasActiveRangedDestination = false;
            return false;
        }

        bool hasActiveCooldown = _combatAIController != null && _combatAIController.HasActiveAttackCooldown;
        EnemyRangedMovementIntent cooldownIntent = EnemyRangedPositioningRules.EvaluateCooldownSpacingIntent(
            distance,
            _rangedOptimalDistance,
            hasLOS,
            hasActiveCooldown,
            isPreparingAttack,
            _positionToOptimalRangeOnCooldown);

        if (cooldownIntent == EnemyRangedMovementIntent.Approach)
        {
            return ApplyRangedMovementOverride(isRetreating: false, hasDestination: false, default);
        }

        if (cooldownIntent == EnemyRangedMovementIntent.Retreat)
        {
            if (EnemyRangedPositioningRules.ShouldKeepActiveDestination(
                    _hasActiveRangedDestination, enemyPos, _activeRangedDestination,
                    _waypointReachRadius, HomeAreaPosition, _leashRadius, IsWalkable))
            {
                return ApplyRangedMovementOverride(isRetreating: false, hasDestination: true, _activeRangedDestination);
            }

            if (EnemyRangedPositioningRules.TryComputeRetreatDestination(
                enemyPos,
                targetPos,
                HomeAreaPosition,
                _leashRadius,
                _rangedRetreatStepDistance,
                IsWalkable,
                HasLos,
                out Vector2 spacingRetreatPos))
            {
                return ApplyRangedMovementOverride(isRetreating: false, hasDestination: true, spacingRetreatPos);
            }
        }

        _isRangedRetreating = false;
        _hasActiveRangedDestination = false;
        return false;
    }

    private bool ApplyRangedMovementOverride(bool isRetreating, bool hasDestination, Vector2 destination)
    {
        _isRangedRetreating = isRetreating;
        _hasActiveRangedDestination = hasDestination;
        if (hasDestination)
        {
            _activeRangedDestination = destination;
        }

        _pursuitLostTickCount = 0;
        IsOnPursuit = true;
        IsAttacking = false;
        MinAttackStayTimer = TickTimer.None;
        return true;
    }

    private Vector2 ComputeReturnHomeDirection()
    {
        Vector2 myPos = transform.position;
        if (EnemyLeashRules.HasArrivedAtHome(myPos, HomeAreaPosition, _homeArrivalRadius))
        {
            CompleteReturnHome();
            return Vector2.zero;
        }

        if (_pathfindingNavigator != null)
        {
            Vector2 dir = _pathfindingNavigator.GetDirectionToTarget(
                myPos, HomeAreaPosition, Runner.Tick, _homeAreaBand, _verticalCapabilities);
            if (_pathfindingNavigator.HasReachedDestination)
            {
                CompleteReturnHome();
                return Vector2.zero;
            }

            if (_pathfindingNavigator.IsStuck || _pathfindingNavigator.LastSearchHitIterationLimit)
            {
                EstablishSafeAlternativeHomeAnchor();
                CompleteReturnHome();
                return Vector2.zero;
            }
            return dir;
        }

        Vector2 toHome = HomeAreaPosition - myPos;
        return toHome.sqrMagnitude > ValidDirectionSqrThreshold ? toHome.normalized : Vector2.zero;
    }

    private Vector2 ComputeNoiseInvestigationDirection(out Vector2 goalPos)
    {
        goalPos = _noiseInvestigatePosition;
        if (Runner == null || (int)Runner.Tick >= _noiseInvestigateEndTick)
        {
            _hasNoiseInvestigation = false;
            return Vector2.zero;
        }

        Vector2 myPos = transform.position;
        bool sameBand = ElevationEffectiveBand == _noiseInvestigateBand;
        if (sameBand && (goalPos - myPos).sqrMagnitude <= _waypointReachRadius * _waypointReachRadius * 2.25f)
        {
            _hasNoiseInvestigation = false;
            return Vector2.zero;
        }

        if (EnemyLeashRules.IsBeyondLeash(myPos, HomeAreaPosition, _leashRadius))
        {
            _hasNoiseInvestigation = false;
            return Vector2.zero;
        }

        if (_pathfindingNavigator != null)
        {
            Vector2 dir = _pathfindingNavigator.GetDirectionToTarget(
                myPos, goalPos, Runner.Tick, _noiseInvestigateBand, _verticalCapabilities);
            if (_pathfindingNavigator.HasReachedDestination || _pathfindingNavigator.IsStuck)
            {
                _hasNoiseInvestigation = false;
                return Vector2.zero;
            }
            return dir;
        }

        Vector2 toNoise = goalPos - myPos;
        return toNoise.sqrMagnitude > ValidDirectionSqrThreshold ? toNoise.normalized : Vector2.zero;
    }

    private void AbandonTargetAndBeginReturn(EntityId leashedTargetId)
    {
        ClearCurrentTarget();
        AggroAlertTimer = default;

        if (!EnemyLeashRules.HasArrivedAtHome(transform.position, HomeAreaPosition, _homeArrivalRadius))
        {
            IsReturningHome = true;
        }
        else
        {
            CompleteReturnHome();
        }

        if (leashedTargetId.Value != 0)
        {
            LeashedTargetIdValue = leashedTargetId.Value;
            LeashReengageLockoutTimer = _leashReengageCooldownSeconds > 0f
                ? TickTimer.CreateFromSeconds(Runner, _leashReengageCooldownSeconds)
                : TickTimer.None;
        }
    }

    private void BeginActivationIfDormant()
    {
        if (!ProjectGrimhold.Gameplay.Enemies.BoneGolem.BoneGolemActivationRules.ShouldBeginActivation(
                _startsDormant, IsDormant, IsActivating, hasTargetOrAggro: true))
        {
            return;
        }

        IsDormant = false;
        IsActivating = true;
        IsOnPursuit = false;
        IsAttacking = false;
        ActivationTimer = TickTimer.CreateFromSeconds(Runner, _activationDurationSeconds);
    }

    private bool IsSafeNonFragileRestPoint(Vector2 position, byte floorIndex, ElevationBand band)
    {
        if (Spawning.EnemySpawnSpatialRules.IsPointOnFragileFloor(position, floorIndex, band))
        {
            return false;
        }

        PathfindingGrid grid = _pathfindingNavigator != null ? _pathfindingNavigator.Grid : null;
        if (grid != null && grid.IsBuilt && !grid.IsWalkableWorldPosition(position, band))
        {
            return false;
        }

        return Spawning.EnemySpawnSpatialRules.HasClearanceAtPoint(position, 0.4f, _obstacleLayer, floorIndex, band);
    }

    private void EstablishSafeAlternativeHomeAnchor()
    {
        byte floorIdx = ElevationFloorIndex;
        ElevationBand currentBand = ElevationEffectiveBand;
        var currentIdentity = new SpatialIdentity(floorIdx, transform.position, currentBand, (float)currentBand);
        EnemyVerticalPursuitRules.TryResolveSafeAlternativeHomeAnchor(
            in currentIdentity,
            pos => IsSafeNonFragileRestPoint(pos, floorIdx, currentBand),
            out SpatialIdentity resolvedAnchor);

        HomeAreaPosition = resolvedAnchor.Position;
        _homeAreaBand = resolvedAnchor.EffectiveBand;
        _patrolRoute = FindClosestPatrolRoute(resolvedAnchor.Position, resolvedAnchor.FloorIndex, resolvedAnchor.EffectiveBand);
        PatrolWaypointIndex = 0;
    }

    private void CompleteReturnHome()
    {
        IsReturningHome = false;
        LeashedTargetIdValue = 0;
        LeashReengageLockoutTimer = TickTimer.None;
        _pathfindingNavigator?.InvalidatePath();

        if (ProjectGrimhold.Gameplay.Enemies.BoneGolem.BoneGolemActivationRules.ShouldReturnToDormant(
                _startsDormant, _returnToDormantOnHomeArrival, hasArrivedAtHome: true))
        {
            IsDormant = true;
            IsActivating = false;
            ActivationTimer = TickTimer.None;
        }
    }

    private bool ShouldBlockReengage(EntityId candidateId)
    {
        bool lockoutActive = _leashReengageCooldownSeconds > 0f
            && Runner != null
            && !LeashReengageLockoutTimer.ExpiredOrNotRunning(Runner);

        return EnemyLeashRules.ShouldBlockReengage(
            candidateId,
            new EntityId(LeashedTargetIdValue),
            IsReturningHome,
            lockoutActive,
            transform.position,
            HomeAreaPosition,
            _leashRadius,
            _leashReengageInnerFactor);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Internal helpers
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Clears the stored target reference and resets pursuit/attack flags.
    /// Also resets the grace tick counter.
    /// </summary>
    private void ClearCurrentTarget()
    {
        _currentTarget = default;
        _pursuitLostTickCount = 0;
        _targetReevaluationRemainingSeconds = 0f;
        _hasLastKnownTargetPosition = false;
        _isTargetOutOfSight = false;
        _isRangedRetreating = false;
        _hasActiveRangedDestination = false;

        _pathfindingNavigator?.InvalidatePath();

        if (Object != null && Object.IsValid)
        {
            IsOnPursuit = false;
            IsAttacking = false;
        }
    }

    private bool TryFindCloserVisiblePlayer(
        EntityId currentTargetId,
        float currentDistance,
        out EntityId closerId,
        out Transform closerTransform)
    {
        closerId = default;
        closerTransform = null;
        if (_entityRegistry == null)
        {
            return false;
        }

        float maxScanRadius = _detectionRange * 1.5f;
        int hitCount = Physics2D.OverlapCircleNonAlloc(
            transform.position,
            maxScanRadius,
            _overlapBuffer,
            _playerLayer);

        float bestDistance = currentDistance - 0.05f;
        for (int i = 0; i < hitCount; i++)
        {
            Collider2D col = _overlapBuffer[i];
            if (col == null || !_entityRegistry.TryGetEntityId(col, out EntityId candidateId) ||
                candidateId == currentTargetId || candidateId == closerId)
            {
                continue;
            }

            if (!TryResolveEligibleTarget(candidateId) || ShouldBlockReengage(candidateId))
            {
                continue;
            }

            Transform candidateTransform = col.attachedRigidbody != null
                ? col.attachedRigidbody.transform
                : col.transform;
            Vector2 candidatePos = candidateTransform.position;
            float distance = Vector2.Distance(transform.position, candidatePos);
            float effectiveDetectionRange = _detectionRange;
            if (_entityRegistry.TryGetCharacter(candidateId, out ICharacter candidateCharacter) &&
                candidateCharacter is PlayerCharacter playerCandidate &&
                playerCandidate.PassiveEffectsController != null &&
                playerCandidate.PassiveEffectsController.HasFamineIdol)
            {
                effectiveDetectionRange *= playerCandidate.PassiveEffectsController.AggroRangeMultiplier;
            }

            if (distance > effectiveDetectionRange || !HasLineOfSightToTarget(candidateId, candidatePos))
            {
                continue;
            }

            if (_requireSameElevationForAttack && !IsTargetOnSameElevation(candidateId, candidatePos))
            {
                continue;
            }

            if (distance < bestDistance)
            {
                bestDistance = distance;
                closerId = candidateId;
                closerTransform = candidateTransform;
            }
        }

        return closerId.Value != 0 && closerTransform != null;
    }

    /// <summary>
    /// Returns true when the entity identified by targetId is alive and can receive damage.
    /// </summary>
    private bool TryResolveEligibleTarget(EntityId targetId)
    {
        return targetId.Value != 0
            && _entityRegistry != null
            && _entityRegistry.TryGetCharacter(targetId, out ICharacter character)
            && character != null
            && character is PlayerCharacter
            && character.IsAlive
            && _entityRegistry.TryGetDamageable(targetId, out IDamageable damageable)
            && damageable != null
            && damageable.CanReceiveDamage;
    }

    private bool TrySwitchToAlternativeTarget(EntityId excludedId)
    {
        if (!TryFindVisibleTarget(excludedId, out EntityId altId, out Transform altTransform))
        {
            return false;
        }

        IsReturningHome = false;
        LeashedTargetIdValue = 0;
        LeashReengageLockoutTimer = TickTimer.None;
        _currentTarget = new EnemyTargetReference(altId, altTransform);
        _pursuitLostTickCount = 0;
        _pathfindingNavigator?.InvalidatePath();
        IsOnPursuit = true;
        IsAttacking = false;
        return true;
    }

    private bool TryFindVisibleTarget(EntityId excludedId, out EntityId bestId, out Transform bestTransform)
    {
        bestId = default;
        bestTransform = null;
        if (_entityRegistry == null)
        {
            return false;
        }

        float maxScanRadius = _detectionRange * 1.5f;
        int hitCount = Physics2D.OverlapCircleNonAlloc(
            transform.position,
            maxScanRadius,
            _overlapBuffer,
            _playerLayer);

        float bestDistance = float.MaxValue;
        Vector2 enemyPos = transform.position;

        for (int i = 0; i < hitCount; i++)
        {
            Collider2D col = _overlapBuffer[i];
            if (col == null) continue;
            if (!_entityRegistry.TryGetEntityId(col, out EntityId candidateId)) continue;
            if (candidateId == excludedId || candidateId == bestId) continue;
            if (!TryResolveEligibleTarget(candidateId) || ShouldBlockReengage(candidateId)) continue;

            Transform candidateTransform = col.attachedRigidbody != null
                ? col.attachedRigidbody.transform
                : col.transform;
            Vector2 candidatePos = candidateTransform.position;
            float distance = Vector2.Distance(enemyPos, candidatePos);
            if (distance > _detectionRange) continue;
            if (!HasLineOfSightToTarget(candidateId, candidatePos)) continue;

            if (distance < bestDistance || (Mathf.Approximately(distance, bestDistance) && candidateId.Value < bestId.Value))
            {
                bestDistance = distance;
                bestId = candidateId;
                bestTransform = candidateTransform;
            }
        }

        return bestId.Value != 0 && bestTransform != null;
    }

    private void CacheDependencies()
    {
        if (_stun == null) _stun = GetComponent<EnemyStunNetworkEffect>();
        if (_shieldDefense == null) _shieldDefense = GetComponent<IShieldDefenseProvider>();
        if (_steeringModifier == null) _steeringModifier = GetComponent<IEnemySteeringModifier>();
        if (_targetAcquisitionListener == null) _targetAcquisitionListener = GetComponent<IEnemyTargetAcquisitionListener>();
        if (_movementOverride == null) _movementOverride = GetComponent<IEnemyMovementOverride>();
        if (_elevationController == null) _elevationController = GetComponent<EntityElevationNetworkController>();
        if (_combatAIController == null) _combatAIController = GetComponent<EnemyCombatAIController>();
        if (_movementMotor == null)
        {
            _movementMotor = GetComponent<Kinematic2DMovementMotor>();
        }

        if (_characterBase == null)
        {
            _characterBase = GetComponent<CharacterBase>();
        }
    }

    private bool ValidateDependencies()
    {
        if (_knockbackCurveConfig == null)
        {
            Debug.LogError($"{nameof(EnemyMovementAIController)} requires a {nameof(KnockbackCurveConfig)}.", this);
            return false;
        }
        if (!_knockbackCurveConfig.TryValidate(out string error))
        {
            Debug.LogError($"{nameof(EnemyMovementAIController)} has invalid knockback configuration: {error}", this);
            return false;
        }

        if (_movementMotor == null)
        {
            Debug.LogError(
                $"{nameof(EnemyMovementAIController)} requires {nameof(Kinematic2DMovementMotor)}.",
                this);
            return false;
        }

        if (_entityRegistry == null)
        {
            Debug.LogError(
                $"{nameof(EnemyMovementAIController)} requires a runner-scoped {nameof(EntityRegistry)}.",
                this);
            return false;
        }

        return true;
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        if (_obstacleLayer == 0)
        {
            _obstacleLayer = EnemyVisionRules.DefaultVisionObstacleMask;
        }

        if (_disengageRange < _detectionRange)
        {
            _disengageRange = _detectionRange;
        }

        if (_movementMotor == null)
        {
            _movementMotor = GetComponent<Kinematic2DMovementMotor>();
        }
    }

    private void OnDrawGizmos()
    {
        Vector3 pos = transform.position;

        // Detection range (green): initiates pursuit.
        Gizmos.color = Color.green;
        Gizmos.DrawWireSphere(pos, _detectionRange);

        // Disengage range (yellow): pursuit dropped only beyond this.
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(pos, _disengageRange);

        // Attack range (red): triggers attack state.
        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(pos, _attackRange);
    }

    private void OnDrawGizmosSelected()
    {
        Vector3 pos = transform.position;

        // Obstacle avoidance cast visualization (Cyan)
        Gizmos.color = Color.cyan;

        Vector2 facing = _defaultFacingDirection.sqrMagnitude > 0.001f 
            ? _defaultFacingDirection.normalized 
            : Vector2.down;
            
        if (Application.isPlaying) 
        {
            facing = FacingDirection;
            if (facing.sqrMagnitude < 0.001f)
            {
                facing = Vector2.down;
            }
        }

        Vector3 forward = new Vector3(facing.x, facing.y, 0f);
        Vector3 castEndPos = pos + forward * _avoidanceSettings.CastDistance;

        Gizmos.DrawWireSphere(pos, _avoidanceSettings.CastRadius);
        Gizmos.DrawWireSphere(castEndPos, _avoidanceSettings.CastRadius);

        Vector3 rightOffset = Vector3.Cross(forward, Vector3.forward).normalized * _avoidanceSettings.CastRadius;
        Gizmos.DrawLine(pos + rightOffset, castEndPos + rightOffset);
        Gizmos.DrawLine(pos - rightOffset, castEndPos - rightOffset);
    }
#endif
}
