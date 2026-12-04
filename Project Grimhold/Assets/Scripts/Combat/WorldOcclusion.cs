using UnityEngine;

/// <summary>
/// Walls, closed doors, railings and pillars live on the WorldCollision layer. Nothing that deals damage or
/// applies an effect may reach a target through them: melee, ability areas, explosions, traps and orb contacts
/// test the line from their source to the target, and thrown objects stop at the first obstacle they cross.
/// </summary>
public static class WorldOcclusion
{
    private const int WorldCollisionLayer = 6;

    /// <summary>Backoff from the obstacle so a clamped landing stays on the near side of it.</summary>
    private const float LandingBackoff = 0.15f;

    public const int Mask = 1 << WorldCollisionLayer;

    private static readonly RaycastHit2D[] s_lineHits = new RaycastHit2D[16];
    private static readonly ContactFilter2D s_worldFilter = new ContactFilter2D
    {
        useLayerMask = true,
        layerMask = Mask,
        useTriggers = false
    };

    /// <summary>True when a wall or closed door crosses the segment between two points.</summary>
    public static bool IsBlocked(Vector2 from, Vector2 to) =>
        (to - from).sqrMagnitude > 0f && Physics2D.Linecast(from, to, Mask).collider != null;

    /// <summary>
    /// True when a wall or closed door on (<paramref name="floorIndex"/>, <paramref name="band"/>)
    /// (or spanning all bands) crosses the segment between two points (Doc 24 §2, §6).
    /// </summary>
    public static bool IsBlocked(Vector2 from, Vector2 to, byte floorIndex, ElevationBand band) =>
        IsBlocked(from, to, floorIndex, band, Mask);

    /// <summary>
    /// True when a collider matching <paramref name="obstacleMask"/> on (<paramref name="floorIndex"/>, <paramref name="band"/>)
    /// (or spanning all bands) crosses the segment between two points (Doc 24 §2, §6).
    /// </summary>
    public static bool IsBlocked(Vector2 from, Vector2 to, byte floorIndex, ElevationBand band, LayerMask obstacleMask)
    {
        if ((to - from).sqrMagnitude <= 0f || obstacleMask.value == 0) return false;
        var filter = new ContactFilter2D
        {
            useLayerMask = true,
            layerMask = obstacleMask,
            useTriggers = false
        };
        int hitCount = Physics2D.Linecast(from, to, filter, s_lineHits);
        ElevationColliderRegistry registry = ElevationColliderRegistry.Active;
        for (int i = 0; i < hitCount; i++)
        {
            Collider2D col = s_lineHits[i].collider;
            if (col == null) continue;
            ElevationSurfaceInfo surface = registry.ResolveOrDefault(col);
            if (ElevationCollisionRules.ShouldCollideWithSurface(floorIndex, band, in surface))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Returns <paramref name="to"/> when the way is clear, otherwise a point just before the first wall or
    /// closed door on the segment, so a thrown object lands against it instead of passing through.
    /// </summary>
    public static Vector2 ClampToFirstObstacle(Vector2 from, Vector2 to)
    {
        Vector2 delta = to - from;
        float distance = delta.magnitude;
        if (distance <= 0f) return to;

        RaycastHit2D hit = Physics2D.Linecast(from, to, Mask);
        if (hit.collider == null) return to;

        Vector2 direction = delta / distance;
        return from + direction * Mathf.Max(0f, hit.distance - LandingBackoff);
    }

    /// <summary>
    /// Elevation-aware variant of <see cref="ClampToFirstObstacle(Vector2, Vector2)"/> that ignores
    /// walls belonging exclusively to other cotas.
    /// </summary>
    public static Vector2 ClampToFirstObstacle(Vector2 from, Vector2 to, byte floorIndex, ElevationBand band)
    {
        Vector2 delta = to - from;
        float distance = delta.magnitude;
        if (distance <= 0f) return to;

        int hitCount = Physics2D.Linecast(from, to, s_worldFilter, s_lineHits);
        ElevationColliderRegistry registry = ElevationColliderRegistry.Active;
        float closestDistance = float.PositiveInfinity;
        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit2D hit = s_lineHits[i];
            if (hit.collider == null || hit.distance >= closestDistance) continue;
            ElevationSurfaceInfo surface = registry.ResolveOrDefault(hit.collider);
            if (ElevationCollisionRules.ShouldCollideWithSurface(floorIndex, band, in surface))
            {
                closestDistance = hit.distance;
            }
        }

        if (float.IsPositiveInfinity(closestDistance)) return to;
        Vector2 direction = delta / distance;
        return from + direction * Mathf.Max(0f, closestDistance - LandingBackoff);
    }
}
