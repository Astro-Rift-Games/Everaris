using System.Collections.Generic;
using UnityEngine;
using Fusion;

namespace ProjectGrimhold.Gameplay.Enemies.Specter
{
    /// <summary>
    /// Host-authoritative AI Controller for the Catacombs Specter (MVP US-78 / TASK-285).
    /// Coordinates alternating incorporeity, Hate List target priority,
    /// reactive & post-attack displacement, and static telegraph area magic attacks.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(EnemyCharacter))]
    [RequireComponent(typeof(Kinematic2DMovementMotor))]
    public sealed class SpecterAIController : NetworkBehaviour
    {
        [Header("Movement & Range")]
        [SerializeField, Min(0.1f)] private float _chaseSpeed = 2.2f;
        [SerializeField, Min(1f)] private float _detectionRange = 7.0f;
        [SerializeField, Min(1f)] private float _disengageRange = 12.0f;
        [SerializeField, Min(1f)] private float _attackRange = 5.0f;
        [SerializeField, Min(1f)] private float _leashRadius = 15.0f;
        [SerializeField, Min(0.1f)] private float _homeArrivalThreshold = SpecterRules.HomeArrivalThreshold;
        [SerializeField, Tooltip("Radius around a Spectral Displacement destination that must be free of walls and obstacles of the Specter's floor and band (TASK-377).")]
        private float _obstacleClearanceRadius = SpecterRules.DefaultObstacleClearanceRadius;

        [Header("Combat Settings")]
        [SerializeField, Min(1f)] private float _detonationDamage = 25f;
        [SerializeField, Min(0f)] private float _detonationKnockback = 2.0f;

        [Header("Physics Layers")]
        [SerializeField] private LayerMask _playerLayer = 1 << 7; // Layer 7: Character
        [SerializeField] private LayerMask _obstacleLayer = (1 << 6) | (1 << 11); // Layer 6: WorldCollision, Layer 11: Obstacles

        [Header("Dependencies")]
        [SerializeField] private EnemyCharacter _character;
        [SerializeField] private Kinematic2DMovementMotor _movementMotor;
        [SerializeField] private EnemyPathfindingNavigator _pathfindingNavigator;
        [SerializeField] private Rigidbody2D _rigidbody;
        [SerializeField] private Collider2D _collider;

        // ─────────────────────────────────────────────────────────────────────────
        // Networked State
        // ─────────────────────────────────────────────────────────────────────────

        [Networked] public SpecterStateType CurrentState { get; set; }
        [Networked] public TickTimer StateTimer { get; set; }
        [Networked] public TickTimer ReactiveDisplacementTimer { get; set; }
        [Networked] public TickTimer AttackCooldownTimer { get; set; }
        [Networked] private NetworkBool ReactiveDisplacementPending { get; set; }
        [Networked] public NetworkBool IsReturningHome { get; private set; }
        [Networked] public Vector2 AttackTargetPosition { get; set; }
        [Networked] public Vector2 FacingDirection { get; set; }
        [Networked] public Vector2 HomeAreaPosition { get; set; }
        /// <summary>Physical hits the incorporeal body absorbed; presentation shows one dispersal per increase (ART-32).</summary>
        [Networked] public int AbsorbedPhysicalHitCount { get; private set; }

        // Host-only runtime tracking
        public EntityId CurrentTargetId { get; private set; }
        private readonly SpecterHateList _hateList = new();
        private Collider2D[] _scanHits = new Collider2D[16];
        private Collider2D[] _allColliders;
        private float _resolvedObstacleClearanceRadius = SpecterRules.DefaultObstacleClearanceRadius;
        private TickTimer _scanTimer;
        private EntityRegistry _entityRegistry;
        private EnemyStunNetworkEffect _stun;
        private EntityElevationNetworkController _elevationController;

        public SpecterHateList HateList => _hateList;

        /// <summary>Clearance radius the Spectral Displacement uses to validate a destination (TASK-377).</summary>
        internal float ObstacleClearanceRadius => _resolvedObstacleClearanceRadius;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        /// <summary>
        /// When enabled on State Authority by the dev Gun-Range choreographer, skips autonomous AI
        /// while preserving networked presentation and audio observation.
        /// </summary>
        public bool SandboxChoreographyManaged { get; set; }

