#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Fusion;
using ProjectGrimhold.Gameplay.Visibility;
using Spawning;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;

/// <summary>
/// Idempotent Unity Editor builder for US-94 (Doc 24):
/// 1. Generates DefaultElevationConfig, placeholder utility sprites (only when missing), UTIL_PORTABLE_LADDER & UTIL_ROPE LootDefinitions,
///    and registers them in LootDefinitionCatalog.
/// 2. Creates BreakableFloor.prefab and utility/weapon LootPickup prefabs, and wires elevation components onto
///    NetworkPlayer, Enemy prefabs, LootPickup, LootContainer, AudioManager, and Systems.prefab.
/// 3. Builds Assets/Scenes/CatacombsElevationTest.unity using the REAL Catacombs tileset assets
///    (Catacombs-FloorVariantsTileset, Catacombs-Atlas walls/cliffs/stairs, Sprite-Lit-Default material) across
///    3 elevation levels (Z-1, Z0, Z+1), structural stairs connecting every neighbor level, breakable floors with
///    validated receptors, dynamic-occlusion Catacombs stone roofs, a Ranged enemy on Z0, a Melee enemy on Z+1
///    next to a breakable floor, and a pickable ranged weapon (LongBow) right by spawn.
/// </summary>
public static class ElevationAssetsAndSandboxBuilder
{
    public const string ConfigPath = "Assets/Scriptable Objects/Elevation/DefaultElevationConfig.asset";
    public const string LadderLootPath = "Assets/Scriptable Objects/Loot/Definitions/UTIL_PORTABLE_LADDER.asset";
    public const string RopeLootPath = "Assets/Scriptable Objects/Loot/Definitions/UTIL_ROPE.asset";
    public const string LongBowLootPath = "Assets/Scriptable Objects/Loot/Definitions/LongBow.asset";
    public const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
    public const string BreakableFloorPrefabPath = "Assets/Prefabs/Elevation/BreakableFloor.prefab";
    public const string LadderPickupPrefabPath = "Assets/Prefabs/Loot/LootPickup_PortableLadder.prefab";
    public const string RopePickupPrefabPath = "Assets/Prefabs/Loot/LootPickup_Rope.prefab";
    public const string LongBowPickupPrefabPath = "Assets/Prefabs/Loot/LootPickup_LongBow.prefab";
    public const string TestScenePath = "Assets/Scenes/CatacombsElevationTest.unity";
    public const string TestSceneName = "CatacombsElevationTest";

    private const string CatacombsTileDir = "Assets/Art/Tilesets/Catacombs/Catacombs/";
    private const string SpriteLitMatPath = "Packages/com.unity.render-pipelines.universal/Runtime/Materials/Sprite-Lit-Default.mat";
    private const string WhiteSquarePngPath = "Assets/Art/Elevation/ElevationTileSquare.png";
    private const string BreakableIntactPngPath = "Assets/Art/Elevation/BreakableFloor_Intact.png";
    private const string BreakableCracked1PngPath = "Assets/Art/Elevation/BreakableFloor_Cracked1.png";
    private const string BreakableCracked2PngPath = "Assets/Art/Elevation/BreakableFloor_Cracked2.png";
    private const string BreakableBrokenPitPngPath = "Assets/Art/Elevation/BreakableFloor_BrokenPit.png";
    private const string LadderUpperPngPath = "Assets/Art/Elevation/PortableLadder_UpperPart.png";
    private const string LadderLowerPngPath = "Assets/Art/Elevation/PortableLadder_LowerPart.png";
    private const string RopeUpperPngPath = "Assets/Art/Elevation/HangingRope_UpperPart.png";
    private const string RopeLowerPngPath = "Assets/Art/Elevation/HangingRope_LowerPart.png";

    /// <summary>
    /// Installed deployable parts are 32x64 px (2x4 tiles at 16 PPU, centre pivot) placed at the BreakableFloor origin:
    /// they cover the 2x2-tile pit plus one tile above (image rows 0-7 are the margin, world y +2.0 to +1.5) and one below,
    /// so the sprite edges fall on tile boundaries (world x -1..+1, y -2..+2). The legacy art sits inside that canvas:
    /// UpperPart at image rows 8-47, LowerPart at rows 8-55, centred horizontally.
    /// </summary>
    internal const int DeployablePartWidthPx = 32;
    internal const int DeployablePartHeightPx = 64;
    internal const int DeployablePartTopMarginRows = 8;
    private const string LadderBasePngPath = "Assets/Art/Consumables & Utilities/PortableLadder/UTIL_PORTABLE_LADDER-Base.png";
    private const string LadderIconPngPath = "Assets/Art/Consumables & Utilities/PortableLadder/UTIL_PORTABLE_LADDER-Icon.png";
    private const string RopeBasePngPath = "Assets/Art/Consumables & Utilities/Rope/UTIL_ROPE-Base.png";
    private const string RopeIconPngPath = "Assets/Art/Consumables & Utilities/Rope/UTIL_ROPE-Icon.png";

    [MenuItem("Grimhold/Elevation/Build All Assets, Prefabs & Test Scene (US-94)")]
    public static void BuildAll()
    {
        EnsureFolder("Assets/Scriptable Objects/Elevation");
        EnsureFolder("Assets/Prefabs/Elevation");
        EnsureFolder("Assets/Art/Elevation");
        EnsureFolder("Assets/Art/Consumables & Utilities/PortableLadder");
        EnsureFolder("Assets/Art/Consumables & Utilities/Rope");

        // 1. Utility sprites, 4-stage breakable floor visual feedback and the installed deployable parts.
        //    Utility sprites and deployable parts keep their final art when the PNG already exists (placeholders are
        //    only generated when missing); the BreakableFloor placeholders are still regenerated on every run.
        Sprite squareSprite = CreateOrLoadPixelSprite(WhiteSquarePngPath, BuildSquarePixels());
        Sprite ladderBase = CreateOrLoadPixelSprite(LadderBasePngPath, BuildLadderPixels());
        Sprite ladderIcon = CreateOrLoadPixelSprite(LadderIconPngPath, BuildLadderPixels());
        Sprite ropeBase = CreateOrLoadPixelSprite(RopeBasePngPath, BuildRopePixels());
        Sprite ropeIcon = CreateOrLoadPixelSprite(RopeIconPngPath, BuildRopePixels());
        Sprite bfIntact = CreateOrLoadPixelSprite32(BreakableIntactPngPath, BuildBreakableFloorPixels(stage: 0));
        Sprite bfCracked1 = CreateOrLoadPixelSprite32(BreakableCracked1PngPath, BuildBreakableFloorPixels(stage: 1));
        Sprite bfCracked2 = CreateOrLoadPixelSprite32(BreakableCracked2PngPath, BuildBreakableFloorPixels(stage: 2));
        Sprite bfBrokenPit = CreateOrLoadPixelSprite32(BreakableBrokenPitPngPath, BuildBreakableFloorPixels(stage: 3));
        Sprite ladderUpperSprite = CreateOrLoadPixelSpriteRect(LadderUpperPngPath, DeployablePartWidthPx, DeployablePartHeightPx, BuildDeployableLadderPixels(isUpperPart: true), preserveExisting: true);
        Sprite ladderLowerSprite = CreateOrLoadPixelSpriteRect(LadderLowerPngPath, DeployablePartWidthPx, DeployablePartHeightPx, BuildDeployableLadderPixels(isUpperPart: false), preserveExisting: true);
        Sprite ropeUpperSprite = CreateOrLoadPixelSpriteRect(RopeUpperPngPath, DeployablePartWidthPx, DeployablePartHeightPx, BuildDeployableHangingRopePixels(isUpperPart: true), preserveExisting: true);
        Sprite ropeLowerSprite = CreateOrLoadPixelSpriteRect(RopeLowerPngPath, DeployablePartWidthPx, DeployablePartHeightPx, BuildDeployableHangingRopePixels(isUpperPart: false), preserveExisting: true);

        // 2. ElevationConfig
        ElevationConfig elevationConfig = CreateOrLoadElevationConfig();

        // 3. Utility LootDefinitions & Catalog registration (prices remain 0 until Docs 14/22 confirm merchant offers)
        LootDefinition ladderDef = CreateOrUpdateUtilityLootDefinition(
            LadderLootPath,
            ElevationUtilityItemIds.PortableLadder,
            "Escalera Portátil",
            "Se instala desde la cota superior en una abertura (1 cota). No apilable.",
            ladderIcon,
            ladderBase,
            35, 0, 0);

        LootDefinition ropeDef = CreateOrUpdateUtilityLootDefinition(
            RopeLootPath,
            ElevationUtilityItemIds.Rope,
            "Soga",
            "Se instala desde la cota superior en una abertura (1 a 2 cotas). No apilable.",
            ropeIcon,
            ropeBase,
            45, 0, 0);

        RegisterInLootCatalog(ladderDef, ropeDef);

        LootDefinition longBowDef = AssetDatabase.LoadAssetAtPath<LootDefinition>(LongBowLootPath);

        // 4. Prefabs
        GameObject breakableFloorPrefab = BuildBreakableFloorPrefab(
            elevationConfig, bfIntact ?? squareSprite, bfCracked1, bfCracked2, bfBrokenPit,
            ladderUpperSprite, ladderLowerSprite, ropeUpperSprite, ropeLowerSprite);
        GameObject ladderPickupPrefab = BuildLootPickupVariantPrefab(LadderPickupPrefabPath, ladderDef);
        GameObject ropePickupPrefab = BuildLootPickupVariantPrefab(RopePickupPrefabPath, ropeDef);
        GameObject longBowPickupPrefab = longBowDef != null
            ? BuildLootPickupVariantPrefab(LongBowPickupPrefabPath, longBowDef)
            : null;

        // 5. Wire existing prefabs cleanly
        WirePlayerPrefab(elevationConfig);
        WireEnemyPrefab("Assets/Prefabs/Enemies/NetworkEnemy.prefab", elevationConfig, EnemyVerticalCapabilities.TerrestrialStandard);
        WireEnemyPrefab("Assets/Prefabs/Enemies/NetworkEnemyRanged.prefab", elevationConfig, EnemyVerticalCapabilities.TerrestrialStandard);
        WireEnemyPrefab("Assets/Prefabs/Enemies/NetworkEnemySpecter.prefab", elevationConfig, EnemyVerticalCapabilities.SpecterStandard);
        WireWorldObjectElevation("Assets/Prefabs/LootPickup.prefab");
        WireWorldObjectElevation("Assets/Prefabs/LootContainer.prefab");
        WireWorldObjectElevation("Assets/Prefabs/Abilities/NetworkTrap.prefab");
        WireAudioManagerPrefab(elevationConfig);

        // 6. Build Catacombs-styled 3-level Test Scene (never mutates Systems.prefab or EditorBuildSettings)
        BuildElevationTestScene(
            elevationConfig,
            breakableFloorPrefab,
            ladderPickupPrefab,
            ropePickupPrefab,
            longBowPickupPrefab);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Fusion.Editor.NetworkProjectConfigUtilities.RebuildPrefabTable();
        Debug.Log("[US-94 Builder] Built Catacombs-styled CatacombsElevationTest.unity without altering Systems.prefab or Build Settings.");
    }

