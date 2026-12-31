using Fusion;
using UnityEngine;

/// <summary>
/// Network component responsible for projectile simulation.
/// Handles kinematic movement, collision detection using its own collider volume,
/// and applies authoritative damage under State Authority in <see cref="FixedUpdateNetwork"/>.
/// Contacts resolve in deterministic spatial order through the prefab's Doc 18 §5.2 impact contract.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkTransform))]
[RequireComponent(typeof(Rigidbody2D))]
[RequireComponent(typeof(Collider2D))]
public sealed class NetworkProjectile : NetworkBehaviour, IPooledNetworkObjectState
{
    [Header("Local Components")]
    [SerializeField]
    private Collider2D _projectileCollider;

    [SerializeField]
    private Rigidbody2D _rigidbody;

    [Header("Impact Contract (Doc 18 §5.2)")]
    [Tooltip("Re-impact policy of this projectile type. Every policy deduplicates a target per event.")]
    [SerializeField]
    private ProjectileReimpactPolicy _reimpactPolicy = ProjectileReimpactPolicy.OncePerTarget;

    [Tooltip("Applied impacts that terminate the projectile. 1 stops on the first valid target.")]
    [SerializeField, Range(1, ProjectileImpactSettings.MaxImpactCountLimit)]
    private int _maxImpactCount = 1;

    [Tooltip("Seconds between pulses; used only by the PeriodicPulse policy.")]
    [SerializeField, Min(0.01f)]
    private float _pulseIntervalSeconds = 0.25f;

    [Networked]
    private int OwnerEntityIdValue { get; set; }

    [Networked]
    private float Damage { get; set; }

    [Networked]
    private DamageType DamageType { get; set; }

    [Networked]
    private Vector2 Direction { get; set; }

    [Networked]
    private float Speed { get; set; }

    [Networked]
    private Vector2 SpawnPosition { get; set; }

    [Networked]
    private float MaximumRange { get; set; }

    [Networked]
    private TickTimer LifetimeTimer { get; set; }

    [Networked]
    private NetworkBool IsUnbounded { get; set; }

    [Networked]
    private NetworkBool EnemyOnly { get; set; }

    // Committed source affiliation, independent of the shooter's later eligibility or registry lifetime.
    // Spawned/rebind reconstruct local dependencies only; Fusion copies this with the flight snapshot.
    [Networked]
    private NetworkBool SourceWasPvEEnemy { get; set; }

    // The shooter's Raid participant (zero when the shooter was not a resolvable player) is committed the same way,
    // so rivalry survives the shooter's despawn and Host Migration: participant ids, unlike NetworkIds, are stable.
    [Networked]
    private NetworkBool SourceWasPlayer { get; set; }

    [Networked]
    private int OwnerParticipantValue { get; set; }

    [Networked]
    private int ImpactLayerMaskValue { get; set; }

    [Networked]
    private NetworkBool ImpactConsumed { get; set; }

    [Networked]
    private NetworkBool ImpactWasGeometryOnly { get; set; }

    [Networked]
    private int SpawnSimulationTick { get; set; }

    [Networked]
    private float KnockbackForce { get; set; }

    [Networked]
    private int EmpowerSourceParticipantValue { get; set; }

    [Networked]
    private int EnvironmentalHazardIdValue { get; set; }

    // Elemental component of an imbued weapon shot (TASK-348), committed when the projectile is fired: one primitive (the element: an
    // imbuing has no level), never re-initialized by Spawned(), copied with the flight snapshot and so restored by the Host
    // Migration state copy. The base is derived from Damage at impact, so Damage and the element travel and stay fixed together.
    [Networked]
    private int ElementalElementValue { get; set; }

    internal ImbueElement ElementalElement => (ImbueElement)ElementalElementValue;

    // Doc 24 §6, §6.1: 3D-lite vertical trajectory locked at spawn (no horizontal correction, no homing).
    [Networked] public byte ElevationFloorIndex { get; private set; }
    [Networked] public float OriginLogicalHeight { get; private set; }
    [Networked] public float VerticalSlopePerUnit { get; private set; }

    public float CurrentLogicalHeight
    {
        get
        {
            if (Object == null || !Object.IsValid) return 0f;
            float traveled = Vector2.Distance(SpawnPosition, transform.position);
            return ElevationCombatRules.EvaluateProjectileHeight(OriginLogicalHeight, VerticalSlopePerUnit, traveled);
        }
    }

    public void SetVerticalTrajectoryAuthoritative(byte floorIndex, float originHeight, float verticalSlopePerUnit)
    {
        if (!HasStateAuthority || Object == null || !Object.IsValid) return;
        ElevationFloorIndex = floorIndex;
        OriginLogicalHeight = ElevationMath.ClampLogicalHeight(originHeight);
        VerticalSlopePerUnit = float.IsFinite(verticalSlopePerUnit) ? verticalSlopePerUnit : 0f;
    }

    // Presentation-only flight metadata. Snapshot copying preserves it; missing metadata stays generic.
    [Networked] private int WeaponSourceSlotValue { get; set; }
    [Networked] private int WeaponAttackSequence { get; set; }
    [Networked] private int WeaponCatalogIndexPlusOne { get; set; }
    [Networked] private int WeaponAttackTypeValue { get; set; }
    public WeaponAttackTag WeaponTag => new((EquipmentSlot)WeaponSourceSlotValue,
        WeaponAttackSequence, WeaponCatalogIndexPlusOne, (AttackType)WeaponAttackTypeValue);

