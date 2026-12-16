#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using Fusion;
using ProjectGrimhold.Gameplay.Visibility;
using Spawning;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;

/// <summary>
/// Builds Assets/Scenes/CatacombsElevationTest.unity as an expansive 88x72 QA Gun-Range
/// using the real Catacombs tileset, 3-level verticality (Z-1, Z0, Z+1), breakable floors,
/// dynamic occlusion sectors, interactable QA buttons, Training Dummies, Traps, Collapse Rifts,
/// Doors, Socket Altar, Extraction Sanctuary, and showcases for all loot & enemy choreographies.
/// </summary>
public static class GunRangeSceneBuilder
{
    public const string ScenePath = "Assets/Scenes/CatacombsElevationTest.unity";
    public const string SceneName = "CatacombsElevationTest";

    private const string CatacombsTileDir = "Assets/Art/Tilesets/Catacombs/Catacombs/";
    private const string SpriteLitMatPath = "Packages/com.unity.render-pipelines.universal/Runtime/Materials/Sprite-Lit-Default.mat";
    private const string SquareSpritePath = "Assets/Art/Elevation/ElevationTileSquare.png";
    private const string LabelFontPath = "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset";

    private const string ElevationConfigPath = "Assets/Scriptable Objects/Elevation/DefaultElevationConfig.asset";
    private const string LootCatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
    private const string AbilityCatalogPath = "Assets/Scriptable Objects/Abilities/Catalogs/AbilityDefinitionCatalog.asset";
    private const string RiftConfigPath = "Assets/Scriptable Objects/DefaultCollapseRiftConfig.asset";

    private const string BreakableFloorPrefabPath = "Assets/Prefabs/Elevation/BreakableFloor.prefab";
    private const string LootPickupPrefabPath = "Assets/Prefabs/LootPickup.prefab";
    private const string BreakableObjectPrefabPath = "Assets/Prefabs/BreakableObject.prefab";
    private const string JarBreakablePrefabPath = "Assets/Prefabs/JarBreakable.prefab";
    private const string LootContainerPrefabPath = "Assets/Prefabs/LootContainer.prefab";
    private const string LockedChestPrefabPath = "Assets/Prefabs/LockedChest.prefab";
    private const string CoffinContainerPrefabPath = "Assets/Prefabs/CoffinLootContainer.prefab";
    private const string TrainingDummyPrefabPath = "Assets/Prefabs/Sandbox/TrainingDummy.prefab";
    private const string BlueSlimePrefabPath = "Assets/Prefabs/Enemies/Slimes/BlueSlime.prefab";
    private const string GreenSlimePrefabPath = "Assets/Prefabs/Enemies/Slimes/GreenSlime.prefab";
    private const string RedSlimePrefabPath = "Assets/Prefabs/Enemies/Slimes/RedSlime.prefab";
    private const string SkeletonRangedPrefabPath = "Assets/Prefabs/Enemies/NetworkEnemyRanged.prefab";
    private const string SpecterPrefabPath = "Assets/Prefabs/Enemies/NetworkEnemySpecter.prefab";
    private const string MeleeBasePrefabPath = "Assets/Prefabs/Enemies/NetworkEnemy.prefab";

