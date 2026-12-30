using System.Collections.Generic;
using Fusion;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.BoneGolem
{
    /// <summary>
    /// Authoritative three-zone Seismic Slam attack for the Bone Golem (GD-28 §§4, 5, 9, 10, 13):
    /// - Freezes strike center (+1.5 u forward) and facing direction during 1.5 s anticipation.
    /// - Resolves direct impact (radius 2.5 u; 30 physical damage; KB 10) and fragile floor deterioration
    ///   (radius 5 u; -3 integrity once per surface) at the main impact tick.
    /// - Emits a radial shockwave (2.5 -> 4.5 u over 0.5 s at 4 u/s; 10 physical damage; KB 5) that
    ///   continues propagating even if the Golem dies or falls after the main impact, while guaranteeing
    ///   at most one hit per player per slam (even if the direct impact was shield-blocked).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BoneGolemSeismicSlamAttack : NetworkBehaviour, IAttack, IPreparedAttackLifecycleListener
    {
        [Header("Configuration")]
        [SerializeField] private BoneGolemSeismicSlamConfig _config;
        [SerializeField] private LayerMask _wallObstacleMask = EnemyVisionRules.DefaultVisionObstacleMask;

        [Header("Dependencies")]
        [SerializeField] private MonoBehaviour _damageResolverSource;

        private readonly HashSet<EntityId> _hitTargetIds = new HashSet<EntityId>();
        private readonly HashSet<NetworkBreakableFloor> _damagedFloors = new HashSet<NetworkBreakableFloor>();
        private readonly List<PlayerCharacter> _candidateBuffer = new List<PlayerCharacter>(16);

        private IDamageResolver _damageResolver;
        private EntityRegistry _registry;
        private EntityElevationNetworkController _elevation;
        private EnemyMovementAIController _movement;
        private CharacterBase _character;

        private EntityId _activeAttackerId;
        private Vector2 _activeFallbackFacing = Vector2.down;
        private float _previousEvaluatedWaveRadius;

        [Networked] public NetworkBool IsAnticipatingSlam { get; private set; }
        [Networked] public Vector2 FixedImpactCenter { get; private set; }
        [Networked] public Vector2 FixedFacingDirection { get; private set; }
        [Networked] public int SlamAnticipationSequence { get; private set; }
        [Networked] public int SlamImpactSequence { get; private set; }
        [Networked] public int SlamCancelSequence { get; private set; }

        [Networked] public NetworkBool IsWaveActive { get; private set; }
        [Networked] public int WaveStartTick { get; private set; }
        [Networked] public int WaveDurationTicks { get; private set; }
        [Networked] public byte WaveFloorIndex { get; private set; }
        [Networked] public sbyte WaveBandValue { get; private set; }
        [Networked] private float WaveStartRadiusNet { get; set; }
        [Networked] private float WaveEndRadiusNet { get; set; }

        public BoneGolemSeismicSlamConfig Config => _config;
        public AttackType Type => AttackType.AreaOfEffect;
        public float CooldownSeconds => _config != null ? _config.CooldownFromImpactSeconds : 4.0f;
        public AttackInputMode InputMode => AttackInputMode.Press;
        public bool PreserveFrozenOriginOnExecute => true;

        public float CurrentWaveRadius
        {
            get
            {
                if (Object == null || !Object.IsValid || !IsWaveActive || Runner == null)
                {
                    return 0f;
                }

                int elapsedTicks = Mathf.Max(0, (int)Runner.Tick - WaveStartTick);
                float progress = WaveDurationTicks > 0
                    ? Mathf.Clamp01((float)elapsedTicks / WaveDurationTicks)
                    : 1f;
                return BoneGolemSeismicSlamRules.ComputeWaveRadius(progress, WaveStartRadiusNet, WaveEndRadiusNet);
            }
        }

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
                IsAnticipatingSlam = false;
                IsWaveActive = false;
                FixedImpactCenter = transform.position;
                FixedFacingDirection = Vector2.down;
                WaveStartRadiusNet = _config != null ? _config.WaveStartRadius : 2.5f;
                WaveEndRadiusNet = _config != null ? _config.WaveEndRadius : 4.5f;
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
            float offset = _config != null ? _config.CenterForwardOffset : 1.5f;

            FixedFacingDirection = dir;
            FixedImpactCenter = BoneGolemSeismicSlamRules.ComputeImpactCenter(frozenRequest.Origin, dir, offset);
            IsAnticipatingSlam = true;
            SlamAnticipationSequence++;
        }

        public void OnPreparationCancelled()
        {
            if (!HasStateAuthority || Object == null || !Object.IsValid)
            {
                return;
            }

            IsAnticipatingSlam = false;
            SlamCancelSequence++;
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
                : (FixedFacingDirection.sqrMagnitude >= 0.0001f ? FixedFacingDirection.normalized : Vector2.down);
            float forwardOffset = _config != null ? _config.CenterForwardOffset : 1.5f;

            if (!IsAnticipatingSlam)
            {
                FixedFacingDirection = dir;
                FixedImpactCenter = BoneGolemSeismicSlamRules.ComputeImpactCenter(request.Origin, dir, forwardOffset);
            }

            IsAnticipatingSlam = false;
            SlamImpactSequence++;

            Vector2 impactCenter = FixedImpactCenter;
            byte floorIndex = _elevation != null ? _elevation.FloorIndex : (byte)0;
            ElevationBand band = _elevation != null ? _elevation.EffectiveBand : ElevationBand.Base;

            _activeAttackerId = request.AttackerId.Value != 0
                ? request.AttackerId
                : (_character != null ? _character.Id : default);
            _activeFallbackFacing = dir;
            _hitTargetIds.Clear();
            _damagedFloors.Clear();

            float directRadius = _config != null ? _config.DirectImpactRadius : 2.5f;
            float directDamage = _config != null ? _config.DirectImpactDamage : 30f;
            float directKnockback = _config != null ? _config.DirectImpactKnockback : 10f;
            float waveStartRadius = _config != null ? _config.WaveStartRadius : 2.5f;
            float waveEndRadius = _config != null ? _config.WaveEndRadius : 4.5f;
            float waveDurationSeconds = _config != null ? _config.WaveDurationSeconds : 0.5f;
            float deteriorationRadius = _config != null ? _config.FloorDeteriorationRadius : 5.0f;
            int integrityDamage = _config != null ? _config.FloorIntegrityDamage : 3;

            ResolveDirectImpact(
                impactCenter,
                floorIndex,
                band,
                directRadius,
                directDamage,
                directKnockback,
                request.SimulationTick);

            ResolveBreakableFloorDeterioration(
                impactCenter,
                floorIndex,
                band,
                deteriorationRadius,
                integrityDamage);

            float dt = Runner.DeltaTime > 0f ? Runner.DeltaTime : (1f / 60f);
            WaveStartTick = (int)Runner.Tick;
            WaveDurationTicks = Mathf.Max(1, Mathf.CeilToInt(waveDurationSeconds / dt));
            WaveFloorIndex = floorIndex;
            WaveBandValue = (sbyte)band;
            WaveStartRadiusNet = waveStartRadius;
            WaveEndRadiusNet = waveEndRadius;
            _previousEvaluatedWaveRadius = waveStartRadius;
            IsWaveActive = true;

            return AttackResult.Executed();
        }

        public override void FixedUpdateNetwork()
        {
            if (!HasStateAuthority || !IsWaveActive || Object == null || !Object.IsValid ||
                Runner == null || !Runner.IsForward)
            {
                return;
            }

            if (_registry == null)
            {
                _registry = Runner.GetComponent<EntityRegistry>();
            }

            if (_registry == null)
            {
                IsWaveActive = false;
                return;
            }

            int elapsedTicks = Mathf.Max(0, (int)Runner.Tick - WaveStartTick);
            if (elapsedTicks <= 0)
            {
                return;
            }

            float progress = WaveDurationTicks > 0
                ? Mathf.Clamp01((float)elapsedTicks / WaveDurationTicks)
                : 1f;
            float waveStartRadius = WaveStartRadiusNet;
            float waveEndRadius = WaveEndRadiusNet;
            float currentRadius = BoneGolemSeismicSlamRules.ComputeWaveRadius(progress, waveStartRadius, waveEndRadius);
            float waveDamage = _config != null ? _config.WaveDamage : 10f;
            float waveKnockback = _config != null ? _config.WaveKnockback : 5f;
            float innerMargin = _config != null ? _config.WaveInnerSweepMargin : 0.35f;

            ElevationBand waveBand = ElevationMath.ClampBand(WaveBandValue);
            CollectEligiblePlayersOnBand(WaveFloorIndex, waveBand);

            Vector2 impactCenter = FixedImpactCenter;
            for (int i = 0; i < _candidateBuffer.Count; i++)
            {
                PlayerCharacter player = _candidateBuffer[i];
                if (player == null || !player.IsAlive || !player.CanReceiveDamage)
                {
                    continue;
                }

                if (_hitTargetIds.Contains(player.Id))
                {
                    continue;
                }

                Vector2 playerPos = player.transform.position;
                if (!BoneGolemSeismicSlamRules.IsWithinWaveFront(
                        impactCenter,
                        playerPos,
                        _previousEvaluatedWaveRadius,
                        currentRadius,
                        waveStartRadius,
                        waveEndRadius,
                        innerMargin))
                {
                    continue;
                }

                if (!EnemyVisionRules.HasLineOfSightOnBand(WaveFloorIndex, waveBand, impactCenter, playerPos, ResolvedObstacleMask))
                {
                    continue;
                }

                _hitTargetIds.Add(player.Id);
                ApplySlamDamageToPlayer(player, impactCenter, waveDamage, waveKnockback, (int)Runner.Tick);
            }

            _previousEvaluatedWaveRadius = currentRadius;

            if (elapsedTicks >= WaveDurationTicks)
            {
                IsWaveActive = false;
            }
        }

        private int ResolveDirectImpact(
            Vector2 impactCenter,
            byte floorIndex,
            ElevationBand band,
            float directRadius,
            float damage,
            float knockback,
            int simulationTick)
        {
            CollectEligiblePlayersOnBand(floorIndex, band);
            int hitCount = 0;

            for (int i = 0; i < _candidateBuffer.Count; i++)
            {
                PlayerCharacter player = _candidateBuffer[i];
                if (player == null || !player.IsAlive || !player.CanReceiveDamage)
                {
                    continue;
                }

                Vector2 playerPos = player.transform.position;
                if (!BoneGolemSeismicSlamRules.IsWithinDirectImpact(impactCenter, playerPos, directRadius))
                {
                    continue;
                }

                if (!EnemyVisionRules.HasLineOfSightOnBand(floorIndex, band, impactCenter, playerPos, ResolvedObstacleMask))
                {
                    continue;
                }

                // Register BEFORE shield resolution so blocked direct hits still exclude the player from the wave (CA-08).
                _hitTargetIds.Add(player.Id);
                ApplySlamDamageToPlayer(player, impactCenter, damage, knockback, simulationTick);
                hitCount++;
            }

            return hitCount;
        }

        private void ResolveBreakableFloorDeterioration(
            Vector2 impactCenter,
            byte floorIndex,
            ElevationBand band,
            float deteriorationRadius,
            int integrityDamage)
        {
            IReadOnlyList<NetworkBreakableFloor> floors = NetworkBreakableFloor.Active;
            if (floors == null || floors.Count == 0 || integrityDamage <= 0)
            {
                return;
            }

            for (int i = 0; i < floors.Count; i++)
            {
                NetworkBreakableFloor floor = floors[i];
                if (floor == null || !floor.HasStateAuthority || floor.Object == null || !floor.Object.IsValid)
                {
                    continue;
                }

                if (floor.FloorState != BreakableFloorState.Intact ||
                    floor.FloorIndex != floorIndex ||
                    floor.UpperBand != band)
                {
                    continue;
                }

                if (!_damagedFloors.Add(floor))
                {
                    continue;
                }

                if (!floor.IntersectsCircle(impactCenter, deteriorationRadius))
                {
                    continue;
                }

                Vector2 samplePos = floor.ClosestPointOnFootprint(impactCenter);
                if (!EnemyVisionRules.HasLineOfSightOnBand(floorIndex, band, impactCenter, samplePos, ResolvedObstacleMask))
                {
                    continue;
                }

                floor.TryApplyIntegrityDamageAuthoritative(integrityDamage);
            }
        }

        private void CollectEligiblePlayersOnBand(byte floorIndex, ElevationBand band)
        {
            _candidateBuffer.Clear();
            if (_registry == null)
            {
                return;
            }

            foreach (ICharacter character in _registry.Characters)
            {
                if (character is not PlayerCharacter player || !player.IsAlive || !player.CanReceiveDamage)
                {
                    continue;
                }

                SpatialIdentity identity = _registry.ResolveSpatialIdentityOrDefault(player.Id, player.transform.position);
                if (identity.FloorIndex == floorIndex && identity.EffectiveBand == band)
                {
                    _candidateBuffer.Add(player);
                }
            }
        }

        private void ApplySlamDamageToPlayer(
            PlayerCharacter player,
            Vector2 impactCenter,
            float damageAmount,
            float knockbackForce,
            int simulationTick)
        {
            Vector2 playerPos = player.transform.position;
            Vector2 kbDirection = BoneGolemSeismicSlamRules.ComputeRadialKnockbackDirection(
                impactCenter,
                playerPos,
                _activeFallbackFacing);

            var request = new DamageRequest(
                attackerId: _activeAttackerId,
                targetId: player.Id,
                amount: damageAmount,
                damageType: DamageType.Physical,
                direction: kbDirection,
                hitPoint: playerPos,
                simulationTick: simulationTick,
                knockbackForce: knockbackForce);

            if (_damageResolver != null)
            {
                _damageResolver.Resolve(in request);
            }
            else
            {
                player.ApplyDamage(in request);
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

            if (_elevation == null)
            {
                _elevation = GetComponent<EntityElevationNetworkController>();
            }

            if (_movement == null)
            {
                _movement = GetComponent<EnemyMovementAIController>();
            }

            if (_character == null)
            {
                _character = GetComponent<CharacterBase>();
            }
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