    // Re-impact progress is flight state: Fusion copies it with the projectile snapshot.
    [Networked]
    private int AppliedImpactCount { get; set; }

    [Networked]
    private int NextPulseTick { get; set; }

    [Networked, Capacity(ProjectileImpactLedger.Capacity)]
    private NetworkArray<int> LedgerTargetIds { get; }

    [Networked, Capacity(ProjectileImpactLedger.Capacity)]
    private NetworkArray<int> LedgerContactTicks { get; }

    // Presentation-only terminal contact metadata so every peer can embed impact visuals in the hit body.
    // The offset is taken on the authority at the impact tick, independent of each peer's interpolation.
    [Networked] private NetworkBool ImpactWasIntercepted { get; set; }
    [Networked] private int ImpactTargetIdValue { get; set; }
    [Networked] private Vector2 ImpactTargetOffset { get; set; }
    // Terminal contact surface point (not the projectile center), so embedded visuals touch the surface.
    [Networked] private Vector2 ImpactSurfacePoint { get; set; }

    /// <summary>Layers this flight collides with; lets presentation resolve what it struck.</summary>
    public int ImpactLayerMask => ImpactLayerMaskValue;

    public bool IsImpactConsumed => ImpactConsumed;
    public bool IsImpactGeometryOnly => ImpactWasGeometryOnly;

    /// <summary>True when a defensive interceptor (not a surface or body) terminated the flight.</summary>
    public bool WasImpactIntercepted => ImpactConsumed && ImpactWasIntercepted;

    /// <summary>
    /// Resolves the body that terminated the flight and the impact offset from its root, on any peer.
    /// Valid while the terminal impact is presented; false for geometry, interception or unknown bodies.
    /// </summary>
    public bool TryGetImpactTarget(out Transform target, out Vector2 offset)
    {
        target = null;
        offset = default;
        if (!ImpactConsumed || ImpactWasGeometryOnly || ImpactTargetIdValue == 0 || _registry == null) return false;
        if (!_registry.TryGetTransform(new EntityId(ImpactTargetIdValue), out target)) return false;
        offset = ImpactTargetOffset;
        return true;
    }

    /// <summary>
    /// Resolves the contact surface point recorded by the authority for the terminal impact, on any peer.
    /// False before an impact is consumed.
    /// </summary>
    public bool TryGetImpactSurfacePoint(out Vector2 point)
    {
        point = ImpactSurfacePoint;
        return ImpactConsumed;
    }

    public event System.Action<Vector2, bool> ImpactResolved;

    /// <summary>Local presentation only: final position and flight direction on a real expiry.</summary>
    public event System.Action<Vector2, Vector2> Expired;

    // A proxy cannot infer a range expiry from its interpolated position, nor distinguish it
    // from an external despawn. Replicate only the authoritative terminal cause, like ImpactConsumed.
    [Networked] private NetworkBool ExpiryConsumed { get; set; }
    private bool _despawnPresented;
    private ProjectileVisualProfilePresenter _visualProfile;
    private ProjectileImpactParticlePresenter _impactPresenter;

    private const int HitBufferCapacity = 16;

    private ContactFilter2D _contactFilter;
    private readonly RaycastHit2D[] _hitBuffer = new RaycastHit2D[HitBufferCapacity];
    private readonly Collider2D[] _overlapBuffer = new Collider2D[HitBufferCapacity];
    private readonly ProjectileContact[] _contacts = new ProjectileContact[HitBufferCapacity * 2];
    private readonly Collider2D[] _contactColliders = new Collider2D[HitBufferCapacity * 2];
    private readonly ProjectileImpactLedger _ledger = new ProjectileImpactLedger();
    private ProjectileImpactSettings _impactSettings = ProjectileImpactSettings.SingleImpact;
    private bool _hasValidImpactSettings;
    private IDamageResolver _damageResolver;
    private DamageResolver _ownDamageResolver;
    private EntityRegistry _registry;
    private NetworkSpawnManager _spawnManager;
    private ElevationConfig _elevationConfig;

    private void Awake()
    {
        CacheComponents();
    }