    [MenuItem("Grimhold/Gun Range/Rebuild CatacombsElevationTest (Gun Range)")]
    public static void BuildGunRangeScene()
    {
        // Load canonical Raid reference asset paths read-only from Gameplay.unity BEFORE NewScene.
        // Using Gameplay.unity (not CatacombsMap.unity) preserves SocketAltarSpawnAssetTests contracts
        // on NetworkSpawnManager & NetworkSpawnSceneConfiguration.
        Scene refScene = EditorSceneManager.OpenPreviewScene("Assets/Scenes/Gameplay.unity");
        string pathConfigPath = null;
        string fogSettingsPath = null;
        string fogMaskMatPath = null;
        string fogQuadMatPath = null;
        string spawnManagerJson = null;

        try
        {
            foreach (GameObject go in refScene.GetRootGameObjects())
            {
                var pg = go.GetComponentInChildren<PathfindingGrid>(true);
                if (pg != null && string.IsNullOrEmpty(pathConfigPath))
                {
                    var obj = new SerializedObject(pg).FindProperty("_config").objectReferenceValue;
                    if (obj != null) pathConfigPath = AssetDatabase.GetAssetPath(obj);
                }

                var fog = go.GetComponentInChildren<VisionFogPresenter>(true);
                if (fog != null && string.IsNullOrEmpty(fogSettingsPath))
                {
                    var soFog = new SerializedObject(fog);
                    var fsObj = soFog.FindProperty("_settings").objectReferenceValue;
                    var fmObj = soFog.FindProperty("_maskMaterial").objectReferenceValue;
                    if (fsObj != null) fogSettingsPath = AssetDatabase.GetAssetPath(fsObj);
                    if (fmObj != null) fogMaskMatPath = AssetDatabase.GetAssetPath(fmObj);
                    var mr = fog.GetComponent<MeshRenderer>();
                    if (mr != null && mr.sharedMaterial != null) fogQuadMatPath = AssetDatabase.GetAssetPath(mr.sharedMaterial);
                }

                var sm = go.GetComponentInChildren<NetworkSpawnManager>(true);
                if (sm != null && spawnManagerJson == null)
                {
                    spawnManagerJson = EditorJsonUtility.ToJson(sm);
                }
            }
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(refScene);
        }

        // Create scene first so NewScene(Single) does not unload ScriptableObjects loaded afterward.
        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        ElevationConfig elevationConfig = AssetDatabase.LoadAssetAtPath<ElevationConfig>(ElevationConfigPath);
        LootDefinitionCatalog lootCatalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(LootCatalogPath);
        AbilityDefinitionCatalog abilityCatalog = AssetDatabase.LoadAssetAtPath<AbilityDefinitionCatalog>(AbilityCatalogPath);
        CollapseRiftConfig riftConfig = AssetDatabase.LoadAssetAtPath<CollapseRiftConfig>(RiftConfigPath);
        TMP_FontAsset labelFont = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(LabelFontPath);
        Sprite buttonSprite = AssetDatabase.LoadAssetAtPath<Sprite>(SquareSpritePath);
        GameObject breakableFloorPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(BreakableFloorPrefabPath);

        PathfindingGridConfig pathConfig = !string.IsNullOrEmpty(pathConfigPath) ? AssetDatabase.LoadAssetAtPath<PathfindingGridConfig>(pathConfigPath) : null;
        VisionFogSettings fogSettings = !string.IsNullOrEmpty(fogSettingsPath) ? AssetDatabase.LoadAssetAtPath<VisionFogSettings>(fogSettingsPath) : null;
        Material fogMaskMat = !string.IsNullOrEmpty(fogMaskMatPath) ? AssetDatabase.LoadAssetAtPath<Material>(fogMaskMatPath) : null;
        Material fogQuadMat = !string.IsNullOrEmpty(fogQuadMatPath) ? AssetDatabase.LoadAssetAtPath<Material>(fogQuadMatPath) : null;

        // Real Catacombs tileset assets
        Material spriteLitMat = AssetDatabase.LoadAssetAtPath<Material>(SpriteLitMatPath);
        TileBase floorBase = LoadCatacombsTile("Catacombs-FloorVariantsTileset_6.asset");
        TileBase[] floorVariants =
        {
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_2.asset"),
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_39.asset"),
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_41.asset"),
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_44.asset"),
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_46.asset"),
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_48.asset"),
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_50.asset")
        };

        TileBase wallRowTop = LoadCatacombsTile("Catacombs-Atlas_712.asset");
        TileBase wallRowUpperMid = LoadCatacombsTile("Catacombs-Atlas_734.asset");
        TileBase wallRowLowerMid = LoadCatacombsTile("Catacombs-Atlas_756.asset");
        TileBase wallRowBottom = LoadCatacombsTile("Catacombs-Atlas_773.asset");
        TileBase wallSolidFill = LoadCatacombsTile("Catacombs-Atlas_1206.asset");

        TileBase[,] stairTiles =
        {
            { LoadCatacombsTile("Catacombs-Atlas_1470.asset"), LoadCatacombsTile("Catacombs-Atlas_1471.asset"), LoadCatacombsTile("Catacombs-Atlas_1471.asset"), LoadCatacombsTile("Catacombs-Atlas_1472.asset") },
            { LoadCatacombsTile("Catacombs-Atlas_1454.asset"), LoadCatacombsTile("Catacombs-Atlas_1455.asset"), LoadCatacombsTile("Catacombs-Atlas_1455.asset"), LoadCatacombsTile("Catacombs-Atlas_1456.asset") },
            { LoadCatacombsTile("Catacombs-Atlas_1434.asset"), LoadCatacombsTile("Catacombs-Atlas_1435.asset"), LoadCatacombsTile("Catacombs-Atlas_1435.asset"), LoadCatacombsTile("Catacombs-Atlas_1436.asset") },
            { LoadCatacombsTile("Catacombs-Atlas_1410.asset"), LoadCatacombsTile("Catacombs-Atlas_1411.asset"), LoadCatacombsTile("Catacombs-Atlas_1411.asset"), LoadCatacombsTile("Catacombs-Atlas_1412.asset") },
            { LoadCatacombsTile("Catacombs-Atlas_1382.asset"), LoadCatacombsTile("Catacombs-Atlas_1383.asset"), LoadCatacombsTile("Catacombs-Atlas_1383.asset"), LoadCatacombsTile("Catacombs-Atlas_1384.asset") }
        };

        TileBase[] stairLeftEdge =
        {
            LoadCatacombsTile("Catacombs-Atlas_1469.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1453.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1433.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1409.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1381.asset")
        };
        TileBase[] stairRightEdge =
        {
            LoadCatacombsTile("Catacombs-Atlas_1473.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1457.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1437.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1413.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1385.asset")
        };

        if (floorBase == null || wallRowBottom == null || wallSolidFill == null || stairTiles[0, 0] == null)
        {
            throw new InvalidOperationException("[GunRangeBuilder] Missing Catacombs Tile assets under " + CatacombsTileDir);
        }

        // 1. Core Audio / Camera / Input / Visibility / Light / EventSystem
        InstantiatePrefabIfExists("Assets/Prefabs/Audio/AudioManager.prefab");
        InstantiatePrefabIfExists("Assets/Prefabs/Audio/WwiseGlobal.prefab");
        GameObject musicGo = InstantiatePrefabIfExists("Assets/Prefabs/Audio/SceneMusic.prefab");
        SceneMusicPresenter musicPresenter = musicGo != null ? musicGo.GetComponent<SceneMusicPresenter>() : null;
        if (musicPresenter != null)
        {
            var soMusic = new SerializedObject(musicPresenter);
            soMusic.FindProperty("_trackKey").stringValue = AudioKeys.Raid;
            soMusic.ApplyModifiedPropertiesWithoutUndo();
        }

        GameObject camGo = InstantiatePrefabIfExists("Assets/Prefabs/Gameplay Camera.prefab");
        Camera mainCam = camGo != null ? camGo.GetComponentInChildren<Camera>(true) : null;
        if (mainCam != null)
        {
            mainCam.tag = "MainCamera";
            camGo.transform.position = new Vector3(0f, 0f, -10f);
        }

        var eventSystemGo = new GameObject("EventSystem");
        eventSystemGo.AddComponent<EventSystem>();
        eventSystemGo.AddComponent<InputSystemUIInputModule>();

        var inputGo = new GameObject("PlayerInput");
        var inputReader = inputGo.AddComponent<PlayerInputReader>();
        var soReader = new SerializedObject(inputReader);
        if (mainCam != null) soReader.FindProperty("_worldCamera").objectReferenceValue = mainCam;
        soReader.ApplyModifiedPropertiesWithoutUndo();
        var fusionInput = inputGo.AddComponent<FusionInputProvider>();
        var soFusionInput = new SerializedObject(fusionInput);
        soFusionInput.FindProperty("_inputReader").objectReferenceValue = inputReader;
        soFusionInput.ApplyModifiedPropertiesWithoutUndo();

        var visGo = new GameObject("VisibilitySystems");
        var visSys = visGo.AddComponent<EntityVisibilitySystem>();
        var occCtrl = visGo.AddComponent<DynamicOcclusionController>();
        var soOcc = new SerializedObject(occCtrl);
        soOcc.FindProperty("_visibilitySystem").objectReferenceValue = visSys;
        soOcc.ApplyModifiedPropertiesWithoutUndo();

        if (fogSettings != null && fogMaskMat != null && fogQuadMat != null)
        {
            GameObject fogGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
            fogGo.name = "VisionFog";
            UnityEngine.Object.DestroyImmediate(fogGo.GetComponent<Collider>());
            var fogMr = fogGo.GetComponent<MeshRenderer>();
            fogMr.sharedMaterial = fogQuadMat;
            fogMr.sortingLayerName = "Fog";
            fogMr.sortingOrder = 0;
            var fogPres = fogGo.AddComponent<VisionFogPresenter>();
            var soFogPres = new SerializedObject(fogPres);
            soFogPres.FindProperty("_visibilitySystem").objectReferenceValue = visSys;
            soFogPres.FindProperty("_camera").objectReferenceValue = mainCam;
            soFogPres.FindProperty("_renderer").objectReferenceValue = fogMr;
            soFogPres.FindProperty("_settings").objectReferenceValue = fogSettings;
            soFogPres.FindProperty("_maskMaterial").objectReferenceValue = fogMaskMat;
            soFogPres.ApplyModifiedPropertiesWithoutUndo();
        }

        var lightGo = new GameObject("Global Light 2D");
        var globalLight = lightGo.AddComponent<Light2D>();
        globalLight.lightType = Light2D.LightType.Global;
        globalLight.intensity = 0.78f;

        // 2. Expansive 88x72 Catacombs Gun-Range Grid (x: -44..44, y: -36..36)
        int worldColLayer = LayerMask.NameToLayer("WorldCollision");
        int interactableLayer = LayerMask.NameToLayer("Interactable");
        var gridGo = new GameObject("Grid");
        gridGo.AddComponent<Grid>();
        var arenaRoot = new GameObject("ElevationSystems");

        // 2a. Outer Perimeter Walls (SpansAllBands)
        Tilemap outerWalls = CreateTilemap(gridGo.transform, "Walls_Outer_AllBands", "Walls", 2, worldColLayer, spriteLitMat, true, Color.white);
        outerWalls.gameObject.AddComponent<ElevationSurfaceCollider>().Configure(0, ElevationBand.Base, spansAllBands: true);
        PaintHorizontalStoneWall(outerWalls, -44, 44, 35, wallRowBottom, wallRowLowerMid, wallRowUpperMid, wallRowTop);
        PaintHorizontalStoneWall(outerWalls, -44, 44, -39, wallRowBottom, wallRowLowerMid, wallRowUpperMid, wallRowTop);
        PaintSolidRect(outerWalls, -45, -43, -39, 39, wallSolidFill);
        PaintSolidRect(outerWalls, 43, 45, -39, 39, wallSolidFill);

        // 2b. Z-1 Lower Crypt (SW Wing: x:-41..-18, y:-32..-16) directly underneath Floor_Z0_Over_Z-1
        Tilemap floorLower = CreateTilemap(gridGo.transform, "Floor_Z-1_Lower", "Floor", 0, 0, spriteLitMat, false, new Color(0.72f, 0.78f, 0.94f, 1f));
        PaintCatacombsFloorRect(floorLower, -41, -18, -32, -16, floorBase, floorVariants, 11);

        Tilemap wallsLower = CreateTilemap(gridGo.transform, "Walls_Z-1_Lower", "Walls", 0, worldColLayer, spriteLitMat, true, new Color(0.78f, 0.84f, 0.96f, 1f));
        wallsLower.gameObject.AddComponent<ElevationSurfaceCollider>().Configure(0, ElevationBand.Lower, spansAllBands: false);
        PaintSolidRect(wallsLower, -42, -42, -33, -15, wallSolidFill); // West crypt wall (Lower-only)
        PaintSolidRect(wallsLower, -17, -17, -33, -15, wallSolidFill); // East crypt wall (Lower-only)
        PaintSolidRect(wallsLower, -42, -17, -33, -33, wallRowTop);    // South crypt wall (Lower-only)
        PaintSolidRect(wallsLower, -41, -31, -16, -16, wallRowBottom); // North crypt wall West of stair
        PaintSolidRect(wallsLower, -26, -18, -16, -16, wallRowBottom); // North crypt wall East of stair

        // 2c. Z0 Open Floor covering entire Gun Range except stacked SW Lower Crypt
        Tilemap floorBaseOpen = CreateTilemap(gridGo.transform, "Floor_Z0_Open", "Floor", 10, 0, spriteLitMat, false, Color.white);
        // Full main block North of y=-17
        PaintCatacombsFloorRect(floorBaseOpen, -42, 42, -17, 34, floorBase, floorVariants, 23);
        // Keep Z0 open around SW Crypt (South & East of crypt) and carve out stair opening (-30..-27, -17..-13)
        PaintCatacombsFloorRect(floorBaseOpen, -42, 42, -34, -34, floorBase, floorVariants, 27);
        PaintCatacombsFloorRect(floorBaseOpen, -17, 42, -33, -18, floorBase, floorVariants, 29);
        PaintCatacombsFloorRect(floorBaseOpen, -42, -42, -33, -18, floorBase, floorVariants, 31);
        ClearRect(floorBaseOpen, -30, -27, -17, -13);

        // 2d. Z0 Floor OVER Z-1 (SW Crypt roof + Z0 floor: x:-41..-18, y:-33..-18)
        Tilemap floorBaseOverLower = CreateTilemap(gridGo.transform, "Floor_Z0_Over_Z-1", "Floor", 10, 0, spriteLitMat, false, Color.white);
        PaintCatacombsFloorRect(floorBaseOverLower, -41, -18, -33, -18, floorBase, floorVariants, 41);

        Tilemap wallsBaseOverLower = CreateTilemap(gridGo.transform, "Walls_Z0_Over_Z-1", "Walls", 11, worldColLayer, spriteLitMat, true, Color.white);
        wallsBaseOverLower.gameObject.AddComponent<ElevationSurfaceCollider>().Configure(0, ElevationBand.Base, spansAllBands: false);
        PaintSolidRect(wallsBaseOverLower, -30, -27, -18, -18, wallRowTop); // Z0-only south stairwell railing

        // 2e. Interior Z0 Framing Walls + Doors & Vision Occlusion Test Room
        Tilemap wallsInteriorBase = CreateTilemap(gridGo.transform, "Walls_Interior_Z0", "Walls", 11, worldColLayer, spriteLitMat, true, Color.white);
        wallsInteriorBase.gameObject.AddComponent<ElevationSurfaceCollider>().Configure(0, ElevationBand.Base, spansAllBands: false);
        // West & East wing dividers with wide 8-tile archways at y=-4..4, y=14..22, y=-24..-16
        PaintSolidRect(wallsInteriorBase, -16, -16, -34, -26, wallSolidFill);
        PaintSolidRect(wallsInteriorBase, -16, -16, -14, -6, wallSolidFill);
        PaintSolidRect(wallsInteriorBase, -16, -16, 6, 12, wallSolidFill);
        PaintSolidRect(wallsInteriorBase, -16, -16, 24, 34, wallSolidFill);
        PaintSolidRect(wallsInteriorBase, 16, 16, -34, -26, wallSolidFill);
        PaintSolidRect(wallsInteriorBase, 16, 16, -14, -6, wallSolidFill);
        PaintSolidRect(wallsInteriorBase, 16, 16, 6, 12, wallSolidFill);
        PaintSolidRect(wallsInteriorBase, 16, 16, 24, 34, wallSolidFill);
        // North & South hub dividers with wide central archways (x=-5..5 North, x=-4..4 South)
        PaintSolidRect(wallsInteriorBase, -15, -6, 12, 12, wallRowBottom);
        PaintSolidRect(wallsInteriorBase, 6, 15, 12, 12, wallRowBottom);
        PaintSolidRect(wallsInteriorBase, -15, -5, -12, -12, wallRowBottom);
        PaintSolidRect(wallsInteriorBase, 5, 15, -12, -12, wallRowBottom);
        // Doors & Vision Occlusion Test Room (SW of West Wing: x:-42..-33, y:-9..-2)
        PaintSolidRect(wallsInteriorBase, -42, -33, -9, -9, wallRowTop); // South wall
        PaintSolidRect(wallsInteriorBase, -33, -33, -9, -2, wallSolidFill); // East wall
        PaintSolidRect(wallsInteriorBase, -42, -41, -2, -2, wallRowBottom); // North wall West of CatacombsDoor
        PaintSolidRect(wallsInteriorBase, -38, -37, -2, -2, wallRowBottom); // North pillar between both doors
        PaintSolidRect(wallsInteriorBase, -34, -33, -2, -2, wallRowBottom); // North wall East of DungeonDoor
        // WallRift mounting pillars in S-Center Rifts bay
        PaintSolidRect(wallsInteriorBase, -12, -10, -23, -23, wallRowBottom);
        PaintSolidRect(wallsInteriorBase, 10, 12, -23, -23, wallRowBottom);

        // 2f. Z+1 Upper Mezzanine (NE Wing: x:18..41, y:14..33) directly over Z0 NE floor
        Tilemap floorUpper = CreateTilemap(gridGo.transform, "Floor_Z+1_Upper", "Floor", 20, 0, spriteLitMat, false, new Color(1.0f, 0.94f, 0.84f, 1f));
        PaintCatacombsFloorRect(floorUpper, 18, 41, 14, 33, floorBase, floorVariants, 53);

        Tilemap wallsUpper = CreateTilemap(gridGo.transform, "Walls_Z+1_Upper", "Walls", 21, worldColLayer, spriteLitMat, true, Color.white);
        wallsUpper.gameObject.AddComponent<ElevationSurfaceCollider>().Configure(0, ElevationBand.Upper, spansAllBands: false);
        PaintSolidRect(wallsUpper, 18, 18, 14, 33, wallSolidFill); // West parapet
        PaintSolidRect(wallsUpper, 41, 41, 14, 33, wallSolidFill); // East parapet
        PaintSolidRect(wallsUpper, 18, 41, 33, 33, wallRowBottom); // North parapet
        PaintSolidRect(wallsUpper, 18, 23, 14, 14, wallRowBottom); // South parapet West of stair
        PaintSolidRect(wallsUpper, 28, 41, 14, 14, wallRowBottom); // South parapet East of stair

        // 2g. Structural 4x5 Catacombs Staircases connecting Z-1 <-> Z0 and Z0 <-> Z+1
        Tilemap accessStairs = CreateTilemap(gridGo.transform, "Access_Stairs", "Floor", 12, 0, spriteLitMat, false, Color.white);
        Tilemap stairTrimWalls = CreateTilemap(gridGo.transform, "Walls_StairTrim", "Walls", 12, worldColLayer, spriteLitMat, true, Color.white);
        stairTrimWalls.gameObject.AddComponent<ElevationSurfaceCollider>().Configure(0, ElevationBand.Base, spansAllBands: true);

        // Stair 1: Z-1 <-> Z0 at x:-30..-27, y:-17..-13 (center X = -28.0)
        PaintCatacombsStair4x5(accessStairs, -30, -17, stairTiles);
        for (int r = 0; r < 5; r++)
        {
            stairTrimWalls.SetTile(new Vector3Int(-31, -17 + r, 0), stairLeftEdge[r]);
            stairTrimWalls.SetTile(new Vector3Int(-26, -17 + r, 0), stairRightEdge[r]);
        }
        CreateStructuralStairZone(arenaRoot.transform, "StructuralStair_Z-1_to_Z0", ElevationBand.Lower, ElevationBand.Base, new Vector2(-28.0f, -17.0f), new Vector2(-28.0f, -12.5f), 2.0f);

        // Stair 2: Z0 <-> Z+1 at x:24..27, y:10..14 (center X = 26.0)
        PaintCatacombsStair4x5(accessStairs, 24, 10, stairTiles);
        for (int r = 0; r < 4; r++)
        {
            stairTrimWalls.SetTile(new Vector3Int(23, 10 + r, 0), stairLeftEdge[r]);
            stairTrimWalls.SetTile(new Vector3Int(28, 10 + r, 0), stairRightEdge[r]);
        }
        Tilemap stairUnderBlockerBase = CreateTilemap(gridGo.transform, "Walls_StairBack_Z0_Only", "Walls", 11, worldColLayer, spriteLitMat, true, Color.white);
        stairUnderBlockerBase.gameObject.AddComponent<ElevationSurfaceCollider>().Configure(0, ElevationBand.Base, spansAllBands: false);
        PaintSolidRect(stairUnderBlockerBase, 24, 27, 14, 14, wallRowTop);
        CreateStructuralStairZone(arenaRoot.transform, "StructuralStair_Z0_to_Z+1", ElevationBand.Base, ElevationBand.Upper, new Vector2(26.0f, 10.0f), new Vector2(26.0f, 14.5f), 2.0f);

        FinalizeTilemap(outerWalls);
        FinalizeTilemap(floorLower);
        FinalizeTilemap(wallsLower);
        FinalizeTilemap(floorBaseOpen);
        FinalizeTilemap(floorBaseOverLower);
        FinalizeTilemap(wallsBaseOverLower);
        FinalizeTilemap(wallsInteriorBase);
        FinalizeTilemap(floorUpper);
        FinalizeTilemap(wallsUpper);
        FinalizeTilemap(accessStairs);
        FinalizeTilemap(stairTrimWalls);
        FinalizeTilemap(stairUnderBlockerBase);

        // 3. Breakable Floors (3 on Z+1 -> Z0, 2 on Z0 -> Z-1)
        var breakableFloors = new List<NetworkBreakableFloor>();
        var deployableConnections = new List<NetworkDeployableConnection>();

        SpriteRenderer bfUpper1 = PlaceBreakableFloor(arenaRoot.transform, breakableFloorPrefab, "BreakableFloor_UpperToBase_1", 0, ElevationBand.Upper, ElevationBand.Base, new Vector2(23f, 24f), new Vector2(23f, 24f), 25, blockWalkInWhenBroken: false, breakableFloors, deployableConnections);
        SpriteRenderer bfUpper2 = PlaceBreakableFloor(arenaRoot.transform, breakableFloorPrefab, "BreakableFloor_UpperToBase_2", 1, ElevationBand.Upper, ElevationBand.Base, new Vector2(30f, 24f), new Vector2(30f, 24f), 25, blockWalkInWhenBroken: false, breakableFloors, deployableConnections);
        SpriteRenderer bfUpper3 = PlaceBreakableFloor(arenaRoot.transform, breakableFloorPrefab, "BreakableFloor_UpperToBase_3_Voluntary", 2, ElevationBand.Upper, ElevationBand.Base, new Vector2(37f, 24f), new Vector2(37f, 24f), 25, blockWalkInWhenBroken: true, breakableFloors, deployableConnections);

        SpriteRenderer bfBase1 = PlaceBreakableFloor(arenaRoot.transform, breakableFloorPrefab, "BreakableFloor_BaseToLower_1", 3, ElevationBand.Base, ElevationBand.Lower, new Vector2(-35f, -24f), new Vector2(-35f, -24f), 15, blockWalkInWhenBroken: false, breakableFloors, deployableConnections);
        SpriteRenderer bfBase2 = PlaceBreakableFloor(arenaRoot.transform, breakableFloorPrefab, "BreakableFloor_BaseToLower_2", 4, ElevationBand.Base, ElevationBand.Lower, new Vector2(-23f, -24f), new Vector2(-23f, -24f), 15, blockWalkInWhenBroken: false, breakableFloors, deployableConnections);

        // 4. Dynamic Occlusion Sectors for Upper Mezzanine and Lower Crypt
        CreateFloorOcclusionSector(
            "RoofSector_Z+1_Over_Z0_OcclusionSector",
            ElevationBand.Upper,
            center: new Vector2(29.5f, 23.5f),
            halfExtents: new Vector2(12.2f, 10.2f),
            renderers: new Renderer[]
            {
                floorUpper.GetComponent<TilemapRenderer>(),
                wallsUpper.GetComponent<TilemapRenderer>(),
                bfUpper1, bfUpper2, bfUpper3
            },
            elevationConfig);

        CreateFloorOcclusionSector(
            "RoofSector_Z0_Over_Z-1_OcclusionSector",
            ElevationBand.Base,
            center: new Vector2(-29.5f, -25.5f),
            halfExtents: new Vector2(12.2f, 8.2f),
            renderers: new Renderer[]
            {
                floorBaseOverLower.GetComponent<TilemapRenderer>(),
                wallsBaseOverLower.GetComponent<TilemapRenderer>(),
                bfBase1, bfBase2
            },
            elevationConfig);

        // 5. West Wing: Socket Altar + Doors
        PlaceElevatedScenePrefab("Assets/Prefabs/SocketAltar.prefab", "SocketAltar_GunRange", new Vector2(-21.0f, 2.2f), ElevationBand.Base);
        PlaceElevatedScenePrefab("Assets/Prefabs/Doors/CatacombsDoor.prefab", "CatacombsDoor_TestRoom", new Vector2(-39.0f, -2.0f), ElevationBand.Base);
        PlaceElevatedScenePrefab("Assets/Prefabs/Doors/DungeonDoor.prefab", "DungeonDoor_TestRoom", new Vector2(-35.0f, -2.0f), ElevationBand.Base);

        // 6. South Wing: Traps + Collapse Rifts Showcase + Extraction Sanctuary
        PlaceElevatedScenePrefab("Assets/Prefabs/Traps/DartTrap.prefab", "DartTrap_South_1", new Vector2(-6.0f, -13.5f), ElevationBand.Base);
        PlaceElevatedScenePrefab("Assets/Prefabs/Traps/DartTrap.prefab", "DartTrap_South_2", new Vector2(6.0f, -13.5f), ElevationBand.Base);
        PlaceElevatedScenePrefab("Assets/Prefabs/Traps/SpikesTrap.prefab", "SpikesTrap_South_1", new Vector2(-10.0f, -17.0f), ElevationBand.Base);
        PlaceElevatedScenePrefab("Assets/Prefabs/Traps/SpikesTrap.prefab", "SpikesTrap_South_2", new Vector2(10.0f, -17.0f), ElevationBand.Base);

        var riftsRoot = new GameObject("GunRangeRiftShowcase");
        riftsRoot.transform.position = new Vector3(0f, -24.5f, 0f);
        var riftShowcase = riftsRoot.AddComponent<GunRangeRiftShowcase>();
        var floorRifts = new List<CollapseFloorRiftVisual>();
        var wallRifts = new List<CollapseWallRiftVisual>();

        GameObject fr1 = PlaceProp(riftsRoot.transform, "Assets/Prefabs/Collapse/FloorRift.prefab", "FloorRift_1", new Vector2(-5.0f, -24.5f));
        GameObject fr2 = PlaceProp(riftsRoot.transform, "Assets/Prefabs/Collapse/FloorRift.prefab", "FloorRift_2", new Vector2(5.0f, -24.5f));
        GameObject wr1 = PlaceProp(riftsRoot.transform, "Assets/Prefabs/Collapse/WallRift.prefab", "WallRift_1", new Vector2(-11.0f, -24.0f));
        GameObject wr2 = PlaceProp(riftsRoot.transform, "Assets/Prefabs/Collapse/WallRift.prefab", "WallRift_2", new Vector2(11.0f, -24.0f));

        if (fr1 != null && fr1.TryGetComponent(out CollapseFloorRiftVisual frv1)) floorRifts.Add(frv1);
        if (fr2 != null && fr2.TryGetComponent(out CollapseFloorRiftVisual frv2)) floorRifts.Add(frv2);
        if (wr1 != null && wr1.TryGetComponent(out CollapseWallRiftVisual wrv1)) wallRifts.Add(wrv1);
        if (wr2 != null && wr2.TryGetComponent(out CollapseWallRiftVisual wrv2)) wallRifts.Add(wrv2);

        var soRift = new SerializedObject(riftShowcase);
        soRift.FindProperty("_config").objectReferenceValue = riftConfig;
        soRift.FindProperty("_labelFont").objectReferenceValue = labelFont;
        AssignObjectArray(soRift.FindProperty("_floorRifts"), floorRifts);
        AssignObjectArray(soRift.FindProperty("_wallRifts"), wallRifts);
        soRift.ApplyModifiedPropertiesWithoutUndo();

        // Extraction Sanctuary (player spawn at South-Center wing AND Hub spawns at center)
        GameObject sanctuary = InstantiatePrefabIfExists("Assets/Prefabs/ExtractionSanctuary.prefab");
        if (sanctuary != null)
        {
            sanctuary.name = "ExtractionSanctuary_South";
            sanctuary.transform.position = new Vector3(0f, -30.5f, 0f);
        }

        // Player Spawn Points in Central Hub around (0, 0)
        var spawnsRoot = new GameObject("HubPlayerSpawns");
        var playerSpawnPoints = new List<Transform>();
        Vector2[] hubSpawnOffsets =
        {
            new(-1.5f, -1.5f), new(1.5f, -1.5f), new(-1.5f, 1.5f), new(1.5f, 1.5f)
        };
        for (int i = 0; i < hubSpawnOffsets.Length; i++)
        {
            var spGo = new GameObject($"SpawnPoint_{i + 1}");
            spGo.transform.SetParent(spawnsRoot.transform, false);
            spGo.transform.position = new Vector3(hubSpawnOffsets[i].x, hubSpawnOffsets[i].y, 0f);
            playerSpawnPoints.Add(spGo.transform);
        }

        // 7. Lighting Props across all wings & all 3 elevation bands
        var lightsRoot = new GameObject("LightingProps");
        PlaceProp(lightsRoot.transform, "Assets/Prefabs/Lighting Props/Brazier.prefab", "Brazier_Hub_W", new Vector2(-12f, 2f));
        PlaceProp(lightsRoot.transform, "Assets/Prefabs/Lighting Props/Brazier.prefab", "Brazier_Hub_E", new Vector2(12f, 2f));
        PlaceProp(lightsRoot.transform, "Assets/Prefabs/Lighting Props/Brazier.prefab", "Brazier_Armory_NW", new Vector2(-39f, 33f));
        PlaceProp(lightsRoot.transform, "Assets/Prefabs/Lighting Props/Brazier.prefab", "Brazier_Range_N", new Vector2(0f, 32f));
        PlaceProp(lightsRoot.transform, "Assets/Prefabs/Lighting Props/Brazier.prefab", "Brazier_Choreo_E", new Vector2(29f, 1f));
        PlaceProp(lightsRoot.transform, "Assets/Prefabs/Lighting Props/Brazier.prefab", "Brazier_Arena_SE", new Vector2(29f, -17f));
        PlaceProp(lightsRoot.transform, "Assets/Prefabs/Lighting Props/Brazier.prefab", "Brazier_Upper_Z+1", new Vector2(21f, 30f));
        PlaceProp(lightsRoot.transform, "Assets/Prefabs/Lighting Props/Brazier.prefab", "Brazier_Lower_Z-1", new Vector2(-21f, -30f));
        PlaceProp(lightsRoot.transform, "Assets/Prefabs/Lighting Props/Torch.prefab", "Torch_DoorsRoom", new Vector2(-37f, -5.5f));
        PlaceProp(lightsRoot.transform, "Assets/Prefabs/Lighting Props/Candle.prefab", "Candle_Altar", new Vector2(-21f, 4.0f));
        PlaceProp(lightsRoot.transform, "Assets/Prefabs/Lighting Props/Multiple Candles.prefab", "MultipleCandles_Range", new Vector2(-6f, 22f));

        // 8. SandboxServices + GunRangeSceneController + QA Pedestal Buttons
        var sandboxRoot = new GameObject("SandboxServices");
        sandboxRoot.AddComponent<NetworkObject>();
        var playerCtrl = sandboxRoot.AddComponent<SandboxPlayerController>();
        var enemySpawner = sandboxRoot.AddComponent<SandboxEnemySpawner>();
        var panel = sandboxRoot.AddComponent<SandboxPanel>();
        var gunRangeCtrl = sandboxRoot.AddComponent<GunRangeSceneController>();

        var soPlayerCtrl = new SerializedObject(playerCtrl);
        soPlayerCtrl.FindProperty("_abilityCatalog").objectReferenceValue = abilityCatalog;
        soPlayerCtrl.FindProperty("_lootCatalog").objectReferenceValue = lootCatalog;
        soPlayerCtrl.ApplyModifiedPropertiesWithoutUndo();

        var soSpawner = new SerializedObject(enemySpawner);
        SetNetworkPrefabRef(soSpawner.FindProperty("_meleePrefab"), MeleeBasePrefabPath);
        SetNetworkPrefabRef(soSpawner.FindProperty("_rangedPrefab"), SkeletonRangedPrefabPath);
        SetNetworkPrefabRef(soSpawner.FindProperty("_dummyPrefab"), TrainingDummyPrefabPath);
        soSpawner.ApplyModifiedPropertiesWithoutUndo();

        var soPanel = new SerializedObject(panel);
        soPanel.FindProperty("_player").objectReferenceValue = playerCtrl;
        soPanel.FindProperty("_spawner").objectReferenceValue = enemySpawner;
        soPanel.FindProperty("_abilityCatalog").objectReferenceValue = abilityCatalog;
        soPanel.FindProperty("_lootCatalog").objectReferenceValue = lootCatalog;
        soPanel.ApplyModifiedPropertiesWithoutUndo();

        var soGunRange = new SerializedObject(gunRangeCtrl);
        soGunRange.FindProperty("_lootCatalog").objectReferenceValue = lootCatalog;
        soGunRange.FindProperty("_abilityCatalog").objectReferenceValue = abilityCatalog;
        soGunRange.FindProperty("_labelFont").objectReferenceValue = labelFont;
        SetNetworkPrefabRef(soGunRange.FindProperty("_lootPickupPrefab"), LootPickupPrefabPath);
        SetNetworkPrefabRef(soGunRange.FindProperty("_breakableObjectPrefab"), BreakableObjectPrefabPath);
        SetNetworkPrefabRef(soGunRange.FindProperty("_jarBreakablePrefab"), JarBreakablePrefabPath);
        SetNetworkPrefabRef(soGunRange.FindProperty("_lootContainerPrefab"), LootContainerPrefabPath);
        SetNetworkPrefabRef(soGunRange.FindProperty("_lockedChestPrefab"), LockedChestPrefabPath);
        SetNetworkPrefabRef(soGunRange.FindProperty("_coffinContainerPrefab"), CoffinContainerPrefabPath);
        SetNetworkPrefabRef(soGunRange.FindProperty("_trainingDummyPrefab"), TrainingDummyPrefabPath);
        SetNetworkPrefabRef(soGunRange.FindProperty("_blueSlimePrefab"), BlueSlimePrefabPath);
        SetNetworkPrefabRef(soGunRange.FindProperty("_greenSlimePrefab"), GreenSlimePrefabPath);
        SetNetworkPrefabRef(soGunRange.FindProperty("_redSlimePrefab"), RedSlimePrefabPath);
        SetNetworkPrefabRef(soGunRange.FindProperty("_skeletonRangedPrefab"), SkeletonRangedPrefabPath);
        SetNetworkPrefabRef(soGunRange.FindProperty("_specterPrefab"), SpecterPrefabPath);
        SetNetworkPrefabRef(soGunRange.FindProperty("_meleeBasePrefab"), MeleeBasePrefabPath);
        soGunRange.FindProperty("_sandboxPlayerController").objectReferenceValue = playerCtrl;
        soGunRange.FindProperty("_sceneMusicPresenter").objectReferenceValue = musicPresenter;
        soGunRange.FindProperty("_riftShowcase").objectReferenceValue = riftShowcase;
        AssignObjectArray(soGunRange.FindProperty("_breakableFloors"), breakableFloors);
        AssignObjectArray(soGunRange.FindProperty("_deployableConnections"), deployableConnections);
        soGunRange.ApplyModifiedPropertiesWithoutUndo();

        CreateButtons(gunRangeCtrl, buttonSprite, labelFont, interactableLayer);
        CreateSectionBanners(labelFont);

        // 9. PathfindingGrid + NetworkSpawnManager (configured cleanly from Gameplay template)
        var pathGridGo = new GameObject("PathfindingGrid");
        var pathGrid = pathGridGo.AddComponent<PathfindingGrid>();
        if (pathConfig != null)
        {
            var soPg = new SerializedObject(pathGrid);
            soPg.FindProperty("_config").objectReferenceValue = pathConfig;
            soPg.ApplyModifiedPropertiesWithoutUndo();
        }

        var spawnMgrGo = new GameObject("NetworkSpawnManager");
        var spawnMgr = spawnMgrGo.AddComponent<NetworkSpawnManager>();
        if (!string.IsNullOrEmpty(spawnManagerJson))
        {
            EditorJsonUtility.FromJsonOverwrite(spawnManagerJson, spawnMgr);
        }

        var spawnConfig = spawnMgrGo.AddComponent<NetworkSpawnSceneConfiguration>();
        var markersRoot = new GameObject("MapMarkers");
        var dummyLootMarker = new GameObject("Loot_1");
        dummyLootMarker.transform.SetParent(markersRoot.transform, false);
        dummyLootMarker.transform.position = new Vector3(-2f, -3f, 0f);

        var soSpawnCfg = new SerializedObject(spawnConfig);
        soSpawnCfg.FindProperty("_spawnPointPolicy").enumValueIndex = (int)SceneSpawnPointPolicy.Required;

        SerializedProperty areasProp = soSpawnCfg.FindProperty("_playerSpawnAreas");
        areasProp.arraySize = 1;
        SerializedProperty area0 = areasProp.GetArrayElementAtIndex(0);
        SerializedProperty areaPoints = area0.FindPropertyRelative("_spawnPoints") ?? area0.FindPropertyRelative("SpawnPoints");
        if (areaPoints != null)
        {
            areaPoints.arraySize = playerSpawnPoints.Count;
            for (int i = 0; i < playerSpawnPoints.Count; i++)
            {
                areaPoints.GetArrayElementAtIndex(i).objectReferenceValue = playerSpawnPoints[i];
            }
        }

        SerializedProperty groupsProp = soSpawnCfg.FindProperty("_spawnGroups");
        groupsProp.arraySize = 1;
        SerializedProperty grp0 = groupsProp.GetArrayElementAtIndex(0);
        SerializedProperty grpType = grp0.FindPropertyRelative("_group") ?? grp0.FindPropertyRelative("Group");
        if (grpType != null) grpType.intValue = (int)SpawnGroupType.Loot;
        SerializedProperty grpAmt = grp0.FindPropertyRelative("_amount") ?? grp0.FindPropertyRelative("Amount");
        if (grpAmt != null) grpAmt.intValue = 0;
        SerializedProperty grpPts = grp0.FindPropertyRelative("_spawnPoints") ?? grp0.FindPropertyRelative("SpawnPoints");
        if (grpPts != null)
        {
            grpPts.arraySize = 1;
            grpPts.GetArrayElementAtIndex(0).objectReferenceValue = dummyLootMarker.transform;
        }
        soSpawnCfg.ApplyModifiedPropertiesWithoutUndo();

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);

