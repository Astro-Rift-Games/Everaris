using System.Collections.Generic;
using Fusion;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.GoblinRaider
{
    /// <summary>
    /// Authoritative frontal 90° dagger slash attack for Goblin Raider (GD-28 §§4, 9, US-106 / TASK-404).
    /// - Reach 1.25 u, arc 90°, fixed orientation during anticipation (0.35 s), recovery 0.25 s, cooldown 1.5 s.
    /// - Deals 6 physical damage and knockback 3, once per valid player inside the cone on the same elevation band.
    /// - Evaluates multi-item dislodge (10%, up to 3 distinct slots, shared 15 s cooldown per victim) on every
    ///   eligible hit even if this Goblin's internal 3-slot bag is already full (CA-17).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GoblinRaiderDaggerAttack : NetworkBehaviour, IAttack, IPreparedAttackLifecycleListener
    {
        private const int InitialColliderBufferSize = 32;

        [Header("Configuration")]
        [SerializeField] private GoblinRaiderConfig _config;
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
        private EnemyMovementAIController _movement;
        private EntityElevationNetworkController _elevation;

        /// <summary>Deterministic test seam (PlayMode tests only): when set, replaces RNG roll in [0,1).</summary>
        internal float? Test_DislodgeRollOverride;

        [Networked] public Vector2 FixedAttackDirection { get; private set; }
        [Networked] public int SlashSequence { get; private set; }
        [Networked] public float LastSlashArcDegrees { get; private set; }
        [Networked] public Vector2 LastSlashDirection { get; private set; }

        public GoblinRaiderConfig Config => _config;
        public AttackType Type => AttackType.Melee;
        public float CooldownSeconds => _config != null ? _config.AttackCooldownSeconds : GoblinRaiderProfileRules.AttackCooldownSeconds;
        public AttackInputMode InputMode => AttackInputMode.Press;
        public bool PreserveFrozenOriginOnExecute => false;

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
                SlashSequence = 0;
                LastSlashArcDegrees = _config != null ? _config.AttackArcDegrees : GoblinRaiderProfileRules.AttackArcDegrees;
                LastSlashDirection = Vector2.down;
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
        }

        public void OnPreparationCancelled()
        {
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

            if (_registry == null)
            {
                return AttackResult.Rejected(AttackFailureReason.MissingConfiguration);
            }

            Vector2 dir = request.Direction.sqrMagnitude >= 0.0001f
                ? request.Direction.normalized
                : (FixedAttackDirection.sqrMagnitude >= 0.0001f ? FixedAttackDirection.normalized : Vector2.down);
            FixedAttackDirection = dir;

            float reach = _config != null ? _config.AttackReach : GoblinRaiderProfileRules.AttackReach;
            float arcDegrees = _config != null ? _config.AttackArcDegrees : GoblinRaiderProfileRules.AttackArcDegrees;
            float damage = _config != null ? _config.DaggerDamage : GoblinRaiderProfileRules.DaggerDamage;
            float knockback = _config != null ? _config.DaggerKnockback : GoblinRaiderProfileRules.DaggerKnockback;
            EntityId attackerId = request.AttackerId.Value != 0
                ? request.AttackerId
                : (_character != null ? _character.Id : default);

            SlashSequence++;
            LastSlashArcDegrees = arcDegrees;
            LastSlashDirection = dir;

            byte floorIndex = _elevation != null ? _elevation.FloorIndex : (byte)0;
            ElevationBand band = _elevation != null ? _elevation.EffectiveBand : ElevationBand.Base;
            ElevationConfig elevCfg = _elevation != null ? _elevation.Config : null;
            SpatialIdentity attackerIdentity = _elevation != null
                ? _elevation.SpatialIdentity
                : SpatialIdentity.DefaultBase(request.Origin);

            float noiseIntensity = NoisePerceptionRules.ResolveDefaultIntensity(NoiseEventKind.ConventionalCombat, elevCfg);
            _registry.NoiseRegistry.EmitNoise(new NoiseEvent(
                floorIndex,
                band,
                request.Origin,
                noiseIntensity,
                NoiseEventKind.ConventionalCombat,
                request.SimulationTick));

            CollectSectorCandidates(request.Origin, dir, reach, arcDegrees, floorIndex, band, in attackerIdentity, elevCfg);

            for (int i = 0; i < _candidates.Count; i++)
            {
                CandidateHit candidate = _candidates[i];
                if (candidate.Orb != null)
                {
                    candidate.Orb.TryConsumeEnemyImpact(attackerId);
                    continue;
                }

                PlayerCharacter player = candidate.Player;
                if (player == null || !player.IsAlive || !player.CanReceiveDamage)
                {
                    continue;
                }

                bool wasDownedBefore = PlayerDownedGate.IsDowned(player);
                var damageRequest = new DamageRequest(
                    attackerId: attackerId,
                    targetId: candidate.PlayerId,
                    amount: damage,
                    damageType: DamageType.Physical,
                    direction: dir,
                    hitPoint: candidate.HitPoint,
                    simulationTick: request.SimulationTick,
                    knockbackForce: knockback);

                DamageResult result = _damageResolver != null
                    ? _damageResolver.Resolve(in damageRequest)
                    : player.ApplyDamage(in damageRequest);

                EvaluateDislodge(player, attackerId, in result, wasDownedBefore, request.SimulationTick, i);
            }

            return AttackResult.Executed();
        }

        private void EvaluateDislodge(
            PlayerCharacter player,
            EntityId attackerId,
            in DamageResult result,
            bool wasDownedBefore,
            int simulationTick,
            int targetOrdinal)
        {
            bool targetAliveAfter = player.IsAlive && !result.IsFatal;
            bool targetDownedAfter = PlayerDownedGate.IsDowned(player);
            bool wasFullyBlocked = !result.IsApplied || result.AppliedDamage <= 0f;

            if (!GoblinDislodgeRules.IsImpactEligibleForDislodge(
                    result.AppliedDamage,
                    wasFullyBlocked,
                    wasDownedBefore,
                    targetAliveAfter,
                    targetDownedAfter))
            {
                return;
            }

            if (!GoblinDislodgeCooldownRegistry.CanTriggerDislodge(Runner, player.Id))
            {
                return;
            }

            float chance = _config != null ? _config.DislodgeChance : GoblinRaiderProfileRules.DislodgeChance;
            ulong seed = unchecked(((ulong)(uint)attackerId.Value << 32) ^ (ulong)(uint)simulationTick ^ ((ulong)(uint)player.Id.Value * 0x9E3779B97F4A7C15UL) ^ (ulong)(targetOrdinal + 1));

            bool triggered = Test_DislodgeRollOverride.HasValue
                ? Test_DislodgeRollOverride.Value < chance
                : GoblinDislodgeRules.RollChance(chance, seed);
            if (!triggered)
            {
                return;
            }

            if (!player.TryGetComponent(out PlayerLootDropNetworkController dropController))
            {
                return;
            }

            int maxSlots = _config != null ? _config.MaxDislodgedSlots : GoblinRaiderProfileRules.MaxDislodgedSlots;
            float minDist = _config != null ? _config.DislodgeMinDistance : GoblinRaiderProfileRules.DislodgeMinDistance;
            float maxDist = _config != null ? _config.DislodgeMaxDistance : GoblinRaiderProfileRules.DislodgeMaxDistance;
            float sharedCooldown = _config != null ? _config.DislodgeSharedCooldownSeconds : GoblinRaiderProfileRules.DislodgeSharedCooldownSeconds;

            int dislodgedCount = dropController.TryAuthoritativeDislodgeByGoblin(
                attackerId,
                maxSlots,
                minDist,
                maxDist,
                seed ^ 0xD1B54A32D192ED03UL);

            if (dislodgedCount > 0)
            {
                GoblinDislodgeCooldownRegistry.StartSharedCooldown(Runner, player.Id, sharedCooldown);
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
            ElevationConfig elevCfg)
        {
            _candidates.Clear();
            _candidateIndexByPlayer.Clear();

            var filter = new ContactFilter2D
            {
                useTriggers = true,
                useLayerMask = false
            };

            int hitCount = Physics2D.OverlapCircle(origin, reach, filter, _colliderBuffer);
            float halfArcCos = Mathf.Cos(arcDegrees * 0.5f * Mathf.Deg2Rad);
            LayerMask obstacleMask = ResolvedObstacleMask;

            for (int i = 0; i < hitCount; i++)
            {
                Collider2D col = _colliderBuffer[i];
                if (col == null)
                {
                    continue;
                }

                ProtectiveOrbCollider orb = col.GetComponent<ProtectiveOrbCollider>() ?? col.GetComponentInParent<ProtectiveOrbCollider>();
                if (orb != null)
                {
                    Vector2 orbPoint = col.ClosestPoint(origin);
                    Vector2 toOrb = orbPoint - origin;
                    if (toOrb.sqrMagnitude > 0.0001f && Vector2.Dot(direction, toOrb.normalized) < halfArcCos)
                    {
                        continue;
                    }

                    if (!EnemyVisionRules.HasLineOfSightOnBand(floorIndex, band, origin, orbPoint, obstacleMask))
                    {
                        continue;
                    }

                    _candidates.Add(new CandidateHit { Orb = orb, HitPoint = orbPoint, SqrDistance = toOrb.sqrMagnitude });
                    continue;
                }

                PlayerCharacter player = col.GetComponent<PlayerCharacter>() ?? col.GetComponentInParent<PlayerCharacter>();
                if (player == null || !player.IsAlive || player.Id.Value == 0)
                {
                    continue;
                }

                Vector2 targetPoint = col.ClosestPoint(origin);
                Vector2 toTarget = targetPoint - origin;
                float distSqr = toTarget.sqrMagnitude;
                if (distSqr > reach * reach)
                {
                    continue;
                }

                if (distSqr > 0.0001f && Vector2.Dot(direction, toTarget.normalized) < halfArcCos)
                {
                    continue;
                }

                SpatialIdentity targetIdentity = _registry != null
                    ? _registry.ResolveSpatialIdentityOrDefault(player.Id, player.transform.position)
                    : SpatialIdentity.DefaultBase(player.transform.position);
                if (!ElevationCombatRules.CanMeleeHit(in attackerIdentity, in targetIdentity, elevCfg))
                {
                    continue;
                }

                if (!EnemyVisionRules.HasLineOfSightOnBand(floorIndex, band, origin, player.transform.position, obstacleMask))
                {
                    continue;
                }

                if (_candidateIndexByPlayer.TryGetValue(player.Id, out int existingIndex))
                {
                    if (distSqr < _candidates[existingIndex].SqrDistance)
                    {
                        _candidates[existingIndex] = new CandidateHit
                        {
                            PlayerId = player.Id,
                            Player = player,
                            HitPoint = targetPoint,
                            SqrDistance = distSqr
                        };
                    }
                    continue;
                }

                _candidateIndexByPlayer[player.Id] = _candidates.Count;
                _candidates.Add(new CandidateHit
                {
                    PlayerId = player.Id,
                    Player = player,
                    HitPoint = targetPoint,
                    SqrDistance = distSqr
                });
            }
        }

        private void CacheDependencies()
        {
            if (_character == null) _character = GetComponent<EnemyCharacter>();
            if (_movement == null) _movement = GetComponent<EnemyMovementAIController>();
            if (_elevation == null) _elevation = GetComponent<EntityElevationNetworkController>();
            if (_damageResolver == null)
            {
                _damageResolver = _damageResolverSource != null
                    ? _damageResolverSource as IDamageResolver
                    : GetComponentInParent<IDamageResolver>();
            }
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            CacheDependencies();
        }
#endif
    }
}