    public static void WireProductionElevationPrefabs()
    {
        ElevationConfig elevationConfig = CreateOrLoadElevationConfig();
        WirePlayerPrefab(elevationConfig);
        WireWorldObjectElevation("Assets/Prefabs/Abilities/NetworkTrap.prefab");
        WireWorldObjectElevation("Assets/Prefabs/LootPickup.prefab");
        WireWorldObjectElevation("Assets/Prefabs/LootContainer.prefab");
        WireAudioManagerPrefab(elevationConfig);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("[US-94 Builder] Wired production elevation components on NetworkPlayer, NetworkTrap, Loot, and AudioManager prefabs.");
    }

    private static TileBase LoadCatacombsTile(string fileName)
    {
        return AssetDatabase.LoadAssetAtPath<TileBase>(CatacombsTileDir + fileName);
    }

    private static Sprite LoadCatacombsTileSprite(string fileName)
    {
        Tile t = AssetDatabase.LoadAssetAtPath<Tile>(CatacombsTileDir + fileName);
        return t != null ? t.sprite : null;
    }

    private static void EnsureFolder(string assetFolderPath)
    {
        string[] parts = assetFolderPath.Split('/');
        string current = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            string next = current + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next))
            {
                AssetDatabase.CreateFolder(current, parts[i]);
            }
            current = next;
        }
    }

    private static Sprite CreateOrLoadPixelSprite(string assetPath, Color32[] pixels16x16)
    {
        if (!File.Exists(assetPath))
        {
            var tex = new Texture2D(16, 16, TextureFormat.RGBA32, false);
            tex.SetPixels32(pixels16x16);
            tex.Apply();
            File.WriteAllBytes(assetPath, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
        }

        if (AssetImporter.GetAtPath(assetPath) is TextureImporter importer)
        {
            bool dirty = false;
            if (importer.textureType != TextureImporterType.Sprite) { importer.textureType = TextureImporterType.Sprite; dirty = true; }
            if (importer.spriteImportMode != SpriteImportMode.Single) { importer.spriteImportMode = SpriteImportMode.Single; dirty = true; }
            if (!Mathf.Approximately(importer.spritePixelsPerUnit, 16f)) { importer.spritePixelsPerUnit = 16f; dirty = true; }
            if (importer.filterMode != FilterMode.Point) { importer.filterMode = FilterMode.Point; dirty = true; }
            if (importer.mipmapEnabled) { importer.mipmapEnabled = false; dirty = true; }
            if (importer.textureCompression != TextureImporterCompression.Uncompressed) { importer.textureCompression = TextureImporterCompression.Uncompressed; dirty = true; }
            if (!importer.alphaIsTransparency) { importer.alphaIsTransparency = true; dirty = true; }
            if (dirty) importer.SaveAndReimport();
        }

        return AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
    }

    private static Sprite CreateOrLoadPixelSprite32(string assetPath, Color32[] pixels32x32)
    {
        return CreateOrLoadPixelSpriteRect(assetPath, 32, 32, pixels32x32);
    }

    /// <summary>
    /// Embeds a bottom-up pixel array (Texture2D row order) into a larger transparent canvas without changing a pixel.
    /// <paramref name="offsetX"/> is the number of transparent columns left of the source and
    /// <paramref name="offsetTopRows"/> the number of transparent image rows above it.
    /// </summary>
    internal static Color32[] EmbedPixels(Color32[] source, int sourceWidth, int sourceHeight, int canvasWidth, int canvasHeight, int offsetX, int offsetTopRows)
    {
        var canvas = new Color32[canvasWidth * canvasHeight];
        int bottomMarginRows = canvasHeight - offsetTopRows - sourceHeight;
        for (int y = 0; y < sourceHeight; y++)
        {
            Array.Copy(source, y * sourceWidth, canvas, (bottomMarginRows + y) * canvasWidth + offsetX, sourceWidth);
        }

        return canvas;
    }

    /// <summary>
    /// Writes the procedural PNG and enforces the sprite import settings. With <paramref name="preserveExisting"/>
    /// an existing PNG is left byte-for-byte untouched (final hand-drawn art) and only its import settings are enforced;
    /// a missing PNG is still generated from <paramref name="pixels"/>.
    /// </summary>
    internal static Sprite CreateOrLoadPixelSpriteRect(string assetPath, int width, int height, Color32[] pixels, bool preserveExisting = false)
    {
        if (preserveExisting && File.Exists(assetPath))
        {
            AssetDatabase.ImportAsset(assetPath);
        }
        else
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            tex.SetPixels32(pixels);
            tex.Apply();
            File.WriteAllBytes(assetPath, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
        }

        if (AssetImporter.GetAtPath(assetPath) is TextureImporter importer)
        {
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.spritePixelsPerUnit = 16f;
            importer.filterMode = FilterMode.Point;
            importer.mipmapEnabled = false;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.alphaIsTransparency = true;
            importer.SaveAndReimport();
        }

        return AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
    }

    private static ElevationConfig CreateOrLoadElevationConfig()
    {
        ElevationConfig cfg = AssetDatabase.LoadAssetAtPath<ElevationConfig>(ConfigPath);
        if (cfg == null)
        {
            cfg = ScriptableObject.CreateInstance<ElevationConfig>();
            AssetDatabase.CreateAsset(cfg, ConfigPath);
        }

        var so = new SerializedObject(cfg);
        so.FindProperty("_cotaVerticalWorldUnits").floatValue = 3.5f;
        so.FindProperty("_fallDurationPerCotaSeconds").floatValue = 0.65f;
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(cfg);
        return cfg;
    }

    private static LootDefinition CreateOrUpdateUtilityLootDefinition(
        string path,
        string id,
        string displayName,
        string description,
        Sprite icon,
        Sprite worldSprite,
        int objectValue,
        int sellValue,
        int buyValue)
    {
        LootDefinition def = AssetDatabase.LoadAssetAtPath<LootDefinition>(path);
        if (def == null)
        {
            def = ScriptableObject.CreateInstance<LootDefinition>();
            AssetDatabase.CreateAsset(def, path);
        }

        var so = new SerializedObject(def);
        so.FindProperty("_id").stringValue = id;
        so.FindProperty("_displayName").stringValue = displayName;
        so.FindProperty("_description").stringValue = description;
        so.FindProperty("_icon").objectReferenceValue = icon;
        so.FindProperty("_worldSprite").objectReferenceValue = worldSprite;
        // Use intValue (NOT enumValueIndex!) because LootCategory has obsolete alias entries that shift enumValueIndex!
        so.FindProperty("_category").intValue = (int)LootCategory.Utility;
        so.FindProperty("_rarity").intValue = (int)LootRarity.Common;
        so.FindProperty("_objectValue").intValue = objectValue;
        so.FindProperty("_stackMax").intValue = 1;
        so.FindProperty("_maxTransportable").intValue = 0;
        so.FindProperty("_family").stringValue = "TraversalUtility";
        so.FindProperty("_tradable").boolValue = true;
        so.FindProperty("_canBeTransferred").boolValue = true;
        so.FindProperty("_canEnterDungeon").boolValue = true;
        so.FindProperty("_canBeFoundInDungeon").boolValue = true;
        so.FindProperty("_canBeDiscarded").boolValue = true;
        so.FindProperty("_canBeUsed").boolValue = true;
        so.FindProperty("_useMode").intValue = (int)ItemUseMode.Channeled;
        so.FindProperty("_quickSlotCompatible").boolValue = true;
        so.FindProperty("_extractionValuePerUnit").intValue = objectValue;
        so.FindProperty("_sellValuePerUnit").intValue = sellValue;
        so.FindProperty("_buyValuePerUnit").intValue = buyValue;
        so.FindProperty("_defaultPickupQuantity").intValue = 1;
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(def);

        if (!def.TryValidate(out string err))
            Debug.LogError($"[US-94 Builder] LootDefinition '{id}' validation failed: {err}");

        return def;
    }

    private static void RegisterInLootCatalog(params LootDefinition[] definitions)
    {
        LootDefinitionCatalog catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
        if (catalog == null) return;

        var so = new SerializedObject(catalog);
        SerializedProperty listProp = so.FindProperty("_definitions");
        var existing = new HashSet<UnityEngine.Object>();
        for (int i = 0; i < listProp.arraySize; i++)
            existing.Add(listProp.GetArrayElementAtIndex(i).objectReferenceValue);

        foreach (LootDefinition def in definitions)
        {
            if (def != null && !existing.Contains(def))
            {
                int idx = listProp.arraySize;
                listProp.InsertArrayElementAtIndex(idx);
                listProp.GetArrayElementAtIndex(idx).objectReferenceValue = def;
            }
        }

        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(catalog);
    }

    private static GameObject BuildBreakableFloorPrefab(
        ElevationConfig config,
        Sprite intactSprite,
        Sprite cracked1Sprite,
        Sprite cracked2Sprite,
        Sprite brokenPitSprite,
        Sprite ladderUpperSprite,
        Sprite ladderLowerSprite,
        Sprite ropeUpperSprite,
        Sprite ropeLowerSprite)
    {
        Material litMat = AssetDatabase.LoadAssetAtPath<Material>(SpriteLitMatPath);
        var root = new GameObject("BreakableFloor");
        try
        {
            root.AddComponent<NetworkObject>();
            var bf = root.AddComponent<NetworkBreakableFloor>();
            var conn = root.AddComponent<NetworkDeployableConnection>();
            var bfVisual = root.AddComponent<BreakableFloorVisualPresenter>();
            var connVisual = root.AddComponent<DeployableConnectionVisualPresenter>();

            var visualGo = new GameObject("SurfaceVisual");
            visualGo.transform.SetParent(root.transform, false);
            visualGo.transform.localScale = Vector3.one; // 32px @ 16 PPU = exact 2x2 footprint!
            var sr = visualGo.AddComponent<SpriteRenderer>();
            sr.sprite = intactSprite;
            if (litMat != null) sr.sharedMaterial = litMat;
            sr.color = Color.white;
            sr.sortingLayerName = "Floor";
            sr.sortingOrder = 25;

            var blockerGo = new GameObject("OpenEdgeBlocker");
            blockerGo.transform.SetParent(root.transform, false);
            blockerGo.layer = LayerMask.NameToLayer("WorldCollision");
            var blockerCol = blockerGo.AddComponent<BoxCollider2D>();
            blockerCol.size = new Vector2(1.9f, 1.9f);
            blockerCol.enabled = false;

            var receptorGo = new GameObject("Receptor");
            receptorGo.transform.SetParent(root.transform, false);
            receptorGo.transform.localPosition = Vector3.zero; // Exact same XY underneath the hole!
            var receptor = receptorGo.AddComponent<ElevationReceptorMarker>();
            receptor.Configure(0, ElevationBand.Base, hasSafeStructuralExit: true, isInsideExtractionZone: false);

            // Split-view Portable Ladder visuals. Every part is a 32x64 sprite (2x4 tiles) at the prefab origin, world y -2.0..+2.0;
            // the art keeps its exact old world position inside that canvas (both parts' top row at world y=+1.50, image row 8),
            // so upper & lower rungs still lock pixel-for-pixel:
            // - UpperPart (art in image rows 8-47): iron hooks + upper rungs entering dark pit
            // - LowerPart (art in image rows 8-55): full lower ladder up to exact upper floor rim!
            SpriteRenderer ladderUpperSr = CreateDeployablePart(root.transform, "PortableLadder_UpperPart", ladderUpperSprite, litMat, Vector3.zero, "Floor", 28);
            SpriteRenderer ladderLowerSr = CreateDeployablePart(root.transform, "PortableLadder_LowerPart", ladderLowerSprite, litMat, Vector3.zero, "Floor", 16);

            // Split-view Hanging Rope visuals (NEVER coiled — pixel-locked to exact y=+1.50 upper rim!):
            SpriteRenderer ropeUpperSr = CreateDeployablePart(root.transform, "Rope_UpperPart", ropeUpperSprite, litMat, Vector3.zero, "Floor", 28);
            SpriteRenderer ropeLowerSr = CreateDeployablePart(root.transform, "Rope_LowerPart", ropeLowerSprite, litMat, Vector3.zero, "Floor", 16);

            var soBf = new SerializedObject(bf);
            soBf.FindProperty("_config").objectReferenceValue = config;
            soBf.FindProperty("_upperBand").intValue = (int)ElevationBand.Upper;
            soBf.FindProperty("_lowerBand").intValue = (int)ElevationBand.Base;
            soBf.FindProperty("_receptor").objectReferenceValue = receptor;
            soBf.FindProperty("_footprintHalfExtents").vector2Value = new Vector2(1.0f, 1.0f);
            soBf.FindProperty("_openEdgeBlockerCollider").objectReferenceValue = blockerCol;
            soBf.FindProperty("_blockWalkInWhenBroken").boolValue = false;
            soBf.FindProperty("_startActiveByDefault").boolValue = true;
            soBf.ApplyModifiedPropertiesWithoutUndo();

            var soConn = new SerializedObject(conn);
            soConn.FindProperty("_config").objectReferenceValue = config;
            soConn.FindProperty("_breakableFloor").objectReferenceValue = bf;
            soConn.FindProperty("_upperBand").intValue = (int)ElevationBand.Upper;
            soConn.FindProperty("_lowerBand").intValue = (int)ElevationBand.Base;
            soConn.FindProperty("_lowerReceptor").objectReferenceValue = receptor;
            soConn.ApplyModifiedPropertiesWithoutUndo();

            var soBfVis = new SerializedObject(bfVisual);
            soBfVis.FindProperty("_floor").objectReferenceValue = bf;
            soBfVis.FindProperty("_surfaceRenderer").objectReferenceValue = sr;
            soBfVis.FindProperty("_intactSprite").objectReferenceValue = intactSprite;
            soBfVis.FindProperty("_crackedLightSprite").objectReferenceValue = cracked1Sprite;
            soBfVis.FindProperty("_crackedHeavySprite").objectReferenceValue = cracked2Sprite;
            soBfVis.FindProperty("_brokenPitSprite").objectReferenceValue = brokenPitSprite;
            soBfVis.ApplyModifiedPropertiesWithoutUndo();

            var soConnVis = new SerializedObject(connVisual);
            soConnVis.FindProperty("_connection").objectReferenceValue = conn;
            soConnVis.FindProperty("_portableLadderUpperPart").objectReferenceValue = ladderUpperSr;
            soConnVis.FindProperty("_portableLadderLowerPart").objectReferenceValue = ladderLowerSr;
            soConnVis.FindProperty("_ropeUpperPart").objectReferenceValue = ropeUpperSr;
            soConnVis.FindProperty("_ropeLowerPart").objectReferenceValue = ropeLowerSr;
            soConnVis.ApplyModifiedPropertiesWithoutUndo();

            return PrefabUtility.SaveAsPrefabAsset(root, BreakableFloorPrefabPath);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    private static SpriteRenderer CreateDeployablePart(
        Transform parent,
        string name,
        Sprite sprite,
        Material mat,
        Vector3 localPos,
        string sortingLayer,
        int sortingOrder)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.transform.localScale = Vector3.one;
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sprite;
        if (mat != null) sr.sharedMaterial = mat;
        sr.sortingLayerName = sortingLayer;
        sr.sortingOrder = sortingOrder;
        go.SetActive(false);
        return sr;
    }

    private static GameObject BuildLootPickupVariantPrefab(string prefabPath, LootDefinition def)
    {
        GameObject basePrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/LootPickup.prefab");
        if (basePrefab == null || def == null) return null;

        GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(basePrefab);
        try
        {
            var pickup = instance.GetComponent<NetworkLootPickup>();
            if (pickup != null)
            {
                var so = new SerializedObject(pickup);
                SerializedProperty defProp = so.FindProperty("_lootDefinition");
                if (defProp != null) defProp.objectReferenceValue = def;
                SerializedProperty qtyProp = so.FindProperty("_quantity");
                if (qtyProp != null) qtyProp.intValue = 1;
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            if (instance.GetComponent<WorldObjectElevation>() == null)
                instance.AddComponent<WorldObjectElevation>();

            return PrefabUtility.SaveAsPrefabAsset(instance, prefabPath);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(instance);
        }
    }

    private static void WirePlayerPrefab(ElevationConfig config)
    {
        const string path = "Assets/Prefabs/NetworkPlayer.prefab";
        GameObject root = PrefabUtility.LoadPrefabContents(path);
        try
        {
            var elev = root.GetComponent<EntityElevationNetworkController>() ?? root.AddComponent<EntityElevationNetworkController>();
            var soElev = new SerializedObject(elev);
            soElev.FindProperty("_config").objectReferenceValue = config;
            soElev.FindProperty("_initialBand").intValue = (int)ElevationBand.Base;
            soElev.FindProperty("_takesFallDamage").boolValue = true;
            soElev.ApplyModifiedPropertiesWithoutUndo();

            var presenter = root.GetComponent<EntityVerticalVisualPresenter>() ?? root.AddComponent<EntityVerticalVisualPresenter>();
            Transform visualChild = root.transform.Find("VisualRoot") ?? root.transform.Find("Body") ?? root.transform.Find("Visual");
            var soPres = new SerializedObject(presenter);
            soPres.FindProperty("_elevationController").objectReferenceValue = elev;
            if (visualChild != null) soPres.FindProperty("_visualRoot").objectReferenceValue = visualChild;
            soPres.FindProperty("_visualHeightOffsetPerCota").floatValue = 0.25f;
            soPres.FindProperty("_fallDropVisualHeightPerCota").floatValue = 0.65f;
            soPres.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, path);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static void WireEnemyPrefab(string path, ElevationConfig config, EnemyVerticalCapabilities capabilities)
    {
        if (!File.Exists(path)) return;
        GameObject root = PrefabUtility.LoadPrefabContents(path);
        try
        {
            var elev = root.GetComponent<EntityElevationNetworkController>() ?? root.AddComponent<EntityElevationNetworkController>();
            var soElev = new SerializedObject(elev);
            soElev.FindProperty("_config").objectReferenceValue = config;
            soElev.FindProperty("_initialBand").intValue = (int)ElevationBand.Base;
            soElev.FindProperty("_takesFallDamage").boolValue = capabilities.TakesFallDamage;
            soElev.ApplyModifiedPropertiesWithoutUndo();

            var ai = root.GetComponent<EnemyMovementAIController>();
            if (ai != null)
            {
                var soAi = new SerializedObject(ai);
                SerializedProperty capProp = soAi.FindProperty("_verticalCapabilities");
                if (capProp != null)
                {
                    capProp.FindPropertyRelative("CanUseStructuralStairs").boolValue = capabilities.CanUseStructuralStairs;
                    capProp.FindPropertyRelative("CanUsePortableLadder").boolValue = capabilities.CanUsePortableLadder;
                    capProp.FindPropertyRelative("CanUseRope").boolValue = capabilities.CanUseRope;
                    capProp.FindPropertyRelative("CanWearAndBreakFloor").boolValue = capabilities.CanWearAndBreakFloor;
                    capProp.FindPropertyRelative("CanVoluntarilyDescendOpening").boolValue = capabilities.CanVoluntarilyDescendOpening;
                    capProp.FindPropertyRelative("TakesFallDamage").boolValue = capabilities.TakesFallDamage;
                    capProp.FindPropertyRelative("CanChangeElevationFreely").boolValue = capabilities.CanChangeElevationFreely;
                }
                soAi.ApplyModifiedPropertiesWithoutUndo();
            }

            PrefabUtility.SaveAsPrefabAsset(root, path);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static void WireWorldObjectElevation(string path)
    {
        if (!File.Exists(path)) return;
        GameObject root = PrefabUtility.LoadPrefabContents(path);
        try
        {
            if (root.GetComponent<WorldObjectElevation>() == null)
            {
                root.AddComponent<WorldObjectElevation>();
                PrefabUtility.SaveAsPrefabAsset(root, path);
            }
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static void WireAudioManagerPrefab(ElevationConfig config)
    {
        const string path = "Assets/Prefabs/Audio/AudioManager.prefab";
        if (!File.Exists(path)) return;
        GameObject root = PrefabUtility.LoadPrefabContents(path);
        try
        {
            var mgr = root.GetComponent<AudioManager>();
            if (mgr != null)
            {
                var so = new SerializedObject(mgr);
                so.FindProperty("_elevationConfig").objectReferenceValue = config;
                so.ApplyModifiedPropertiesWithoutUndo();
                PrefabUtility.SaveAsPrefabAsset(root, path);
            }
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static void BuildElevationTestScene(
        ElevationConfig config,
        GameObject breakableFloorPrefab,
        GameObject ladderPickupPrefab,
        GameObject ropePickupPrefab,
        GameObject longBowPickupPrefab)
    {
        // Load canonical Raid reference asset paths read-only from Gameplay.unity BEFORE NewScene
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
                    spawnManagerJson = EditorJsonUtility.ToJson(sm);
            }
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(refScene);
        }

        // Create the new scene FIRST — NewScene(Single) unloads unreferenced ScriptableObjects (like Tile assets)!
        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        // Reload all ScriptableObjects, Prefabs, Materials, and Catacombs Tile assets AFTER NewScene
        config = AssetDatabase.LoadAssetAtPath<ElevationConfig>(ConfigPath);
        breakableFloorPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(BreakableFloorPrefabPath);
        ladderPickupPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(LadderPickupPrefabPath);
        ropePickupPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RopePickupPrefabPath);
        longBowPickupPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(LongBowPickupPrefabPath);
        PathfindingGridConfig pathConfig = !string.IsNullOrEmpty(pathConfigPath) ? AssetDatabase.LoadAssetAtPath<PathfindingGridConfig>(pathConfigPath) : null;
        VisionFogSettings fogSettings = !string.IsNullOrEmpty(fogSettingsPath) ? AssetDatabase.LoadAssetAtPath<VisionFogSettings>(fogSettingsPath) : null;
        Material fogMaskMat = !string.IsNullOrEmpty(fogMaskMatPath) ? AssetDatabase.LoadAssetAtPath<Material>(fogMaskMatPath) : null;
        Material fogQuadMat = !string.IsNullOrEmpty(fogQuadMatPath) ? AssetDatabase.LoadAssetAtPath<Material>(fogQuadMatPath) : null;

        // Load real Catacombs tileset assets
        Material spriteLitMat = AssetDatabase.LoadAssetAtPath<Material>(SpriteLitMatPath);
        TileBase floorBase = LoadCatacombsTile("Catacombs-FloorVariantsTileset_6.asset");
        TileBase[] floorVariants = new[]
        {
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_2.asset"),
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_39.asset"),
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_41.asset"),
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_44.asset"),
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_46.asset"),
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_48.asset"),
            LoadCatacombsTile("Catacombs-FloorVariantsTileset_50.asset")
        };

        // Authentic Catacombs 4-row stone wall tiles (top -> bottom) + solid dark interior fill
        TileBase wallRowTop = LoadCatacombsTile("Catacombs-Atlas_712.asset");
        TileBase wallRowUpperMid = LoadCatacombsTile("Catacombs-Atlas_734.asset");
        TileBase wallRowLowerMid = LoadCatacombsTile("Catacombs-Atlas_756.asset");
        TileBase wallRowBottom = LoadCatacombsTile("Catacombs-Atlas_773.asset");
        TileBase wallSolidFill = LoadCatacombsTile("Catacombs-Atlas_1206.asset");

        // Authentic Catacombs 4x5 retaining cliff / terrace drop edge tiles
        TileBase[] cliffRows = new[]
        {
            LoadCatacombsTile("Catacombs-Atlas_1458.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1438.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1414.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1386.asset")
        };

        // Authentic Catacombs 4x5 staircase tiles (bottom row 0 -> top row 4)
        TileBase[,] stairTiles = new TileBase[5, 4]
        {
            { LoadCatacombsTile("Catacombs-Atlas_1470.asset"), LoadCatacombsTile("Catacombs-Atlas_1471.asset"), LoadCatacombsTile("Catacombs-Atlas_1471.asset"), LoadCatacombsTile("Catacombs-Atlas_1472.asset") },
            { LoadCatacombsTile("Catacombs-Atlas_1454.asset"), LoadCatacombsTile("Catacombs-Atlas_1455.asset"), LoadCatacombsTile("Catacombs-Atlas_1455.asset"), LoadCatacombsTile("Catacombs-Atlas_1456.asset") },
            { LoadCatacombsTile("Catacombs-Atlas_1434.asset"), LoadCatacombsTile("Catacombs-Atlas_1435.asset"), LoadCatacombsTile("Catacombs-Atlas_1435.asset"), LoadCatacombsTile("Catacombs-Atlas_1436.asset") },
            { LoadCatacombsTile("Catacombs-Atlas_1410.asset"), LoadCatacombsTile("Catacombs-Atlas_1411.asset"), LoadCatacombsTile("Catacombs-Atlas_1411.asset"), LoadCatacombsTile("Catacombs-Atlas_1412.asset") },
            { LoadCatacombsTile("Catacombs-Atlas_1382.asset"), LoadCatacombsTile("Catacombs-Atlas_1383.asset"), LoadCatacombsTile("Catacombs-Atlas_1383.asset"), LoadCatacombsTile("Catacombs-Atlas_1384.asset") }
        };

        TileBase[] stairLeftEdge = new[]
        {
            LoadCatacombsTile("Catacombs-Atlas_1469.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1453.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1433.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1409.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1381.asset")
        };
        TileBase[] stairRightEdge = new[]
        {
            LoadCatacombsTile("Catacombs-Atlas_1473.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1457.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1437.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1413.asset"),
            LoadCatacombsTile("Catacombs-Atlas_1385.asset")
        };

        if (floorBase == null || wallRowBottom == null || wallSolidFill == null || cliffRows[0] == null || stairTiles[0, 0] == null)
        {
            throw new InvalidOperationException("[US-94 Builder] Failed to load required Catacombs Tile assets from " + CatacombsTileDir);
        }

        // 1. Core Audio / Camera / Input / Visibility / Light / EventSystem
        InstantiatePrefabIfExists("Assets/Prefabs/Audio/AudioManager.prefab");
        InstantiatePrefabIfExists("Assets/Prefabs/Audio/WwiseGlobal.prefab");
        GameObject musicGo = InstantiatePrefabIfExists("Assets/Prefabs/Audio/SceneMusic.prefab");
        if (musicGo != null && musicGo.TryGetComponent(out SceneMusicPresenter musicPresenter))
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
            camGo.transform.position = new Vector3(-5f, -3f, -10f);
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
        globalLight.intensity = 0.72f;

        // 2. Real Catacombs Grid & TRUE VERTICALLY STACKED 3-Level Arena (x: -12..12, y: -12..12)
        //    - NW (x:-12..-1, y:  2..12): Open Z0 Spawn Courtyard (Sanctuary + LongBow + Chest)
        //    - SE (x:  0..12, y:-12.. 1): Open Z0 Combat Hall (Ranged Enemy + Stair Up to Z+1)
        //    - SW (x:-12..-1, y:-12..-3): STACKED Z0 OVER Z-1 (Floor_Z0_Over_Z-1 IS the roof of Z-1!)
        //    - NE (x:  1..12, y:  2..12): STACKED Z+1 OVER Z0 (Floor_Z+1_Upper IS the roof of Z0 NE!)
        int worldColLayer = LayerMask.NameToLayer("WorldCollision");
        var gridGo = new GameObject("Grid");
        gridGo.AddComponent<Grid>();
        var arenaRoot = new GameObject("ElevationSystems");

        // 2a. Outer Perimeter Walls (SpansAllBands — seals the 25x25 Catacombs arena on all cotas)
        Tilemap outerWalls = CreateTilemap(gridGo.transform, "Walls_Outer_AllBands", "Walls", 2, worldColLayer, spriteLitMat, true, Color.white);
        outerWalls.gameObject.AddComponent<ElevationSurfaceCollider>().Configure(0, ElevationBand.Base, spansAllBands: true);
        PaintHorizontalStoneWall(outerWalls, -13, 13, 13, wallRowBottom, wallRowLowerMid, wallRowUpperMid, wallRowTop);
        PaintHorizontalStoneWall(outerWalls, -13, 13, -16, wallRowBottom, wallRowLowerMid, wallRowUpperMid, wallRowTop);
        PaintSolidRect(outerWalls, -14, -13, -16, 16, wallSolidFill);
        PaintSolidRect(outerWalls, 13, 14, -16, 16, wallSolidFill);

        // 2b. Z-1 Lower Crypt (SW: x:-12..-1, y:-12..-1) — sits DIRECTLY UNDER Floor_Z0_Over_Z-1!
        Tilemap floorLower = CreateTilemap(gridGo.transform, "Floor_Z-1_Lower", "Floor", 0, 0, spriteLitMat, false, new Color(0.72f, 0.78f, 0.94f, 1f));
        PaintCatacombsFloorRect(floorLower, -12, -1, -12, -1, floorBase, floorVariants, 11);

        Tilemap wallsLower = CreateTilemap(gridGo.transform, "Walls_Z-1_Lower", "Walls", 0, worldColLayer, spriteLitMat, true, new Color(0.78f, 0.84f, 0.96f, 1f));
        wallsLower.gameObject.AddComponent<ElevationSurfaceCollider>().Configure(0, ElevationBand.Lower, spansAllBands: false);
        PaintSolidRect(wallsLower, 0, 0, -12, -1, wallSolidFill); // East crypt wall (Lower-only)
        PaintSolidRect(wallsLower, -12, -9, -1, -1, wallRowBottom); // North crypt wall West of stair (Lower-only)
        PaintSolidRect(wallsLower, -4, 0, -1, -1, wallRowBottom);   // North crypt wall East of stair (Lower-only)

        // 2c. Z0 Base Open Floor (NW Courtyard + West Stair Bypass + ENTIRE East Half incl. underneath Z+1!)
        Tilemap floorBaseOpen = CreateTilemap(gridGo.transform, "Floor_Z0_Open", "Floor", 10, 0, spriteLitMat, false, Color.white);
        PaintCatacombsFloorRect(floorBaseOpen, -12, -1, 2, 12, floorBase, floorVariants, 23);     // NW Spawn Courtyard
        PaintCatacombsFloorRect(floorBaseOpen, -12, -9, -2, 1, floorBase, floorVariants, 29);    // West bypass around Z-1 stair
        PaintCatacombsFloorRect(floorBaseOpen, -4, -1, -2, 1, floorBase, floorVariants, 31);     // Center bypass around Z-1 stair
        PaintCatacombsFloorRect(floorBaseOpen, 0, 12, -12, 12, floorBase, floorVariants, 37);    // ENTIRE East half (SE + under NE Z+1!)

        // 2d. Z0 Floor OVER Z-1 (SW: x:-12..-1, y:-12..-3) — acts as Z0 floor AND Z-1 ceiling (DynamicOcclusionSector!)
        Tilemap floorBaseOverLower = CreateTilemap(gridGo.transform, "Floor_Z0_Over_Z-1", "Floor", 10, 0, spriteLitMat, false, Color.white);
        PaintCatacombsFloorRect(floorBaseOverLower, -12, -1, -12, -3, floorBase, floorVariants, 41);

        // Z0-only south stairwell railing so Z0 players don't walk off the back edge of the Z-1 stair
        Tilemap wallsBaseOverLower = CreateTilemap(gridGo.transform, "Walls_Z0_Over_Z-1", "Walls", 11, worldColLayer, spriteLitMat, true, Color.white);
        wallsBaseOverLower.gameObject.AddComponent<ElevationSurfaceCollider>().Configure(0, ElevationBand.Base, spansAllBands: false);
        PaintSolidRect(wallsBaseOverLower, -8, -5, -3, -3, wallRowTop);

        // 2e. Z+1 Upper Mezzanine (NE: x:1..12, y:2..12) — sits DIRECTLY OVER Z0 NE floor and acts as its ceiling!
        Tilemap floorUpper = CreateTilemap(gridGo.transform, "Floor_Z+1_Upper", "Floor", 20, 0, spriteLitMat, false, new Color(1.0f, 0.94f, 0.84f, 1f));
        PaintCatacombsFloorRect(floorUpper, 1, 12, 2, 12, floorBase, floorVariants, 53);

        // Upper-only parapet walls along West (x=1) & South (y=2, leaving stair gap x=4..7) — IGNORED when walking under Z+1 on Z0!
        Tilemap wallsUpper = CreateTilemap(gridGo.transform, "Walls_Z+1_Upper", "Walls", 21, worldColLayer, spriteLitMat, true, Color.white);
        wallsUpper.gameObject.AddComponent<ElevationSurfaceCollider>().Configure(0, ElevationBand.Upper, spansAllBands: false);
        PaintSolidRect(wallsUpper, 1, 1, 2, 12, wallSolidFill);      // West parapet of Z+1 balcony
        PaintSolidRect(wallsUpper, 1, 3, 2, 2, wallRowBottom);       // South parapet West of stair
        PaintSolidRect(wallsUpper, 8, 12, 2, 2, wallRowBottom);      // South parapet East of stair

        // 2f. Real Catacombs 4x5 Structural Staircases (North = Up, South = Down) + clean side trim & stair-underside blockers
        Tilemap accessStairs = CreateTilemap(gridGo.transform, "Access_Stairs", "Floor", 12, 0, spriteLitMat, false, Color.white);
        Tilemap stairTrimWalls = CreateTilemap(gridGo.transform, "Walls_StairTrim", "Walls", 12, worldColLayer, spriteLitMat, true, Color.white);
        stairTrimWalls.gameObject.AddComponent<ElevationSurfaceCollider>().Configure(0, ElevationBand.Base, spansAllBands: true);

        // Stair 1: Z-1 <-> Z0 at x:-8..-5, y:-2..2 (center X = -6.0)
        PaintCatacombsStair4x5(accessStairs, -8, -2, stairTiles);
        for (int r = 0; r < 5; r++)
        {
            stairTrimWalls.SetTile(new Vector3Int(-9, -2 + r, 0), stairLeftEdge[r]);
            stairTrimWalls.SetTile(new Vector3Int(-4, -2 + r, 0), stairRightEdge[r]);
        }
        CreateStructuralStairZone(arenaRoot.transform, "StructuralStair_Z-1_to_Z0", ElevationBand.Lower, ElevationBand.Base, new Vector2(-6.0f, -2.0f), new Vector2(-6.0f, 2.5f), 2.0f);

        // Stair 2: Z0 <-> Z+1 at x:4..7, y:-2..2 (center X = 6.0)
        PaintCatacombsStair4x5(accessStairs, 4, -2, stairTiles);
        for (int r = 0; r < 4; r++) // Stop at y=1 so Z0 players have open headroom inside y:2..12 underneath Z+1!
        {
            stairTrimWalls.SetTile(new Vector3Int(3, -2 + r, 0), stairLeftEdge[r]);
            stairTrimWalls.SetTile(new Vector3Int(8, -2 + r, 0), stairRightEdge[r]);
        }
        // Z0-only stair-underside blocker at y=2 (x:4..7): prevents walking into the back of the Z0->Z+1 stairs from under Z+1,
        // while players climbing UP the stairs are already on Upper by y=1 and pass right over it!
        Tilemap stairUnderBlockerBase = CreateTilemap(gridGo.transform, "Walls_StairBack_Z0_Only", "Walls", 11, worldColLayer, spriteLitMat, true, Color.white);
        stairUnderBlockerBase.gameObject.AddComponent<ElevationSurfaceCollider>().Configure(0, ElevationBand.Base, spansAllBands: false);
        PaintSolidRect(stairUnderBlockerBase, 4, 7, 2, 2, wallRowTop);

        CreateStructuralStairZone(arenaRoot.transform, "StructuralStair_Z0_to_Z+1", ElevationBand.Base, ElevationBand.Upper, new Vector2(6.0f, -2.0f), new Vector2(6.0f, 2.5f), 2.0f);

        DeclareWalkableFloor(floorLower, ElevationBand.Lower, ElevationBand.Lower);
        DeclareWalkableFloor(floorBaseOpen, ElevationBand.Base, ElevationBand.Base);
        DeclareWalkableFloor(floorBaseOverLower, ElevationBand.Base, ElevationBand.Base);
        DeclareWalkableFloor(floorUpper, ElevationBand.Upper, ElevationBand.Upper);
        DeclareWalkableFloor(accessStairs, ElevationBand.Lower, ElevationBand.Upper);

        FinalizeTilemap(outerWalls);
        FinalizeTilemap(floorLower);
        FinalizeTilemap(wallsLower);
        FinalizeTilemap(floorBaseOpen);
        FinalizeTilemap(floorBaseOverLower);
        FinalizeTilemap(wallsBaseOverLower);
        FinalizeTilemap(floorUpper);
        FinalizeTilemap(wallsUpper);
        FinalizeTilemap(accessStairs);
        FinalizeTilemap(stairTrimWalls);
        FinalizeTilemap(stairUnderBlockerBase);

        // 3. Breakable Floors — receptors are CO-LOCATED at EXACT SAME XY so falls drop straight down under the hole!
        SpriteRenderer bfUpper1Sr = PlaceBreakableFloor(arenaRoot.transform, breakableFloorPrefab, "BreakableFloor_UpperToBase_East", 0, ElevationBand.Upper, ElevationBand.Base, new Vector2(9f, 7f), new Vector2(9f, 7f), sortingOrder: 25);
        SpriteRenderer bfUpper2Sr = PlaceBreakableFloor(arenaRoot.transform, breakableFloorPrefab, "BreakableFloor_UpperToBase_NearMelee", 1, ElevationBand.Upper, ElevationBand.Base, new Vector2(5f, 9f), new Vector2(5f, 9f), sortingOrder: 25);
        SpriteRenderer bfBase1Sr = PlaceBreakableFloor(arenaRoot.transform, breakableFloorPrefab, "BreakableFloor_BaseToLower_SW", 2, ElevationBand.Base, ElevationBand.Lower, new Vector2(-5f, -8f), new Vector2(-5f, -8f), sortingOrder: 15);

        // 4. Dynamic Occlusion Sectors — Upper floor IS the roof of Lower floor and fades out smoothly when walking underneath!
        CreateFloorOcclusionSector(
            "RoofSector_Z+1_Over_Z0_OcclusionSector",
            ElevationBand.Upper,
            center: new Vector2(6.5f, 7.0f),
            halfExtents: new Vector2(6.2f, 5.7f),
            renderers: new Renderer[]
            {
                floorUpper.GetComponent<TilemapRenderer>(),
                wallsUpper.GetComponent<TilemapRenderer>(),
                bfUpper1Sr,
                bfUpper2Sr
            },
            config);

        CreateFloorOcclusionSector(
            "RoofSector_Z0_Over_Z-1_OcclusionSector",
            ElevationBand.Base,
            center: new Vector2(-6.5f, -7.25f),
            halfExtents: new Vector2(6.2f, 5.4f),
            renderers: new Renderer[]
            {
                floorBaseOverLower.GetComponent<TilemapRenderer>(),
                wallsBaseOverLower.GetComponent<TilemapRenderer>(),
                bfBase1Sr
            },
            config);

        // Add Catacombs braziers for warm authentic lighting across all 3 stacked areas
        PlaceLightingProp("Assets/Prefabs/Lighting Props/Brazier.prefab", "Brazier_Z0_Spawn", new Vector2(-10f, 10f));
        PlaceLightingProp("Assets/Prefabs/Lighting Props/Brazier.prefab", "Brazier_Z0_ArenaSE", new Vector2(10f, -10f));
        PlaceLightingProp("Assets/Prefabs/Lighting Props/Brazier.prefab", "Brazier_Z+1_UpperNE", new Vector2(10f, 11f));
        PlaceLightingProp("Assets/Prefabs/Lighting Props/Brazier.prefab", "Brazier_Z-1_LowerSW", new Vector2(-10f, -10f));

        // 5. Enemies requested: Ranged on Z0 intermediate, Melee on Z+1 upper near breakable floors (+ basic patrol routes)
        EnemyPatrolRoute rangedPatrol = CreatePatrolRoute(
            arenaRoot.transform,
            "PatrolRoute_Ranged_Z0",
            new[] { new Vector2(6f, -7f), new Vector2(10f, -7f), new Vector2(10f, -10f), new Vector2(3f, -10f) });
        EnemyPatrolRoute meleePatrol = CreatePatrolRoute(
            arenaRoot.transform,
            "PatrolRoute_Melee_Z+1",
            new[] { new Vector2(8f, 10f), new Vector2(10.5f, 10f), new Vector2(10.5f, 4.5f), new Vector2(4.5f, 5.5f) });

        PlaceSceneEnemy("Assets/Prefabs/Enemies/NetworkEnemyRanged.prefab", "Enemy_Ranged_Z0_Intermediate", new Vector2(6f, -7f), ElevationBand.Base, rangedPatrol);
        PlaceSceneEnemy("Assets/Prefabs/Enemies/NetworkEnemy.prefab", "Enemy_Melee_Z+1_UpperNearBreakable", new Vector2(8f, 10f), ElevationBand.Upper, meleePatrol);

        // 6. Pickables: LongBow ranged weapon right by Z0 spawn + Portable Ladder & Rope on Z+1 + LootContainer on Z0
        PlaceScenePickup(longBowPickupPrefab, "LootPickup_LongBow_Z0", new Vector2(-4f, 7f), ElevationBand.Base);
        PlaceScenePickup(ladderPickupPrefab, "LootPickup_PortableLadder_Upper", new Vector2(3f, 6f), ElevationBand.Upper);
        PlaceScenePickup(ropePickupPrefab, "LootPickup_Rope_Upper", new Vector2(3f, 10f), ElevationBand.Upper);

        GameObject containerGo = InstantiatePrefabIfExists("Assets/Prefabs/LootContainer.prefab");
        if (containerGo != null)
        {
            containerGo.name = "LootContainer_Z0";
            containerGo.transform.position = new Vector3(-10f, 5f, 0f);
        }

        // 7. Extraction Sanctuary & Player Spawns (Z0 Base NW Courtyard) + PathfindingGrid + NetworkSpawnManager
        GameObject sanctuary = InstantiatePrefabIfExists("Assets/Prefabs/ExtractionSanctuary.prefab");
        var playerSpawnPoints = new List<Transform>();
        if (sanctuary != null)
        {
            sanctuary.name = "ExtractionSanctuary_1";
            sanctuary.transform.position = new Vector3(-7f, 7f, 0f);
            for (int i = 1; i <= 4; i++)
            {
                Transform sp = sanctuary.transform.Find("Spawnpoint " + i);
                if (sp != null) playerSpawnPoints.Add(sp);
            }
        }
        if (mainCam != null)
        {
            camGo.transform.position = new Vector3(-7f, 7f, -10f);
        }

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
            EditorJsonUtility.FromJsonOverwrite(spawnManagerJson, spawnMgr);

        var spawnConfig = spawnMgrGo.AddComponent<NetworkSpawnSceneConfiguration>();
        var markersRoot = new GameObject("MapMarkers");
        var dummyLootMarker = new GameObject("Loot_1");
        dummyLootMarker.transform.SetParent(markersRoot.transform, false);
        dummyLootMarker.transform.position = new Vector3(-2f, -1f, 0f);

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
                areaPoints.GetArrayElementAtIndex(i).objectReferenceValue = playerSpawnPoints[i];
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

        // Assign unique deterministic SortKeys on scene NetworkObjects
        int sortKey = 100;
        foreach (NetworkObject no in UnityEngine.Object.FindObjectsByType<NetworkObject>(FindObjectsSortMode.None))
        {
            var soNo = new SerializedObject(no);
            SerializedProperty skProp = soNo.FindProperty("SortKey");
            if (skProp != null && skProp.intValue == 0)
            {
                skProp.intValue = sortKey++;
                soNo.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, TestScenePath);
    }

    private static void FinalizeTilemap(Tilemap tm)
    {
        if (tm == null) return;
        tm.CompressBounds();
        tm.RefreshAllTiles();
        EditorUtility.SetDirty(tm);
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

    private static void DeclareWalkableFloor(Tilemap tilemap, ElevationBand lowestBand, ElevationBand highestBand) =>
        tilemap.gameObject.AddComponent<WalkableFloorSurface>().Configure(tilemap, 0, lowestBand, highestBand);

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

    private static void PaintCliffStrip(Tilemap tm, int xMin, int xMax, int yBottom, TileBase[] cliffRows)
    {
        for (int x = xMin; x <= xMax; x++)
            for (int r = 0; r < cliffRows.Length; r++)
                tm.SetTile(new Vector3Int(x, yBottom + r, 0), cliffRows[r]);
    }

    private static void PaintCatacombsStair4x5(Tilemap tm, int xLeft, int yBottom, TileBase[,] stairTiles)
    {
        for (int r = 0; r < 5; r++)
            for (int c = 0; c < 4; c++)
                tm.SetTile(new Vector3Int(xLeft + c, yBottom + r, 0), stairTiles[r, c]);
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

    private static void PlaceLightingProp(string prefabPath, string name, Vector2 pos)
    {
        GameObject inst = InstantiatePrefabIfExists(prefabPath);
        if (inst == null) return;
        inst.name = name;
        inst.transform.position = new Vector3(pos.x, pos.y, 0f);
    }

    private static GameObject InstantiatePrefabIfExists(string assetPath)
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
        return prefab != null ? (GameObject)PrefabUtility.InstantiatePrefab(prefab) : null;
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
        int sortingOrder)
    {
        if (prefab == null) return null;
        GameObject inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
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

        // Align deployable UpperPart/LowerPart sorting orders with this hole's exact floor bands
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
            soBf.FindProperty("_blockWalkInWhenBroken").boolValue = false;
            soBf.FindProperty("_startActiveByDefault").boolValue = true;
            soBf.ApplyModifiedPropertiesWithoutUndo();
        }

        if (conn != null)
        {
            var soConn = new SerializedObject(conn);
            soConn.FindProperty("_upperBand").intValue = (int)upper;
            soConn.FindProperty("_lowerBand").intValue = (int)lower;
            soConn.ApplyModifiedPropertiesWithoutUndo();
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

    private static EnemyPatrolRoute CreatePatrolRoute(Transform parent, string name, Vector2[] points)
    {
        var routeGo = new GameObject(name);
        routeGo.transform.SetParent(parent, false);
        var route = routeGo.AddComponent<EnemyPatrolRoute>();

        var waypoints = new Transform[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            var wpGo = new GameObject("Waypoint_" + i);
            wpGo.transform.SetParent(routeGo.transform, false);
            wpGo.transform.position = new Vector3(points[i].x, points[i].y, 0f);
            waypoints[i] = wpGo.transform;
        }

        var so = new SerializedObject(route);
        SerializedProperty wpProp = so.FindProperty("_waypoints");
        wpProp.arraySize = waypoints.Length;
        for (int i = 0; i < waypoints.Length; i++)
        {
            wpProp.GetArrayElementAtIndex(i).objectReferenceValue = waypoints[i];
        }
        so.ApplyModifiedPropertiesWithoutUndo();
        return route;
    }

    private static void PlaceSceneEnemy(string prefabPath, string name, Vector2 pos, ElevationBand band, EnemyPatrolRoute patrolRoute = null)
    {
        GameObject inst = InstantiatePrefabIfExists(prefabPath);
        if (inst == null) return;
        inst.name = name;
        inst.transform.position = new Vector3(pos.x, pos.y, 0f);

        var elev = inst.GetComponent<EntityElevationNetworkController>();
        if (elev != null)
        {
            var so = new SerializedObject(elev);
            so.FindProperty("_initialBand").intValue = (int)band;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        var ai = inst.GetComponent<EnemyMovementAIController>();
        if (ai != null && patrolRoute != null)
        {
            var soAi = new SerializedObject(ai);
            SerializedProperty patrolProp = soAi.FindProperty("_patrolRoute");
            if (patrolProp != null)
            {
                patrolProp.objectReferenceValue = patrolRoute;
                soAi.ApplyModifiedPropertiesWithoutUndo();
            }
        }
    }

    private static void PlaceScenePickup(GameObject prefab, string name, Vector2 pos, ElevationBand band)
    {
        if (prefab == null) return;
        GameObject inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        inst.name = name;
        inst.transform.position = new Vector3(pos.x, pos.y, 0f);
        var elev = inst.GetComponent<WorldObjectElevation>();
        if (elev != null)
        {
            var so = new SerializedObject(elev);
            so.FindProperty("_initialBand").intValue = (int)band;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }

    private static Color32[] BuildSquarePixels()
    {
        var pixels = new Color32[16 * 16];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
                pixels[y * 16 + x] = (x == 0 || y == 0 || x == 15 || y == 15)
                    ? new Color32(220, 220, 220, 255)
                    : new Color32(255, 255, 255, 255);
        return pixels;
    }

    private static Color32[] BuildLadderPixels()
    {
        var pixels = new Color32[16 * 16];
        var wood = new Color32(176, 122, 68, 255);
        var dark = new Color32(110, 72, 36, 255);
        for (int y = 1; y <= 14; y++)
        {
            pixels[y * 16 + 4] = dark;
            pixels[y * 16 + 5] = wood;
            pixels[y * 16 + 10] = wood;
            pixels[y * 16 + 11] = dark;
            if (y == 3 || y == 7 || y == 11)
                for (int x = 5; x <= 10; x++) pixels[y * 16 + x] = wood;
        }
        return pixels;
    }

    private static Color32[] BuildRopePixels()
    {
        var pixels = new Color32[16 * 16];
        var rope = new Color32(214, 184, 122, 255);
        var shade = new Color32(148, 120, 72, 255);
        for (int y = 2; y <= 13; y++)
            for (int x = 3; x <= 12; x++)
            {
                float r = Mathf.Sqrt((x - 7.5f) * (x - 7.5f) + (y - 7.5f) * (y - 7.5f));
                if (r >= 2.2f && r <= 5.2f)
                    pixels[y * 16 + x] = ((x + y) % 2 == 0) ? rope : shade;
            }
        return pixels;
    }

    /// <summary>
    /// Generates 4 crisp 32x32 pixel-art breakable-floor stages matching the Catacombs stone palette:
    /// stage 0 = Intact fragile stone slab (distinct dark seam border + faint hairline crack)
    /// stage 1 = Cracked Light (branching dark fissures)
    /// stage 2 = Cracked Heavy (deep dark fractures & missing stone chips)
    /// stage 3 = Broken Pit (unmistakable dark abyss hole surrounded by jagged broken stone rim)
    /// </summary>
    private static Color32[] BuildBreakableFloorPixels(int stage)
    {
        const int size = 32;
        var pixels = new Color32[size * size];

        var stoneBase = new Color32(138, 128, 114, 255);
        var stoneLight = new Color32(162, 150, 134, 255);
        var stoneDark = new Color32(94, 86, 76, 255);
        var rimBorder = new Color32(72, 62, 52, 255);
        var crackDark = new Color32(34, 28, 24, 255);
        var abyssOuter = new Color32(18, 16, 22, 255);
        var abyssCore = new Color32(6, 5, 10, 255);

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                bool isBorder = x <= 1 || y <= 1 || x >= size - 2 || y >= size - 2;
                bool isTileSeam = (x == 16 || y == 16) && stage < 3;
                int n = ((x * 37 + y * 17) ^ (x * y)) & 7;
                Color32 c = isBorder ? rimBorder : (n == 0 ? stoneLight : (n == 1 ? stoneDark : stoneBase));
                if (isTileSeam && !isBorder) c = stoneDark;

                float dx = x - 15.5f;
                float dy = y - 15.5f;
                float dist = Mathf.Sqrt(dx * dx + dy * dy);

                if (stage == 3)
                {
                    // Deep jagged dark pit with broken stone rim
                    float jagged = Mathf.Sin(Mathf.Atan2(dy, dx) * 7f) * 1.4f + Mathf.Cos(Mathf.Atan2(dy, dx) * 11f) * 0.9f;
                    float pitRadius = 11.5f + jagged;
                    if (dist < pitRadius - 2.2f)
                        c = abyssCore;
                    else if (dist < pitRadius)
                        c = abyssOuter;
                    else if (dist < pitRadius + 1.6f)
                        c = rimBorder;
                }
                else
                {
                    // Hairline center crack even at stage 0 so players recognize fragile slabs immediately
                    bool hairline = Mathf.Abs((x - 16) - (y - 16) / 2) <= 0 && x >= 11 && x <= 21 && y >= 10 && y <= 22;
                    if (hairline) c = stoneDark;

                    if (stage >= 1)
                    {
                        bool crackA = Mathf.Abs((x - 15) - (y - 16)) <= 0 && x >= 6 && x <= 25;
                        bool crackB = Mathf.Abs((x - 16) + (y - 15) / 2) <= 0 && y >= 7 && y <= 24;
                        if (crackA || crackB) c = crackDark;
                    }

                    if (stage >= 2)
                    {
                        bool crackC = Mathf.Abs((x - 15) - (y - 16)) <= 1 && x >= 4 && x <= 27;
                        bool crackD = Mathf.Abs((x - 16) + (y - 16)) <= 1 && x >= 5 && x <= 26;
                        bool crackE = Mathf.Abs(y - 15 - (x - 16) / 3) <= 0 && x >= 4 && x <= 28;
                        if (crackC || crackD || crackE) c = crackDark;
                        if (dist < 4.5f) c = abyssOuter;
                    }
                }

                pixels[y * size + x] = c;
            }
        }

        return pixels;
    }

    /// <summary>
    /// Placeholder pixels for an installed Portable Ladder part, only used when the PNG is missing (the final art is
    /// preserved): the legacy 24-px-wide art embedded in the 32x64 part canvas, UpperPart at image rows 8-47 and
    /// LowerPart at rows 8-55, centred horizontally.
    /// </summary>
    internal static Color32[] BuildDeployableLadderPixels(bool isUpperPart)
    {
        int legacyHeight = isUpperPart ? 40 : 48;
        return EmbedPixels(
            BuildLegacyDeployableLadderPixels(isUpperPart), 24, legacyHeight,
            DeployablePartWidthPx, DeployablePartHeightPx, (DeployablePartWidthPx - 24) / 2, DeployablePartTopMarginRows);
    }

    /// <summary>
    /// Legacy 24x40 / 24x48 placeholder art. Builds pixel-aligned split Portable Ladder segments sharing exact world-Y
    /// coordinates (worldPy = y + 8 for the UpperPart, y for the LowerPart; both top out at worldPy = 47, the exact upper
    /// rim y=+1.50, with identical rung phases).
    /// </summary>
    private static Color32[] BuildLegacyDeployableLadderPixels(bool isUpperPart)
    {
        int w = 24;
        int h = isUpperPart ? 40 : 48;
        var pixels = new Color32[w * h];

        var woodLight = new Color32(196, 140, 82, 255);
        var woodMid = new Color32(154, 102, 54, 255);
        var woodDark = new Color32(94, 58, 28, 255);
        var ironLight = new Color32(168, 174, 184, 255);
        var ironDark = new Color32(72, 76, 84, 255);
        var groundShadow = new Color32(12, 10, 16, 150);

        for (int y = 0; y < h; y++)
        {
            int worldPy = isUpperPart ? (y + 8) : y; // 0..47 maps identically to world y = -1.50..+1.50

            float depthAlpha = 1f;
            if (isUpperPart && y < 10) depthAlpha = Mathf.Clamp01(y / 10f);
            else if (!isUpperPart && worldPy > 38) depthAlpha = Mathf.Clamp01((47 - worldPy) / 9f);

            for (int x = 0; x < w; x++)
            {
                Color32 c = default;

                // Subtle ground shadow at base of LowerPart
                if (!isUpperPart && worldPy <= 3 && x >= 3 && x <= 20)
                {
                    c = groundShadow;
                }

                // Vertical wooden side rails (x = 5..7 and x = 16..18)
                bool leftRail = x >= 5 && x <= 7;
                bool rightRail = x >= 16 && x <= 18;
                bool inRailY = isUpperPart ? (y >= 1 && worldPy <= 45) : (worldPy >= 2 && worldPy <= 46);

                if ((leftRail || rightRail) && inRailY)
                {
                    bool edge = (x == 5 || x == 7 || x == 16 || x == 18);
                    c = edge ? woodDark : woodLight;
                }

                // Iron rim hooks at the top of UpperPart (worldPy = 42..47)
                if (isUpperPart && worldPy >= 42 && ((x >= 4 && x <= 8) || (x >= 15 && x <= 19)))
                {
                    c = (worldPy == 47 || x == 4 || x == 8 || x == 15 || x == 19) ? ironDark : ironLight;
                }

                // Horizontal rungs locked to worldPy so UpperPart & LowerPart align pixel-for-pixel!
                if (inRailY && x >= 7 && x <= 16 && worldPy >= 6 && worldPy <= 40)
                {
                    int mod = (worldPy - 6) % 6;
                    if (mod == 0) c = woodDark;
                    else if (mod == 1) c = woodLight;
                    else if (mod == 2) c = woodMid;
                }

                if (c.a > 0)
                {
                    c.a = (byte)Mathf.RoundToInt(c.a * depthAlpha);
                }
                pixels[y * w + x] = c;
            }
        }

        return pixels;
    }

    /// <summary>
    /// Placeholder pixels for an installed Hanging Rope part, only used when the PNG is missing (the final art is
    /// preserved): the legacy 20-px-wide art embedded in the 32x64 part canvas, UpperPart at image rows 8-47 and
    /// LowerPart at rows 8-55, centred horizontally.
    /// </summary>
    internal static Color32[] BuildDeployableHangingRopePixels(bool isUpperPart)
    {
        int legacyHeight = isUpperPart ? 40 : 48;
        return EmbedPixels(
            BuildLegacyDeployableHangingRopePixels(isUpperPart), 20, legacyHeight,
            DeployablePartWidthPx, DeployablePartHeightPx, (DeployablePartWidthPx - 20) / 2, DeployablePartTopMarginRows);
    }

    /// <summary>
    /// Legacy 20x40 / 20x48 placeholder art. Builds pixel-aligned split Hanging Rope segments sharing exact world-Y
    /// coordinates (worldPy = y + 8 for the UpperPart, y for the LowerPart).
    /// </summary>
    private static Color32[] BuildLegacyDeployableHangingRopePixels(bool isUpperPart)
    {
        int w = 20;
        int h = isUpperPart ? 40 : 48;
        var pixels = new Color32[w * h];

        var ropeLight = new Color32(226, 196, 134, 255);
        var ropeMid = new Color32(182, 148, 92, 255);
        var ropeDark = new Color32(114, 88, 50, 255);
        var ironLight = new Color32(166, 172, 182, 255);
        var ironDark = new Color32(66, 70, 78, 255);
        var groundShadow = new Color32(12, 10, 16, 130);

        for (int y = 0; y < h; y++)
        {
            int worldPy = isUpperPart ? (y + 8) : y;

            float depthAlpha = 1f;
            if (isUpperPart && y < 10) depthAlpha = Mathf.Clamp01(y / 10f);
            else if (!isUpperPart && worldPy > 38) depthAlpha = Mathf.Clamp01((47 - worldPy) / 9f);

            // Slight natural hang curve only at very bottom tail (worldPy < 10)
            int centerX = 10 + (!isUpperPart && worldPy < 10 ? Mathf.RoundToInt(Mathf.Sin(worldPy * 0.55f) * 0.8f) : 0);

            for (int x = 0; x < w; x++)
            {
                Color32 c = default;

                // Cast shadow below dangling end on lower floor
                if (!isUpperPart && worldPy >= 1 && worldPy <= 4 && Mathf.Abs(x - 10) <= 3)
                {
                    c = groundShadow;
                }

                // Main vertical braided rope shaft (braid pattern locked to worldPy!)
                bool inRopeY = isUpperPart ? (y >= 1 && worldPy <= 42) : (worldPy >= 5 && worldPy <= 46);
                int dx = x - centerX;
                if (inRopeY && Mathf.Abs(dx) <= 2)
                {
                    if (Mathf.Abs(dx) == 2)
                    {
                        c = ropeDark;
                    }
                    else
                    {
                        bool braidHighlight = ((worldPy + dx) & 3) < 2;
                        c = braidHighlight ? ropeLight : ropeMid;
                    }
                }

                // Climbing grip knots spaced cleanly along the rope (locked to worldPy)
                if (!isUpperPart && worldPy >= 10 && worldPy <= 38 && ((worldPy - 10) % 10) <= 2 && Mathf.Abs(dx) <= 3)
                {
                    c = (Mathf.Abs(dx) == 3 || ((worldPy - 10) % 10) == 0) ? ropeDark : ropeLight;
                }

                // Frayed dangling tail at very bottom of LowerPart (worldPy = 3..5)
                if (!isUpperPart && worldPy >= 3 && worldPy <= 5 && (x == centerX - 2 || x == centerX || x == centerX + 2))
                {
                    c = ropeMid;
                }

                // Heavy iron anchor piton & tied loop knot at top of UpperPart (worldPy = 40..47)
                if (isUpperPart && worldPy >= 40 && worldPy <= 46)
                {
                    if (worldPy >= 44 && Mathf.Abs(x - 10) <= 3)
                    {
                        c = (Mathf.Abs(x - 10) == 3 || worldPy == 46) ? ironDark : ironLight;
                    }
                    else if (worldPy >= 40 && worldPy <= 43 && Mathf.Abs(x - 10) <= 4)
                    {
                        c = (Mathf.Abs(x - 10) == 4) ? ropeDark : ropeLight;
                    }
                }

                if (c.a > 0)
                {
                    c.a = (byte)Mathf.RoundToInt(c.a * depthAlpha);
                }
                pixels[y * w + x] = c;
            }
        }

        return pixels;
    }
}
#endif