        public void SandboxSetChoreographyStateAuthoritative(
            SpecterStateType state,
            Vector2 facing,
            Vector2 attackTargetPosition,
            float durationSeconds)
        {
            if (!HasStateAuthority || Runner == null || !Object.IsValid)
            {
                return;
            }

            SandboxChoreographyManaged = true;
            CurrentState = state;
            FacingDirection = facing.sqrMagnitude > 0.0001f ? facing.normalized : Vector2.down;
            AttackTargetPosition = attackTargetPosition;
            StateTimer = durationSeconds > 0f
                ? TickTimer.CreateFromSeconds(Runner, durationSeconds)
                : default;
            SetCollidersActive(!SpecterRules.IsHidden(state) && state != SpecterStateType.Muerte);
        }
#endif

        private void Awake()
        {
            CacheDependencies();
        }

        public override void Spawned()
        {
            CacheDependencies();

            if (_playerLayer == 0) _playerLayer = LayerMask.GetMask("Character");
            if (_obstacleLayer == 0) _obstacleLayer = LayerMask.GetMask("WorldCollision", "Obstacles");
            ResolveObstacleClearanceRadius();
            _entityRegistry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;

            _pathfindingNavigator?.Initialize(Runner, HasStateAuthority);

            if (HasStateAuthority)
            {
                if (!HostMigrationRestoreUtility.IsRestoreSpawn(this))
                {
                    HomeAreaPosition = transform.position;
                    FacingDirection = Vector2.down;
                    CurrentState = SpecterStateType.Reposo;
                    IsReturningHome = false;
                    SetCollidersActive(true);
                }
                else
                {
                    SetCollidersActive(!SpecterRules.IsHidden(CurrentState) && CurrentState != SpecterStateType.Muerte);
                }
            }
        }

        private void ResolveObstacleClearanceRadius()
        {
            _resolvedObstacleClearanceRadius =
                SpecterRules.ResolveObstacleClearanceRadius(_obstacleClearanceRadius, out bool isInvalid);
            if (isInvalid)
            {
                Debug.LogError(
                    $"[{nameof(SpecterAIController)}] Invalid obstacle clearance radius {_obstacleClearanceRadius} on '{name}'; " +
                    $"using the default {SpecterRules.DefaultObstacleClearanceRadius}.",
                    this);
            }
        }

        public override void FixedUpdateNetwork()
        {
            if (!HasStateAuthority) return;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (SandboxChoreographyManaged)
            {
                return;
            }
#endif
            if (_stun != null && _stun.IsActive)
            {
                InterruptChannelForStun();
                return;
            }
            if (ReactiveDisplacementPending)
            {
                ReactiveDisplacementPending = false;
                TransitionTo(SpecterStateType.Desvanecimiento);
            }

            switch (CurrentState)
            {
                case SpecterStateType.Reposo:
                    UpdateReposo();
                    break;
                case SpecterStateType.Persecucion:
                    UpdatePersecucion();
                    break;
                case SpecterStateType.Canalizacion:
                    UpdateCanalizacion();
                    break;
                case SpecterStateType.Detonacion:
                    UpdateDetonacion();
                    break;
                case SpecterStateType.Recuperacion:
                    UpdateRecuperacion();
                    break;
                case SpecterStateType.Desvanecimiento:
                    UpdateDesvanecimiento();
                    break;
                case SpecterStateType.Desvanecido:
                    UpdateDesvanecido();
                    break;
                case SpecterStateType.Reaparicion:
                    UpdateReaparicion();
                    break;
                case SpecterStateType.Muerte:
                    break;
            }
        }

        /// <summary>Cancel the telegraphed AoE without entering Detonacion. Presentation observes the new state.</summary>
        internal void InterruptChannelForStun()
        {
            if (!HasStateAuthority || Runner == null || !Runner.IsSimulationUpdating || !Runner.IsForward) return;
            if (CurrentState == SpecterStateType.Canalizacion)
            {
                AttackCooldownTimer = TickTimer.CreateFromSeconds(Runner, SpecterRules.AttackCooldown);
                TransitionTo(SpecterStateType.Persecucion);
            }
        }