    public override void Spawned()
    {
        _despawnPresented = false;
        CacheComponents();
        ConfigureContactFilter();

        _hasValidImpactSettings = ProjectileImpactSettings.TryCreate(_reimpactPolicy, _maxImpactCount,
            _pulseIntervalSeconds, Runner.DeltaTime, out _impactSettings, out string impactError);
        if (!_hasValidImpactSettings && HasStateAuthority)
        {
            Debug.LogError($"{nameof(NetworkProjectile)} impact contract is invalid: {impactError} The projectile is despawned without impacts.", this);
        }

        _spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        _registry = Runner.GetComponent<EntityRegistry>();
        if (_registry == null)
        {
            Debug.LogError($"{nameof(NetworkProjectile)}: EntityRegistry was not found on the NetworkRunner GameObject.", this);
        }

        // Independent flight never uses the shooter's resolver. A bounded one does, and falls back to the prefab's own
        // when it has none: after a restore no spawner supplies it, and the shooter's avatar may leave mid-flight.
        TryGetComponent(out _ownDamageResolver);
        if (IsUnbounded)
        {
            _damageResolver = null;
            if (_ownDamageResolver == null) Debug.LogError($"{nameof(NetworkProjectile)} requires a projectile-local {nameof(DamageResolver)} for unbounded flight.", this);
        }

        // Align physical starting state and force Unity physics synchronization
        if (Direction.sqrMagnitude > 0.0001f)
        {
            float angle = Mathf.Atan2(Direction.y, Direction.x) * Mathf.Rad2Deg;
            transform.rotation = Quaternion.Euler(0f, 0f, angle);
            if (_rigidbody != null)
            {
                _rigidbody.rotation = angle;
            }
        }

        if (_rigidbody != null)
        {
            _rigidbody.position = transform.position;
        }
        Physics2D.SyncTransforms();

        // Read the replicated identity/type on every peer; never infer current equipped weapon.
        _visualProfile = GetComponent<ProjectileVisualProfilePresenter>();
        _impactPresenter = GetComponent<ProjectileImpactParticlePresenter>();
        if (_visualProfile != null && _visualProfile.isActiveAndEnabled) _visualProfile.BeginFlight(WeaponTag, DamageType);
        if (_impactPresenter != null) _impactPresenter.BeginFlight(DamageType);
    }

    /// <summary>
    /// Computes the exact XY point where the projectile crosses the horizontal plane separating
    /// <paramref name="prevBand"/> and <paramref name="nextBand"/> and verifies that an open
    /// floor aperture actually covers that crossing point (Doc 24 §6, CA-04).
    /// Prevents a nearby hole behind/beside the shooter from letting a shot pass through solid floor.
    /// </summary>
    internal static Vector2 ComputeBandCrossingPoint(
        Vector2 segmentStart,
        Vector2 segmentEnd,
        float prevHeight,
        float nextHeight,
        ElevationBand prevBand,
        ElevationBand nextBand)
    {
        float crossingHeight = ((float)prevBand + (float)nextBand) * 0.5f;
        float dh = nextHeight - prevHeight;
        if (Mathf.Abs(dh) <= 0.00001f)
        {
            return (segmentStart + segmentEnd) * 0.5f;
        }

        float t = Mathf.Clamp01((crossingHeight - prevHeight) / dh);
        return Vector2.Lerp(segmentStart, segmentEnd, t);
    }

    internal static bool HasOpenApertureForCrossing(
        byte floorIndex,
        Vector2 segmentStart,
        Vector2 segmentEnd,
        float prevHeight,
        float nextHeight,
        ElevationBand prevBand,
        ElevationBand nextBand)
    {
        if (prevBand == nextBand)
        {
            return true;
        }

        Vector2 crossingPoint = ComputeBandCrossingPoint(segmentStart, segmentEnd, prevHeight, nextHeight, prevBand, nextBand);
        var floors = NetworkBreakableFloor.Active;
        for (int i = 0; i < floors.Count; i++)
        {
            NetworkBreakableFloor floor = floors[i];
            if (floor == null || floor.FloorIndex != floorIndex || !floor.IsOpenAperture)
            {
                continue;
            }

            var aperture = new ProjectGrimhold.Gameplay.Visibility.ElevationVisionAperture(
                floor.FloorIndex,
                floor.UpperBand,
                floor.LowerBand,
                floor.transform.position,
                floor.FootprintHalfExtents);
            if (aperture.ConnectsBands(prevBand, nextBand) && floor.ContainsPoint(crossingPoint))
            {
                return true;
            }
        }

        return false;
    }

