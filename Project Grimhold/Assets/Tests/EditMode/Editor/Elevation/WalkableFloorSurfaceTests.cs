using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>Declared walkable floor (TASK-400): what a surface covers, and which floors each dungeon scene declares.</summary>
public sealed class WalkableFloorSurfaceTests
{
    private readonly List<Object> _created = new();

    [TearDown]
    public void TearDown()
    {
        foreach (Object item in _created) if (item != null) Object.DestroyImmediate(item);
        _created.Clear();
    }

    [Test]
    public void Rectangle_CoversItsInteriorOnly()
    {
        WalkableFloorSurface surface = CreateSurface();
        surface.transform.position = new Vector3(10f, 0f, 0f);
        surface.ConfigureRectangle(new Vector2(4f, 2f), 0, ElevationBand.Base, ElevationBand.Base);

        Assert.That(surface.Covers(0, ElevationBand.Base, new Vector2(11.9f, 0.9f)), Is.True);
        Assert.That(surface.Covers(0, ElevationBand.Base, new Vector2(12.1f, 0f)), Is.False);
        Assert.That(surface.Covers(0, ElevationBand.Base, Vector2.zero), Is.False);
    }

    [Test]
    public void RectangleOffset_MovesTheCoveredArea()
    {
        WalkableFloorSurface surface = CreateSurface();
        surface.ConfigureRectangle(new Vector2(2f, 3f), 0, ElevationBand.Base, ElevationBand.Base, new Vector2(0f, 1.5f));

        Assert.That(surface.Covers(0, ElevationBand.Base, new Vector2(0.9f, 2.9f)), Is.True);
        Assert.That(surface.Covers(0, ElevationBand.Base, new Vector2(0f, -0.1f)), Is.False);
    }

    [Test]
    public void Tilemap_CoversPaintedCellsOnly()
    {
        var grid = Track(new GameObject("Grid", typeof(Grid)));
        var tilemap = new GameObject("Floor", typeof(Tilemap)).GetComponent<Tilemap>();
        tilemap.transform.SetParent(grid.transform, false);
        tilemap.SetTile(new Vector3Int(2, 0, 0), Track(ScriptableObject.CreateInstance<Tile>()));
        var surface = tilemap.gameObject.AddComponent<WalkableFloorSurface>();
        surface.Configure(tilemap, 0, ElevationBand.Base, ElevationBand.Base);

        Assert.That(surface.Covers(0, ElevationBand.Base, new Vector2(2.5f, 0.5f)), Is.True);
        Assert.That(surface.Covers(0, ElevationBand.Base, new Vector2(1.5f, 0.5f)), Is.False);
    }

    [Test]
    public void Surface_CoversOnlyItsFloorAndBands()
    {
        WalkableFloorSurface surface = CreateSurface();
        surface.ConfigureRectangle(Vector2.one * 4f, 1, ElevationBand.Lower, ElevationBand.Base);

        Assert.That(surface.Covers(1, ElevationBand.Lower, Vector2.zero), Is.True);
        Assert.That(surface.Covers(1, ElevationBand.Base, Vector2.zero), Is.True);
        Assert.That(surface.Covers(1, ElevationBand.Upper, Vector2.zero), Is.False);
        Assert.That(surface.Covers(0, ElevationBand.Base, Vector2.zero), Is.False);
    }

    private static IEnumerable<TestCaseData> SceneFloors()
    {
        const string upper = "Upper", lower = "Lower", ground = "Base";
        yield return new TestCaseData("Assets/Scenes/CatacombsMap.unity",
            new[] { $"Floor:{ground}-{ground}", $"Access:{ground}-{ground}" }).SetName("Scene_DeclaresItsWalkableFloors(CatacombsMap)");
        yield return new TestCaseData("Assets/Scenes/CatacombsElevationTest.unity",
            new[]
            {
                $"Floor_Z-1_Lower:{lower}-{lower}", $"Floor_Z0_Open:{ground}-{ground}", $"Floor_Z0_Over_Z-1:{ground}-{ground}",
                $"Floor_Z+1_Upper:{upper}-{upper}", $"Access_Stairs:{lower}-{upper}"
            }).SetName("Scene_DeclaresItsWalkableFloors(CatacombsElevationTest)");
        yield return new TestCaseData("Assets/Scenes/Gameplay.unity",
            new[] { $"Floor:{ground}-{ground}" }).SetName("Scene_DeclaresItsWalkableFloors(Gameplay)");
        yield return new TestCaseData("Assets/Scenes/Graybox.unity",
            new[] { $"Floor:{ground}-{ground}" }).SetName("Scene_DeclaresItsWalkableFloors(Graybox)");
        yield return new TestCaseData("Assets/Scenes/AbilitySandbox.unity",
            new[] { $"Floor:{ground}-{ground}" }).SetName("Scene_DeclaresItsWalkableFloors(AbilitySandbox)");
    }

    [TestCaseSource(nameof(SceneFloors))]
    public void Scene_DeclaresItsWalkableFloors(string scenePath, string[] expected)
    {
        var scene = EditorSceneManager.OpenPreviewScene(scenePath);
        try
        {
            WalkableFloorSurface[] surfaces = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<WalkableFloorSurface>(true))
                .Where(surface => surface.gameObject.activeInHierarchy &&
                    surface.GetComponentInParent<NetworkDoor>() == null).ToArray();
            Assert.That(surfaces.Select(s => $"{s.name}:{s.LowestBand}-{s.HighestBand}"), Is.EquivalentTo(expected));
            foreach (WalkableFloorSurface surface in surfaces)
            {
                Assert.That(surface.FloorIndex, Is.Zero, surface.name);
                if (!surface.TryGetComponent(out Tilemap own))
                {
                    Assert.That(surface.Covers(0, surface.LowestBand, surface.transform.position), Is.True, surface.name);
                    continue;
                }

                Assert.That(surface.Tilemap, Is.SameAs(own), $"{surface.name} declares its own tiles.");
                Vector3Int painted = default;
                foreach (Vector3Int cell in own.cellBounds.allPositionsWithin)
                    if (own.HasTile(cell)) { painted = cell; break; }
                Assert.That(surface.Covers(0, surface.LowestBand, own.GetCellCenterWorld(painted)), Is.True, surface.name);
            }
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    /// <summary>Several doorways of the map have no floor tile, so an open one must bring its own ground.</summary>
    [Test]
    public void CatacombsMap_EveryDoorwayIsWalkable()
    {
        var scene = EditorSceneManager.OpenPreviewScene("Assets/Scenes/CatacombsMap.unity");
        try
        {
            WalkableFloorSurface[] surfaces = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<WalkableFloorSurface>()).ToArray();
            NetworkDoor[] doors = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<NetworkDoor>()).ToArray();
            Assert.That(doors, Is.Not.Empty);
            foreach (NetworkDoor door in doors)
            {
                for (float y = 0.5f; y < 3f; y++)
                {
                    Vector2 left = (Vector2)door.transform.position + new Vector2(-0.5f, y);
                    Assert.That(surfaces.Any(s => s.Covers(0, ElevationBand.Base, left)), Is.True, $"Doorway cell at {left}");
                    Assert.That(surfaces.Any(s => s.Covers(0, ElevationBand.Base, left + Vector2.right)), Is.True,
                        $"Doorway cell at {left + Vector2.right}");
                }
            }
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    private WalkableFloorSurface CreateSurface() => Track(new GameObject("Floor")).AddComponent<WalkableFloorSurface>();

    private T Track<T>(T item) where T : Object
    {
        _created.Add(item);
        return item;
    }
}
