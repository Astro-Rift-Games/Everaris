using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// O(1) lookup table mapping static world <see cref="Collider2D"/> instances to their
/// <see cref="ElevationSurfaceInfo"/>. Avoids per-tick GetComponent calls in movement,
/// projectile, visibility and pathfinding queries.
/// </summary>
public sealed class ElevationColliderRegistry
{
    private readonly Dictionary<Collider2D, ElevationSurfaceInfo> _surfaces = new Dictionary<Collider2D, ElevationSurfaceInfo>();

    /// <summary>
    /// Scene-active registry populated by <see cref="ElevationSurfaceCollider"/> OnEnable/OnDisable.
    /// Cleared automatically when colliders disable or destroy; tests may also create isolated instances.
    /// </summary>
    public static ElevationColliderRegistry Active { get; } = new ElevationColliderRegistry();

    public int RegisteredCount => _surfaces.Count;

    public void Register(Collider2D collider, in ElevationSurfaceInfo info)
    {
        if (collider == null)
        {
            return;
        }

        _surfaces[collider] = info;
    }

    public void Unregister(Collider2D collider)
    {
        if (collider != null)
        {
            _surfaces.Remove(collider);
        }
    }

    public ElevationSurfaceInfo ResolveOrDefault(Collider2D collider)
    {
        if (collider != null && _surfaces.TryGetValue(collider, out ElevationSurfaceInfo info))
        {
            return info;
        }

        return ElevationSurfaceInfo.DefaultBase;
    }

    public bool TryGetInfo(Collider2D collider, out ElevationSurfaceInfo info)
    {
        if (collider != null && _surfaces.TryGetValue(collider, out info))
        {
            return true;
        }

        info = ElevationSurfaceInfo.DefaultBase;
        return false;
    }

    public void Clear()
    {
        _surfaces.Clear();
    }
}