        // Bake Fusion NetworkObjects AFTER initial SaveScene so Unity GlobalObjectIds exist and
        // Fusion generates genuine unique uint SortKeys for every scene NetworkObject.
        var baker = new Fusion.Editor.NetworkObjectBakerEditTime();
        foreach (NetworkObject no in UnityEngine.Object.FindObjectsByType<NetworkObject>(FindObjectsSortMode.None))
        {
            baker.Bake(no.gameObject);
            EditorUtility.SetDirty(no);
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log("[GunRangeBuilder] Built expansive CatacombsElevationTest Gun-Range at " + ScenePath);
    }

    private static void CreateButtons(
        GunRangeSceneController controller,
        Sprite buttonSprite,
        TMP_FontAsset labelFont,
        int interactableLayer)
    {
        var buttonsRoot = new GameObject("GunRangeButtons");

        (GunRangeInteractableAction Action, Vector2 Pos, Color Color)[] buttonSpecs =
        {
            (GunRangeInteractableAction.ResetScene, new Vector2(-9f, 5.5f), new Color(0.92f, 0.34f, 0.28f, 1f)),
            (GunRangeInteractableAction.UnlockAllAbilities, new Vector2(-3f, 5.5f), new Color(0.28f, 0.72f, 0.96f, 1f)),
            (GunRangeInteractableAction.RefillPlayerAndCooldowns, new Vector2(3f, 5.5f), new Color(0.28f, 0.88f, 0.45f, 1f)),
            (GunRangeInteractableAction.DamageOrDownPlayer, new Vector2(9f, 5.5f), new Color(0.95f, 0.56f, 0.20f, 1f)),
            (GunRangeInteractableAction.ToggleMusicMute, new Vector2(-9f, 8.8f), new Color(0.75f, 0.48f, 0.92f, 1f)),
            (GunRangeInteractableAction.SpawnLiveCombatWave, new Vector2(-3f, 8.8f), new Color(0.92f, 0.82f, 0.26f, 1f)),
            (GunRangeInteractableAction.ClearLiveCombatWave, new Vector2(3f, 8.8f), new Color(0.58f, 0.66f, 0.76f, 1f)),
            (GunRangeInteractableAction.CycleRiftPressurePhase, new Vector2(9f, 8.8f), new Color(0.24f, 0.92f, 0.88f, 1f))
        };

        for (int i = 0; i < buttonSpecs.Length; i++)
        {
            var spec = buttonSpecs[i];
            var go = new GameObject($"Button_{spec.Action}");
            go.transform.SetParent(buttonsRoot.transform, false);
            go.transform.position = new Vector3(spec.Pos.x, spec.Pos.y, 0f);
            if (interactableLayer >= 0)
            {
                go.layer = interactableLayer;
            }

            go.AddComponent<NetworkObject>();
            var col = go.AddComponent<CircleCollider2D>();
            col.isTrigger = true;
            col.radius = 0.75f;

            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = buttonSprite;
            sr.sortingLayerName = "Characters";
            sr.sortingOrder = 50;
            sr.color = spec.Color;

            var prompt = go.AddComponent<InteractionPromptMetadata>();
            var soPrompt = new SerializedObject(prompt);
            soPrompt.FindProperty("_promptText").stringValue = GunRangeButtonRules.GetDefaultPrompt(spec.Action);
            soPrompt.ApplyModifiedPropertiesWithoutUndo();

            var elev = go.AddComponent<WorldObjectElevation>();
            var soElev = new SerializedObject(elev);
            soElev.FindProperty("_initialBand").intValue = (int)ElevationBand.Base;
            soElev.ApplyModifiedPropertiesWithoutUndo();

            var btn = go.AddComponent<GunRangeButtonInteractable>();
            btn.ConfigureInEditor(spec.Action, controller, sr, spec.Color, labelFont);
        }
    }

