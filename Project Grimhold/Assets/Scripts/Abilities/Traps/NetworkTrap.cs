using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Caster-owned, runtime-spawned trap entity. Under State Authority it waits for the first valid enemy of its caster
/// inside its trigger radius, applies the creature <see cref="ImmobilizeEffect"/> or trap-only rival-player
/// <see cref="PlayerImmobilizationNetworkEffect"/> (both carry the trap's periodic damage while immobilized),
/// raises <see cref="Triggered"/> once and despawns; it also despawns when its lifetime ends. When several valid
/// enemies are inside, the nearest one triggers it (lowest entity id on an exact tie). The effect parameters and the
/// caster's Raid participant are [Networked] state committed at placement, so a Host Migration restore keeps a fully
/// working trap (a C# subscription would be lost) and the trap keeps targeting and crediting rivals after the
/// caster's avatar is gone (Doc 18 section 4.2, Doc 11 section 11). It owns no ability or placement rules: those
/// belong to the behaviour that spawns it.
/// </summary>
[DisallowMultipleComponent]
public sealed class NetworkTrap : NetworkBehaviour
{
    private const int OverlapBufferSize = 16;

    /// <summary>
    /// Entity id stored for a restored caster or source whose avatar is not in the snapshot but whose Raid
    /// participant is committed. No entity can own it, so a reused id never inherits the attribution.
    /// </summary>
    internal const int GoneEntityIdValue = -1;

    // Eviction scratch shared by the main thread only; grown on demand and never exposed.
    private static int[] s_evictionRemainingTicks = new int[8];

    [Networked] private int CasterEntityIdValue { get; set; }
    // Committed at placement like a projectile's shooter: the avatar may be gone when the trap triggers.
    [Networked] private int CasterParticipantValue { get; set; }
    [Networked] private TickTimer LifetimeTimer { get; set; }
    [Networked] private int TargetLayerMaskValue { get; set; }
    [Networked] private float TriggerRadius { get; set; }
    [Networked] private NetworkBool HasTriggered { get; set; }
    [Networked] private int TriggeredTargetIdValue { get; set; }
    [Networked] private float ImmobilizeSeconds { get; set; }
    [Networked] private float PlayerImmobilizeSeconds { get; set; }
    [Networked] private float DamagePerTick { get; set; }
    [Networked] private float TickIntervalSeconds { get; set; }
    [Networked] private int DamageTypeValue { get; set; }
    [Networked] private NetworkBool Purifiable { get; set; }

    private readonly Collider2D[] _overlapBuffer = new Collider2D[OverlapBufferSize];
    private ContactFilter2D _contactFilter;
    private EntityRegistry _registry;
    private NetworkSpawnManager _spawnManager;
    private WorldObjectElevation _elevation;
    private ElevationConfig _elevationConfig;

    /// <summary>Raised once on State Authority with the triggering enemy, before the trap despawns.</summary>
    public event Action<EntityId> Triggered;

    public EntityId CasterId => new EntityId(CasterEntityIdValue);

    /// <summary>The Raid participant that placed the trap; invalid when the caster was not a resolvable player.</summary>
    public RaidParticipantId CasterParticipant
    {
        get
        {
            RaidParticipantId.TryCreate(CasterParticipantValue, out RaidParticipantId participant);
            return participant;
        }
    }
    public bool IsTriggered => Object != null && Object.IsValid && HasTriggered;
    public EntityId TriggeredTargetId => new EntityId(TriggeredTargetIdValue);

    /// <summary>Remaining lifetime in simulation ticks; zero once the lifetime is over or not running.</summary>
    public int RemainingLifetimeTicks(NetworkRunner runner) => LifetimeTimer.RemainingTicks(runner) ?? 0;

    private void Awake()
    {
        _elevation = GetComponent<WorldObjectElevation>();
    }

    public override void Spawned()
    {
        // Initial state is written by InitializeNetworkState before spawning; a Host Migration restore spawn must
        // keep the restored values (including the running lifetime timer), so nothing is written here.
        if (_elevation == null) _elevation = GetComponent<WorldObjectElevation>();
        _registry = Runner.GetComponent<EntityRegistry>();
        if (_registry == null)
            Debug.LogError($"{nameof(NetworkTrap)}: EntityRegistry was not found on the NetworkRunner GameObject.", this);

        _contactFilter = new ContactFilter2D { useLayerMask = true, useTriggers = true };
        _contactFilter.SetLayerMask(new LayerMask { value = TargetLayerMaskValue });
    }

