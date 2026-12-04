using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Resolves final landing coordinates when a receptor is occupied by simultaneous falls or
/// standing entities (Doc 24 §11: minimum valid offset to a free walkable position).
/// </summary>
public static class ReceptorLandingResolver
{
    public const float DefaultEntityClearanceRadius = 0.75f;
    public const float DefaultWalkableCheckRadius = 0.35f;
    private const int RadialSamples = 8;
    private const int MaxRings = 3;

    private static readonly Collider2D[] s_overlapHits = new Collider2D[16];
    private static readonly ContactFilter2D s_worldFilter = new ContactFilter2D
    {
        useLayerMask = true,
        layerMask = WorldOcclusion.Mask,
        useTriggers = false
    };

    /// <summary>
    /// Pure deterministic landing offset resolver tested in EditMode without Unity physics.
    /// </summary>
    public static Vector2 ResolveMinimumFreePosition(
        Vector2 receptorCenter,
        IReadOnlyList<Vector2> occupiedSameCotaPositions,
        float clearanceRadius = DefaultEntityClearanceRadius,
        System.Func<Vector2, bool> isWalkablePredicate = null)
    {
        float minDistSqr = clearanceRadius * clearanceRadius;
        if (IsCandidateValid(receptorCenter, occupiedSameCotaPositions, minDistSqr, isWalkablePredicate))
        {
            return receptorCenter;
        }

        for (int ring = 1; ring <= MaxRings; ring++)
        {
            float radius = clearanceRadius * ring;
            for (int i = 0; i < RadialSamples; i++)
            {
                float angle = (i * Mathf.PI * 2f) / RadialSamples;
                Vector2 candidate = receptorCenter + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                if (IsCandidateValid(candidate, occupiedSameCotaPositions, minDistSqr, isWalkablePredicate))
                {
                    return candidate;
                }
            }
        }

        return receptorCenter;
    }

    /// <summary>
    /// Verifies that <paramref name="candidate"/> on (<paramref name="floorIndex"/>, <paramref name="targetBand"/>)
    /// is unobstructed by same-cota world geometry and walkable in <see cref="LayeredNavigationGraph.Active"/> when present.
    /// </summary>
    public static bool IsWalkableOnTargetBand(
        Vector2 candidate,
        byte floorIndex,
        ElevationBand targetBand,
        float checkRadius = DefaultWalkableCheckRadius)
    {
        int hitCount = Physics2D.OverlapCircle(candidate, Mathf.Max(0.05f, checkRadius), s_worldFilter, s_overlapHits);
        ElevationColliderRegistry colliderRegistry = ElevationColliderRegistry.Active;
        for (int i = 0; i < hitCount; i++)
        {
            Collider2D col = s_overlapHits[i];
            if (col == null) continue;
            ElevationSurfaceInfo surface = colliderRegistry.ResolveOrDefault(col);
            if (ElevationCollisionRules.ShouldCollideWithSurface(floorIndex, targetBand, in surface))
            {
                return false;
            }
        }

        LayeredNavigationGraph graph = LayeredNavigationGraph.Active;
        if (graph != null &&
            graph.FloorIndex == floorIndex &&
            graph.TryWorldToCell(candidate, out int cx, out int cy) &&
            !graph.IsWalkable(targetBand, cx, cy))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Runtime helper resolving a free walkable landing point against registered entities and world
    /// geometry/navigation on the target cota.
    /// </summary>
    public static Vector2 ResolveLandingPosition(
        Vector2 receptorCenter,
        byte floorIndex,
        ElevationBand targetBand,
        EntityRegistry registry,
        EntityId selfId,
        float clearanceRadius = DefaultEntityClearanceRadius,
        System.Func<Vector2, bool> isWalkablePredicate = null)
    {
        List<Vector2> occupied = null;
        if (registry != null)
        {
            occupied = new List<Vector2>(8);
            foreach (ICharacter character in registry.Characters)
            {
                if (character == null || !character.IsAlive || character.Id == selfId)
                {
                    continue;
                }

                if (character is Component comp)
                {
                    SpatialIdentity id = registry.ResolveSpatialIdentityOrDefault(character.Id, comp.transform.position);
                    if (id.FloorIndex == floorIndex && id.EffectiveBand == targetBand)
                    {
                        occupied.Add(comp.transform.position);
                    }
                }
            }
        }

        System.Func<Vector2, bool> walkability = isWalkablePredicate ??
            (pos => IsWalkableOnTargetBand(pos, floorIndex, targetBand));
        return ResolveMinimumFreePosition(receptorCenter, occupied, clearanceRadius, walkability);
    }

    private static bool IsCandidateValid(
        Vector2 candidate,
        IReadOnlyList<Vector2> occupied,
        float minDistSqr,
        System.Func<Vector2, bool> isWalkablePredicate)
    {
        if (isWalkablePredicate != null && !isWalkablePredicate(candidate))
        {
            return false;
        }

        if (occupied != null)
        {
            for (int i = 0; i < occupied.Count; i++)
            {
                if ((candidate - occupied[i]).sqrMagnitude < minDistSqr)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
