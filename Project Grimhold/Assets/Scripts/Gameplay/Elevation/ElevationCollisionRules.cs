/// <summary>
/// Pure elevation collision isolation rules (Doc 24 §2, §11, CA-01).
/// </summary>
public static class ElevationCollisionRules
{
    /// <summary>
    /// Returns true if an entity on <paramref name="entityFloor"/> / <paramref name="entityBand"/>
    /// should collide with a world collider described by <paramref name="surface"/>.
    /// </summary>
    public static bool ShouldCollideWithSurface(
        byte entityFloor,
        ElevationBand entityBand,
        in ElevationSurfaceInfo surface)
    {
        if (entityFloor != surface.FloorIndex)
        {
            return false;
        }

        return surface.SpansAllBands || surface.Band == entityBand;
    }

    /// <summary>
    /// Returns true if two entities may collide physically with each other (CA-01 & Doc 24 §11).
    /// Entities on different cotas NEVER collide, and a Falling entity does not physically block
    /// other entities until landing.
    /// </summary>
    public static bool ShouldEntitiesCollide(
        byte floorA,
        ElevationBand bandA,
        VerticalMovementState stateA,
        byte floorB,
        ElevationBand bandB,
        VerticalMovementState stateB)
    {
        if (stateA == VerticalMovementState.Falling || stateB == VerticalMovementState.Falling)
        {
            return false;
        }

        return floorA == floorB && bandA == bandB;
    }

    /// <summary>
    /// Returns true if two entities share the same floor and effective cota for gameplay
    /// interactions (loot pickup, container, revive, extraction, Doc 24 §11).
    /// </summary>
    public static bool CanInteractAcrossElevation(
        in SpatialIdentity actor,
        in SpatialIdentity target)
    {
        return actor.FloorIndex == target.FloorIndex &&
               actor.EffectiveBand == target.EffectiveBand;
    }
}