        public void TransitionTo(SpecterStateType newState)
        {
            if (!HasStateAuthority || CurrentState == SpecterStateType.Muerte) return;

            CurrentState = newState;

            switch (newState)
            {
                case SpecterStateType.Reposo:
                    StateTimer = default;
                    SetCollidersActive(true);
                    break;

                case SpecterStateType.Persecucion:
                    StateTimer = default;
                    SetCollidersActive(true);
                    break;

                case SpecterStateType.Canalizacion:
                    StateTimer = TickTimer.CreateFromSeconds(Runner, SpecterRules.ChannelDuration);
                    SetCollidersActive(true);
                    break;

                case SpecterStateType.Detonacion:
                    StateTimer = TickTimer.CreateFromSeconds(Runner, SpecterRules.DetonationDuration);
                    ExecuteDetonation();
                    SetCollidersActive(true);
                    break;

                case SpecterStateType.Recuperacion:
                    StateTimer = TickTimer.CreateFromSeconds(Runner, SpecterRules.RecoveryDuration);
                    SetCollidersActive(true);
                    break;

                case SpecterStateType.Desvanecimiento:
                    StateTimer = TickTimer.CreateFromSeconds(Runner, SpecterRules.FadeOutDuration);
                    SetCollidersActive(false);
                    break;

                case SpecterStateType.Desvanecido:
                    StateTimer = TickTimer.CreateFromSeconds(Runner, SpecterRules.HiddenDuration);
                    SetCollidersActive(false);
                    ExecuteTeleportRelocation();
                    break;

                case SpecterStateType.Reaparicion:
                    StateTimer = TickTimer.CreateFromSeconds(Runner, SpecterRules.FadeInDuration);
                    SetCollidersActive(true);
                    break;

                case SpecterStateType.Muerte:
                    StateTimer = default;
                    SetCollidersActive(false);
                    break;
            }
        }

        /// <summary>State Authority: records a hit that resolved to no damage when the incorporeal body absorbed it.</summary>
        public void OnHitFullyMitigated(DamageType damageType, float requestedAmount)
        {
            if (!HasStateAuthority) return;
            if (!SpecterRules.AbsorbsPhysicalHit(CurrentState, damageType, requestedAmount)) return;

            AbsorbedPhysicalHitCount++;
        }

        public void OnDamageReceived(EntityId attackerId, float damage, DamageType damageType, bool isFatal)
        {
            OnDamageReceived(attackerId, damage, damageType, isFatal, hasMagicalComponent: damageType == DamageType.Magical);
        }

        public void OnDamageReceived(EntityId attackerId, float damage, DamageType damageType, bool isFatal, bool hasMagicalComponent)
        {
            if (!HasStateAuthority || CurrentState == SpecterStateType.Muerte) return;
            if (!SpecterRules.CanReceiveDamage(CurrentState)) return;

            bool isMagic = hasMagicalComponent || damageType == DamageType.Magical;
            bool isCooldownActive = !ReactiveDisplacementTimer.ExpiredOrNotRunning(Runner);

            if (attackerId.Value != 0 && damage > 0f)
            {
                _hateList.RecordDamage(attackerId, damage);
            }

            if (SpecterRules.CanTriggerReactiveDisplacement(CurrentState, isMagic, isFatal, isCooldownActive))
            {
                ReactiveDisplacementTimer = TickTimer.CreateFromSeconds(Runner, SpecterRules.ReactiveDisplacementCooldown);
                // Damage can arrive outside our FSM tick. Preserve the reaction without advancing while Stunned.
                if (_stun != null && _stun.IsActive)
                    ReactiveDisplacementPending = true;
                else
                    TransitionTo(SpecterStateType.Desvanecimiento);
            }
        }

        private void UpdateReposo()
        {
            if (_scanTimer.ExpiredOrNotRunning(Runner))
            {
                _scanTimer = TickTimer.CreateFromSeconds(Runner, 0.2f);
                if (TryScanForPlayer(out PlayerCharacter detectedPlayer))
                {
                    CurrentTargetId = detectedPlayer.Id;
                    TransitionTo(SpecterStateType.Persecucion);
                }
            }
        }

