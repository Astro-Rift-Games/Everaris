using Fusion;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.CatacombsBat
{
    /// <summary>
    /// Authoritative immediate single-target bite attack for Catacombs Bat (GD-28 §§4, 9, US-107):
    /// - 0 s anticipation, triggers at <= 0.75 u, resolves up to 1.0 u.
    /// - 3 physical damage to the bat's single target; no knockback, no status, no contact damage, no friendly fire.
    /// - Blocked by solid walls and elevation mismatches; player shield blocks according to general rules
    ///   while always consuming the full 1.25 s cooldown.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CatacombsBatBiteAttack : NetworkBehaviour, IAttack
    {
        [Header("Configuration")]
        [SerializeField] private CatacombsBatConfig _config;
        [SerializeField] private LayerMask _wallObstacleMask = EnemyVisionRules.DefaultVisionObstacleMask;

        [Header("Dependencies")]
        [SerializeField] private MonoBehaviour _damageResolverSource;

        private IDamageResolver _damageResolver;
        private EntityRegistry _registry;
        private EnemyCharacter _character;
        private EnemyMovementAIController _movement;
        private EnemyStunNetworkEffect _stun;
        private EntityElevationNetworkController _elevation;

        [Networked] public int BiteSequence { get; private set; }
        [Networked] public Vector2 LastBiteDirection { get; private set; }

        public CatacombsBatConfig Config => _config;
        public AttackType Type => AttackType.Melee;
        public float CooldownSeconds => _config != null ? _config.BiteCooldownSeconds : CatacombsBatProfileRules.BiteCooldownSeconds;
        public AttackInputMode InputMode => AttackInputMode.Press;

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
                BiteSequence = 0;
                LastBiteDirection = Vector2.down;
            }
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

            if (_character != null && !_character.IsAlive)
            {
                return AttackResult.Rejected(AttackFailureReason.ControlDisabled);
            }

            if (_stun != null && _stun.IsActive)
            {
                return AttackResult.Rejected(AttackFailureReason.ControlDisabled);
            }

            if (_elevation != null && !_elevation.CanPerformOffensiveActions)
            {
                return AttackResult.Rejected(AttackFailureReason.ControlDisabled);
            }

            if (_registry == null)
            {
                return AttackResult.Rejected(AttackFailureReason.MissingConfiguration);
            }

            float reach = _config != null ? _config.BiteResolveReach : CatacombsBatProfileRules.BiteResolveReach;
            float damage = _config != null ? _config.BiteDamage : CatacombsBatProfileRules.BiteDamage;
            Vector2 origin = transform.position;
            EntityId attackerId = request.AttackerId.Value != 0
                ? request.AttackerId
                : (_character != null ? _character.Id : default);

            byte floorIndex = _elevation != null ? _elevation.FloorIndex : (byte)0;
            ElevationBand band = _elevation != null ? _elevation.EffectiveBand : ElevationBand.Base;
            ElevationConfig elevCfg = _elevation != null ? _elevation.Config : null;
            SpatialIdentity attackerIdentity = _elevation != null
                ? _elevation.SpatialIdentity
                : SpatialIdentity.DefaultBase(origin);

            // Resolve exclusively the bat's active target (fallback to closest eligible player only in direct unit invocation without target).
            EntityId targetId = default;
            PlayerCharacter targetPlayer = null;
            Vector2 targetPos = Vector2.zero;

            if (_movement != null && _movement.TryGetCurrentTarget(out EntityId activeId, out Transform activeTransform))
            {
                if (_registry.TryGetDamageable(activeId, out IDamageable dmg) &&
                    dmg is PlayerCharacter activePlayer &&
                    activePlayer.IsAlive &&
                    activePlayer.CanReceiveDamage)
                {
                    targetId = activeId;
                    targetPlayer = activePlayer;
                    targetPos = activeTransform.position;
                }
            }
            else
            {
                FindClosestPlayerWithinReach(origin, reach, out targetId, out targetPlayer, out targetPos);
            }

            Vector2 dir = request.Direction.sqrMagnitude >= 0.0001f ? request.Direction.normalized : Vector2.down;
            if (targetPlayer != null)
            {
                Vector2 toTarget = targetPos - origin;
                if (toTarget.sqrMagnitude >= 0.0001f)
                {
                    dir = toTarget.normalized;
                }
            }

            BiteSequence++;
            LastBiteDirection = dir;

            float noiseIntensity = NoisePerceptionRules.ResolveDefaultIntensity(NoiseEventKind.ConventionalCombat, elevCfg);
            _registry.NoiseRegistry.EmitNoise(new NoiseEvent(
                floorIndex,
                band,
                origin,
                noiseIntensity,
                NoiseEventKind.ConventionalCombat,
                request.SimulationTick));

            if (targetPlayer == null || targetId.Value == 0)
            {
                return AttackResult.Executed();
            }

            Vector2 hitPoint = targetPos;
            if ((hitPoint - origin).sqrMagnitude > reach * reach)
            {
                return AttackResult.Executed();
            }

            SpatialIdentity targetIdentity = _registry.ResolveSpatialIdentityOrDefault(targetId, hitPoint);
            if (!ElevationCombatRules.CanMeleeHit(in attackerIdentity, in targetIdentity, elevCfg))
            {
                return AttackResult.Executed();
            }

            if (!EnemyVisionRules.HasLineOfSightOnBand(floorIndex, band, origin, hitPoint, ResolvedObstacleMask))
            {
                return AttackResult.Executed();
            }

            ProtectiveOrbCollider orb = targetPlayer.GetComponentInChildren<ProtectiveOrbCollider>(false);
            if (orb != null && orb.CanInterceptEnemyImpact(attackerId))
            {
                orb.TryConsumeEnemyImpact(attackerId);
                return AttackResult.Executed();
            }

            var dmgReq = new DamageRequest(
                attackerId: attackerId,
                targetId: targetId,
                amount: damage,
                damageType: DamageType.Physical,
                direction: dir,
                hitPoint: hitPoint,
                simulationTick: request.SimulationTick,
                knockbackForce: 0f);

            if (_damageResolver != null)
            {
                _damageResolver.Resolve(in dmgReq);
            }
            else
            {
                targetPlayer.ApplyDamage(in dmgReq);
            }

            return AttackResult.Executed();
        }

        private void FindClosestPlayerWithinReach(
            Vector2 origin,
            float reach,
            out EntityId bestId,
            out PlayerCharacter bestPlayer,
            out Vector2 bestPos)
        {
            bestId = default;
            bestPlayer = null;
            bestPos = origin;
            float bestSqr = reach * reach;

            Collider2D[] cols = Physics2D.OverlapCircleAll(origin, reach);
            for (int i = 0; i < cols.Length; i++)
            {
                Collider2D col = cols[i];
                if (col == null) continue;
                if (!_registry.TryGetEntityId(col, out EntityId candidateId) || !_registry.IsDamageCollider(candidateId, col)) continue;
                if (!_registry.TryGetDamageable(candidateId, out IDamageable dmg) || dmg is not PlayerCharacter player || !player.IsAlive || !player.CanReceiveDamage) continue;

                Vector2 pos = player.transform.position;
                float sqr = (pos - origin).sqrMagnitude;
                if (sqr <= bestSqr)
                {
                    bestSqr = sqr;
                    bestId = candidateId;
                    bestPlayer = player;
                    bestPos = pos;
                }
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
