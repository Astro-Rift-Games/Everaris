using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;
using Assert = NUnit.Framework.Assert;

public sealed class GameplayCameraSceneCompositionTests
{
    private const string ConfigPath = "Assets/Scriptable Objects/GameplayCameraConfig.asset";
    private const string PrefabPath = "Assets/Prefabs/Gameplay Camera.prefab";
    private const string QualitySettingsPath = "ProjectSettings/QualitySettings.asset";
    private const int ReferencePpu = 16;
    private const int ReferenceWidth = 640;
    private const int ReferenceHeight = 360;
    private const float ReferenceOrthographicSize = 11.25f;
    private const float Tolerance = 0.01f;

    // Scenes are inspected through isolated preview scenes and never saved, so the
    // dirty state of scenes left open by other tests does not affect these checks.
    private Scene _scene;

    [TearDown]
    public void CloseWithoutSaving()
    {
        if (_scene.IsValid())
        {
            EditorSceneManager.ClosePreviewScene(_scene);
        }
    }

    [TestCase("Assets/Scenes/Lobby-Town.unity")]
    [TestCase("Assets/Scenes/CatacombsMap.unity")]
    public void MappedScene_WiresCameraConfigCursorInputAndEnclosingBounds(string scenePath)
    {
        _scene = EditorSceneManager.OpenPreviewScene(scenePath);

        LocalCameraController controller = One<LocalCameraController>();
        var serialized = new SerializedObject(controller);

        Assert.That(serialized.FindProperty("_config").objectReferenceValue,
            Is.SameAs(AssetDatabase.LoadAssetAtPath<GameplayCameraConfig>(ConfigPath)));
        Assert.That(serialized.FindProperty("_cursorInput").objectReferenceValue, Is.SameAs(One<PlayerInputReader>()));
        AssertPixelPerfectCamera(controller.gameObject);

        var mapBounds = serialized.FindProperty("_mapBounds").objectReferenceValue as CameraMapBounds;
        Assert.That(mapBounds, Is.Not.Null, "LocalCameraController._mapBounds must be assigned.");
        Assert.That(One<CameraMapBounds>(), Is.SameAs(mapBounds));

        Bounds tilemapUnion = TilemapWorldUnion();
        Rect bounds = mapBounds.WorldBounds;
        Assert.That(bounds.xMin, Is.LessThanOrEqualTo(tilemapUnion.min.x + Tolerance), "min x");
        Assert.That(bounds.yMin, Is.LessThanOrEqualTo(tilemapUnion.min.y + Tolerance), "min y");
        Assert.That(bounds.xMax, Is.GreaterThanOrEqualTo(tilemapUnion.max.x - Tolerance), "max x");
        Assert.That(bounds.yMax, Is.GreaterThanOrEqualTo(tilemapUnion.max.y - Tolerance), "max y");
    }

    [TestCase("Assets/Scenes/Gameplay.unity")]
    [TestCase("Assets/Scenes/AbilitySandbox.unity")]
    public void UnboundedScene_WiresCameraConfigAndCursorInput(string scenePath)
    {
        _scene = EditorSceneManager.OpenPreviewScene(scenePath);

        LocalCameraController controller = One<LocalCameraController>();
        var serialized = new SerializedObject(controller);

        Assert.That(serialized.FindProperty("_config").objectReferenceValue,
            Is.SameAs(AssetDatabase.LoadAssetAtPath<GameplayCameraConfig>(ConfigPath)));
        Assert.That(serialized.FindProperty("_cursorInput").objectReferenceValue, Is.SameAs(One<PlayerInputReader>()));
        AssertPixelPerfectCamera(controller.gameObject);
    }

    [Test]
    public void GameplayCameraPrefab_HasPixelPerfectCameraConfiguredFor640x360At16Ppu()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        Assert.That(prefab, Is.Not.Null, "Gameplay Camera.prefab must exist.");

        AssertPixelPerfectCamera(prefab);