        private void UpdatePersecucion()
        {
            Vector2 myPos = transform.position;

            // Leash check first: return to Home Area via fading without consuming reactive cooldown (§5 / TASK-315).
            if (SpecterRules.ShouldReturnToHomeViaFade(myPos, HomeAreaPosition, _leashRadius, hasEligibleTarget: true, _homeArrivalThreshold))
            {
                BeginReturnToHomeViaFade();
                return;
            }

            if (!TryGetPlayer(CurrentTargetId, out PlayerCharacter targetPlayer) || !targetPlayer.IsAlive)
            {
                _hateList.Remove(CurrentTargetId);
                if (TrySelectTarget(out EntityId nextTargetId) && TryGetPlayer(nextTargetId, out targetPlayer))
                {
                    CurrentTargetId = nextTargetId;
                }
                else
                {
                    CurrentTargetId = default;
                    if (SpecterRules.ShouldReturnToHomeViaFade(myPos, HomeAreaPosition, _leashRadius, hasEligibleTarget: false, _homeArrivalThreshold))
                    {
                        BeginReturnToHomeViaFade();
                    }
                    else
                    {
                        _pathfindingNavigator?.InvalidatePath();
                        TransitionTo(SpecterStateType.Reposo);
                    }
                    return;
                }
            }

            Vector2 targetPos = targetPlayer.transform.position;
            float distanceToTarget = Vector2.Distance(myPos, targetPos);

            if (distanceToTarget > _disengageRange)
            {
                _hateList.Remove(CurrentTargetId);
                if (TrySelectTarget(out EntityId nextTargetId) && TryGetPlayer(nextTargetId, out targetPlayer))
                {
                    CurrentTargetId = nextTargetId;
                    targetPos = targetPlayer.transform.position;
                    distanceToTarget = Vector2.Distance(myPos, targetPos);
                }
                else
                {
                    CurrentTargetId = default;
                    if (SpecterRules.ShouldReturnToHomeViaFade(myPos, HomeAreaPosition, _leashRadius, hasEligibleTarget: false, _homeArrivalThreshold))
                    {
                        BeginReturnToHomeViaFade();
                    }
                    else
                    {
                        _pathfindingNavigator?.InvalidatePath();
                        TransitionTo(SpecterStateType.Reposo);
                    }
                    return;
                }
            }

            // Check attack readiness: within range, attack cooldown expired, and line of sight unobstructed (§9 / TASK-285)
            if (distanceToTarget <= _attackRange && AttackCooldownTimer.ExpiredOrNotRunning(Runner) && HasLineOfSight(myPos, targetPos))
            {
                AttackTargetPosition = targetPos;
                _pathfindingNavigator?.InvalidatePath();
                TransitionTo(SpecterStateType.Canalizacion);
                return;
            }

            // Navigable pursuit around walls using shared PathfindingGrid (TASK-315)
            Vector2 dir;
            if (_pathfindingNavigator != null &&
                _pathfindingNavigator.enabled &&
                _pathfindingNavigator.Grid != null &&
                _pathfindingNavigator.Grid.IsBuilt)
            {
                dir = _pathfindingNavigator.GetDirectionToTarget(myPos, targetPos, Runner.Tick);
                if (_pathfindingNavigator.IsStuck)
                {
                    BeginReturnToHomeViaFade();
                    return;
                }
            }
            else
            {
                Vector2 delta = targetPos - myPos;
                dir = delta.sqrMagnitude > 0.0001f ? delta.normalized : Vector2.zero;
            }

            if (dir.sqrMagnitude > 0.0001f)
            {
                FacingDirection = dir.normalized;
                if (_movementMotor != null)
                {
                    _movementMotor.Move(FacingDirection * _chaseSpeed * Runner.DeltaTime);
                }
            }
        }

        private void BeginReturnToHomeViaFade()
        {
            _hateList.Clear();
            CurrentTargetId = default;
            IsReturningHome = true;
            _pathfindingNavigator?.InvalidatePath();
            // Intentionally does NOT touch ReactiveDisplacementTimer (§5 / TASK-315).
            TransitionTo(SpecterStateType.Desvanecimiento);
        }

        private void UpdateCanalizacion()
        {
            if (StateTimer.Expired(Runner))
            {
                TransitionTo(SpecterStateType.Detonacion);
            }
        }

