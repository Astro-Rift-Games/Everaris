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
    private static readonly RaycastHit2D[] s_lineHits = new RaycastHit2D[16];
    private static readonly ContactFilter2D s_worldFilter = new ContactFilter2D
    {
        useLayerMask = true,
        layerMask = WorldOcclusion.Mask,
        useTriggers = false
    };

    /// <summary>
    /// Pure deterministic landing offset resolver tested in EditMode without Unity physics.
    /// Returns true if a valid reachable point was found; otherwise returns false with
    /// <paramref name="resolvedPosition"/> set to <paramref name="receptorCenter"/>.
    /// </summary>
    public static bool TryResolveMinimumFreePosition(
        Vector2 receptorCenter,
        IReadOnlyList<Vector2> occupiedSameCotaPositions,
        out Vector2 resolvedPosition,
        float clearanceRadius = DefaultEntityClearanceRadius,
        System.Func<Vector2, bool> isWalkablePredicate = null,
        System.Func<Vector2, Vector2, bool> hasClearPathPredicate = null)
    {
        float minDistSqr = clearanceRadius * clearanceRadius;
        if (IsCandidateValid(receptorCenter, occupiedSameCotaPositions, minDistSqr, isWalkablePredicate))
        {
            resolvedPosition = receptorCenter;
            return true;
        }

        for (int ring = 1; ring <= MaxRings; ring++)
        {
            float radius = clearanceRadius * ring;
            for (int i = 0; i < RadialSamples; i++)
            {
                float angle = (i * Mathf.PI * 2f) / RadialSamples;
                Vector2 candidate = receptorCenter + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                if (IsCandidateValid(candidate, occupiedSameCotaPositions, minDistSqr, isWalkablePredicate) &&
                    (hasClearPathPredicate == null || hasClearPathPredicate(receptorCenter, candidate)))
                {
                    resolvedPosition = candidate;
                    return true;
                }
            }
        }

        resolvedPosition = receptorCenter;
        return false;
    }

    /// <summary>
    /// Pure deterministic landing offset resolver tested in EditMode without Unity physics.
    /// </summary>
    public static Vector2 ResolveMinimumFreePosition(
        Vector2 receptorCenter,
        IReadOnlyList<Vector2> occupiedSameCotaPositions,
        float clearanceRadius = DefaultEntityClearanceRadius,
        System.Func<Vector2, bool> isWalkablePredicate = null,
        System.Func<Vector2, Vector2, bool> hasClearPathPredicate = null)
    {
        TryResolveMinimumFreePosition(
            receptorCenter,
            occupiedSameCotaPositions,
            out Vector2 resolved,
            clearanceRadius,
            isWalkablePredicate,
            hasClearPathPredicate);
        return resolved;
    }

    /// <summary>
    /// Returns true when no same-cota solid world geometry crosses the segment
    /// (<paramref name="origin"/>, <paramref name="candidate"/>]. Colliders strictly containing
    /// <paramref name="origin"/> (<c>fraction &lt;= 0</c>) are skipped so an entity whose receptor
    /// center lies inside a single obstacle can still resolve just outside it without crossing
    /// another wall.
    /// </summary>
    public static bool HasClearPathOnTargetBand(
        Vector2 origin,
        Vector2 candidate,
        byte floorIndex,
        ElevationBand targetBand)
    {
        if ((candidate - origin).sqrMagnitude <= 0.000001f)
        {
            return true;
        }

        int hitCount = Physics2D.Linecast(origin, candidate, s_worldFilter, s_lineHits);
        ElevationColliderRegistry colliderRegistry = ElevationColliderRegistry.Active;
        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit2D hit = s_lineHits[i];
            if (hit.collider == null || hit.fraction <= 0f)
            {
                continue;
            }

            ElevationSurfaceInfo surface = colliderRegistry.ResolveOrDefault(hit.collider);
            if (ElevationCollisionRules.ShouldCollideWithSurface(floorIndex, targetBand, in surface))
            {
                return false;
            }
        }

        return true;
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
    /// Runtime helper resolving a free, reachable, walkable landing point against registered entities
    /// and world geometry/navigation on the target cota. Logs a clear error identifying the receptor
    /// when no valid reachable candidate exists.
    /// </summary>
    public static bool TryResolveLandingPosition(
        Vector2 receptorCenter,
        byte floorIndex,
        ElevationBand targetBand,
        EntityRegistry registry,
        EntityId selfId,
        out Vector2 resolvedPosition,
        float clearanceRadius = DefaultEntityClearanceRadius,
        System.Func<Vector2, bool> isWalkablePredicate = null,
        System.Func<Vector2, Vector2, bool> hasClearPathPredicate = null,
        string receptorContext = null,
        Object logContext = null)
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
        System.Func<Vector2, Vector2, bool> reachability = hasClearPathPredicate ??
            ((origin, candidate) => HasClearPathOnTargetBand(origin, candidate, floorIndex, targetBand));

        bool found = TryResolveMinimumFreePosition(
            receptorCenter,
            occupied,
            out resolvedPosition,
            clearanceRadius,
            walkability,
            reachability);

        if (!found)
        {
            string receptorLabel = !string.IsNullOrEmpty(receptorContext)
                ? receptorContext
                : (logContext != null ? logContext.name : "UnknownReceptor");
            Debug.LogError(
                $"[{nameof(ReceptorLandingResolver)}] No valid reachable landing position found for receptor '{receptorLabel}' at {receptorCenter} (Floor {floorIndex}, Band {targetBand}). Falling back to receptor center; verify receptor placement against walls.",
                logContext);
        }

        return found;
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
        System.Func<Vector2, bool> isWalkablePredicate = null,
        System.Func<Vector2, Vector2, bool> hasClearPathPredicate = null,
        string receptorContext = null,
        Object logContext = null)
    {
        TryResolveLandingPosition(
            receptorCenter,
            floorIndex,
            targetBand,
            registry,
            selfId,
            out Vector2 resolvedPosition,
            clearanceRadius,
            isWalkablePredicate,
            hasClearPathPredicate,
            receptorContext,
            logContext);
        return resolvedPosition;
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
