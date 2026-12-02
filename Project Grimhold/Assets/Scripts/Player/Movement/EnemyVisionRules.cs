using UnityEngine;

/// <summary>
/// Pure deterministic decision returned by <see cref="EnemyVisionRules.EvaluateTargetEngagement"/>.
/// </summary>
public readonly struct EnemyTargetEngagementDecision
{
    public bool DropTarget { get; }
    public bool IsOnPursuit { get; }
    public bool IsAttacking { get; }
    public int NextPursuitLostTickCount { get; }
    public bool ShouldClearAggro { get; }

    public EnemyTargetEngagementDecision(
        bool dropTarget,
        bool isOnPursuit,
        bool isAttacking,
        int nextPursuitLostTickCount,
        bool shouldClearAggro)
    {
        DropTarget = dropTarget;
        IsOnPursuit = isOnPursuit;
        IsAttacking = isAttacking;
        NextPursuitLostTickCount = nextPursuitLostTickCount;
        ShouldClearAggro = shouldClearAggro;
    }
}

/// <summary>
/// Pure line-of-sight and target engagement visibility rules shared by enemy AI controllers.
/// Centralizes the canonical solid-wall vision mask (<c>WorldCollision | Obstacles</c>) and
/// ensures neither melee nor ranged enemies detect, hold pursuit without grace/aggro, or attack
/// through solid walls.
/// </summary>
public static class EnemyVisionRules
{
    public const int WorldCollisionLayer = 6;
    public const int ObstaclesLayer = 11;
    public const int DefaultVisionObstacleMask = (1 << WorldCollisionLayer) | (1 << ObstaclesLayer);

    /// <summary>
    /// Returns true when <paramref name="obstacleLayer"/> includes the solid world collision layer.
    /// </summary>
    public static bool IncludesWorldCollision(LayerMask obstacleLayer)
    {
        return (obstacleLayer.value & (1 << WorldCollisionLayer)) != 0;
    }

    private static readonly RaycastHit2D[] ElevationLosHitBuffer = new RaycastHit2D[16];

    /// <summary>
    /// Returns true when the segment from <paramref name="from"/> to <paramref name="to"/> is not
    /// obstructed by a solid obstacle collider or an active smoke zone.
    /// </summary>
    public static bool HasLineOfSight(Vector2 from, Vector2 to, LayerMask obstacleLayer)
    {
        return !Physics2D.Linecast(from, to, obstacleLayer)
            && !SmokeZoneRegistry.IsLineOccluded(from, to);
    }

    /// <summary>
    /// Elevation-aware line-of-sight check on a single floor and cota: ignores walls that belong
    /// to other elevation bands (e.g. lower/upper floor walls) via <see cref="ElevationColliderRegistry"/>.
    /// </summary>
    public static bool HasLineOfSightOnBand(
        byte floorIndex,
        ElevationBand band,
        Vector2 from,
        Vector2 to,
        LayerMask obstacleLayer)
    {
        if (SmokeZoneRegistry.IsLineOccluded(from, to, floorIndex: floorIndex, band: band, filterByElevation: true))
        {
            return false;
        }

        var filter = new ContactFilter2D
        {
            useLayerMask = true,
            layerMask = obstacleLayer,
            useTriggers = false
        };

        int hitCount = Physics2D.Linecast(from, to, filter, ElevationLosHitBuffer);
        for (int i = 0; i < hitCount; i++)
        {
            Collider2D hitCollider = ElevationLosHitBuffer[i].collider;
            if (hitCollider == null)
            {
                continue;
            }

            ElevationSurfaceInfo surface = ElevationColliderRegistry.Active.ResolveOrDefault(hitCollider);
            if (!ElevationCollisionRules.ShouldCollideWithSurface(floorIndex, band, in surface))
            {
                continue;
            }

            return false;
        }

        return true;
    }

    /// <summary>
    /// Full cross-cota line-of-sight check for enemies: enforces floor separation, requires an open
    /// aperture when observer and target are on different cotas, and filters obstacle walls strictly
    /// by the observer's current elevation band so walls on other floors never block sight.
    /// </summary>
    public static bool HasLineOfSightAtElevation(
        in SpatialIdentity observer,
        in SpatialIdentity target,
        LayerMask obstacleLayer)
    {
        if (observer.FloorIndex != target.FloorIndex)
        {
            return false;
        }

        if (observer.EffectiveBand != target.EffectiveBand)
        {
            bool hasOpenAperture = false;
            var floors = NetworkBreakableFloor.Active;
            for (int i = 0; i < floors.Count; i++)
            {
                NetworkBreakableFloor floor = floors[i];
                if (floor == null || !floor.IsOpenAperture || floor.FloorIndex != observer.FloorIndex)
                {
                    continue;
                }

                var aperture = new ProjectGrimhold.Gameplay.Visibility.ElevationVisionAperture(
                    floor.FloorIndex,
                    floor.UpperBand,
                    floor.LowerBand,
                    floor.transform.position,
                    floor.FootprintHalfExtents);
                if (aperture.ConnectsBands(observer.EffectiveBand, target.EffectiveBand) &&
                    ProjectGrimhold.Gameplay.Visibility.ElevationVisionRules.SegmentIntersectsAabb(
                        observer.Position, target.Position, aperture.Center, aperture.HalfExtents))
                {
                    hasOpenAperture = true;
                    break;
                }
            }

            if (!hasOpenAperture)
            {
                return false;
            }
        }

        return HasLineOfSightOnBand(observer.FloorIndex, observer.EffectiveBand, observer.Position, target.Position, obstacleLayer);
    }

    /// <summary>
    /// Evaluates active target pursuit and attack flags given distance, LOS, aggro, stun and grace state.
    /// Attacking strictly requires line of sight regardless of distance or aggro state.
    /// </summary>
    public static EnemyTargetEngagementDecision EvaluateTargetEngagement(
        float distance,
        float disengageRange,
        float attackRangeThreshold,
        bool hasLineOfSight,
        bool aggroActive,
        bool isStunned,
        int currentPursuitLostTicks,
        int pursuitLostGraceTicks)
    {
        if (!aggroActive && distance > disengageRange)
        {
            return new EnemyTargetEngagementDecision(
                dropTarget: true,
                isOnPursuit: false,
                isAttacking: false,
                nextPursuitLostTickCount: 0,
                shouldClearAggro: false);
        }

        if (hasLineOfSight)
        {
            bool shouldClearAggro = distance <= disengageRange;
            bool inAttackRange = distance <= attackRangeThreshold;
            bool isAttacking = inAttackRange && !isStunned;

            return new EnemyTargetEngagementDecision(
                dropTarget: false,
                isOnPursuit: true,
                isAttacking: isAttacking,
                nextPursuitLostTickCount: 0,
                shouldClearAggro: shouldClearAggro);
        }

        if (aggroActive)
        {
            return new EnemyTargetEngagementDecision(
                dropTarget: false,
                isOnPursuit: true,
                isAttacking: false,
                nextPursuitLostTickCount: currentPursuitLostTicks,
                shouldClearAggro: false);
        }

        int nextLostTicks = currentPursuitLostTicks + 1;
        if (nextLostTicks >= pursuitLostGraceTicks)
        {
            return new EnemyTargetEngagementDecision(
                dropTarget: true,
                isOnPursuit: false,
                isAttacking: false,
                nextPursuitLostTickCount: 0,
                shouldClearAggro: false);
        }

        return new EnemyTargetEngagementDecision(
            dropTarget: false,
            isOnPursuit: true,
            isAttacking: false,
            nextPursuitLostTickCount: nextLostTicks,
            shouldClearAggro: false);
    }
}