    private static void CreateSectionBanners(TMP_FontAsset font)
    {
        var root = new GameObject("GunRangeSignage");
        (string Name, Vector2 Pos, string Text, float Size)[] banners =
        {
            ("Sign_Hub", new Vector2(0f, 10.7f), "HUB CENTRAL — BOTONES QA (Interactuar con F | Panel Sandbox: F9)", 3.8f),
            ("Sign_Weapons", new Vector2(-31.5f, 33.4f), "ARMERÍA NW — TODAS LAS ARMAS (17)", 3.8f),
            ("Sign_Armor", new Vector2(-31.5f, 22.8f), "ESCUDO + SETS DE ARMADURA (6 SETS)", 3.6f),
            ("Sign_Consumables", new Vector2(-36.4f, 9.8f), "CONSUMIBLES", 3.3f),
            ("Sign_Utilities", new Vector2(-25.4f, 9.8f), "UTILIDADES", 3.3f),
            ("Sign_Gems", new Vector2(-32.0f, 4.9f), "GEMAS + ALTAR DE ENGARCE", 3.3f),
            ("Sign_Valuables", new Vector2(-25.5f, 0.2f), "TESOROS / RECURSOS / MONEDAS", 3.1f),
            ("Sign_Doors", new Vector2(-37.0f, -0.4f), "PUERTAS Y VISIBILIDAD", 3.1f),
            ("Sign_Containers", new Vector2(-25.0f, -6.5f), "COFRES / CONTENEDORES", 3.1f),
            ("Sign_Breakables", new Vector2(-7.2f, 32.5f), "BREAKABLES (Cajas y Jarras)", 3.5f),
            ("Sign_Range", new Vector2(6.0f, 32.5f), "GALERÍA DE TIRO Y DUMMIES", 3.5f),
            ("Sign_Dist_5m", new Vector2(6.0f, 23.0f), "5m", 2.8f),
            ("Sign_Dist_10m", new Vector2(6.0f, 18.0f), "10m", 2.8f),
            ("Sign_Dist_15m", new Vector2(6.0f, 13.0f), "15m", 2.8f),
            ("Sign_Upper", new Vector2(29.5f, 31.8f), "PISO SUPERIOR Z+1 — PISOS QUEBRADIZOS + ESCALERA", 3.6f),
            ("Sign_Choreographies", new Vector2(29.0f, 9.2f), "COREOGRAFÍAS DE ENEMIGOS (Todos los Estados en Bucle)", 3.6f),
            ("Sign_LowerCrypt", new Vector2(-29.5f, -31.5f), "ZONA INFERIOR Z-1 — CRIPTA (Audio + Oclusión)", 3.5f),
            ("Sign_Traps", new Vector2(0.0f, -19.5f), "TRAMPAS (Dardos + Pinchos)", 3.4f),
            ("Sign_Extraction", new Vector2(0.0f, -27.2f), "SANTUARIO DE EXTRACCIÓN", 3.4f),
            ("Sign_LiveArena", new Vector2(29.0f, -15.0f), "ARENA DE COMBATE IA REAL", 3.8f)
        };

        for (int i = 0; i < banners.Length; i++)
        {
            var b = banners[i];
            GunRangeWorldLabel.Create(
                root.transform,
                b.Name,
                new Vector3(b.Pos.x, b.Pos.y, 0f),
                b.Text,
                font,
                fontSize: b.Size,
                color: new Color(0.98f, 0.90f, 0.62f, 1f),
                maxWidth: 16f);
        }
    }

