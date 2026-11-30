using UnityEngine;

/// <summary>
/// Pure cross-cota combat resolution rules for Melee, Projectiles and AoE (Doc 24 §6, §6.2, CA-04, TASK-357).
/// No intrinsic damage, defense or range modifiers are applied for height differences.
/// </summary>
public static class ElevationCombatRules
{
    public const float DefaultMeleeMaxVerticalReach = 0.45f;
    public const float DefaultEntityVerticalBodyHeight = 0.75f;
    public const float DefaultGroundAoeVerticalHeight = 0.40f;

    /// <summary>
    /// Melee hits only targets on the same floor and effective cota within vertical melee reach
    /// (Doc 24 §6, §6.2). Applies identically to Players and Enemies.
    /// </summary>
    public static bool CanMeleeHit(
        in SpatialIdentity attacker,
        in SpatialIdentity target,
        ElevationConfig config = null)
    {
        if (attacker.FloorIndex != target.FloorIndex)
        {
            return false;
        }

        if (attacker.EffectiveBand != target.EffectiveBand)
        {
            return false;
        }

        float maxReach = config != null ? config.MeleeMaxVerticalReachCotas : DefaultMeleeMaxVerticalReach;
        return Mathf.Abs(attacker.LogicalHeight - target.LogicalHeight) <= maxReach;
    }

    /// <summary>
    /// Evaluates a projectile's logical height at <paramref name="horizontalDistanceTraveled"/> along its
    /// spawn-locked vertical slope (Doc 24 §6, §6.1, CA-04).
    /// </summary>
    public static float EvaluateProjectileHeight(
        float originHeight,
        float verticalSlopePerUnit,
        float horizontalDistanceTraveled)
    {
        float dist = Mathf.Max(0f, horizontalDistanceTraveled);
        return originHeight + verticalSlopePerUnit * dist;
    }

    /// <summary>
    /// Returns true when a projectile at <paramref name="projectileHeight"/> intersects the target's
    /// vertical body volume [target.LogicalHeight, target.LogicalHeight + bodyHeight] on the same floor.
    /// </summary>
    public static bool DoesProjectileHeightIntersectTarget(
        byte projectileFloor,
        float projectileHeight,
        in SpatialIdentity target,
        ElevationConfig config = null)
    {
        if (projectileFloor != target.FloorIndex)
        {
            return false;
        }

        float bodyHeight = config != null ? config.EntityVerticalBodyHeightCotas : DefaultEntityVerticalBodyHeight;
        return projectileHeight >= target.LogicalHeight - 0.1f &&
               projectileHeight <= target.LogicalHeight + bodyHeight;
    }

    /// <summary>
    /// Returns true if a projectile traversing from <paramref name="previousHeight"/> to
    /// <paramref name="currentHeight"/> crossed a solid floor plane without an open aperture at that XY
    /// (Doc 24 §6, CA-04: solid floor intercepts ascending/descending projectiles).
    /// </summary>
    public static bool DoesSolidFloorInterceptTrajectory(
        float previousHeight,
        float currentHeight,
        bool hasOpenApertureAtPosition)
    {
        if (hasOpenApertureAtPosition)
        {
            return false;
        }

        ElevationBand prevBand = ElevationMath.ToEffectiveBand(previousHeight);
        ElevationBand currBand = ElevationMath.ToEffectiveBand(currentHeight);
        return prevBand != currBand;
    }

    /// <summary>
    /// Returns true if a solid collider intercepts a projectile at its current floor and logical height.
    /// </summary>
    public static bool DoesSolidColliderInterceptProjectile(
        byte projectileFloor,
        float projectileHeight,
        in ElevationSurfaceInfo surfaceInfo)
    {
        ElevationBand band = ElevationMath.ToEffectiveBand(projectileHeight);
        return ElevationCollisionRules.ShouldCollideWithSurface(projectileFloor, band, in surfaceInfo);
    }

    /// <summary>
    /// AoE and persistent ground effects stay confined to their origin cota and vertical ground volume.
    /// Suspended entities (Climbing or Falling above the ground volume) are not hit (Doc 24 §6, §6.2).
    /// </summary>
    public static bool CanGroundAoeHit(
        byte aoeFloor,
        ElevationBand aoeBand,
        in SpatialIdentity target,
        VerticalMovementState targetState,
        ElevationConfig config = null)
    {
        if (aoeFloor != target.FloorIndex)
        {
            return false;
        }

        float aoeHeight = (float)aoeBand;
        float volumeHeight = config != null ? config.GroundAoeVerticalHeightCotas : DefaultGroundAoeVerticalHeight;
        float verticalOffset = target.LogicalHeight - aoeHeight;

        if (targetState == VerticalMovementState.Climbing || targetState == VerticalMovementState.Falling)
        {
            return verticalOffset >= -0.05f && verticalOffset <= volumeHeight;
        }

        return target.EffectiveBand == aoeBand && Mathf.Abs(verticalOffset) <= volumeHeight;
    }
}
