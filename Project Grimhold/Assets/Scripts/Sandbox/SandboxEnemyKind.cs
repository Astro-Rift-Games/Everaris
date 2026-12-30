#if UNITY_EDITOR || DEVELOPMENT_BUILD
/// <summary>Kind of entity the sandbox spawner can create (includes Post-MVP enemies for testing without toggling MVP catalog flags).</summary>
public enum SandboxEnemyKind : byte
{
    Melee = 0,
    Ranged = 1,
    Dummy = 2,
    GreenSlime = 3,
    RedSlime = 4,
    SkeletonWarriorDefensive = 5,
    SkeletonWarriorOffensive = 6,
    Specter = 7,
    BoneGolem = 8,
    CatacombsBat = 9,
    GoblinRaider = 10
}
#endif