    private static readonly System.Reflection.FieldInfo PrefabRefData0Field =
        typeof(NetworkPrefabRef).GetField("_data0", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
    private static readonly System.Reflection.FieldInfo PrefabRefData1Field =
        typeof(NetworkPrefabRef).GetField("_data1", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    private static void SetNetworkPrefabRef(SerializedProperty prop, string assetPath)
    {
        if (prop == null) return;
        string guidString = AssetDatabase.AssetPathToGUID(assetPath);
        if (string.IsNullOrEmpty(guidString) || !NetworkPrefabRef.TryParse(guidString, out NetworkPrefabRef parsed))
        {
            Debug.LogError($"[GunRangeBuilder] Could not parse NetworkPrefabRef for asset '{assetPath}'.");
            return;
        }

        long data0 = (long)PrefabRefData0Field.GetValue(parsed);
        long data1 = (long)PrefabRefData1Field.GetValue(parsed);
        SerializedProperty p0 = prop.FindPropertyRelative("RawGuidValue.Array.data[0]");
        SerializedProperty p1 = prop.FindPropertyRelative("RawGuidValue.Array.data[1]");
        if (p0 != null && p1 != null)
        {
            p0.longValue = data0;
            p1.longValue = data1;
        }
    }

    private static void AssignObjectArray<T>(SerializedProperty prop, List<T> items) where T : UnityEngine.Object
    {
        if (prop == null) return;
        prop.arraySize = items.Count;
        for (int i = 0; i < items.Count; i++)
        {
            prop.GetArrayElementAtIndex(i).objectReferenceValue = items[i];
        }
    }

    private static GameObject PlaceProp(Transform parent, string prefabPath, string name, Vector2 pos)
    {
        GameObject inst = InstantiatePrefabIfExists(prefabPath);
        if (inst == null) return null;
        inst.name = name;
        inst.transform.SetParent(parent, false);
        inst.transform.position = new Vector3(pos.x, pos.y, 0f);
        return inst;
    }

    private static void PlaceElevatedScenePrefab(string prefabPath, string name, Vector2 pos, ElevationBand band)
    {
        GameObject inst = InstantiatePrefabIfExists(prefabPath);
        if (inst == null) return;
        inst.name = name;
        inst.transform.position = new Vector3(pos.x, pos.y, 0f);
        if (inst.TryGetComponent(out WorldObjectElevation elev))
        {
            var soElev = new SerializedObject(elev);
            soElev.FindProperty("_initialBand").intValue = (int)band;
            soElev.ApplyModifiedPropertiesWithoutUndo();
        }
    }

    private static SpriteRenderer PlaceBreakableFloor(
        Transform parent,
        GameObject prefab,
        string name,
        int siteIndex,
        ElevationBand upper,
        ElevationBand lower,
        Vector2 position,
        Vector2 receptorWorldPos,
        int sortingOrder,
        bool blockWalkInWhenBroken,
        List<NetworkBreakableFloor> floorCollector,
        List<NetworkDeployableConnection> connectionCollector)
    {
        if (prefab == null) return null;
        var inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        inst.name = name;
        inst.transform.SetParent(parent, false);
        inst.transform.position = new Vector3(position.x, position.y, 0f);

        var bf = inst.GetComponent<NetworkBreakableFloor>();
        var conn = inst.GetComponent<NetworkDeployableConnection>();
        Transform receptorTf = inst.transform.Find("Receptor");
        ElevationReceptorMarker receptor = receptorTf != null ? receptorTf.GetComponent<ElevationReceptorMarker>() : null;
        if (receptorTf != null && receptor != null)
        {
            receptorTf.position = new Vector3(receptorWorldPos.x, receptorWorldPos.y, 0f);
            receptor.Configure(0, lower, hasSafeStructuralExit: true, isInsideExtractionZone: false);
        }

        SpriteRenderer surfaceSr = inst.transform.Find("SurfaceVisual")?.GetComponent<SpriteRenderer>();
        if (surfaceSr != null)
        {
            surfaceSr.sortingOrder = sortingOrder;
        }

        int upperDeployOrder = sortingOrder + 3;
        int lowerDeployOrder = lower == ElevationBand.Lower ? 5 : 16;
        SetChildSortingOrder(inst.transform, "PortableLadder_UpperPart", upperDeployOrder);
        SetChildSortingOrder(inst.transform, "Rope_UpperPart", upperDeployOrder);
        SetChildSortingOrder(inst.transform, "PortableLadder_LowerPart", lowerDeployOrder);
        SetChildSortingOrder(inst.transform, "Rope_LowerPart", lowerDeployOrder);

        if (bf != null)
        {
            var soBf = new SerializedObject(bf);
            soBf.FindProperty("_siteIndex").intValue = siteIndex;
            soBf.FindProperty("_upperBand").intValue = (int)upper;
            soBf.FindProperty("_lowerBand").intValue = (int)lower;
            soBf.FindProperty("_blockWalkInWhenBroken").boolValue = blockWalkInWhenBroken;
            soBf.FindProperty("_startActiveByDefault").boolValue = true;
            soBf.ApplyModifiedPropertiesWithoutUndo();
            floorCollector?.Add(bf);
        }

        if (conn != null)
        {
            var soConn = new SerializedObject(conn);
            soConn.FindProperty("_upperBand").intValue = (int)upper;
            soConn.FindProperty("_lowerBand").intValue = (int)lower;
            soConn.ApplyModifiedPropertiesWithoutUndo();
            connectionCollector?.Add(conn);
        }

        return surfaceSr;
    }

    private static void SetChildSortingOrder(Transform root, string childName, int sortingOrder)
    {
        SpriteRenderer sr = root.Find(childName)?.GetComponent<SpriteRenderer>();
        if (sr != null)
        {
            sr.sortingOrder = sortingOrder;
        }
    }

    private static void CreateFloorOcclusionSector(
        string name,
        ElevationBand sectorBand,
        Vector2 center,
        Vector2 halfExtents,
        Renderer[] renderers,
        ElevationConfig config)
    {
        var validRenderers = new List<Renderer>();
        if (renderers != null)
        {
            foreach (Renderer r in renderers)
            {
                if (r != null) validRenderers.Add(r);
            }
        }

        var sectorGo = new GameObject(name);
        sectorGo.transform.position = new Vector3(center.x, center.y, 0f);
        var sector = sectorGo.AddComponent<DynamicOcclusionSector>();
        sector.Configure(0, sectorBand, halfExtents, validRenderers.ToArray(), config);
    }

    private static void CreateStructuralStairZone(Transform parent, string name, ElevationBand lower, ElevationBand upper, Vector2 lowerAnchor, Vector2 upperAnchor, float halfWidth)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        Vector2 mid = (lowerAnchor + upperAnchor) * 0.5f;
        go.transform.position = new Vector3(mid.x, mid.y, 0f);
        var stair = go.AddComponent<StructuralStairZone>();
        stair.Configure(0, lower, upper, lowerAnchor, upperAnchor, halfWidth);
    }

    private static TileBase LoadCatacombsTile(string fileName) =>
        AssetDatabase.LoadAssetAtPath<TileBase>(CatacombsTileDir + fileName);

    private static GameObject InstantiatePrefabIfExists(string assetPath)
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
        return prefab != null ? (GameObject)PrefabUtility.InstantiatePrefab(prefab) : null;
    }

