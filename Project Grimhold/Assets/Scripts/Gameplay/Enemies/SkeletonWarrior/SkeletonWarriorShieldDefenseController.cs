using Fusion;
using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.SkeletonWarrior
{
    /// <summary>
    /// Authoritative directional shield controller for the Defensive Skeleton Warrior
    /// (GD-28 §§4.1, 9, 10; Doc 18 §4.4; US-103 TASK-387).
    /// Active during pursuit, positioning and remaining cooldown; deactivated during anticipation,
    /// impact, recovery, Stun, Falling/Landing, ReturnHome, Idle/Patrol and Death.
    /// Slow and Root (ImmobilizeEffect) deliberately keep the shield raised.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SkeletonWarriorShieldDefenseController : NetworkBehaviour, IShieldDefenseProvider
    {
        [Header("Configuration")]
        [SerializeField] private SkeletonWarriorProfileConfig _config;

        private EnemyCharacter _character;
        private EnemyMovementAIController _movement;
        private EnemyCombatAIController _combat;
        private EnemyStunNetworkEffect _stun;
        private EntityElevationNetworkController _elevation;
        private SkeletonWarriorSlashAttack _slashAttack;

        [Networked] public NetworkBool IsShieldRaised { get; private set; }
        [Networked] public int ShieldBlockSequence { get; private set; }
        [Networked] public Vector2 LastBlockImpactPoint { get; private set; }

        public SkeletonWarriorProfileConfig ProfileConfig => _config;
        public SkeletonWarriorProfileType Profile => _config != null ? _config.Profile : SkeletonWarriorProfileType.Defensive;

        bool IShieldDefenseProvider.IsShieldRaised => Object != null && Object.IsValid && IsShieldRaised;

        public float GuardMovementSpeedMultiplier =>
            _config != null
                ? SkeletonWarriorShieldRules.ResolveGuardMovementSpeedMultiplier(
                    Object != null && Object.IsValid && IsShieldRaised,
                    _config.GuardMovementSpeedMultiplier)
                : 1f;

        public bool ShouldFaceTargetWhileGuarding => Object != null && Object.IsValid && IsShieldRaised;

        private void Awake()
        {
            CacheDependencies();
        }

        public override void Spawned()
        {
            CacheDependencies();
            if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
            {
                IsShieldRaised = false;
                ShieldBlockSequence = 0;
                LastBlockImpactPoint = Vector2.zero;
            }
        }

        public override void FixedUpdateNetwork()
        {
            if (!HasStateAuthority || Object == null || !Object.IsValid)
            {
                return;
            }

            IsShieldRaised = EvaluateLiveShouldBeRaised(requireStoredRaisedFlag: false);
        }

        public float ApplyShieldMitigation(in DamageRequest request, float incomingDamage, out bool wasBlocked)
        {
            wasBlocked = false;
            if (!HasStateAuthority || Object == null || !Object.IsValid || _config == null || !_config.HasShield)
            {
                return incomingDamage;
            }

            // Re-evaluate live state so same-tick Stun/Attack/Fall immediately drops protection with zero stale window.
            bool effectivelyRaised = EvaluateLiveShouldBeRaised(requireStoredRaisedFlag: true);
            if (!effectivelyRaised)
            {
                return incomingDamage;
            }

            Vector2 facing = _movement != null ? _movement.FacingDirection : Vector2.down;
            float mitigated = SkeletonWarriorShieldRules.CalculateMitigatedDamage(
                true,
                _config.ShieldArcDegrees,
                _config.ShieldPhysicalAbsorption,
                _config.ShieldMagicalAbsorption,
                facing,
                in request,
                incomingDamage,
                out wasBlocked);

            if (wasBlocked)
            {
                ShieldBlockSequence++;
                LastBlockImpactPoint = request.HitPoint;
            }

            return mitigated;
        }

        public float ApplySecondaryMagicalMitigation(in DamageRequest request, float secondaryMagicalDamage) =>
            ApplySecondaryMagicalShieldMitigation(in request, secondaryMagicalDamage, out _);

        public float ApplySecondaryMagicalShieldMitigation(
            in DamageRequest request,
            float secondaryMagicalDamage,
            out bool secondaryBlocked)
        {
            secondaryBlocked = false;
            if (!HasStateAuthority || Object == null || !Object.IsValid || _config == null || !_config.HasShield)
            {
                return secondaryMagicalDamage;
            }

            if (!EvaluateLiveShouldBeRaised(requireStoredRaisedFlag: true))
            {
                return secondaryMagicalDamage;
            }

            Vector2 facing = _movement != null ? _movement.FacingDirection : Vector2.down;
            return SkeletonWarriorShieldRules.CalculateHybridSecondaryMagicalMitigation(
                true,
                _config.ShieldArcDegrees,
                _config.ShieldMagicalAbsorption,
                facing,
                in request,
                secondaryMagicalDamage,
                out secondaryBlocked);
        }

        private bool EvaluateLiveShouldBeRaised(bool requireStoredRaisedFlag)
        {
            if (_config == null || !_config.HasShield)
            {
                return false;
            }

            if (requireStoredRaisedFlag && !IsShieldRaised)
            {
                return false;
            }

            bool isAlive = _character != null && _character.IsAlive;
            bool isOnPursuit = _movement != null && _movement.IsOnPursuit;
            bool isReturningHome = _movement != null && _movement.IsReturningHome;
            bool isPreparingAttack = _combat != null && _combat.IsPreparingAttack;
            bool isResolvingAttackImpact = _slashAttack != null && _slashAttack.IsResolvingImpactOrInterCut;
            bool isInRecovery = _combat != null && _combat.IsInRecovery;
            bool isStunned = _stun != null && _stun.IsActive;
            VerticalMovementState verticalState = _elevation != null
                ? _elevation.VerticalState
                : VerticalMovementState.Grounded;

            return SkeletonWarriorShieldRules.ShouldShieldBeRaised(
                _config.Profile,
                isAlive,
                isOnPursuit,
                isReturningHome,
                isPreparingAttack,
                isResolvingAttackImpact,
                isInRecovery,
                isStunned,
                verticalState);
        }

        private void CacheDependencies()
        {
            if (_character == null) _character = GetComponent<EnemyCharacter>();
            if (_movement == null) _movement = GetComponent<EnemyMovementAIController>();
            if (_combat == null) _combat = GetComponent<EnemyCombatAIController>();
            if (_stun == null) _stun = GetComponent<EnemyStunNetworkEffect>();
            if (_elevation == null) _elevation = GetComponent<EntityElevationNetworkController>();
            if (_slashAttack == null) _slashAttack = GetComponent<SkeletonWarriorSlashAttack>();
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            CacheDependencies();
        }
#endif
    }
}
