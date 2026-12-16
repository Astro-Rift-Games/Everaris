using Spawning;

public static class EnemyThreatCost
{
    public const int GreenSlimeCost = 4;
    public const int RedSlimeCost = 5;
    public const int SkeletonRangedCost = 6;
    public const int SkeletonWarriorCost = 6;
    public const int SpecterCost = 8;
    public const int BoneGolemCost = 12;
    public const int DefaultCost = GreenSlimeCost;

    public static int GetCost()
    {
        return DefaultCost;
    }

    public static int GetCost(string enemyId)
    {
        if (MvpEnemyCatalog.TryGetProfile(enemyId, out MvpEnemyProfile profile))
        {
            return profile.ThreatCost;
        }

        return DefaultCost;
    }
}
