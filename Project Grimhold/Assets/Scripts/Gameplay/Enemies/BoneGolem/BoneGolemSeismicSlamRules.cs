using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.BoneGolem
{
    /// <summary>
    /// Pure geometric and combat resolution rules for the Bone Golem's Seismic Slam (GD-28 §§4, 5, 9).
    /// </summary>
    public static class BoneGolemSeismicSlamRules
    {
        public static bool CanStartSlam(
            bool isAlive,
            bool isDormant,
            bool isActivating,
            bool isStunned,
            bool canPerformElevationActions,
            bool isInRecovery,
            bool cooldownReady,
            bool sameElevation,
            bool hasLineOfSight,
            float distanceToTarget,
            float triggerRange)
        {
            return isAlive &&
                   !isDormant &&
                   !isActivating &&
                   !isStunned &&
                   canPerformElevationActions &&
                   !isInRecovery &&
                   cooldownReady &&
                   sameElevation &&
                   hasLineOfSight &&
                   distanceToTarget <= triggerRange;
        }

        public static bool ShouldCancelAnticipation(bool isAlive, bool isStunned, bool canPerformElevationActions) =>
            !isAlive || isStunned || !canPerformElevationActions;

        public static Vector2 ComputeImpactCenter(Vector2 golemOrigin, Vector2 facingDirection, float forwardOffset)
        {
            Vector2 dir = facingDirection.sqrMagnitude >= 0.0001f
                ? facingDirection.normalized
                : Vector2.down;
            return golemOrigin + dir * Mathf.Max(0f, forwardOffset);
        }

        public static bool IsWithinDirectImpact(Vector2 impactCenter, Vector2 targetPosition, float directRadius) =>
            (targetPosition - impactCenter).sqrMagnitude <= directRadius * directRadius;

        public static float ComputeWaveRadius(float normalizedProgress, float startRadius, float endRadius) =>
            Mathf.Lerp(startRadius, endRadius, Mathf.Clamp01(normalizedProgress));

        /// <summary>
        /// Evaluates whether <paramref name="targetPosition"/> is caught by the outward-sweeping wave front
        /// during the current tick step while respecting the outer boundary <paramref name="endRadius"/>.
        /// </summary>
        public static bool IsWithinWaveFront(
            Vector2 impactCenter,
            Vector2 targetPosition,
            float previousRadius,
            float currentRadius,
            float startRadius,
            float endRadius,
            float innerSweepMargin = 0.35f)
        {
            float dist = Vector2.Distance(impactCenter, targetPosition);
            if (dist > endRadius + 0.0001f || dist > currentRadius + 0.0001f)
            {
                return false;
            }

            float minRadius = Mathf.Max(startRadius, previousRadius - Mathf.Max(0f, innerSweepMargin));
            return dist >= minRadius - 0.0001f;
        }

        public static Vector2 ComputeRadialKnockbackDirection(
            Vector2 impactCenter,
            Vector2 targetPosition,
            Vector2 fallbackFacing)
        {
            Vector2 delta = targetPosition - impactCenter;
            if (delta.sqrMagnitude >= 0.0001f)
            {
                return delta.normalized;
            }

            return fallbackFacing.sqrMagnitude >= 0.0001f
                ? fallbackFacing.normalized
                : Vector2.up;
        }
    }
}