    private static float ResolveContextualVerticalSlope(
        EntityRegistry registry,
        EntityId shooterId,
        in SpatialIdentity shooterSpatial,
        Vector2 aimDirection,
        float maxRange,
        ElevationConfig elevationConfig = null)
    {
        if (registry == null || aimDirection.sqrMagnitude < 0.0001f)
        {
            return 0f;
        }

        Vector2 dir = aimDirection.normalized;
        float range = maxRange > 0.1f ? maxRange : 24f;
        float maxPerpDistance = elevationConfig != null
            ? Mathf.Max(0.85f, elevationConfig.ContextualAimCursorRadius)
            : 1.15f;
        float bodyHeight = elevationConfig != null
            ? elevationConfig.EntityVerticalBodyHeightCotas
            : ElevationCombatRules.DefaultEntityVerticalBodyHeight;

        bool foundSameCota = false;
        bool foundOtherCota = false;
        float bestOtherCotaPerp = float.PositiveInfinity;
        SpatialIdentity bestOtherTarget = default;

        foreach (System.Collections.Generic.KeyValuePair<EntityId, IElevationProvider> entry in registry.ElevationProviders)
        {
            EntityId candidateId = entry.Key;
            IElevationProvider provider = entry.Value;
            if (candidateId == shooterId || provider == null) continue;
            if (!registry.TryGetDamageable(candidateId, out IDamageable dmg) || dmg == null) continue;
            if (dmg is ICharacter character && !character.IsAlive) continue;

            SpatialIdentity candidateSpatial = provider.SpatialIdentity;
            if (candidateSpatial.FloorIndex != shooterSpatial.FloorIndex) continue;

            Vector2 toTarget = candidateSpatial.Position - shooterSpatial.Position;
            float along = Vector2.Dot(toTarget, dir);
            if (along <= 0.15f || along > range) continue;

            float perp = Mathf.Abs(toTarget.x * dir.y - toTarget.y * dir.x);
            if (perp > maxPerpDistance) continue;

            if (candidateSpatial.EffectiveBand == shooterSpatial.EffectiveBand)
            {
                foundSameCota = true;
                break;
            }

            // Cross-cota candidate: must be reachable through an open floor aperture along the aim segment.
            bool connectsThroughHole = false;
            var floors = NetworkBreakableFloor.Active;
            for (int i = 0; i < floors.Count; i++)
            {
                NetworkBreakableFloor bf = floors[i];
                if (bf == null || !bf.IsOpenAperture || bf.FloorIndex != shooterSpatial.FloorIndex) continue;
                var aperture = new ProjectGrimhold.Gameplay.Visibility.ElevationVisionAperture(
                    bf.FloorIndex, bf.UpperBand, bf.LowerBand, bf.transform.position, bf.FootprintHalfExtents);
                if (aperture.ConnectsBands(shooterSpatial.EffectiveBand, candidateSpatial.EffectiveBand) &&
                    ProjectGrimhold.Gameplay.Visibility.ElevationVisionRules.SegmentIntersectsAabb(
                        shooterSpatial.Position, candidateSpatial.Position, aperture.Center, aperture.HalfExtents))
                {
                    connectsThroughHole = true;
                    break;
                }
            }

            if (connectsThroughHole && perp < bestOtherCotaPerp)
            {
                bestOtherCotaPerp = perp;
                bestOtherTarget = candidateSpatial;
                foundOtherCota = true;
            }
        }

        // Doc 24 §6.1: Prioritize attacker's own cota when targets overlap in XY.
        if (foundSameCota || !foundOtherCota)
        {
            return 0f;
        }

        // Aim at the vertical center of the target's body volume [LogicalHeight, LogicalHeight + bodyHeight]
        // so upward and downward shots land safely inside the hit interval instead of clipping the feet.
        float shooterOriginHeight = shooterSpatial.LogicalHeight + bodyHeight * 0.35f;
        float targetCenterHeight = bestOtherTarget.LogicalHeight + bodyHeight * 0.5f;
        return ContextualHeightAimRules.ComputeSlope(
            shooterSpatial.Position,
            shooterOriginHeight,
            bestOtherTarget.Position,
            targetCenterHeight);
    }

    private void CacheComponents()
    {
        if (_projectileCollider == null)
        {
            _projectileCollider = GetComponent<Collider2D>();
        }

        if (_rigidbody == null)
        {
            _rigidbody = GetComponent<Rigidbody2D>();
        }
    }

    private void ConfigureContactFilter()
    {
        _contactFilter = new ContactFilter2D
        {
            useLayerMask = true,
            useTriggers = true // Allow interacting with triggers based on configured layer mask
        };
        _contactFilter.SetLayerMask(new LayerMask { value = ImpactLayerMaskValue });
    }

    private ProjectileContactShooter Shooter
    {
        get
        {
            RaidParticipantId.TryCreate(OwnerParticipantValue, out RaidParticipantId participant);
            return new ProjectileContactShooter(SourceWasPvEEnemy, SourceWasPlayer, participant);
        }
    }

    private bool TryGetImpact(Collider2D collider, out EntityId targetId)
    {
        bool hasState = Object != null && Object.IsValid;
        return TryGetImpact(collider, new EntityId(hasState ? OwnerEntityIdValue : 0),
            hasState ? Shooter : default, hasState && EnemyOnly, out targetId);
    }

    private bool TryGetImpact(Collider2D collider, EntityId ownerId, ProjectileContactShooter shooter, bool enemyOnly,
        out EntityId targetId)
    {
        targetId = default;

        if (collider == null || collider == _projectileCollider)
        {
            return false;
        }

        // Orb children are local interception geometry, never registry entities or ordinary world blockers.
        // Own, teammate and unresolved-affiliation player flights and consumed orbs pass through them.
        if (collider.TryGetComponent(out ProtectiveOrbCollider orb))
        {
            if (orb.OwnerId == ownerId) return false;
            return Object != null && Object.IsValid && orb.CanInterceptEnemyProjectileImpact(ownerId, shooter);
        }

        // Static world geometry has no entity id but still consumes the projectile if on the projectile's cota.
        if (_registry == null || !_registry.TryGetEntityId(collider, out targetId))
        {
            if (Object != null && Object.IsValid)
            {
                ElevationSurfaceInfo surface = ElevationColliderRegistry.Active.ResolveOrDefault(collider);
                if (!ElevationCombatRules.DoesSolidColliderInterceptProjectile(ElevationFloorIndex, CurrentLogicalHeight, in surface))
                {
                    return false;
                }
            }
            return true;
        }

        if (targetId == ownerId) return false;
        if (Object != null && Object.IsValid)
        {
            SpatialIdentity targetIdentity = _registry.ResolveSpatialIdentityOrDefault(targetId, collider.transform.position);
            if (!ElevationCombatRules.DoesProjectileHeightIntersectTarget(ElevationFloorIndex, CurrentLogicalHeight, in targetIdentity, ResolveElevationConfig(targetId)))
            {
                return false;
            }
        }
        if (!enemyOnly)
        {
            if (shooter.IsPveEnemy &&
                _registry.TryGetDamageable(targetId, out IDamageable pvpTarget) &&
                pvpTarget is IAbilityEnemyTarget)
            {
                return false;
            }

            return _registry.IsDamageCollider(targetId, collider);
        }
        // Collision and effect eligibility are separate (Doc 18 §5.1): excluded allies are passed through.
        if (_registry.TryGetDamageable(targetId, out IDamageable candidate) &&
            (candidate is ICharacter || candidate is IAbilityEnemyTarget))
            return _registry.IsDamageCollider(targetId, collider) &&
                AbilityTargetPredicate.IsValidEnemy(ownerId, shooter.Participant, candidate, ResolveSpawnManager());

        // Registered non-character world objects are geometry in the PvE ability mode, not damage targets.
        targetId = default;
        return true;
    }

