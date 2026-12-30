using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.SkeletonWarrior
{
    /// <summary>
    /// Immutable shared configuration for a Skeleton Warrior combat profile (GD-28 §§1.1, 4, 9).
    /// Never mutate during gameplay.
    /// </summary>
    [CreateAssetMenu(fileName = "SkeletonWarriorProfileConfig", menuName = "Grimhold/Enemies/Skeleton Warrior Profile Config")]
    public sealed class SkeletonWarriorProfileConfig : ScriptableObject
    {
        [Header("Identity")]
        [SerializeField] private SkeletonWarriorProfileType _profile = SkeletonWarriorProfileType.Defensive;

        [Header("Stats & Locomotion (GD-28 §9)")]
        [SerializeField, Min(1f)] private float _maxHealth = SkeletonWarriorProfileRules.DefensiveMaxHealth;
        [SerializeField, Min(0f)] private float _patrolSpeed = SkeletonWarriorProfileRules.DefensivePatrolSpeed;
        [SerializeField, Min(0f)] private float _pursuitSpeed = SkeletonWarriorProfileRules.DefensivePursuitSpeed;
        [SerializeField, Range(0.05f, 1f)] private float _guardMovementSpeedMultiplier = SkeletonWarriorProfileRules.DefensiveGuardSpeedMultiplier;

        [Header("Shield Defense (Defensive Profile Only)")]
        [SerializeField] private bool _hasShield = true;
        [SerializeField, Range(0f, 360f)] private float _shieldArcDegrees = SkeletonWarriorProfileRules.DefensiveShieldArcDegrees;
        [SerializeField, Range(0f, 1f)] private float _shieldPhysicalAbsorption = SkeletonWarriorProfileRules.DefensivePhysicalAbsorption;
        [SerializeField, Range(0f, 1f)] private float _shieldMagicalAbsorption = SkeletonWarriorProfileRules.DefensiveMagicalAbsorption;

        [Header("Slash Combat (GD-28 §§4.1, 4.2, 9)")]
        [SerializeField, Min(1)] private int _slashCount = SkeletonWarriorProfileRules.DefensiveSlashCount;
        [SerializeField, Range(1f, 360f)] private float _slashArcDegrees = SkeletonWarriorProfileRules.DefensiveAttackArcDegrees;
        [SerializeField, Min(0.1f)] private float _slashReach = SkeletonWarriorProfileRules.AttackReach;
        [SerializeField, Min(0f)] private float _damagePerSlash = SkeletonWarriorProfileRules.DefensiveDamage;
        [SerializeField, Min(0f)] private float _finalSlashKnockback = SkeletonWarriorProfileRules.KnockbackForce;
        [SerializeField, Min(0.05f)] private float _windupSeconds = SkeletonWarriorProfileRules.DefensiveWindupSeconds;
        [SerializeField, Min(0f)] private float _interCutDelaySeconds = 0f;
        [SerializeField, Min(0f)] private float _recoverySeconds = SkeletonWarriorProfileRules.DefensiveRecoverySeconds;
        [SerializeField, Min(0f)] private float _cooldownFromLastImpactSeconds = SkeletonWarriorProfileRules.DefensiveCooldownSeconds;

        public SkeletonWarriorProfileType Profile => _profile;
        public float MaxHealth => _maxHealth;
        public float PatrolSpeed => _patrolSpeed;
        public float PursuitSpeed => _pursuitSpeed;
        public float GuardMovementSpeedMultiplier => _guardMovementSpeedMultiplier;
        public bool HasShield => _hasShield;
        public float ShieldArcDegrees => _shieldArcDegrees;
        public float ShieldPhysicalAbsorption => _shieldPhysicalAbsorption;
        public float ShieldMagicalAbsorption => _shieldMagicalAbsorption;
        public int SlashCount => _slashCount;
        public float SlashArcDegrees => _slashArcDegrees;
        public float SlashReach => _slashReach;
        public float DamagePerSlash => _damagePerSlash;
        public float FinalSlashKnockback => _finalSlashKnockback;
        public float WindupSeconds => _windupSeconds;
        public float InterCutDelaySeconds => _interCutDelaySeconds;
        public float RecoverySeconds => _recoverySeconds;
        public float CooldownFromLastImpactSeconds => _cooldownFromLastImpactSeconds;

        public void ConfigureForTest(
            SkeletonWarriorProfileType profile,
            float maxHealth,
            float patrolSpeed,
            float pursuitSpeed,
            float guardMovementSpeedMultiplier,
            bool hasShield,
            float shieldArcDegrees,
            float shieldPhysicalAbsorption,
            float shieldMagicalAbsorption,
            int slashCount,
            float slashArcDegrees,
            float slashReach,
            float damagePerSlash,
            float finalSlashKnockback,
            float windupSeconds,
            float interCutDelaySeconds,
            float recoverySeconds,
            float cooldownFromLastImpactSeconds)
        {
            _profile = profile;
            _maxHealth = maxHealth;
            _patrolSpeed = patrolSpeed;
            _pursuitSpeed = pursuitSpeed;
            _guardMovementSpeedMultiplier = guardMovementSpeedMultiplier;
            _hasShield = hasShield;
            _shieldArcDegrees = shieldArcDegrees;
            _shieldPhysicalAbsorption = shieldPhysicalAbsorption;
            _shieldMagicalAbsorption = shieldMagicalAbsorption;
            _slashCount = slashCount;
            _slashArcDegrees = slashArcDegrees;
            _slashReach = slashReach;
            _damagePerSlash = damagePerSlash;
            _finalSlashKnockback = finalSlashKnockback;
            _windupSeconds = windupSeconds;
            _interCutDelaySeconds = interCutDelaySeconds;
            _recoverySeconds = recoverySeconds;
            _cooldownFromLastImpactSeconds = cooldownFromLastImpactSeconds;
        }

        public bool TryValidate(out string error)
        {
            if (_maxHealth <= 0f)
            {
                error = $"{name}: MaxHealth must be positive.";
                return false;
            }

            if (_patrolSpeed < 0f || _pursuitSpeed < 0f)
            {
                error = $"{name}: Speeds cannot be negative.";
                return false;
            }

            if (_hasShield && (_shieldArcDegrees <= 0f || _shieldArcDegrees > 360f))
            {
                error = $"{name}: ShieldArcDegrees must be in (0, 360].";
                return false;
            }

            if (_slashCount < 1 || _slashArcDegrees <= 0f || _slashArcDegrees > 360f || _slashReach <= 0f)
            {
                error = $"{name}: Slash count, arc and reach must be valid positive values.";
                return false;
            }

            if (_windupSeconds <= 0f || _recoverySeconds < 0f || _cooldownFromLastImpactSeconds < 0f || _interCutDelaySeconds < 0f)
            {
                error = $"{name}: Timing values are out of range.";
                return false;
            }

            error = null;
            return true;
        }
    }
}
