using System;
using UnityEngine;

/// <summary>
/// Configurable vertical traversal capabilities per PvE enemy archetype (Doc 24 §9, TASK-359).
/// Default terrestrial preset (and Specter): structural stairs Yes, portable/rope No,
/// wear/break floor Yes, voluntary opening descent No, involuntary fall/damage Yes, free cota change No.
/// </summary>
[Serializable]
public struct EnemyVerticalCapabilities
{
    public bool CanUseStructuralStairs;
    public bool CanUsePortableLadder;
    public bool CanUseRope;
    public bool CanWearAndBreakFloor;
    public bool CanVoluntarilyDescendOpening;
    public bool TakesFallDamage;
    public bool CanChangeElevationFreely;
    public bool CanFlyOverOpenings;

    public static EnemyVerticalCapabilities TerrestrialStandard => new EnemyVerticalCapabilities
    {
        CanUseStructuralStairs = true,
        CanUsePortableLadder = false,
        CanUseRope = false,
        CanWearAndBreakFloor = true,
        CanVoluntarilyDescendOpening = false,
        TakesFallDamage = true,
        CanChangeElevationFreely = false,
        CanFlyOverOpenings = false
    };

    /// <summary>Doc 24 §9: Specter receives no free vertical bypass exception.</summary>
    public static EnemyVerticalCapabilities SpecterStandard => TerrestrialStandard;

    /// <summary>
    /// GD-28 Catacombs Bat aerial profile over Doc 24: flies over openings/broken floors within its cota,
    /// switches cota exclusively via structural stairs, never wears/breaks floors, and takes no fall damage while alive.
    /// </summary>
    public static EnemyVerticalCapabilities AerialStandard => new EnemyVerticalCapabilities
    {
        CanUseStructuralStairs = true,
        CanUsePortableLadder = false,
        CanUseRope = false,
        CanWearAndBreakFloor = false,
        CanVoluntarilyDescendOpening = false,
        TakesFallDamage = false,
        CanChangeElevationFreely = false,
        CanFlyOverOpenings = true
    };

    public bool CanTraverseConnection(ElevationConnectionType connectionType)
    {
        return connectionType switch
        {
            ElevationConnectionType.StructuralStair => CanUseStructuralStairs,
            ElevationConnectionType.PortableLadder => CanUsePortableLadder,
            ElevationConnectionType.Rope => CanUseRope,
            ElevationConnectionType.FloorOpening => CanVoluntarilyDescendOpening,
            _ => false
        };
    }
}
