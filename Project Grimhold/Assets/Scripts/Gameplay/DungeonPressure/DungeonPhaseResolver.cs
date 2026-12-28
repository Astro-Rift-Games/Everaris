public static class DungeonPhaseResolver
{
    public static DungeonPressurePhase Resolve(int remainingSeconds, int reinforcementsThreshold, int criticalThreshold)
    {
        if (remainingSeconds > reinforcementsThreshold)
        {
            return DungeonPressurePhase.Normal;
        }
        
        if (remainingSeconds > criticalThreshold)
        {
            return DungeonPressurePhase.Reinforcements;
        }
        
        if (remainingSeconds > 0)
        {
            return DungeonPressurePhase.CriticalPressure;
        }

        return DungeonPressurePhase.Collapse;
    }
    /// <summary>
    /// Legacy TASK-376 gate retained for API compatibility.
    /// Under US-105 (Doc 10 §9.2, Doc 20 §9), reinforcements roll loot in all reinforcement phases (E1-E3)
    /// with a x0.25 probability multiplier rather than hard-disabling loot in Collapse.
    /// </summary>
    public static bool GeneratesWithoutLoot(DungeonPressurePhase phase)
    {
        return false;
    }
}
