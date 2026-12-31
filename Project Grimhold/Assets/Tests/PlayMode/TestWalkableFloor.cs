#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using UnityEngine;

/// <summary>Declares walkable ground for PlayMode fixtures that run in an empty scene.</summary>
internal static class TestWalkableFloor
{
    public static GameObject Create(Vector2 position, Vector2 size, ElevationBand lowest = ElevationBand.Base,
        ElevationBand highest = ElevationBand.Base)
    {
        var floor = new GameObject("TestWalkableFloor");
        floor.transform.position = position;
        floor.AddComponent<WalkableFloorSurface>().ConfigureRectangle(size, 0, lowest, highest);
        return floor;
    }
}
#endif