        private void UpdateDetonacion()
        {
            if (StateTimer.Expired(Runner))
            {
                TransitionTo(SpecterStateType.Recuperacion);
            }
        }

        private void UpdateRecuperacion()
        {
            if (StateTimer.Expired(Runner))
            {
                // After 1.5s recovery concludes, start 3.0s cooldown before next attack channel (§9 / TASK-285)
                AttackCooldownTimer = TickTimer.CreateFromSeconds(Runner, SpecterRules.AttackCooldown);
                // Post-attack displacement does NOT consume reactive displacement cooldown
                TransitionTo(SpecterStateType.Desvanecimiento);
            }
        }

        private void UpdateDesvanecimiento()
        {
            if (StateTimer.Expired(Runner))
            {
                TransitionTo(SpecterStateType.Desvanecido);
            }
        }

        private void UpdateDesvanecido()
        {
            if (StateTimer.Expired(Runner))
            {
                TransitionTo(SpecterStateType.Reaparicion);
            }
        }

        private void UpdateReaparicion()
        {
            if (StateTimer.Expired(Runner))
            {
                if (IsReturningHome)
                {
                    IsReturningHome = false;
                    _pathfindingNavigator?.InvalidatePath();
                    TransitionTo(SpecterStateType.Reposo);
                }
                else
                {
                    TransitionTo(SpecterStateType.Persecucion);
                }
            }
        }

        private void ExecuteDetonation()
        {
            byte specterFloor = _elevationController != null ? _elevationController.FloorIndex : (byte)0;
            ElevationBand specterBand = _elevationController != null ? _elevationController.EffectiveBand : ElevationBand.Base;
            ElevationConfig elevationConfig = _elevationController != null ? _elevationController.Config : null;

            int count = Physics2DOverlapUtility.OverlapCircleAllNonAlloc(
                AttackTargetPosition,
                SpecterRules.DetonationRadius,
                _playerLayer.value,
                ref _scanHits);

            if (count == 0) return;

            var candidates = new List<(EntityId id, Vector2 position)>(count);
            var playerMap = new Dictionary<EntityId, PlayerCharacter>();

            for (int i = 0; i < count; i++)
            {
                Collider2D col = _scanHits[i];
                if (col != null)
                {
                    PlayerCharacter player = col.GetComponentInParent<PlayerCharacter>();
                    if (player != null && player.IsAlive && !playerMap.ContainsKey(player.Id))
                    {
                        SpatialIdentity targetSpatial = _entityRegistry != null
                            ? _entityRegistry.ResolveSpatialIdentityOrDefault(player.Id, player.transform.position)
                            : SpatialIdentity.DefaultBase(player.transform.position);
                        VerticalMovementState targetState = _entityRegistry != null &&
                            _entityRegistry.TryGetElevationProvider(player.Id, out IElevationProvider targetElev)
                                ? targetElev.VerticalState
                                : VerticalMovementState.Grounded;
                        if (!ElevationCombatRules.CanGroundAoeHit(specterFloor, specterBand, in targetSpatial, targetState, elevationConfig))
                        {
                            continue;
                        }

                        candidates.Add((player.Id, (Vector2)player.transform.position));
                        playerMap[player.Id] = player;
                    }
                }
            }
            System.Array.Clear(_scanHits, 0, count);

            bool LinecastWallCheck(Vector2 from, Vector2 to)
            {
                int mask = _obstacleLayer.value != 0 ? _obstacleLayer.value : WorldOcclusion.Mask;
                return WorldOcclusion.IsBlocked(from, to, specterFloor, specterBand, mask);
            }

            List<EntityId> affected = SpecterAttackOcclusion.ResolveAffectedTargets(
                AttackTargetPosition,
                SpecterRules.DetonationRadius,
                candidates,
                LinecastWallCheck);

            for (int i = 0; i < affected.Count; i++)
            {
                if (playerMap.TryGetValue(affected[i], out PlayerCharacter hitPlayer))
                {
                    Vector2 knockbackDir = ((Vector2)hitPlayer.transform.position - AttackTargetPosition).normalized;
                    if (knockbackDir == Vector2.zero) knockbackDir = Vector2.up;

                    var request = new DamageRequest(
                        _character != null ? _character.Id : default,
                        hitPlayer.Id,
                        _detonationDamage,
                        DamageType.Magical,
                        knockbackDir,
                        (Vector2)hitPlayer.transform.position,
                        Runner != null ? Runner.Tick.Raw : 0,
                        knockbackForce: _detonationKnockback);

                    hitPlayer.ApplyDamage(request);
                }
            }
        }

