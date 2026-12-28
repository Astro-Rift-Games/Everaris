using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.SkeletonWarrior
{
    /// <summary>
    /// Pure slash sector geometry, knockback assignment and timing calculations for both Skeleton Warrior
    /// combat profiles (GD-28 §§4.1, 4.2, 9; US-103 TASK-387, TASK-388).
    /// </summary>
    public static class SkeletonWarriorCombatRules
    {
        private const float OriginOverlapSqrThreshold = 0.000001f;
        private const float ReachTolerance = 0.0001f;
        private const float DotTolerance = 0.000001f;

        public static bool IsTargetWithinSlashSector(
            Vector2 origin,
            Vector2 fixedDirection,
            Vector2 targetClosestPoint,
            float maxReach,
            float arcDegrees)
        {
            if (!IsFinite(origin) || !IsFinite(fixedDirection) || !IsFinite(targetClosestPoint) ||
                !IsPositiveFinite(maxReach) || !IsPositiveFinite(arcDegrees) || arcDegrees > 360f)
            {
                return false;
            }

            if (fixedDirection.sqrMagnitude < OriginOverlapSqrThreshold)
            {
                return false;
            }

            Vector2 delta = targetClosestPoint - origin;
            float sqrDist = delta.sqrMagnitude;
            float maxDistWithTolerance = maxReach + ReachTolerance;
            if (sqrDist > maxDistWithTolerance * maxDistWithTolerance)
            {
                return false;
            }

            if (sqrDist <= OriginOverlapSqrThreshold)
            {
                return true;
            }

            float minDot = Mathf.Cos(arcDegrees * 0.5f * Mathf.Deg2Rad);
            return Vector2.Dot(fixedDirection.normalized, delta.normalized) + DotTolerance >= minDot;
        }

        public static float GetKnockbackForSlashIndex(
            SkeletonWarriorProfileType profile,
            int zeroBasedSlashIndex,
            float configuredKnockback)
        {
            if (!IsPositiveFinite(configuredKnockback) || zeroBasedSlashIndex < 0)
            {
                return 0f;
            }

            if (profile == SkeletonWarriorProfileType.Defensive)
            {
                return zeroBasedSlashIndex == 0 ? configuredKnockback : 0f;
            }

            // Offensive double slash: knockback applies ONLY on the second cut (index 1).
            return zeroBasedSlashIndex == 1 ? configuredKnockback : 0f;
        }

        public static bool HasFollowUpSlash(int currentZeroBasedSlashIndex, int totalSlashes) =>
            currentZeroBasedSlashIndex >= 0 && currentZeroBasedSlashIndex + 1 < totalSlashes;

        public static float ComputeTotalComboActiveDuration(
            float windupSeconds,
            int slashCount,
            float interCutDelaySeconds,
            float recoverySeconds)
        {
            int gaps = slashCount > 1 ? slashCount - 1 : 0;
            return Mathf.Max(0f, windupSeconds) + (gaps * Mathf.Max(0f, interCutDelaySeconds)) + Mathf.Max(0f, recoverySeconds);
        }

        public static float ComputeMinimumIntervalBetweenSequences(
            float windupSeconds,
            int slashCount,
            float interCutDelaySeconds,
            float cooldownFromLastImpactSeconds)
        {
            int gaps = slashCount > 1 ? slashCount - 1 : 0;
            return Mathf.Max(0f, windupSeconds) + (gaps * Mathf.Max(0f, interCutDelaySeconds)) + Mathf.Max(0f, cooldownFromLastImpactSeconds);
        }

        private static bool IsFinite(Vector2 v) =>
            !float.IsNaN(v.x) && !float.IsInfinity(v.x) &&
            !float.IsNaN(v.y) && !float.IsInfinity(v.y);

        private static bool IsPositiveFinite(float value) =>
            !float.IsNaN(value) && !float.IsInfinity(value) && value > 0f;
    }
}
