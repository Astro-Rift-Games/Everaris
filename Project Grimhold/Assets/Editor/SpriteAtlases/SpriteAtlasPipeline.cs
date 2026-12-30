using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.U2D;
using Object = UnityEngine.Object;

/// <summary>
/// Single definition of the sprite atlases of <c>Assets/Art</c> (TASK-411): which sprites belong to each one, which stay loose and
/// why. <see cref="Audit"/> reports every difference between this definition and the project.
/// </summary>
public static class SpriteAtlasPipeline
{
    public const string ArtRoot = "Assets/Art";
    public const string AtlasFolder = "Assets/Art/Atlases";
    private const string SetsFolder = "Assets/Art/Character/Sets/Sets";
    private const int MaxPageSize = 4096;
    private const int Padding = 4;

    /// <summary>
    /// The first rule whose path contains the sprite decides. A sprite with a normal map and one without never share an atlas: the
    /// second would get an empty normal and be lit wrongly, so its atlas name takes the "_NoNormals" suffix.
    /// </summary>
    private static readonly (string Path, string Atlas)[] Rules =
    {
        // Loose on purpose (null atlas).
        ("Assets/Art/UI/Equipment/", null), // Equipment icons: the enhancement effects need the whole texture.
        ("Assets/Art/Treasures/TRE_WANDERER_EYE-Icon.png", null), // Also an equipment icon.
        ("Assets/Art/Weapons/Animations Spritesheets/", "Character_Base"),
        ("Assets/Art/Weapons/Shield/", "Character_Base"),
        ("Assets/Art/Weapons/", null), // The weapon sprites are also the equipment icons.
        ("Assets/Art/Props/Collapse/", null), // The rift kit reads the pixels of its textures.
        ("Assets/Art/UI/ScreenDamage/", null), // Its shader samples by texel of the whole texture.
        ("Assets/Art/UI/Charcoal/", null), // Already one sheet.
        ("Assets/Art/UI/UI.png", null), // Already one sheet.
        ("Assets/Art/UI/Enhancement/", null), // Drawn by the enhancement shader over whole textures.
        ("Assets/Art/Tilesets/", null), // Already one sheet for each tileset; ProvisionalTileset has its own atlas.
        ("Assets/Art/NPCs/", null), // One sheet for each Town NPC.
        ("Assets/Art/Character/Player-Shadow.png", null), // Not used and bilinear.

        ("Assets/Art/Character/", "Character_Base"),
        ("Assets/Art/Slime/", "Enemies"),
        ("Assets/Art/Skeletons/", "Enemies"),
        ("Assets/Art/Specter/", "Enemies"),
        ("Assets/Art/Props/", "World"),
        ("Assets/Art/Elevation/", "World"),
        ("Assets/Art/Projectiles/", "World"),
        ("Assets/Art/VFX/", "World"),
        ("Assets/Art/Consumables & Utilities/", "Loot"),
        ("Assets/Art/Loot/", "Loot"),
        ("Assets/Art/Treasures/", "Loot"),
        ("Assets/Art/UI/", "UI"),
    };

    /// <summary>Null when the sprite texture stays loose; throws when no rule covers it.</summary>
    public static string ResolveAtlas(string path, bool hasNormalMap)
    {
        string atlas;
        if (path.StartsWith(SetsFolder + "/", StringComparison.Ordinal))
        {
            // One atlas for each set: a raid only loads the sets that somebody wears.
            atlas = "Character_Set_" + path.Substring(SetsFolder.Length + 1).Split('/')[0];
        }
        else
        {
            int rule = Array.FindIndex(Rules, candidate => path.StartsWith(candidate.Path, StringComparison.Ordinal));
            if (rule < 0) throw new InvalidOperationException($"No sprite atlas rule covers '{path}'.");
            atlas = Rules[rule].Atlas;
        }

        return atlas == null || hasNormalMap ? atlas : atlas + "_NoNormals";
    }

