namespace ProjectGrimhold.Gameplay.Enemies.GoblinRaider
{
    /// <summary>
    /// Canonical GD-28 §9 baseline stats and tuning constants for the Goblin Raider
    /// (Goblin Saqueador de Catacumbas — US-106).
    /// </summary>
    public static class GoblinRaiderProfileRules
    {
        public const float MaxHealth = 60f;
        public const float PatrolSpeed = 0.9f;
        public const float PursuitSpeed = 1.8f;
        public const float FleeSpeed = 2.25f;

        public const float DetectionRange = 5.0f;
        public const float PickupDetectionRange = 4.0f;
        public const float CombatLeashRadius = 12.0f;
        public const float EscapeLeashRadius = 18.0f;

        public const float AttackStartRange = 1.0f;
        public const float AttackReach = 1.25f;
        public const float AttackArcDegrees = 90.0f;
        public const float AnticipationSeconds = 0.35f;
        public const float RecoverySeconds = 0.25f;
        public const float AttackCooldownSeconds = 1.5f;
        public const float DaggerDamage = 6.0f;
        public const float DaggerKnockback = 3.0f;

        public const float TargetReevaluationSeconds = 1.0f;
        public const float LostTargetSearchSeconds = 3.0f;

        public const float DislodgeChance = 0.10f;
        public const float DislodgeSharedCooldownSeconds = 15.0f;
        public const int MaxDislodgedSlots = 3;
        public const float DislodgeMinDistance = 1.0f;
        public const float DislodgeMaxDistance = 2.0f;

        public const float PickupCollectRange = 0.75f;
        public const float PickupCollectDurationSeconds = 0.5f;
        public const int InternalBagCapacity = 3;

        public const float MaxFleeDurationSeconds = 8.0f;
        public const float SafeFleeDistance = 6.0f;

        public const int MinPackSize = 3;
        public const int MaxPackSize = 4;
        public const int MaxInstancesPerEncounter = 6;
        public const int ThreatCost = 3;
        public const int SpawnWeight = 40;

        public const float KillExperience = 7.5f;
        public const float ExtractionProgress = 7.5f;

        public const int CorpseOwnSlots = 6;
        public const int CorpseReservedSlots = 3;
        public const int CorpseTotalSlots = 9;

        public const float VisualScaleFactor = 0.75f;
    }
}
