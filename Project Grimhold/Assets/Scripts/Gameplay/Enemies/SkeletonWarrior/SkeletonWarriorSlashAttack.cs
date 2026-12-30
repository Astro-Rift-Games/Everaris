using System.Collections.Generic;
using Fusion;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.SkeletonWarrior
{
    /// <summary>
    /// Authoritative frontal sector slash attack for both Skeleton Warrior profiles:
    /// - Defensive (GD-28 §4.1): single 90° slash, 1.5 u reach, 15 physical damage, KB 7.
    /// - Offensive (GD-28 §4.2): immobile 2-cut combo separated by 0.3 s, 120° arc, 1.5 u reach,
    ///   10 physical damage each, KB 7 ONLY on the second cut.
    /// Each cut resolves geometry, blocking and damage independently. CC/Death/Fall cancels pending
    /// cuts without reverting damage already applied; CC triggers full cooldown immediately.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SkeletonWarriorSlashAttack : NetworkBehaviour, IAttack, IPreparedAttackLifecycleListener, ISequentialAttackController
    {
        private const int InitialColliderBufferSize = 32;

        [Header("Configuration")]
        [SerializeField] private SkeletonWarriorProfileConfig _config;
        [SerializeField] private LayerMask _wallObstacleMask = EnemyVisionRules.DefaultVisionObstacleMask;

        [Header("Dependencies")]
        [SerializeField] private MonoBehaviour _damageResolverSource;

        private struct CandidateHit
        {
            public EntityId PlayerId;
            public PlayerCharacter Player;
            public Vector2 HitPoint;
            public ProtectiveOrbCollider Orb;
            public float SqrDistance;
        }

        private Collider2D[] _colliderBuffer = new Collider2D[InitialColliderBufferSize];
        private readonly Dictionary<EntityId, int> _candidateIndexByPlayer = new();
        private readonly List<CandidateHit> _candidates = new(8);

        private IDamageResolver _damageResolver;
        private EntityRegistry _registry;
        private EnemyCharacter _character;
        private EnemyCombatAIController _combat;
        private EnemyMovementAIController _movement;
        private EnemyStunNetworkEffect _stun;
        private EntityElevationNetworkController _elevation;

        private EntityId _activeAttackerId;
        private int _pendingNextSlashIndex;
        private bool _isResolvingImpactNow;

        [Networked] public Vector2 FixedAttackDirection { get; private set; }
        [Networked] public NetworkBool IsInterCutDelayActive { get; private set; }
        [Networked] private TickTimer InterCutTimer { get; set; }
        [Networked] public int SlashSequence { get; private set; }
        [Networked] public byte LastSlashHandIndex { get; private set; }
        [Networked] public float LastSlashArcDegrees { get; private set; }
        [Networked] public Vector2 LastSlashDirection { get; private set; }

        public SkeletonWarriorProfileConfig ProfileConfig => _config;
        public AttackType Type => AttackType.Melee;
        public float CooldownSeconds => _config != null ? _config.CooldownFromLastImpactSeconds : SkeletonWarriorProfileRules.DefensiveCooldownSeconds;
        public AttackInputMode InputMode => AttackInputMode.Press;
        public bool PreserveFrozenOriginOnExecute => false;

        public bool IsSequenceInProgress => Object != null && Object.IsValid && IsInterCutDelayActive;
        public bool DefersRecoveryAndCooldownToSequence => _config != null && _config.SlashCount > 1;
        public bool IsResolvingImpactOrInterCut => _isResolvingImpactNow || IsSequenceInProgress;

        private LayerMask ResolvedObstacleMask =>
            _wallObstacleMask.value != 0
                ? _wallObstacleMask
                : (_movement != null && _movement.ObstacleLayer.value != 0
                    ? _movement.ObstacleLayer
                    : EnemyVisionRules.DefaultVisionObstacleMask);

        private void Awake()
        {
            CacheDependencies();
        }

        public override void Spawned()
        {
            CacheDependencies();
            _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;

            if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
            {
                FixedAttackDirection = Vector2.down;
                IsInterCutDelayActive = false;
                InterCutTimer = TickTimer.None;
                SlashSequence = 0;
                LastSlashHandIndex = 0;
                LastSlashArcDegrees = _config != null ? _config.SlashArcDegrees : SkeletonWarriorProfileRules.DefensiveAttackArcDegrees;
                LastSlashDirection = Vector2.down;
                _pendingNextSlashIndex = 0;
            }
        }

        public void OnPreparationStarted(in AttackRequest frozenRequest)
        {
            if (!HasStateAuthority || Object == null || !Object.IsValid)
            {
                return;
            }

            Vector2 dir = frozenRequest.Direction.sqrMagnitude >= 0.0001f
                ? frozenRequest.Direction.normalized
                : Vector2.down;

            FixedAttackDirection = dir;
            IsInterCutDelayActive = false;
            InterCutTimer = TickTimer.None;
            _pendingNextSlashIndex = 0;
        }

        public void OnPreparationCancelled()
        {
            if (!HasStateAuthority || Object == null || !Object.IsValid)
            {
                return;
            }

            IsInterCutDelayActive = false;
            InterCutTimer = TickTimer.None;
            _pendingNextSlashIndex = 0;
        }

        public AttackResult Execute(in AttackRequest request)
        {
            if (!HasStateAuthority || Object == null || !Object.IsValid || Runner == null)
            {
                return AttackResult.Rejected(AttackFailureReason.MissingAuthority);
            }

            CacheDependencies();
            if (_registry == null)
            {
                _registry = Runner.GetComponent<EntityRegistry>();
            }

            if (_registry == null || _config == null)
            {
                return AttackResult.Rejected(AttackFailureReason.MissingConfiguration);
            }

            Vector2 dir = request.Direction.sqrMagnitude >= 0.0001f
                ? request.Direction.normalized
                : (FixedAttackDirection.sqrMagnitude >= 0.0001f ? FixedAttackDirection.normalized : Vector2.down);

            FixedAttackDirection = dir;
            _activeAttackerId = request.AttackerId.Value != 0
                ? request.AttackerId
                : (_character != null ? _character.Id : default);

            Vector2 origin = request.Origin;
            ResolveSlashAuthoritative(0, origin, dir, request.SimulationTick);

            if (SkeletonWarriorCombatRules.HasFollowUpSlash(0, _config.SlashCount))
            {
                _pendingNextSlashIndex = 1;
                IsInterCutDelayActive = true;
                float delay = Mathf.Max(0.01f, _config.InterCutDelaySeconds);
                InterCutTimer = TickTimer.CreateFromSeconds(Runner, delay);
            }
            else
            {
                _pendingNextSlashIndex = 0;
                IsInterCutDelayActive = false;
                InterCutTimer = TickTimer.None;
            }

            return AttackResult.Executed();
        }

        public override void FixedUpdateNetwork()
        {
            if (!HasStateAuthority || !IsInterCutDelayActive || Object == null || !Object.IsValid ||
                Runner == null || !Runner.IsForward)
            {
                return;
            }

            bool isAlive = _character == null || _character.IsAlive;
            bool isStunned = _stun != null && _stun.IsActive;
            bool blockedByElevation = _elevation != null && !_elevation.CanPerformOffensiveActions;

            if (!isAlive || blockedByElevation)
            {
                InterruptSequenceAuthoritative(consumeFullCooldown: false);
                return;
            }

            if (isStunned)
            {
                InterruptSequenceAuthoritative(consumeFullCooldown: true);
                return;
            }

            if (!InterCutTimer.ExpiredOrNotRunning(Runner))
            {
                return;
            }

            int slashIndex = _pendingNextSlashIndex > 0 ? _pendingNextSlashIndex : 1;
            Vector2 dir = FixedAttackDirection.sqrMagnitude >= 0.0001f ? FixedAttackDirection.normalized : Vector2.down;
            Vector2 origin = _combat != null && _combat.AttackOrigin != null
                ? (Vector2)_combat.AttackOrigin.position
                : (Vector2)transform.position;
            int currentTick = (int)Runner.Tick;

            ResolveSlashAuthoritative(slashIndex, origin, dir, currentTick);

            if (SkeletonWarriorCombatRules.HasFollowUpSlash(slashIndex, _config.SlashCount))
            {
                _pendingNextSlashIndex = slashIndex + 1;
                float delay = Mathf.Max(0.01f, _config.InterCutDelaySeconds);
                InterCutTimer = TickTimer.CreateFromSeconds(Runner, delay);
            }
            else
            {
                IsInterCutDelayActive = false;
                InterCutTimer = TickTimer.None;
                _pendingNextSlashIndex = 0;

                var followUpRequest = new AttackRequest(_activeAttackerId, origin, dir, currentTick);
                _combat?.CompleteSequentialAttackAuthoritative(in followUpRequest);
            }
        }

        public void InterruptSequenceAuthoritative(bool consumeFullCooldown)
        {
            if (!HasStateAuthority || Object == null || !Object.IsValid)
            {
                return;
            }

            bool wasActive = IsInterCutDelayActive;
            IsInterCutDelayActive = false;
            InterCutTimer = TickTimer.None;
            _pendingNextSlashIndex = 0;

            if (wasActive && consumeFullCooldown)
            {
                _combat?.StartCooldownFromCancellationAuthoritative();
            }
        }

        private void ResolveSlashAuthoritative(int slashIndex, Vector2 origin, Vector2 direction, int simulationTick)
        {
            _isResolvingImpactNow = true;
            try
            {
                if (_registry == null)
                {
                    _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
                }

                if (_registry == null || _config == null)
                {
                    return;
                }

                float reach = _config.SlashReach;
                float arcDegrees = _config.SlashArcDegrees;
                float damage = _config.DamagePerSlash;
                float knockback = SkeletonWarriorCombatRules.GetKnockbackForSlashIndex(
                    _config.Profile,
                    slashIndex,
                    _config.FinalSlashKnockback);

                SlashSequence++;
                LastSlashHandIndex = (byte)(slashIndex % 2);
                LastSlashArcDegrees = arcDegrees;
                LastSlashDirection = direction;

                byte floorIndex = _elevation != null ? _elevation.FloorIndex : (byte)0;
                ElevationBand band = _elevation != null ? _elevation.EffectiveBand : ElevationBand.Base;
                ElevationConfig elevCfg = _elevation != null ? _elevation.Config : null;
                SpatialIdentity attackerIdentity = _elevation != null
                    ? _elevation.SpatialIdentity
                    : SpatialIdentity.DefaultBase(origin);

                float noiseIntensity = NoisePerceptionRules.ResolveDefaultIntensity(NoiseEventKind.ConventionalCombat, elevCfg);
                _registry.NoiseRegistry.EmitNoise(new NoiseEvent(
                    floorIndex,
                    band,
                    origin,
                    noiseIntensity,
                    NoiseEventKind.ConventionalCombat,
                    simulationTick));

                CollectSectorCandidates(origin, direction, reach, arcDegrees, floorIndex, band, in attackerIdentity, elevCfg);

                for (int i = 0; i < _candidates.Count; i++)
                {
                    CandidateHit candidate = _candidates[i];
                    if (candidate.Orb != null)
                    {
                        candidate.Orb.TryConsumeEnemyImpact(_activeAttackerId);
                        continue;
                    }

                    if (candidate.Player == null || !candidate.Player.IsAlive || !candidate.Player.CanReceiveDamage)
                    {
                        continue;
                    }

                    var request = new DamageRequest(
                        attackerId: _activeAttackerId,
                        targetId: candidate.PlayerId,
                        amount: damage,
                        damageType: DamageType.Physical,
                        direction: direction,
                        hitPoint: candidate.HitPoint,
                        simulationTick: simulationTick,
                        knockbackForce: knockback);

                    if (_damageResolver != null)
                    {
                        _damageResolver.Resolve(in request);
                    }
                    else
                    {
                        candidate.Player.ApplyDamage(in request);
                    }
                }
            }
            finally
            {
                _candidates.Clear();
                _candidateIndexByPlayer.Clear();
                _isResolvingImpactNow = false;
            }
        }

        private void CollectSectorCandidates(
            Vector2 origin,
            Vector2 direction,
            float reach,
            float arcDegrees,
            byte floorIndex,
            ElevationBand band,
            in SpatialIdentity attackerIdentity,
            ElevationConfig attackerConfig)
        {
            _candidates.Clear();
            _candidateIndexByPlayer.Clear();

            var filter = new ContactFilter2D
            {
                useLayerMask = false,
                useTriggers = true
            };

            int hitCount = Physics2DOverlapUtility.OverlapCircleAllNonAlloc(
                origin,
                reach,
                filter,
                ref _colliderBuffer);

            Vector2 bodyOrigin = transform.position;
            LayerMask obstacleMask = ResolvedObstacleMask;

            for (int i = 0; i < hitCount; i++)
            {
                Collider2D col = _colliderBuffer[i];
                if (col == null)
                {
                    continue;
                }

                ProtectiveOrbCollider orb = null;
                EntityId targetId;
                if (col.TryGetComponent(out ProtectiveOrbCollider foundOrb))
                {
                    if (!foundOrb.CanInterceptEnemyImpact(_activeAttackerId))
                    {
                        continue;
                    }

                    orb = foundOrb;
                    targetId = foundOrb.OwnerId;
                }
                else if (!_registry.TryGetEntityId(col, out targetId) || !_registry.IsDamageCollider(targetId, col))
                {
                    continue;
                }

                if (targetId == _activeAttackerId || targetId.Value == 0)
                {
                    continue;
                }

                if (!_registry.TryGetDamageable(targetId, out IDamageable damageable) ||
                    damageable is not PlayerCharacter player ||
                    !player.IsAlive ||
                    !player.CanReceiveDamage)
                {
                    continue;
                }

                Vector2 hitPoint = col.ClosestPoint(origin);
                if (!SkeletonWarriorCombatRules.IsTargetWithinSlashSector(origin, direction, hitPoint, reach, arcDegrees))
                {
                    continue;
                }

                SpatialIdentity targetIdentity = _registry.ResolveSpatialIdentityOrDefault(targetId, hitPoint);
                if (!ElevationCombatRules.CanMeleeHit(in attackerIdentity, in targetIdentity, attackerConfig))
                {
                    continue;
                }

                if (!EnemyVisionRules.HasLineOfSightOnBand(floorIndex, band, bodyOrigin, hitPoint, obstacleMask))
                {
                    continue;
                }

                float sqrDist = (hitPoint - origin).sqrMagnitude;
                if (_candidateIndexByPlayer.TryGetValue(targetId, out int existingIndex))
                {
                    CandidateHit previous = _candidates[existingIndex];
                    bool preferOrb = orb != null && previous.Orb == null;
                    bool closerSameKind = (orb != null) == (previous.Orb != null) && sqrDist < previous.SqrDistance;
                    if (preferOrb || closerSameKind)
                    {
                        _candidates[existingIndex] = new CandidateHit
                        {
                            PlayerId = targetId,
                            Player = player,
                            HitPoint = hitPoint,
                            Orb = orb,
                            SqrDistance = sqrDist
                        };
                    }
                }
                else
                {
                    _candidateIndexByPlayer[targetId] = _candidates.Count;
                    _candidates.Add(new CandidateHit
                    {
                        PlayerId = targetId,
                        Player = player,
                        HitPoint = hitPoint,
                        Orb = orb,
                        SqrDistance = sqrDist
                    });
                }
            }

            if (hitCount > 0)
            {
                System.Array.Clear(_colliderBuffer, 0, hitCount);
            }
        }

        private void CacheDependencies()
        {
            if (_damageResolverSource != null)
            {
                _damageResolver = _damageResolverSource as IDamageResolver;
            }

            if (_damageResolver == null)
            {
                _damageResolver = GetComponent<IDamageResolver>() ?? GetComponentInParent<IDamageResolver>();
            }

            if (_character == null) _character = GetComponent<EnemyCharacter>();
            if (_combat == null) _combat = GetComponent<EnemyCombatAIController>();
            if (_movement == null) _movement = GetComponent<EnemyMovementAIController>();
            if (_stun == null) _stun = GetComponent<EnemyStunNetworkEffect>();
            if (_elevation == null) _elevation = GetComponent<EntityElevationNetworkController>();
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (_wallObstacleMask == 0)
            {
                _wallObstacleMask = EnemyVisionRules.DefaultVisionObstacleMask;
            }

            CacheDependencies();
        }
#endif
    }
}
