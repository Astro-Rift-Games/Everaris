using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.SkeletonWarrior
{
    /// <summary>
    /// Pure directional shield activation and damage mitigation rules for the Defensive Skeleton Warrior
    /// (GD-28 §§4.1, 9; Doc 18 §4.4; US-103 TASK-387).
    /// Slow and Root (ImmobilizeEffect) do NOT lower the shield.
    /// </summary>
    public static class SkeletonWarriorShieldRules
    {
        public static bool ShouldShieldBeRaised(
            SkeletonWarriorProfileType profile,
            bool isAlive,
            bool isOnPursuit,
            bool isReturningHome,
            bool isPreparingAttack,
            bool isResolvingAttackImpact,
            bool isInRecovery,
            bool isStunned,
            VerticalMovementState verticalState)
        {
            if (profile != SkeletonWarriorProfileType.Defensive)
            {
                return false;
            }

            if (!isAlive || isStunned || verticalState != VerticalMovementState.Grounded)
            {
                return false;
            }

            if (!isOnPursuit || isReturningHome)
            {
                return false;
            }

            if (isPreparingAttack || isResolvingAttackImpact || isInRecovery)
            {
                return false;
            }

            return true;
        }

        public static float ResolveGuardMovementSpeedMultiplier(bool isShieldRaised, float configuredMultiplier)
        {
            if (!isShieldRaised)
            {
                return 1f;
            }

            if (float.IsNaN(configuredMultiplier) || float.IsInfinity(configuredMultiplier))
            {
                return SkeletonWarriorProfileRules.DefensiveGuardSpeedMultiplier;
            }

            return Mathf.Clamp(configuredMultiplier, 0.05f, 1f);
        }

        public static float CalculateMitigatedDamage(
            bool isShieldRaised,
            float shieldArcDegrees,
            float physicalAbsorption,
            float magicalAbsorption,
            Vector2 facingDirection,
            in DamageRequest request,
            float incomingDamage,
            out bool wasBlocked)
        {
            wasBlocked = false;
            if (!isShieldRaised || !IsPositiveFinite(incomingDamage))
            {
                return Mathf.Max(0f, float.IsFinite(incomingDamage) ? incomingDamage : 0f);
            }

            if (request.DamageType == DamageType.TrueDamage)
            {
                return incomingDamage;
            }

            if (request.DamageType != DamageType.Physical && request.DamageType != DamageType.Magical)
            {
                return incomingDamage;
            }

            if (!ShieldDefenseMath.IsWithinDefensiveArc(shieldArcDegrees, facingDirection, request.Direction))
            {
                return incomingDamage;
            }

            wasBlocked = true;
            float absorption = request.DamageType == DamageType.Physical
                ? Mathf.Clamp01(physicalAbsorption)
                : Mathf.Clamp01(magicalAbsorption);

            return incomingDamage * (1f - absorption);
        }

        public static float CalculateHybridSecondaryMagicalMitigation(
            bool isShieldRaised,
            float shieldArcDegrees,
            float magicalAbsorption,
            Vector2 facingDirection,
            in DamageRequest request,
            float secondaryMagicalDamage,
            out bool secondaryBlocked)
        {
            secondaryBlocked = false;
            if (!isShieldRaised || !IsPositiveFinite(secondaryMagicalDamage))
            {
                return Mathf.Max(0f, float.IsFinite(secondaryMagicalDamage) ? secondaryMagicalDamage : 0f);
            }

            if (!ShieldDefenseMath.IsWithinDefensiveArc(shieldArcDegrees, facingDirection, request.Direction))
            {
                return secondaryMagicalDamage;
            }

            secondaryBlocked = true;
            return secondaryMagicalDamage * (1f - Mathf.Clamp01(magicalAbsorption));
        }

        private static bool IsPositiveFinite(float value) =>
            !float.IsNaN(value) && !float.IsInfinity(value) && value > 0f;
    }
}