        private void ExecuteTeleportRelocation()
        {
            Vector2 destination;

            if (IsReturningHome)
            {
                CurrentTargetId = default;
                destination = HomeAreaPosition;
            }
            else
            {
                Vector2 myPos = transform.position;
                Vector2 targetPos = myPos;

                var candidates = GetActivePlayerCandidates();
                if (candidates.Count == 0)
                {
                    CurrentTargetId = default;
                    IsReturningHome = true;
                    destination = HomeAreaPosition;
                }
                else
                {
                    if (_hateList.SelectTarget(candidates, myPos, out EntityId selectedId))
                    {
                        CurrentTargetId = selectedId;
                        if (TryGetPlayer(selectedId, out PlayerCharacter player))
                        {
                            targetPos = player.transform.position;
                        }
                    }
                    else
                    {
                        CurrentTargetId = candidates[0].Id;
                        targetPos = candidates[0].Position;
                    }

                    // Checks that destination itself is free of walls/obstacles on the Specter's cota (TASK-285, TASK-357)
                    byte specterFloor = _elevationController != null ? _elevationController.FloorIndex : (byte)0;
                    ElevationBand specterBand = _elevationController != null ? _elevationController.EffectiveBand : ElevationBand.Base;
                    bool IsPointBlocked(Vector2 pt) => SpecterObstacleClearance.IsPointBlocked(
                        pt, ObstacleClearanceRadius, _obstacleLayer, specterFloor, specterBand, _scanHits);

                    destination = SpecterTeleportRules.FindDestination(
                        myPos,
                        targetPos,
                        HomeAreaPosition,
                        _leashRadius,
                        IsPointBlocked);
                }
            }

            if (TryGetComponent(out NetworkTransform netTransform))
            {
                netTransform.Teleport(new Vector3(destination.x, destination.y, transform.position.z));
            }
            else
            {
                transform.position = destination;
                if (_rigidbody != null)
                {
                    _rigidbody.position = destination;
                }
            }
        }

        private bool TrySelectTarget(out EntityId targetId)
        {
            targetId = default;
            var candidates = GetActivePlayerCandidates();
            if (candidates.Count == 0) return false;

            if (_hateList.SelectTarget(candidates, transform.position, out targetId))
            {
                return true;
            }

            // Fallback to closest candidate
            targetId = candidates[0].Id;
            return true;
        }

        private List<SpecterHateList.CandidateTarget> GetActivePlayerCandidates()
        {
            int count = Physics2D.OverlapCircleNonAlloc(
                transform.position,
                _disengageRange,
                _scanHits,
                _playerLayer);

            byte specterFloor = _elevationController != null ? _elevationController.FloorIndex : (byte)0;
            ElevationBand specterBand = _elevationController != null ? _elevationController.EffectiveBand : ElevationBand.Base;
            var list = new List<SpecterHateList.CandidateTarget>(count);
            var seen = new HashSet<EntityId>();

            for (int i = 0; i < count; i++)
            {
                Collider2D col = _scanHits[i];
                if (col != null)
                {
                    PlayerCharacter player = col.GetComponentInParent<PlayerCharacter>();
                    if (player != null && player.IsAlive && seen.Add(player.Id))
                    {
                        IElevationProvider playerElev = player.GetComponent<IElevationProvider>();
                        byte playerFloor = playerElev != null ? playerElev.FloorIndex : (byte)0;
                        ElevationBand playerBand = playerElev != null ? playerElev.EffectiveBand : ElevationBand.Base;
                        if (playerFloor != specterFloor || playerBand != specterBand)
                        {
                            continue;
                        }

                        list.Add(new SpecterHateList.CandidateTarget(player.Id, player.transform.position));
                    }
                }
            }

            return list;
        }