    /// <summary>Differences between the definition and the project; empty when the pipeline is up to date.</summary>
    public static List<string> Audit()
    {
        var problems = new List<string>();
        Dictionary<string, List<string>> expected = CollectExpected(problems);
        string[] loose = FindLoose().ToArray();
        foreach ((string name, List<string> textures) in expected)
        {
            string path = AtlasPath(name);
            var atlas = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(path);
            if (atlas == null)
            {
                problems.Add($"{path} is missing: {textures.Count} sprite textures are loose. Run {MenuPath}.");
                continue;
            }

            AuditSettings(path, problems);
            string[] packables = atlas.GetPackables().Select(AssetDatabase.GetAssetPath).ToArray();
            if (packables.Any(string.IsNullOrEmpty)) problems.Add($"{name} has a missing packable. Run {MenuPath}.");
            foreach (string texture in textures)
                if (!packables.Any(packable => Covers(packable, texture))) problems.Add($"{texture} is not in {name}. Run {MenuPath}.");
            foreach ((string other, List<string> foreign) in expected)
                if (other != name)
                    foreach (string texture in foreign)
                        if (packables.Any(packable => Covers(packable, texture))) problems.Add($"{texture} belongs to {other}, not to {name}.");
            foreach (string texture in loose)
                if (packables.Any(packable => Covers(packable, texture))) problems.Add($"{texture} must stay loose, but it is in {name}.");
        }

        if (AssetDatabase.IsValidFolder(AtlasFolder))
            foreach (string guid in AssetDatabase.FindAssets("t:SpriteAtlas", new[] { AtlasFolder }))
            {
                string name = Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(guid));
                if (!expected.ContainsKey(name)) problems.Add($"{name} is not part of the definition.");
            }