    private static Tilemap CreateTilemap(Transform parent, string name, string sortingLayer, int sortingOrder, int layer, Material mat, bool addCollider, Color tint)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.layer = layer;
        var tm = go.AddComponent<Tilemap>();
        tm.color = tint;
        var renderer = go.AddComponent<TilemapRenderer>();
        renderer.sortingLayerName = sortingLayer;
        renderer.sortingOrder = sortingOrder;
        if (mat != null) renderer.sharedMaterial = mat;
        if (addCollider) go.AddComponent<TilemapCollider2D>();
        return tm;
    }

    private static void FinalizeTilemap(Tilemap tm)
    {
        if (tm == null) return;
        tm.CompressBounds();
        tm.RefreshAllTiles();
        EditorUtility.SetDirty(tm);
    }

    private static void PaintCatacombsFloorRect(Tilemap tm, int xMin, int xMax, int yMin, int yMax, TileBase baseTile, TileBase[] variants, int seed)
    {
        for (int x = xMin; x <= xMax; x++)
        {
            for (int y = yMin; y <= yMax; y++)
            {
                int hash = Math.Abs(x * 73856093 ^ y * 19349663 ^ seed * 83492791);
                TileBase chosen = (variants != null && variants.Length > 0 && (hash % 5 == 0))
                    ? variants[(hash / 5) % variants.Length] ?? baseTile
                    : baseTile;
                tm.SetTile(new Vector3Int(x, y, 0), chosen);
            }
        }
    }

    private static void PaintHorizontalStoneWall(Tilemap tm, int xMin, int xMax, int yBottom, TileBase row0, TileBase row1, TileBase row2, TileBase row3)
    {
        for (int x = xMin; x <= xMax; x++)
        {
            tm.SetTile(new Vector3Int(x, yBottom + 0, 0), row0);
            tm.SetTile(new Vector3Int(x, yBottom + 1, 0), row1);
            tm.SetTile(new Vector3Int(x, yBottom + 2, 0), row2);
            tm.SetTile(new Vector3Int(x, yBottom + 3, 0), row3);
        }
    }

    private static void PaintSolidRect(Tilemap tm, int xMin, int xMax, int yMin, int yMax, TileBase tile)
    {
        for (int x = xMin; x <= xMax; x++)
            for (int y = yMin; y <= yMax; y++)
                tm.SetTile(new Vector3Int(x, y, 0), tile);
    }

    private static void ClearRect(Tilemap tm, int xMin, int xMax, int yMin, int yMax)
    {
        for (int x = xMin; x <= xMax; x++)
            for (int y = yMin; y <= yMax; y++)
                tm.SetTile(new Vector3Int(x, y, 0), null);
    }

    private static void PaintCatacombsStair4x5(Tilemap tm, int xLeft, int yBottom, TileBase[,] stairTiles)
    {
        for (int r = 0; r < 5; r++)
            for (int c = 0; c < 4; c++)
                tm.SetTile(new Vector3Int(xLeft + c, yBottom + r, 0), stairTiles[r, c]);
    }
}
#endif