        Camera cam = prefab.GetComponent<Camera>();
        Assert.That(cam.orthographicSize, Is.EqualTo(ReferenceOrthographicSize).Within(0.0001f));
    }

    [Test]
    public void GameplayCameraConfig_MatchesReferenceOrthographicSize()
    {
        GameplayCameraConfig config = AssetDatabase.LoadAssetAtPath<GameplayCameraConfig>(ConfigPath);
        Assert.That(config, Is.Not.Null, "GameplayCameraConfig.asset must exist.");
        Assert.That(config.OrthographicSize, Is.EqualTo(ReferenceOrthographicSize).Within(0.0001f));
    }

    [Test]
    public void QualitySettings_DisablesAntiAliasingAndAnisotropicFilteringAcrossAllLevels()
    {
        Object[] assets = AssetDatabase.LoadAllAssetsAtPath(QualitySettingsPath);
        Assert.That(assets, Is.Not.Empty, "QualitySettings.asset must load.");

        var serialized = new SerializedObject(assets[0]);
        SerializedProperty levels = serialized.FindProperty("m_QualitySettings");
        Assert.That(levels, Is.Not.Null);
        Assert.That(levels.arraySize, Is.GreaterThan(0));

        for (int i = 0; i < levels.arraySize; i++)
        {
            SerializedProperty level = levels.GetArrayElementAtIndex(i);
            string levelName = level.FindPropertyRelative("name").stringValue;
            int antiAliasing = level.FindPropertyRelative("antiAliasing").intValue;
            int anisotropic = level.FindPropertyRelative("anisotropicTextures").intValue;

            Assert.That(antiAliasing, Is.EqualTo(0), $"Quality level '{levelName}' must disable antiAliasing.");
            Assert.That(anisotropic, Is.EqualTo(0), $"Quality level '{levelName}' must disable anisotropicTextures.");
        }
    }

    private static void AssertPixelPerfectCamera(GameObject cameraObject)
    {
        Camera cam = cameraObject.GetComponent<Camera>();
        Assert.That(cam, Is.Not.Null, "Camera component is required.");
        Assert.That(cam.orthographic, Is.True, "Camera must be orthographic.");
        Assert.That(cam.allowHDR, Is.False, "Camera.allowHDR must be disabled for pixel-perfect rendering.");
        Assert.That(cam.allowMSAA, Is.False, "Camera.allowMSAA must be disabled for pixel-perfect rendering.");
        Assert.That(cam.allowDynamicResolution, Is.False, "Camera.allowDynamicResolution must be disabled.");

        PixelPerfectCamera pp = cameraObject.GetComponent<PixelPerfectCamera>();
        Assert.That(pp, Is.Not.Null, "PixelPerfectCamera component is required.");
        Assert.That(pp.assetsPPU, Is.EqualTo(ReferencePpu));
        Assert.That(pp.refResolutionX, Is.EqualTo(ReferenceWidth));
        Assert.That(pp.refResolutionY, Is.EqualTo(ReferenceHeight));
        Assert.That(pp.gridSnapping, Is.EqualTo(PixelPerfectCamera.GridSnapping.None));
        Assert.That(pp.cropFrame, Is.EqualTo(PixelPerfectCamera.CropFrame.Windowbox));
    }

    private Bounds TilemapWorldUnion()
    {
        bool hasBounds = false;
        Bounds union = default;

        foreach (Tilemap tilemap in All<Tilemap>())
        {
            tilemap.CompressBounds();
            Bounds local = tilemap.localBounds;
            if (local.size == Vector3.zero)
            {
                continue;
            }

            foreach (float x in new[] { local.min.x, local.max.x })
            {
                foreach (float y in new[] { local.min.y, local.max.y })
                {
                    Vector3 world = tilemap.transform.TransformPoint(new Vector3(x, y, 0f));
                    if (!hasBounds)
                    {
                        union = new Bounds(world, Vector3.zero);
                        hasBounds = true;
                    }
                    else
                    {
                        union.Encapsulate(world);
                    }
                }
            }
        }

        Assert.That(hasBounds, Is.True, "Scene has no populated tilemaps.");
        return union;
    }

    private T One<T>() where T : Component
    {
        T[] found = All<T>();
        Assert.That(found, Has.Length.EqualTo(1), "Expected exactly one " + typeof(T).Name + ".");
        return found[0];
    }

    private T[] All<T>() where T : Component
    {
        return _scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<T>(true)).ToArray();
    }
}