    /// <summary>
    /// The shooter's elevation configuration is a local asset reference, not flight state, so a restored projectile
    /// has none: it uses the one of the entity being tested.
    /// </summary>
    private ElevationConfig ResolveElevationConfig(EntityId targetId)
    {
        if (_elevationConfig != null) return _elevationConfig;
        return _registry.TryGetElevationProvider(targetId, out IElevationProvider provider) &&
            provider is EntityElevationNetworkController controller ? controller.Config : null;
    }

    /// <summary>
    /// The runner's manager, resolved in <see cref="Spawned"/>; re-resolved only while still missing so contacts
    /// never search components per candidate.
    /// </summary>
    private NetworkSpawnManager ResolveSpawnManager()
    {
        if (_spawnManager == null && Runner != null) _spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        return _spawnManager;
    }

    /// <summary>
    /// Initializes network properties of the projectile prior to spawning completing.
    /// Can only be called during the initialization callback of the spawner on the State Authority.
    /// </summary>
    public void InitializeNetworkState(in ProjectileSpawnRequest request, int impactLayerMaskValue,
        RaidParticipantId empowerSourceId = default)
    {
        if (!HasStateAuthority) return;

        EntityRegistry sourceRegistry = Runner.GetComponent<EntityRegistry>();
        IDamageable source = null;
        bool hasSource = sourceRegistry != null && sourceRegistry.TryGetDamageable(request.OwnerId, out source);
        SourceWasPvEEnemy = hasSource && source is IAbilityEnemyTarget;
        PlayerCharacter shooter = hasSource ? source as PlayerCharacter : null;
        SourceWasPlayer = shooter != null;
        OwnerParticipantValue = shooter != null &&
            AbilityAllyAffiliation.TryGetParticipantId(shooter, out RaidParticipantId shooterParticipant)
            ? shooterParticipant.Value : 0;
        SpatialIdentity shooterSpatial = sourceRegistry != null
            ? sourceRegistry.ResolveSpatialIdentityOrDefault(request.OwnerId, request.Origin)
            : SpatialIdentity.DefaultBase(request.Origin);
        _elevationConfig = sourceRegistry != null &&
            sourceRegistry.TryGetElevationProvider(request.OwnerId, out IElevationProvider shooterProvider) &&
            shooterProvider is EntityElevationNetworkController shooterElev
                ? shooterElev.Config
                : null;
        float bodyHeight = _elevationConfig != null
            ? _elevationConfig.EntityVerticalBodyHeightCotas
            : ElevationCombatRules.DefaultEntityVerticalBodyHeight;
        ElevationFloorIndex = shooterSpatial.FloorIndex;
        OriginLogicalHeight = shooterSpatial.LogicalHeight + bodyHeight * 0.35f;
        VerticalSlopePerUnit = request.LockSameElevationTrajectory
            ? 0f
            : ResolveContextualVerticalSlope(
                sourceRegistry,
                request.OwnerId,
                in shooterSpatial,
                request.Direction,
                request.IsUnbounded ? 24f : request.MaximumRange,
                _elevationConfig);

        // Doc 24 §9.1: Weapon projectile launch emits ConventionalCombat gameplay noise (intensity 60).
        if (sourceRegistry != null && Runner != null)
        {
            float shotNoise = NoisePerceptionRules.ResolveDefaultIntensity(NoiseEventKind.ConventionalCombat, _elevationConfig);
            sourceRegistry.NoiseRegistry.EmitNoise(new NoiseEvent(
                ElevationFloorIndex,
                shooterSpatial.EffectiveBand,
                request.Origin,
                shotNoise,
                NoiseEventKind.ConventionalCombat,
                Runner.Tick));
        }
        WeaponSourceSlotValue = (int)request.WeaponTag.SourceSlot;
        WeaponAttackSequence = request.WeaponTag.AttackSequence;
        WeaponCatalogIndexPlusOne = request.WeaponTag.WeaponCatalogIndexPlusOne;
        WeaponAttackTypeValue = (int)request.WeaponTag.AttackType;
        OwnerEntityIdValue = request.OwnerId.Value;
        EmpowerSourceParticipantValue = empowerSourceId.IsValid ? empowerSourceId.Value : 0;
        EnvironmentalHazardIdValue = request.EnvironmentalHazardId.Value;
        ElementalElementValue = (int)request.ElementalElement;
        Damage = request.Damage;
        DamageType = request.DamageType;
        Direction = request.Direction;
        Speed = request.Speed;
        SpawnPosition = request.Origin;
        MaximumRange = request.MaximumRange;
        IsUnbounded = request.IsUnbounded;
        EnemyOnly = request.EnemyOnly;
        LifetimeTimer = request.IsUnbounded ? TickTimer.None : TickTimer.CreateFromSeconds(Runner, request.LifetimeSeconds);
        ImpactLayerMaskValue = impactLayerMaskValue;
        ImpactConsumed = false;
        ExpiryConsumed = false;
        ImpactWasGeometryOnly = false;
        ImpactWasIntercepted = false;
        ImpactTargetIdValue = 0;
        ImpactTargetOffset = default;
        ImpactSurfacePoint = default;
        SpawnSimulationTick = request.SimulationTick;
        KnockbackForce = request.KnockbackForce;
        AppliedImpactCount = 0;
        NextPulseTick = Runner.Tick.Raw;
        for (int i = 0; i < ProjectileImpactLedger.Capacity; i++)
        {
            LedgerTargetIds.Set(i, 0);
            LedgerContactTicks.Set(i, 0);
        }

    }

