using System;
using Spawning;

namespace ProjectGrimhold.Gameplay.Enemies.SkeletonWarrior
{
    /// <summary>
    /// Pure profile resolution and authoritative prototype constants for the Catacombs Skeleton Warrior
    /// (GD-28 §§1.1, 4, 9, 13; US-103).
    /// </summary>
    public static class SkeletonWarriorProfileRules
    {
        // Shared parameters (GD-28 §9)
        public const float DetectionRange = 5.0f;
        public const float LeashRadius = 12.0f;
        public const float AttackStartRange = 1.25f;
        public const float AttackReach = 1.5f;
        public const float TargetReevaluationIntervalSeconds = 1.0f;
        public const float LostTargetSearchDurationSeconds = 3.0f;
        public const float AggroAlertDurationSeconds = 3.0f;
        public const float ScanIntervalSeconds = 0.1f;
        public const int ThreatCost = 6;
        public const int SpawnWeight = 40;
        public const float KillExperience = 15f;
        public const int ExpeditionProgressReward = 15;
        public const int CorpseSlotCapacity = 6;
        public const float KnockbackForce = 7.0f;

        // Defensive profile (Sword & Shield)
        public const float DefensiveMaxHealth = 125f;
        public const float DefensivePatrolSpeed = 0.6f;
        public const float DefensivePursuitSpeed = 1.2f;
        public const float DefensiveGuardSpeedMultiplier = 0.7f; // 1.2 * 0.7 = 0.84 u/s
        public const float DefensiveDamage = 15f;
        public const int DefensiveSlashCount = 1;
        public const float DefensiveAttackArcDegrees = 90f;
        public const float DefensiveShieldArcDegrees = 120f;
        public const float DefensiveWindupSeconds = 0.75f;
        public const float DefensiveRecoverySeconds = 0.75f;
        public const float DefensiveCooldownSeconds = 2.5f;
        public const float DefensivePhysicalAbsorption = 1.0f;
        public const float DefensiveMagicalAbsorption = 0.35f;

        // Offensive profile (Dual Swords)
        public const float OffensiveMaxHealth = 100f;
        public const float OffensivePatrolSpeed = 0.75f;
        public const float OffensivePursuitSpeed = 1.5f;
        public const float OffensiveDamage = 10f;
        public const int OffensiveSlashCount = 2;
        public const float OffensiveAttackArcDegrees = 120f;
        public const float OffensiveWindupSeconds = 0.5f;
        public const float OffensiveInterCutDelaySeconds = 0.3f;
        public const float OffensiveRecoverySeconds = 0.5f;
        public const float OffensiveCooldownSeconds = 2.0f;

        public static SkeletonWarriorProfileType ResolveProfile(
            SkeletonWarriorProfileAssignmentMode mode,
            Random random)
        {
            switch (mode)
            {
                case SkeletonWarriorProfileAssignmentMode.ManualDefensive:
                    return SkeletonWarriorProfileType.Defensive;

                case SkeletonWarriorProfileAssignmentMode.ManualOffensive:
                    return SkeletonWarriorProfileType.Offensive;

                case SkeletonWarriorProfileAssignmentMode.Random5050:
                default:
                    if (random == null)
                    {
                        throw new ArgumentNullException(nameof(random), "Random source is required for 50/50 profile assignment.");
                    }

                    return random.Next(2) == 0
                        ? SkeletonWarriorProfileType.Defensive
                        : SkeletonWarriorProfileType.Offensive;
            }
        }

        public static string GetMvpProfileId(SkeletonWarriorProfileType profile) =>
            profile == SkeletonWarriorProfileType.Defensive
                ? MvpEnemyCatalog.SkeletonWarriorDefensiveId
                : MvpEnemyCatalog.SkeletonWarriorOffensiveId;

        public static bool MatchesArchetypeOrProfile(string rawId)
        {
            if (string.IsNullOrWhiteSpace(rawId))
            {
                return false;
            }

            string normalized = MvpEnemyCatalog.NormalizeId(rawId);
            return string.Equals(normalized, MvpEnemyCatalog.SkeletonWarriorArchetypeKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, MvpEnemyCatalog.SkeletonWarriorDefensiveId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, MvpEnemyCatalog.SkeletonWarriorOffensiveId, StringComparison.OrdinalIgnoreCase);
        }

        public static bool UsesTerrestrialStandardCapabilities(in EnemyVerticalCapabilities capabilities) =>
            capabilities.CanUseStructuralStairs &&
            !capabilities.CanUsePortableLadder &&
            !capabilities.CanUseRope &&
            capabilities.CanWearAndBreakFloor &&
            !capabilities.CanVoluntarilyDescendOpening &&
            capabilities.TakesFallDamage &&
            !capabilities.CanChangeElevationFreely;
    }
}