        private bool TryScanForPlayer(out PlayerCharacter detectedPlayer)
        {
            detectedPlayer = null;
            int count = Physics2D.OverlapCircleNonAlloc(
                transform.position,
                _detectionRange,
                _scanHits,
                _playerLayer);

            byte specterFloor = _elevationController != null ? _elevationController.FloorIndex : (byte)0;
            ElevationBand specterBand = _elevationController != null ? _elevationController.EffectiveBand : ElevationBand.Base;
            float closestDist = float.MaxValue;
            Vector2 myPos = transform.position;
            var seen = new HashSet<EntityId>();

            for (int i = 0; i < count; i++)
            {
                Collider2D col = _scanHits[i];
                if (col != null)
                {
                    PlayerCharacter player = col.GetComponentInParent<PlayerCharacter>();
                    if (player != null && player.IsAlive && seen.Add(player.Id))
                    {
                        IElevationProvider playerElev = player.GetComponent<IElevationProvider>();
                        byte playerFloor = playerElev != null ? playerElev.FloorIndex : (byte)0;
                        ElevationBand playerBand = playerElev != null ? playerElev.EffectiveBand : ElevationBand.Base;
                        if (playerFloor != specterFloor || playerBand != specterBand)
                        {
                            continue;
                        }

                        Vector2 playerPos = player.transform.position;
                        if (HasLineOfSight(myPos, playerPos))
                        {
                            float dist = Vector2.Distance(myPos, playerPos);
                            if (dist < closestDist)
                            {
                                closestDist = dist;
                                detectedPlayer = player;
                            }
                        }
                    }
                }
            }

            return detectedPlayer != null;
        }

        private bool TryGetPlayer(EntityId entityId, out PlayerCharacter player)
        {
            player = null;
            if (entityId.Value == 0) return false;

            if (_entityRegistry != null && _entityRegistry.TryGetCharacter(entityId, out ICharacter character) && character is PlayerCharacter pc)
            {
                player = pc;
                return true;
            }

            int count = Physics2D.OverlapCircleNonAlloc(
                transform.position,
                _disengageRange + 5f,
                _scanHits,
                _playerLayer);

            for (int i = 0; i < count; i++)
            {
                Collider2D col = _scanHits[i];
                if (col != null)
                {
                    PlayerCharacter p = col.GetComponentInParent<PlayerCharacter>();
                    if (p != null && p.Id == entityId)
                    {
                        player = p;
                        return true;
                    }
                }
            }

            return false;
        }

        private bool HasLineOfSight(Vector2 from, Vector2 to)
        {
            byte specterFloor = _elevationController != null ? _elevationController.FloorIndex : (byte)0;
            ElevationBand specterBand = _elevationController != null ? _elevationController.EffectiveBand : ElevationBand.Base;
            return EnemyVisionRules.HasLineOfSightOnBand(specterFloor, specterBand, from, to, _obstacleLayer);
        }

        /// <summary>
        /// Toggles all physical movement and damage hitbox colliders according to incorporeity state (TASK-285).
        /// During Desvanecimiento and Desvanecido, all body colliders are disabled so projectiles pass through cleanly.
        /// </summary>
        private void SetCollidersActive(bool active)
        {
            if (_allColliders == null || _allColliders.Length == 0)
            {
                _allColliders = GetComponentsInChildren<Collider2D>(true);
            }

            for (int i = 0; i < _allColliders.Length; i++)
            {
                var col = _allColliders[i];
                if (col == null) continue;

                col.enabled = active;
            }
        }

        private void CacheDependencies()
        {
            if (_stun == null) _stun = GetComponent<EnemyStunNetworkEffect>();
            if (_character == null) _character = GetComponent<EnemyCharacter>();
            if (_movementMotor == null) _movementMotor = GetComponent<Kinematic2DMovementMotor>();
            if (_pathfindingNavigator == null) _pathfindingNavigator = GetComponent<EnemyPathfindingNavigator>();
            if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody2D>();
            if (_collider == null) _collider = GetComponent<Collider2D>();
            if (_elevationController == null) _elevationController = GetComponent<EntityElevationNetworkController>();
            _allColliders = GetComponentsInChildren<Collider2D>(true);
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            CacheDependencies();
            if (_playerLayer == 0) _playerLayer = LayerMask.GetMask("Character");
            if (_obstacleLayer == 0) _obstacleLayer = LayerMask.GetMask("WorldCollision", "Obstacles");
        }
#endif
    }
}
