namespace ProjectGrimhold.Gameplay.Enemies.SkeletonWarrior
{
    /// <summary>
    /// Preconfigured combat profile of a Skeleton Warrior instance (GD-28 §1.1, CA-01, CA-02).
    /// Fixed at spawn with no internal inventory or runtime weapon swapping.
    /// </summary>
    public enum SkeletonWarriorProfileType : byte
    {
        Defensive = 0,
        Offensive = 1
    }

    /// <summary>
    /// Encounter-level assignment mode for Skeleton Warrior profiles (CA-01).
    /// </summary>
    public enum SkeletonWarriorProfileAssignmentMode : byte
    {
        Random5050 = 0,
        ManualDefensive = 1,
        ManualOffensive = 2
    }
}
