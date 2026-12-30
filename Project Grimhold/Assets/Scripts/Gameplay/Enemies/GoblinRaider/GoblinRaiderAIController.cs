using Fusion;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.GoblinRaider
{
    public enum GoblinBehaviorPhase : byte
    {
        Normal = 0,
        ApproachingPickup = 1,
        CollectingPickup = 2,
        Fleeing = 3
    }

    /// <summary>
    /// Authoritative Goblin Raider looting &amp; divergent-flee state machine (GD-28 §§5, 6, 7, 9, US-106 / TASK-405).
    /// Coordinates 1-to-1 pickup assignment, interruptible 0.5 s collection channel, 8 s divergent flee
    /// within Escape Leash (18 u), and encounter-scoped alert sharing via <see cref="GoblinLootingCoordinator"/>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GoblinRaiderAIController : NetworkBehaviour, IEnemyMovementOverride, IEnemyTargetAcquisitionListener
    {
        [SerializeField] private GoblinRaiderConfig _config;
        [SerializeField] private EnemyCharacter _character;
        [SerializeField] private EnemyMovementAIController _movement;
        [SerializeField] private EnemyCombatAIController _combat;
        [SerializeField] private EnemyStunNetworkEffect _stun;
        [SerializeField] private EntityElevationNetworkController _elevation;
        [SerializeField] private GoblinLootBagController _bag;

        [Networked] public GoblinBehaviorPhase CurrentPhase { get; private set; }
        [Networked] private TickTimer CollectionTimer { get; set; }
        [Networked] private TickTimer FleeTimer { get; set; }
        [Networked] private Vector2 FleeDirection { get; set; }

        private TickTimer _pickupScanTimer;
        private Vector2 _overrideMoveDir;
        private float _overrideMoveSpeed;

        public GoblinRaiderConfig Config => _config;
        public EnemyCharacter Character => _character;
        public EnemyMovementAIController Movement => _movement;
        public GoblinLootBagController Bag => _bag;
        public EntityId CharacterId => _character != null ? _character.Id : default;
        public byte ElevationFloorIndex => _elevation != null ? _elevation.FloorIndex : (byte)0;
        public ElevationBand ElevationEffectiveBand => _elevation != null ? _elevation.EffectiveBand : ElevationBand.Base;

        public bool CanAcceptNewPickupAssignment
        {
            get
            {
                if (Object == null || !Object.IsValid || _character == null || !_character.IsAlive) return false;
                if (CurrentPhase != GoblinBehaviorPhase.Normal) return false;
                if (_stun != null && _stun.IsActive) return false;
                if (_elevation != null && _elevation.VerticalState == VerticalMovementState.Falling) return false;
                if (_combat != null && _combat.IsAttackSequenceActive) return false;
                return true;
            }
        }

        public bool IsOverridingMovement =>
            Object != null && Object.IsValid &&
            (CurrentPhase == GoblinBehaviorPhase.ApproachingPickup ||
             CurrentPhase == GoblinBehaviorPhase.CollectingPickup ||
             CurrentPhase == GoblinBehaviorPhase.Fleeing);

        public bool SuppressAttackInitiation =>
            Object != null && Object.IsValid &&
            (CurrentPhase == GoblinBehaviorPhase.CollectingPickup ||
             CurrentPhase == GoblinBehaviorPhase.Fleeing);

        public bool TryResolveOverrideMove(out Vector2 direction, out float speed)
        {
            direction = _overrideMoveDir;
            speed = _overrideMoveSpeed;
            return IsOverridingMovement;
        }

        private void Awake()
        {
            CacheDependencies();
        }

        public override void Spawned()
        {
            CacheDependencies();
            if (HasStateAuthority && Runner != null)
            {
                GoblinLootingCoordinator.Register(Runner, this);
                if (!HostMigrationRestoreUtility.IsRestoreSpawn(this))
                {
                    CurrentPhase = GoblinBehaviorPhase.Normal;
                    CollectionTimer = TickTimer.None;
                    FleeTimer = TickTimer.None;
                    FleeDirection = Vector2.zero;
                }
            }
        }

        public override void Despawned(NetworkRunner runner, bool hasState)
        {
            GoblinLootingCoordinator.Unregister(runner, this);
        }

        private void OnDestroy()
        {
            if (Runner != null)
            {
                GoblinLootingCoordinator.Unregister(Runner, this);
            }
        }

        public void OnTargetAcquiredFromPassive(EntityId targetId, Transform targetTransform, bool fromSharedAlert)
        {
            if (!HasStateAuthority || Runner == null || fromSharedAlert || _character == null || _character.EncounterIdValue <= 0)
            {
                return;
            }

            GoblinLootingCoordinator.AlertSameEncounterPeers(Runner, this, targetId, targetTransform, _character.EncounterIdValue);
        }

        public bool IsPickupNavigable(Vector2 pickupPosition)
        {
            EnemyPathfindingNavigator nav = _movement != null ? _movement.PathfindingNavigator : null;
            if (nav == null || nav.Grid == null)
            {
                // In minimal test scenes without a baked PathfindingGrid, require unobstructed same-band line.
                LayerMask obstacleMask = _movement != null ? _movement.ObstacleLayer : EnemyVisionRules.DefaultVisionObstacleMask;
                return EnemyVisionRules.HasLineOfSightOnBand(
                    ElevationFloorIndex,
                    ElevationEffectiveBand,
                    transform.position,
                    pickupPosition,
                    obstacleMask);
            }

            return nav.Grid.IsWalkableWorldPosition(pickupPosition, ElevationEffectiveBand);
        }

        public override void FixedUpdateNetwork()
        {
            if (!HasStateAuthority || Object == null || !Object.IsValid || Runner == null)
            {
                return;
            }

            _overrideMoveDir = Vector2.zero;
            _overrideMoveSpeed = 0f;

            if (_character == null || !_character.IsAlive)
            {
                AbortLootingAndFlee();
                return;
            }

            bool isStunned = _stun != null && _stun.IsActive;
            bool isKnockback = _movement != null && _movement.IsKnockbackActive;
            bool isFalling = _elevation != null && _elevation.VerticalState == VerticalMovementState.Falling;

            // Valid interruptions cancel pickup collection while preserving already-looted bag items (CA-15, CA-21).
            if (CurrentPhase == GoblinBehaviorPhase.CollectingPickup && (isStunned || isKnockback || isFalling))
            {
                CancelCollectionToNormal();
                return;
            }

            if (isFalling || isStunned)
            {
                return;
            }

            switch (CurrentPhase)
            {
                case GoblinBehaviorPhase.Normal:
                    StepNormal();
                    break;
                case GoblinBehaviorPhase.ApproachingPickup:
                    StepApproachingPickup();
                    break;
                case GoblinBehaviorPhase.CollectingPickup:
                    StepCollectingPickup();
                    break;
                case GoblinBehaviorPhase.Fleeing:
                    StepFleeing();
                    break;
            }
        }

        private void StepNormal()
        {
            if (_combat != null && _combat.IsAttackSequenceActive)
            {
                return;
            }

            if (!_pickupScanTimer.ExpiredOrNotRunning(Runner))
            {
                return;
            }

            float scanInterval = _config != null ? _config.PickupScanIntervalSeconds : 0.25f;
            _pickupScanTimer = TickTimer.CreateFromSeconds(Runner, scanInterval);

            float detectRadius = _config != null ? _config.PickupDetectionRange : GoblinRaiderProfileRules.PickupDetectionRange;
            if (GoblinLootingCoordinator.TryAssignClosestEligiblePickup(Runner, this, detectRadius, out _))
            {
                CurrentPhase = GoblinBehaviorPhase.ApproachingPickup;
            }
        }

        private void StepApproachingPickup()
        {
            if (!GoblinLootingCoordinator.TryGetAssignedPickup(Runner, CharacterId, out NetworkLootPickup pickup) ||
                _bag == null || !_bag.CanAcceptAny(pickup.LootDefinition, pickup.Amount))
            {
                GoblinLootingCoordinator.ReleaseAssignment(Runner, CharacterId);
                CurrentPhase = GoblinBehaviorPhase.Normal;
                return;
            }

            Vector2 selfPos = transform.position;
            Vector2 pickupPos = pickup.transform.position;
            float collectRange = _config != null ? _config.PickupCollectRange : GoblinRaiderProfileRules.PickupCollectRange;
            float dist = Vector2.Distance(selfPos, pickupPos);

            if (dist <= collectRange)
            {
                float collectDuration = _config != null ? _config.PickupCollectDurationSeconds : GoblinRaiderProfileRules.PickupCollectDurationSeconds;
                CurrentPhase = GoblinBehaviorPhase.CollectingPickup;
                CollectionTimer = TickTimer.CreateFromSeconds(Runner, collectDuration);
                _overrideMoveDir = Vector2.zero;
                _overrideMoveSpeed = 0f;
                return;
            }

            Vector2 moveDir = Vector2.zero;
            EnemyPathfindingNavigator nav = _movement != null ? _movement.PathfindingNavigator : null;
            if (nav != null && nav.Grid != null && nav.Grid.IsBuilt)
            {
                moveDir = nav.GetDirectionToTarget(selfPos, pickupPos, Runner.Tick, ElevationEffectiveBand, _movement.VerticalCapabilities);
            }

            if (moveDir.sqrMagnitude < 0.0001f)
            {
                Vector2 dir = pickupPos - selfPos;
                moveDir = dir.sqrMagnitude > 0.0001f ? dir.normalized : Vector2.zero;
            }

            _overrideMoveDir = moveDir;
            _overrideMoveSpeed = _config != null ? _config.ApproachSpeed : GoblinRaiderProfileRules.PursuitSpeed;
        }

        private void StepCollectingPickup()
        {
            _overrideMoveDir = Vector2.zero;
            _overrideMoveSpeed = 0f;

            if (!GoblinLootingCoordinator.TryGetAssignedPickup(Runner, CharacterId, out NetworkLootPickup pickup) ||
                _bag == null || !_bag.CanAcceptAny(pickup.LootDefinition, pickup.Amount))
            {
                CancelCollectionToNormal();
                return;
            }

            float collectRange = _config != null ? _config.PickupCollectRange : GoblinRaiderProfileRules.PickupCollectRange;
            if (Vector2.Distance(transform.position, pickup.transform.position) > collectRange + 0.25f)
            {
                CurrentPhase = GoblinBehaviorPhase.ApproachingPickup;
                return;
            }

            if (!CollectionTimer.ExpiredOrNotRunning(Runner))
            {
                return;
            }

            int collected = _bag.TryCollectFromPickupAuthoritative(pickup, CharacterId);
            GoblinLootingCoordinator.ReleaseAssignment(Runner, CharacterId);
            CollectionTimer = TickTimer.None;

            if (collected <= 0)
            {
                CurrentPhase = GoblinBehaviorPhase.Normal;
                return;
            }

            TryStartFleeOrResume();
        }

        private void TryStartFleeOrResume()
        {
            float safeDist = _config != null ? _config.SafeFleeDistance : GoblinRaiderProfileRules.SafeFleeDistance;
            if (!TryGetNearestThreat(out Vector2 threatCentroid, out float nearestDist) || nearestDist >= safeDist)
            {
                // Already safe: omit flee (CA-18).
                CurrentPhase = GoblinBehaviorPhase.Normal;
                return;
            }

            Vector2 selfPos = transform.position;
            Vector2 homePos = _movement != null ? _movement.HomeAreaPosition : selfPos;
            float escapeLeash = _config != null ? _config.EscapeLeashRadius : GoblinRaiderProfileRules.EscapeLeashRadius;

            if (!GoblinLootingCoordinator.TrySelectDivergentFleeDirection(
                    Runner,
                    this,
                    selfPos,
                    homePos,
                    escapeLeash,
                    threatCentroid,
                    IsFleeProbeNavigable,
                    out Vector2 chosenDir))
            {
                // Blocked / cornered: resume combat keeping stolen loot (CA-20).
                CurrentPhase = GoblinBehaviorPhase.Normal;
                return;
            }

            float maxFlee = _config != null ? _config.MaxFleeDurationSeconds : GoblinRaiderProfileRules.MaxFleeDurationSeconds;
            FleeDirection = chosenDir;
            FleeTimer = TickTimer.CreateFromSeconds(Runner, maxFlee);
            CurrentPhase = GoblinBehaviorPhase.Fleeing;
            _overrideMoveDir = chosenDir;
            _overrideMoveSpeed = _config != null ? _config.FleeSpeed : GoblinRaiderProfileRules.FleeSpeed;
        }

        private void StepFleeing()
        {
            Vector2 selfPos = transform.position;
            Vector2 homePos = _movement != null ? _movement.HomeAreaPosition : selfPos;
            float safeDist = _config != null ? _config.SafeFleeDistance : GoblinRaiderProfileRules.SafeFleeDistance;
            float escapeLeash = _config != null ? _config.EscapeLeashRadius : GoblinRaiderProfileRules.EscapeLeashRadius;
            float combatLeash = _config != null ? _config.CombatLeashRadius : GoblinRaiderProfileRules.CombatLeashRadius;

            bool timedOut = FleeTimer.ExpiredOrNotRunning(Runner);
            bool atEscapeLimit = Vector2.Distance(selfPos, homePos) >= escapeLeash - 0.1f;
            bool isSafe = !TryGetNearestThreat(out _, out float nearestDist) || nearestDist >= safeDist;
            bool nextBlocked = FleeDirection.sqrMagnitude < 0.0001f || !IsFleeProbeNavigable(selfPos + FleeDirection * 0.8f);

            if (timedOut || atEscapeLimit || isSafe || nextBlocked)
            {
                GoblinLootingCoordinator.ClearFleeDirection(Runner, CharacterId);
                FleeDirection = Vector2.zero;
                FleeTimer = TickTimer.None;
                CurrentPhase = GoblinBehaviorPhase.Normal;

                if (Vector2.Distance(selfPos, homePos) > combatLeash)
                {
                    _movement?.ForceReturnHomeAuthoritative();
                }
                return;
            }

            _overrideMoveDir = FleeDirection;
            _overrideMoveSpeed = _config != null ? _config.FleeSpeed : GoblinRaiderProfileRules.FleeSpeed;
        }

        private bool IsFleeProbeNavigable(Vector2 probePos)
        {
            LayerMask obstacleMask = _movement != null ? _movement.ObstacleLayer : EnemyVisionRules.DefaultVisionObstacleMask;
            if (!EnemyVisionRules.HasLineOfSightOnBand(
                    ElevationFloorIndex,
                    ElevationEffectiveBand,
                    transform.position,
                    probePos,
                    obstacleMask))
            {
                return false;
            }

            EnemyPathfindingNavigator nav = _movement != null ? _movement.PathfindingNavigator : null;
            if (nav != null && nav.Grid != null)
            {
                return nav.Grid.IsWalkableWorldPosition(probePos, ElevationEffectiveBand);
            }

            return true;
        }

        private bool TryGetNearestThreat(out Vector2 centroid, out float nearestDistance)
        {
            centroid = Vector2.zero;
            nearestDistance = float.MaxValue;
            Vector2 selfPos = transform.position;
            int count = 0;

            PlayerCharacter[] players = UnityEngine.Object.FindObjectsByType<PlayerCharacter>();
            for (int i = 0; i < players.Length; i++)
            {
                PlayerCharacter p = players[i];
                if (p == null || p.Object == null || !p.Object.IsValid || !p.IsAlive) continue;
                if (p.Runner != Runner) continue;

                float dist = Vector2.Distance(selfPos, p.transform.position);
                if (dist < nearestDistance) nearestDistance = dist;
                centroid += (Vector2)p.transform.position;
                count++;
            }

            if (count == 0) return false;
            centroid /= count;
            return true;
        }

        private void CancelCollectionToNormal()
        {
            GoblinLootingCoordinator.ReleaseAssignment(Runner, CharacterId);
            CollectionTimer = TickTimer.None;
            CurrentPhase = GoblinBehaviorPhase.Normal;
        }

        private void AbortLootingAndFlee()
        {
            GoblinLootingCoordinator.ReleaseAssignment(Runner, CharacterId);
            GoblinLootingCoordinator.ClearFleeDirection(Runner, CharacterId);
            CollectionTimer = TickTimer.None;
            FleeTimer = TickTimer.None;
            FleeDirection = Vector2.zero;
            CurrentPhase = GoblinBehaviorPhase.Normal;
        }

        private void CacheDependencies()
        {
            if (_character == null) _character = GetComponent<EnemyCharacter>();
            if (_movement == null) _movement = GetComponent<EnemyMovementAIController>();
            if (_combat == null) _combat = GetComponent<EnemyCombatAIController>();
            if (_stun == null) _stun = GetComponent<EnemyStunNetworkEffect>();
            if (_elevation == null) _elevation = GetComponent<EntityElevationNetworkController>();
            if (_bag == null) _bag = GetComponent<GoblinLootBagController>();
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            CacheDependencies();
        }
#endif
    }
}
