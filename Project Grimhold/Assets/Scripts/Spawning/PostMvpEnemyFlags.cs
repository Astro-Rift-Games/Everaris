using System;

namespace Spawning
{
    /// <summary>
    /// Feature flags enabling Post-MVP enemies outside the locked MVP catalog (Doc 10 §9.1).
    /// Keep <see cref="None"/> as the default in MVP builds.
    /// </summary>
    [Flags]
    public enum PostMvpEnemyFlags
    {
        None = 0,
        CatacombsBat = 1 << 0,
        GoblinRaider = 1 << 1
    }
}
