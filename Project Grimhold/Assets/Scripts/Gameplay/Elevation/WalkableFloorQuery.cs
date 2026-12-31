using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Answers whether there is ground to stand something on: a declared <see cref="WalkableFloorSurface"/> on the floor
/// and band, without an open breakable floor or an open drop edge there. It does not look at walls or obstacles;
/// those have colliders and are checked by the caller.
/// </summary>
public static class WalkableFloorQuery
{
    /// <summary>True when the scene declares at least one floor; without any, nothing is walkable.</summary>
    public static bool HasDeclaredFloor => WalkableFloorSurface.Active.Count > 0;

    /// <summary>True when the center and the four extremes of a round footprint are on walkable ground.</summary>
    public static bool IsFootprintWalkable(byte floorIndex, ElevationBand band, Vector2 center, float radius) =>
        IsWalkable(floorIndex, band, center) &&
        IsWalkable(floorIndex, band, center + new Vector2(radius, 0f)) &&
        IsWalkable(floorIndex, band, center - new Vector2(radius, 0f)) &&
        IsWalkable(floorIndex, band, center + new Vector2(0f, radius)) &&
        IsWalkable(floorIndex, band, center - new Vector2(0f, radius));

    public static bool IsWalkable(byte floorIndex, ElevationBand band, Vector2 worldPosition) =>
        IsCoveredByFloor(floorIndex, band, worldPosition) && !IsInsideOpening(floorIndex, band, worldPosition);

    private static bool IsCoveredByFloor(byte floorIndex, ElevationBand band, Vector2 worldPosition)
    {
        IReadOnlyList<WalkableFloorSurface> surfaces = WalkableFloorSurface.Active;
        for (int i = 0; i < surfaces.Count; i++)
        {
            if (surfaces[i] != null && surfaces[i].Covers(floorIndex, band, worldPosition)) return true;
        }

        return false;
    }

    private static bool IsInsideOpening(byte floorIndex, ElevationBand band, Vector2 worldPosition)
    {
        IReadOnlyList<NetworkBreakableFloor> floors = NetworkBreakableFloor.Active;
        for (int i = 0; i < floors.Count; i++)
        {
            NetworkBreakableFloor floor = floors[i];
            if (floor != null && floor.FloorIndex == floorIndex && floor.UpperBand == band && floor.IsOpenAperture &&
                floor.ContainsPoint(worldPosition)) return true;
        }

        IReadOnlyList<ElevationDropEdgeZone> edges = ElevationDropEdgeZone.Active;
        for (int i = 0; i < edges.Count; i++)
        {
            ElevationDropEdgeZone edge = edges[i];
            if (edge != null && edge.FloorIndex == floorIndex && edge.SourceBand == band &&
                edge.ContainsPoint(worldPosition)) return true;
        }

        return false;
    }
}