    /// <summary>
    /// Initializes the networked state before spawning completes. Only valid during the spawner's
    /// <c>onBeforeSpawned</c> callback on the State Authority.
    /// </summary>
    public void InitializeNetworkState(EntityId casterId, float lifetimeSeconds, float triggerRadius, int targetLayerMask,
        float immobilizeSeconds, float damagePerTick, float tickIntervalSeconds, DamageType damageType, bool purifiable,
        float playerImmobilizeSeconds = 3f, byte floorIndex = 0, ElevationBand elevationBand = ElevationBand.Base,
        ElevationConfig elevationConfig = null)
    {
        CasterEntityIdValue = casterId.Value;
        CasterParticipantValue = ResolveCasterParticipant(casterId);
        LifetimeTimer = TickTimer.CreateFromSeconds(Runner, lifetimeSeconds);
        TriggerRadius = triggerRadius;
        TargetLayerMaskValue = targetLayerMask;
        HasTriggered = false;
        TriggeredTargetIdValue = 0;
        ImmobilizeSeconds = immobilizeSeconds;
        PlayerImmobilizeSeconds = playerImmobilizeSeconds;
        DamagePerTick = damagePerTick;
        TickIntervalSeconds = tickIntervalSeconds;
        DamageTypeValue = (int)damageType;
        Purifiable = purifiable;
        _elevationConfig = elevationConfig;
        if (_elevation == null) _elevation = GetComponent<WorldObjectElevation>();
        if (_elevation != null)
        {
            _elevation.SetElevationAuthoritative(floorIndex, elevationBand);
        }
    }

    private int ResolveCasterParticipant(EntityId casterId)
    {
        EntityRegistry registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        return registry != null && registry.TryGetDamageable(casterId, out IDamageable source) &&
            source is PlayerCharacter casterPlayer &&
            AbilityAllyAffiliation.TryGetParticipantId(casterPlayer, out RaidParticipantId participant)
            ? participant.Value : 0;
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || !Runner.IsForward || HasTriggered) return;

        if (LifetimeTimer.ExpiredOrNotRunning(Runner))
        {
            Runner.Despawn(Object);
            return;
        }

        if (!TryFindTriggeringEnemy(out EntityId enemyId)) return;