    /// <summary>
    /// Assigns required runtime dependencies.
    /// </summary>
    public void SetRuntimeDependencies(IDamageResolver damageResolver)
    {
        _damageResolver = damageResolver;
    }

    public override void Render()
    {
        if (Direction.sqrMagnitude > 0.0001f)
        {
            transform.rotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(Direction.y, Direction.x) * Mathf.Rad2Deg);
        }
    }

    public override void FixedUpdateNetwork()
    {
        // Execute gameplay simulation exclusively under State Authority
        if (!HasStateAuthority || !Runner.IsForward || ImpactConsumed)
        {
            return;
        }

        // Every projectile must have a valid end condition; an invalid contract never flies.
        if (!_hasValidImpactSettings)
        {
            Runner.Despawn(Object);
            return;
        }

        // 1. Validate expiration by lifetime
        if (!IsUnbounded && LifetimeTimer.ExpiredOrNotRunning(Runner))
        {
            ExpiryConsumed = true;
            Runner.Despawn(Object);
            return;
        }

        // 2. Calculate accumulated distance and remaining range
        Vector2 currentPosition = _rigidbody.position;
        float remainingRange = 0f;
        if (!IsUnbounded)
        {
            float traveledDistance = Vector2.Distance(SpawnPosition, currentPosition);
            remainingRange = MaximumRange - traveledDistance;
            if (remainingRange <= 0f)
            {
                ExpiryConsumed = true;
                Runner.Despawn(Object);
                return;
            }
        }

        // 3. Unbounded means no distance/lifetime policy, not an invented huge limit.
        float requestedDistance = Speed * Runner.DeltaTime;
        bool reachesMaximumRange = !IsUnbounded && requestedDistance >= remainingRange;
        float travelDistance = IsUnbounded ? requestedDistance : Mathf.Min(requestedDistance, remainingRange);

        // 3b. Doc 24 §6, CA-04: Ascending/descending projectiles crossing a solid floor plane without an open aperture are intercepted.
        if (Mathf.Abs(VerticalSlopePerUnit) > 0.0001f)
        {
            float startTraveled = Vector2.Distance(SpawnPosition, currentPosition);
            float prevHeight = ElevationCombatRules.EvaluateProjectileHeight(OriginLogicalHeight, VerticalSlopePerUnit, startTraveled);
            float nextHeight = ElevationCombatRules.EvaluateProjectileHeight(OriginLogicalHeight, VerticalSlopePerUnit, startTraveled + travelDistance);
            Vector2 sweepEndPos = currentPosition + Direction * travelDistance;
            ElevationBand prevBand = ElevationMath.ToEffectiveBand(prevHeight);
            ElevationBand nextBand = ElevationMath.ToEffectiveBand(nextHeight);
            bool hasAperture = HasOpenApertureForCrossing(
                ElevationFloorIndex, currentPosition, sweepEndPos, prevHeight, nextHeight, prevBand, nextBand);
            if (ElevationCombatRules.DoesSolidFloorInterceptTrajectory(prevHeight, nextHeight, hasAperture))
            {
                Vector2 crossingPoint = ComputeBandCrossingPoint(
                    currentPosition, sweepEndPos, prevHeight, nextHeight, prevBand, nextBand);
                ImpactConsumed = true;
                ImpactWasGeometryOnly = true;
                _rigidbody.position = crossingPoint;
                transform.position = crossingPoint;
                ImpactSurfacePoint = crossingPoint;
                Runner.Despawn(Object);
                return;
            }
        }

        // 4. Gather contacts along the tick's sweep using the projectile's real collision volume.
        Physics2D.SyncTransforms();
        int contactCount = GatherContacts(currentPosition, travelDistance);

        // 5. Resolve contacts in authoritative spatial order through the declared impact contract.
        //    Contacts after the terminating one are discarded (Doc 18 §5.2).
        contactCount = ProjectileContactResolver.SortAndDeduplicate(_contacts, contactCount);
        int eventTick = Runner.Tick.Raw;
        bool pulseDue = _impactSettings.Policy == ProjectileReimpactPolicy.PeriodicPulse && eventTick >= NextPulseTick;
        if (pulseDue) NextPulseTick = eventTick + _impactSettings.PulseIntervalTicks;

        LoadLedger();
        var sink = new ContactSink(this);
        ProjectileContactResolution resolution = ProjectileContactResolver.Resolve(_contacts, contactCount,
            _impactSettings, _ledger, eventTick, pulseDue, AppliedImpactCount, ref sink);
        AppliedImpactCount = resolution.ImpactsApplied;
        StoreLedger();

        ProjectileContact terminal = resolution.IsTerminated ? _contacts[resolution.TerminalIndex] : default;
        System.Array.Clear(_contacts, 0, _contacts.Length);
        System.Array.Clear(_contactColliders, 0, _contactColliders.Length);

        // 6. Terminate at the deciding contact or move the projectile forward.
        if (resolution.IsTerminated)
        {
            // Functional disappearance is immediate; VFX trails observe Despawned independently.
            ImpactConsumed = true;
            ImpactWasGeometryOnly = terminal.Kind != ProjectileContactKind.Target;

            Vector2 impactPosition = currentPosition + Direction * terminal.Distance;
            _rigidbody.position = impactPosition;
            transform.position = impactPosition;
            RecordImpactTarget(in terminal);

            Runner.Despawn(Object);
            return;
        }

        Vector2 nextPosition = currentPosition + Direction * travelDistance;
        _rigidbody.position = nextPosition;
        transform.position = nextPosition;

        // Despawn if maximum range is reached in this tick
        if (reachesMaximumRange)
        {
            ExpiryConsumed = true;
            Runner.Despawn(Object);
        }
    }

    private void RecordImpactTarget(in ProjectileContact terminal)
    {
        ImpactWasIntercepted = terminal.Kind == ProjectileContactKind.Interceptor;
        ImpactSurfacePoint = terminal.Point;
        ImpactTargetIdValue = 0;
        ImpactTargetOffset = default;
        if (terminal.Kind != ProjectileContactKind.Target || _registry == null ||
            !_registry.TryGetTransform(new EntityId(terminal.EntityIdValue), out Transform target)) return;
        ImpactTargetIdValue = terminal.EntityIdValue;
        ImpactTargetOffset = terminal.Point - (Vector2)target.position;
    }

    private int GatherContacts(Vector2 currentPosition, float travelDistance)
    {
        int count = 0;
        int hitCount = _projectileCollider.Cast(Direction, _contactFilter, _hitBuffer, travelDistance);
        for (int i = 0; i < hitCount; i++)
            TryAddContact(_hitBuffer[i].collider, _hitBuffer[i].distance, _hitBuffer[i].point, ref count);
        System.Array.Clear(_hitBuffer, 0, hitCount);

        // Re-impact policies need contacts the projectile is already inside, not only those ahead of it.
        if (_impactSettings.TracksContinuousContact)
        {
            int overlapCount = _projectileCollider.Overlap(_contactFilter, _overlapBuffer);
            for (int i = 0; i < overlapCount; i++)
            {
                Collider2D collider = _overlapBuffer[i];
                if (collider != null)
                    TryAddContact(collider, 0f, collider.ClosestPoint(currentPosition), ref count);
            }

            System.Array.Clear(_overlapBuffer, 0, overlapCount);
        }

        return count;
    }

    private void TryAddContact(Collider2D collider, float distance, Vector2 point, ref int count)
    {
        if (count >= _contacts.Length || !TryGetImpact(collider, out EntityId targetId)) return;

        ProjectileContact contact;
        if (collider.TryGetComponent(out ProtectiveOrbCollider orb))
            contact = new ProjectileContact(ProjectileContactKind.Interceptor, orb.OwnerId.Value, orb.SlotIndex,
                distance, point, count);
        else if (targetId.Value == 0)
            contact = new ProjectileContact(ProjectileContactKind.Blocker, 0, 0, distance, point, count);
        else
            contact = new ProjectileContact(ProjectileContactKind.Target, targetId.Value, 0, distance, point, count);

        _contacts[count] = contact;
        _contactColliders[count] = collider;
        count++;
    }

    private void LoadLedger()
    {
        for (int i = 0; i < ProjectileImpactLedger.Capacity; i++)
            _ledger.SetEntry(i, LedgerTargetIds.Get(i), LedgerContactTicks.Get(i));
    }

    private void StoreLedger()
    {
        for (int i = 0; i < ProjectileImpactLedger.Capacity; i++)
        {
            LedgerTargetIds.Set(i, _ledger.GetTargetId(i));
            LedgerContactTicks.Set(i, _ledger.GetTick(i));
        }
    }

    private bool TryInterceptContact(in ProjectileContact contact)
    {
        // Commit only the resolved orb. An inactive slot is passed through, including when a previous
        // projectile consumed it in this same tick, so it can never hide the contacts behind it.
        Collider2D collider = _contactColliders[contact.SourceIndex];
        return collider != null && collider.TryGetComponent(out ProtectiveOrbCollider orb) &&
            orb.TryConsumeEnemyProjectileImpact(new EntityId(OwnerEntityIdValue), Shooter);
    }

    private void ApplyContactImpact(in ProjectileContact contact)
    {
        IDamageResolver damageResolver = ResolveDamageResolver();
        if (damageResolver == null) return;

        RaidParticipantId.TryCreate(EmpowerSourceParticipantValue, out RaidParticipantId empowerSourceId);
        DamageRequest damageRequest = new DamageRequest(
            new EntityId(OwnerEntityIdValue),
            new EntityId(contact.EntityIdValue),
            Damage,
            DamageType,
            Direction,
            contact.Point,
            Runner.Tick,
            KnockbackForce,
            empowerSourceId: empowerSourceId,
            environmentalHazardId: new EntityId(EnvironmentalHazardIdValue),
            weaponTag: WeaponTag,
            elementalElement: (ImbueElement)ElementalElementValue
        );

        PlayerCharacter targetPlayer = _registry != null &&
            _registry.TryGetDamageable(damageRequest.TargetId, out IDamageable target) ? target as PlayerCharacter : null;
        bool wasDowned = targetPlayer != null && targetPlayer.IsDowned;
        DamageResult result = damageResolver.Resolve(in damageRequest);
        if (result.IsApplied && result.AppliedDamage > 0f && !wasDowned)
        {
            GoneSourceContribution.TryRecord(_registry, damageRequest.AttackerId, Shooter.Participant, targetPlayer,
                Runner.Tick.Raw);
        }
    }

    // The supplied resolver lives on the shooter's avatar, so it can be destroyed before the impact.
    private IDamageResolver ResolveDamageResolver()
    {
        bool isSuppliedAlive = _damageResolver is Object component ? component != null : _damageResolver != null;
        if (isSuppliedAlive) return _damageResolver;
        return _ownDamageResolver != null ? _ownDamageResolver : null;
    }

    private readonly struct ContactSink : IProjectileContactSink
    {
        private readonly NetworkProjectile _projectile;

        public ContactSink(NetworkProjectile projectile) => _projectile = projectile;

        public bool TryIntercept(in ProjectileContact contact) => _projectile.TryInterceptContact(in contact);

        public void ApplyImpact(in ProjectileContact contact) => _projectile.ApplyContactImpact(in contact);
    }

    internal int GetRestoredOwnerEntityIdValue() => OwnerEntityIdValue;
    internal void SetRestoredOwnerEntityId(EntityId newOwnerId)
    {
        OwnerEntityIdValue = newOwnerId.Value;
    }

    internal int GetRestoredHazardIdValue() => EnvironmentalHazardIdValue;
    internal void SetRestoredHazardId(EntityId newHazardId)
    {
        EnvironmentalHazardIdValue = newHazardId.Value;
    }

    /// <summary>
    /// Supplies the resolver of the restored shooter or trap, which no spawner does after a Host Migration. As when
    /// the shot is fired, independent (unbounded) flight keeps its own resolver.
    /// </summary>
    internal void SetRestoredDamageResolver(IDamageResolver sourceResolver)
    {
        if (!IsUnbounded) SetRuntimeDependencies(sourceResolver);
    }

    /// <summary>
    /// True when a restored flight can go on without its shooter's avatar: it committed the shooter's participant,
    /// which decides rivalry and credit, and its prefab resolves its own damage.
    /// </summary>
    internal bool CanOutliveRestoredOwner => Object != null && Object.IsValid && SourceWasPlayer &&
        Shooter.Participant.IsValid && TryGetComponent(out DamageResolver _);

    /// <summary>
    /// Keeps a restored flight whose shooter is not in the snapshot. The stale entity id is replaced by
    /// <see cref="NetworkTrap.GoneEntityIdValue"/> so a reused id is never excluded or credited.
    /// </summary>
    internal void DetachRestoredOwner()
    {
        if (!HasStateAuthority) return;

        OwnerEntityIdValue = NetworkTrap.GoneEntityIdValue;
    }

    /// <summary>
    /// Ends a restored flight that depends on a missing shooter. It despawns on its next simulation tick, before
    /// any contact, instead of failing the whole Host Migration restore.
    /// </summary>
    internal void ExpireRestoredProjectile()
    {
        if (!HasStateAuthority) return;

        OwnerEntityIdValue = NetworkTrap.GoneEntityIdValue;
        IsUnbounded = false;
        LifetimeTimer = TickTimer.None;
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        // Fusion calls this before despawn; hasState alone does not mean normal flight ended.
        // Shutdown (including HostMigration) disposes the simulation, not a projectile expiry.
        if (_despawnPresented || !hasState || runner == null || !runner.IsRunning ||
            runner.IsShutdown)
        {
            if (_visualProfile != null) _visualProfile.RestoreDefaults();
            return;
        }

        _despawnPresented = true;
        if (ImpactConsumed)
            ImpactResolved?.Invoke(transform.position, ImpactWasGeometryOnly);
        else if (ExpiryConsumed)
            Expired?.Invoke(transform.position, Direction);
        // Terminal subscribers consume the profile before any pooled instance resets its visuals.
        if (_visualProfile != null) _visualProfile.RestoreDefaults();
    }

    /// <summary>Drops the caster's and the runner's references; <see cref="Spawned"/> and the spawner supply new ones.</summary>
    void IPooledNetworkObjectState.ResetForReuse()
    {
        _damageResolver = null;
        _registry = null;
        _spawnManager = null;
        _elevationConfig = null;
        _despawnPresented = false;
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        CacheComponents();
    }
#endif
}
