namespace ProjectGrimhold.Gameplay.Enemies.CatacombsBat
{
    /// <summary>
    /// Approved baseline constants for Catacombs Bat (GD-28 §§1–9, US-107).
    /// </summary>
    public static class CatacombsBatProfileRules
    {
        public const float MaxHealth = 15f;
        public const float BiteDamage = 3f;
        public const float PatrolSpeed = 1.25f;
        public const float PursuitSpeed = 2.25f;
        public const float PursuitSpeedMultiplier = 1.8f; // 1.25 * 1.8 = 2.25 u/s

        public const float DetectionRange = 5f;
        public const float DisengageRange = 12f;
        public const float LeashRadius = 12f;

        public const float BiteTriggerRange = 0.75f;
        public const float BiteResolveReach = 1.0f;
        public const float AnticipationSeconds = 0f;
        public const float BiteCooldownSeconds = 1.25f;
        public const float InitialStaggerMinSeconds = 0f;
        public const float InitialStaggerMaxSeconds = 0.5f;
        public const float DefaultInvestigationDurationSeconds = 3f;

        public const int ThreatCost = 1;
        public const int BaseSpawnWeight = 40; // 100% relative to Green Slime (40)
        public const int HabitualGroupMin = 4;
        public const int HabitualGroupMax = 6;
        public const int MaxInitialGroupSize = 8;

        public const float KillExperience = 2.5f;
        public const float ExtractionProgress = 2.5f;
        public const int CorpseSlotCapacity = 6;
        public const float VisualScaleFactor = 0.5f;

        /// <summary>GD-28 §3: Fire x1, Ice x1, Electricity x2 (Vulnerable), Toxic x1.</summary>
        public static ElementalAffinityProfile CreateDefaultAffinities() =>
            new ElementalAffinityProfile(
                fire: ElementalAffinity.Normal,
                ice: ElementalAffinity.Normal,
                lightning: ElementalAffinity.Vulnerable,
                toxic: ElementalAffinity.Normal);
    }
}
