namespace ProjectGrimhold.Gameplay.Enemies.BoneGolem
{
    /// <summary>
    /// Pure activation and rest transition rules for the Bone Golem (GD-28 §§2, 5, 9, CA-01).
    /// </summary>
    public static class BoneGolemActivationRules
    {
        public static bool ShouldBeginActivation(bool startsDormant, bool isDormant, bool isActivating, bool hasTargetOrAggro) =>
            startsDormant && isDormant && !isActivating && hasTargetOrAggro;

        public static bool CanEngageCombatOrMove(bool isDormant, bool isActivating) =>
            !isDormant && !isActivating;

        public static bool ShouldReturnToDormant(bool startsDormant, bool returnToDormantOnHomeArrival, bool hasArrivedAtHome) =>
            startsDormant && returnToDormantOnHomeArrival && hasArrivedAtHome;
    }
}