        HasTriggered = true;
        TriggeredTargetIdValue = enemyId.Value;
        ApplyEffect(enemyId);
        Triggered?.Invoke(enemyId);
        Runner.Despawn(Object);
    }

    /// <summary>
    /// Applies the effect to the triggering enemy, attributed to the caster. A failure is logged and never keeps
    /// the trap alive: the trap is consumed by its trigger either way.
    /// </summary>
    private void ApplyEffect(EntityId enemyId)
    {
        if (_registry != null && _registry.TryGetDamageable(enemyId, out IDamageable target) &&
            target is PlayerCharacter player)
        {
            RaidParticipantId casterParticipant = CasterParticipant;
            if (!player.TryGetComponent(out PlayerImmobilizationNetworkEffect playerEffect) ||
                !playerEffect.TryApply(CasterId, PlayerImmobilizeSeconds, DamagePerTick, TickIntervalSeconds,
                    (DamageType)DamageTypeValue, casterParticipant))
            {
                Debug.LogError($"{nameof(NetworkTrap)} could not apply its effect to the triggering player.", this);
                return;
            }

            // Only an accepted immobilization is effective crowd control (Doc 19 section 6.1). The committed
            // participant credits it even when the caster's avatar is gone.
            if (player.TryGetComponent(out CombatContributionTracker tracker))
                tracker.TryRecordContribution(casterParticipant, Runner.Tick.Raw, CombatContributionKind.CrowdControl);
            return;
        }

        ImmobilizeEffect effect = null;
        if (_registry != null && _registry.TryGetTransform(enemyId, out Transform enemyTransform) && enemyTransform != null)
            effect = enemyTransform.GetComponent<ImmobilizeEffect>() ?? enemyTransform.GetComponentInParent<ImmobilizeEffect>();

        if (effect == null || !effect.TryApply(CasterId, ImmobilizeSeconds, DamagePerTick, TickIntervalSeconds,
                (DamageType)DamageTypeValue, Purifiable))
        {
            Debug.LogError($"{nameof(NetworkTrap)} could not apply its effect to the triggering enemy.", this);
        }
    }

    private bool TryFindTriggeringEnemy(out EntityId enemyId)
    {
        enemyId = default;
        if (_registry == null) return false;

        Physics2D.SyncTransforms();
        Vector2 origin = transform.position;
        int count = Physics2D.OverlapCircle(origin, TriggerRadius, _contactFilter, _overlapBuffer);
        EntityId caster = CasterId;
        RaidParticipantId casterParticipant = CasterParticipant;
        // Resolved once and cached: the tick path must not repeat component searches.
        if (_spawnManager == null) _spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        NetworkSpawnManager spawnManager = _spawnManager;
        SpatialIdentity trapSpatial = _elevation != null
            ? _elevation.SpatialIdentity
            : SpatialIdentity.DefaultBase(origin);
        float bestSqrDistance = float.PositiveInfinity;
        int bestId = int.MaxValue;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            Collider2D collider = _overlapBuffer[i];
            if (collider == null || !_registry.TryGetEntityId(collider, out EntityId candidateId)) continue;
            if (candidateId.Value == 0 || !_registry.IsDamageCollider(candidateId, collider)) continue;
            Vector2 closestPoint = collider.ClosestPoint(origin);
            float sqrDistance = (closestPoint - origin).sqrMagnitude;
            // Cheapest test first: a candidate that cannot beat the current choice needs no further validation.
            if (!IsPreferredCandidate(sqrDistance, candidateId.Value, bestSqrDistance, bestId)) continue;
            // A trap never triggers on someone on another cota or behind a wall on its own cota.
            SpatialIdentity candidateSpatial = _registry.ResolveSpatialIdentityOrDefault(candidateId, closestPoint);
            VerticalMovementState candidateState = _registry.TryGetElevationProvider(candidateId, out IElevationProvider candidateElev)
                ? candidateElev.VerticalState
                : VerticalMovementState.Grounded;
            if (!ElevationCombatRules.CanGroundAoeHit(trapSpatial.FloorIndex, trapSpatial.EffectiveBand, in candidateSpatial, candidateState, _elevationConfig))
            {
                continue;
            }
            if (WorldOcclusion.IsBlocked(origin, closestPoint, trapSpatial.FloorIndex, trapSpatial.EffectiveBand)) continue;
            if (!_registry.TryGetDamageable(candidateId, out IDamageable damageable)) continue;
            if (damageable is PlayerCharacter player)
            {
                if (!AbilityTargetPredicate.IsValidCombatant(caster, damageable) ||
                    !TrapPlayerTargetRules.IsValidTarget(casterParticipant, player, spawnManager)) continue;
            }
            else if (!AbilityTargetPredicate.IsValidEnemy(caster, damageable)) continue;

            enemyId = candidateId;
            bestSqrDistance = sqrDistance;
            bestId = candidateId.Value;
            found = true;
        }

        Array.Clear(_overlapBuffer, 0, count);
        return found;
    }

    /// <summary>
    /// The deterministic trigger choice: the nearer candidate wins; on an exact distance tie the lower entity id,
    /// so the result never depends on the physics overlap order.
    /// </summary>
    internal static bool IsPreferredCandidate(float sqrDistance, int candidateId, float bestSqrDistance, int bestId) =>
        sqrDistance < bestSqrDistance || (sqrDistance == bestSqrDistance && candidateId < bestId);

    /// <summary>
    /// Makes room for one new trap of <paramref name="casterId"/>: when the caster already owns
    /// <paramref name="maxPerCaster"/> untriggered traps, despawns the one with the least remaining lifetime.
    /// Returns true when a trap was despawned. State Authority only. <paramref name="scratch"/> is overwritten.
    /// </summary>
    public static bool TryEvictForNewTrap(NetworkRunner runner, EntityId casterId, int maxPerCaster, List<NetworkTrap> scratch)
    {
        if (runner == null || scratch == null) return false;

        scratch.Clear();
        runner.GetAllBehaviours(scratch);

        int owned = 0;
        for (int i = 0; i < scratch.Count; i++)
        {
            NetworkTrap trap = scratch[i];
            if (trap == null || trap.Object == null || !trap.Object.IsValid) continue;
            if (trap.CasterId != casterId || trap.HasTriggered) continue;
            scratch[owned++] = trap;
        }
        scratch.RemoveRange(owned, scratch.Count - owned);

        if (s_evictionRemainingTicks.Length < owned)
            s_evictionRemainingTicks = new int[Math.Max(owned, s_evictionRemainingTicks.Length * 2)];
        for (int i = 0; i < owned; i++)
            s_evictionRemainingTicks[i] = scratch[i].RemainingLifetimeTicks(runner);

        int index = TrapRules.SelectEvictionIndex(s_evictionRemainingTicks, owned, maxPerCaster);
        if (index == TrapRules.NoEviction) return false;

        NetworkObject evicted = scratch[index].Object;
        if (!evicted.HasStateAuthority) return false;

        runner.Despawn(evicted);
        return true;
    }

    internal int GetRestoredCasterEntityIdValue() => CasterEntityIdValue;
    internal void SetRestoredCasterEntityId(EntityId newCasterId) => CasterEntityIdValue = newCasterId.Value;

    /// <summary>True when the restored trap carries a committed caster participant (not legacy state).</summary>
    internal bool HasRestoredCommittedCaster => Object != null && Object.IsValid && CasterParticipant.IsValid;

    /// <summary>
    /// Keeps a restored trap whose caster avatar is not in the snapshot: rivalry and credit run on the committed
    /// participant, and the stale caster entity id is replaced by <see cref="GoneEntityIdValue"/>.
    /// </summary>
    internal void DetachRestoredCaster()
    {
        if (!HasStateAuthority) return;

        CasterEntityIdValue = GoneEntityIdValue;
    }

    /// <summary>
    /// Ends the lifetime of a restored trap whose caster could not be remapped, so it despawns on its next
    /// simulation tick without ever triggering, instead of failing the whole Host Migration restore.
    /// </summary>
    internal void ExpireRestoredTrap()
    {
        if (!HasStateAuthority) return;

        LifetimeTimer = TickTimer.None;
    }
}