        return problems;
    }

    private const string MenuPath = "Grimhold/Art/Rebuild Sprite Atlases";

    [MenuItem(MenuPath)]
    public static void Rebuild()
    {
        var problems = new List<string>();
        Dictionary<string, List<string>> expected = CollectExpected(problems);
        if (problems.Count > 0) throw new InvalidOperationException(string.Join("\n", problems));
        if (!AssetDatabase.IsValidFolder(AtlasFolder)) AssetDatabase.CreateFolder(ArtRoot, "Atlases");
        foreach ((string name, List<string> textures) in expected)
        {
            string path = AtlasPath(name);
            var asset = new SpriteAtlasAsset();
            asset.Add(ToPackables(name, textures, expected));
            SpriteAtlasAsset.Save(asset, path);
            Object.DestroyImmediate(asset);
            AssetDatabase.ImportAsset(path);
            var importer = (SpriteAtlasImporter)AssetImporter.GetAtPath(path);
            Configure(importer);
            importer.SaveAndReimport();
        }

        SpriteAtlasUtility.PackAllAtlases(EditorUserBuildSettings.activeBuildTarget);
        foreach (string problem in Audit()) Debug.LogError("[SpriteAtlasPipeline] " + problem);
    }

    private static string AtlasPath(string name) => $"{AtlasFolder}/{name}.spriteatlasv2";

    /// <summary>The sprites that each atlas must pack, counted from the import settings of its textures.</summary>
    public static Dictionary<string, int> CountExpectedSprites()
    {
        var factories = new UnityEditor.U2D.Sprites.SpriteDataProviderFactories();
        factories.Init();
        return CollectExpected(new List<string>()).ToDictionary(pair => pair.Key, pair => pair.Value.Sum(texture =>
        {
            var provider = factories.GetSpriteEditorDataProviderFromObject(AssetImporter.GetAtPath(texture));
            provider.InitSpriteEditorDataProvider();
            return provider.GetSpriteRects().Length;
        }));
    }

    private static Dictionary<string, List<string>> CollectExpected(List<string> problems)
    {
        var expected = new Dictionary<string, List<string>>();
        foreach (string path in AssetDatabase.FindAssets("t:Texture2D", new[] { ArtRoot }).Select(AssetDatabase.GUIDToAssetPath)
                     .Distinct().OrderBy(path => path, StringComparer.Ordinal))
        {
            if (AssetImporter.GetAtPath(path) is not TextureImporter { textureType: TextureImporterType.Sprite } importer) continue;
            string atlas;
            try
            {
                atlas = ResolveAtlas(path, importer.secondarySpriteTextures.Any(link => link.name == "_NormalMap" && link.texture != null));
            }
            catch (InvalidOperationException exception)
            {
                problems.Add(exception.Message);
                continue;
            }

            if (atlas == null) continue;
            if (importer.filterMode != FilterMode.Point) problems.Add($"{path} is not point filtered.");
            if (!expected.TryGetValue(atlas, out List<string> textures)) expected[atlas] = textures = new List<string>();
            textures.Add(path);
        }

        return expected;
    }

    /// <summary>Uses a folder when everything in it goes to the same atlas, so a new frame is packed without a rebuild.</summary>
    private static Object[] ToPackables(string name, List<string> textures, Dictionary<string, List<string>> expected)
    {
        var others = new HashSet<string>(expected.Where(pair => pair.Key != name).SelectMany(pair => pair.Value));
        others.UnionWith(FindLoose());
        var packables = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string texture in textures)
        {
            string packable = texture;
            for (string folder = Parent(texture); folder != ArtRoot && !others.Any(other => other.StartsWith(folder + "/", StringComparison.Ordinal));
                 folder = Parent(folder))
                packable = folder;
            packables.Add(packable);
        }

        return packables.Select(AssetDatabase.LoadAssetAtPath<Object>).ToArray();
    }

    private static IEnumerable<string> FindLoose() => AssetDatabase.FindAssets("t:Texture2D", new[] { ArtRoot })
        .Select(AssetDatabase.GUIDToAssetPath)
        .Where(path => AssetImporter.GetAtPath(path) is TextureImporter { textureType: TextureImporterType.Sprite } && ResolveAtlas(path, true) == null);

    private static bool Covers(string packable, string texture) =>
        packable == texture || texture.StartsWith(packable + "/", StringComparison.Ordinal);

    private static string Parent(string path) => path.Substring(0, path.LastIndexOf('/'));

    private static void Configure(SpriteAtlasImporter importer)
    {
        importer.includeInBuild = true;
        importer.packingSettings = new SpriteAtlasPackingSettings
        {
            blockOffset = 1,
            padding = Padding,
            enableRotation = false,
            enableTightPacking = false,
            enableAlphaDilation = false
        };
        importer.textureSettings = new SpriteAtlasTextureSettings
        {
            filterMode = FilterMode.Point,
            generateMipMaps = false,
            readable = false,
            sRGB = true,
            anisoLevel = 1
        };
        TextureImporterPlatformSettings platform = importer.GetPlatformSettings("DefaultTexturePlatform");
        platform.maxTextureSize = MaxPageSize;
        platform.textureCompression = TextureImporterCompression.Uncompressed;
        platform.crunchedCompression = false;
        importer.SetPlatformSettings(platform);
    }

    private static void AuditSettings(string path, List<string> problems)
    {
        if (AssetImporter.GetAtPath(path) is not SpriteAtlasImporter importer)
        {
            problems.Add($"{path} has no sprite atlas importer.");
            return;
        }

        SpriteAtlasPackingSettings packing = importer.packingSettings;
        if (packing.enableRotation || packing.enableTightPacking || packing.padding < Padding)
            problems.Add($"{path}: packing must have no rotation, no tight packing and a padding of at least {Padding}.");
        SpriteAtlasTextureSettings texture = importer.textureSettings;
        if (texture.filterMode != FilterMode.Point || texture.generateMipMaps || texture.readable)
            problems.Add($"{path}: pages must be point filtered, without mipmaps and not readable.");
        if (importer.GetPlatformSettings("DefaultTexturePlatform").textureCompression != TextureImporterCompression.Uncompressed)
            problems.Add($"{path}: pages must be uncompressed.");
        if (!importer.includeInBuild) problems.Add($"{path} is not included in the build.");
    }
}
