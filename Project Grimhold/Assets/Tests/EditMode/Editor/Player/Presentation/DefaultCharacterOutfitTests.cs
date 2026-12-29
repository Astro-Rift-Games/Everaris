using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Guards the visual-only default villager outfit: its art, its sprite mappings against the real base
/// sprites, the import settings that keep rects/pivots aligned, and its wiring on the Raid and Town player prefabs.
/// </summary>
public sealed class DefaultCharacterOutfitTests
{
    private const string OutfitAssetPath = "Assets/Scriptable Objects/DefaultCharacterOutfit.asset";
    private const string NetworkPlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
    private const string SocialPlayerPrefabPath = "Assets/Prefabs/SocialPlayer.prefab";
    private const string CharacterArtFolder = "Assets/Art/Character";
    private const string OutfitArtFolder = "Assets/Art/Character/DefaultOutfit";
    private const int ExpectedMappingsPerPart = 324;

    private static readonly string[] Directions = { "N", "NE", "NW", "S", "SE", "SW" };

    private static readonly (string Name, int FrameCount)[] Motions =
    {
        ("Idle", 6),
        ("Walk", 8),
        ("Sprint", 8),
        ("Knockback", 4),
        ("Downed_Enter", 8),
        ("Downed_Idle", 6),
        ("Downed_Move", 8),
        ("Downed_Recover", 5),
    };

    private const string Body = "Body";
    private const string Legs = "Legs";

    [Test]
    public void Asset_ExistsAtTheScriptableObjectConvention()
    {
        Assert.That(LoadOutfit(), Is.Not.Null, OutfitAssetPath);
    }

    [TestCase(Body)]
    [TestCase(Legs)]
    public void Visual_IsValidFinalArtWithAWhiteTint(string part)
    {
        EquipmentVisualDefinition visual = GetVisual(LoadOutfit(), part);

        Assert.That(visual, Is.Not.Null, part);
        Assert.That(visual.UsesBaseSpritesAsPlaceholder, Is.False, $"{part} must use real art, not a tinted copy");
        Assert.That(visual.TryValidate(out string error), Is.True, error);
        Assert.That(visual.Tint, Is.EqualTo(Color.white), part);
    }

    [TestCase(Body)]
    [TestCase(Legs)]
    public void Mappings_CoverEveryFrameOfEveryDirectionAndMotionExactlyOnce(string part)
    {
        List<(Sprite Base, Sprite Outfit)> mappings = ReadMappings(LoadOutfit(), part);

        Assert.That(mappings.Count, Is.EqualTo(ExpectedMappingsPerPart), part);
        Assert.That(new HashSet<Sprite>(mappings.ConvertAll(m => m.Base)).Count, Is.EqualTo(mappings.Count),
            $"{part} duplicates a base sprite");
        Assert.That(new HashSet<Sprite>(mappings.ConvertAll(m => m.Outfit)).Count, Is.EqualTo(mappings.Count),
            $"{part} duplicates an outfit sprite");
    }

    [TestCase(Body)]
    [TestCase(Legs)]
    public void Mappings_PairEachBaseFrameWithTheOutfitFrameAtTheSameIndex(string part)
    {
        EquipmentVisualDefinition visual = GetVisual(LoadOutfit(), part);
        int checkedFrames = 0;

        foreach (string direction in Directions)
        {
            foreach ((string motion, int frameCount) in Motions)
            {
                for (int frame = 0; frame < frameCount; frame++)
                {
                    Sprite baseSprite = LoadSprite(
                        $"{CharacterArtFolder}/{part}/{motion}/Player-{part}-{motion}-{direction}-Sheet.png",
                        $"Player-{part}-{motion}-{direction}-Sheet_{frame}");
                    Sprite expected = LoadSprite(
                        $"{OutfitArtFolder}/{part}/{motion}/DefaultOutfit-{part}-{motion}-{direction}-Sheet.png",
                        $"DefaultOutfit-{part}-{motion}-{direction}-Sheet_{frame}");

                    Assert.That(visual.ResolveSprite(baseSprite), Is.EqualTo(expected),
                        $"{part} {motion}-{direction} frame {frame}");
                    checkedFrames++;
                }
            }

            Sprite baseDirection = LoadSprite(
                $"{CharacterArtFolder}/{part}/Directions/Player-{part}-{direction}.png",
                $"Player-{part}-{direction}_0");
            Sprite expectedDirection = LoadSprite(
                $"{OutfitArtFolder}/{part}/Directions/DefaultOutfit-{part}-{direction}.png",
                $"DefaultOutfit-{part}-{direction}_0");

            Assert.That(visual.ResolveSprite(baseDirection), Is.EqualTo(expectedDirection),
                $"{part} Directions-{direction}");
            checkedFrames++;
        }

        Assert.That(checkedFrames, Is.EqualTo(ExpectedMappingsPerPart), part);
    }

    [TestCase(Body)]
    [TestCase(Legs)]
    public void ImportedSprites_MatchTheirBaseCounterpartRectPivotAndScale(string part)
    {
        EquipmentVisualDefinition visual = GetVisual(LoadOutfit(), part);

        foreach ((Sprite baseSprite, Sprite outfitSprite) in ReadMappings(LoadOutfit(), part))
        {
            Assert.That(outfitSprite.rect, Is.EqualTo(baseSprite.rect), outfitSprite.name);
            Assert.That(outfitSprite.pivot, Is.EqualTo(baseSprite.pivot), outfitSprite.name);
            Assert.That(outfitSprite.pixelsPerUnit, Is.EqualTo(baseSprite.pixelsPerUnit), outfitSprite.name);
            Assert.That(outfitSprite.texture.filterMode, Is.EqualTo(baseSprite.texture.filterMode), outfitSprite.name);
            Assert.That(visual.ResolveSprite(baseSprite), Is.SameAs(outfitSprite), baseSprite.name);
        }
    }

    [TestCase(Body)]
    [TestCase(Legs)]
    public void TextureImporters_MirrorTheBaseImportSettings(string part)
    {
        int compared = 0;
        foreach ((Sprite baseSprite, Sprite outfitSprite) in ReadMappings(LoadOutfit(), part))
        {
            var baseImporter = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(baseSprite));
            var outfitImporter = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(outfitSprite));

            Assert.That(outfitImporter.spriteImportMode, Is.EqualTo(baseImporter.spriteImportMode), outfitSprite.name);
            Assert.That(outfitImporter.spritePixelsPerUnit, Is.EqualTo(baseImporter.spritePixelsPerUnit), outfitSprite.name);
            Assert.That(outfitImporter.filterMode, Is.EqualTo(baseImporter.filterMode), outfitSprite.name);
            Assert.That(outfitImporter.mipmapEnabled, Is.EqualTo(baseImporter.mipmapEnabled), outfitSprite.name);
            Assert.That(outfitImporter.textureCompression, Is.EqualTo(baseImporter.textureCompression), outfitSprite.name);
            Assert.That(outfitImporter.maxTextureSize, Is.EqualTo(baseImporter.maxTextureSize), outfitSprite.name);
            Assert.That(outfitImporter.alphaIsTransparency, Is.EqualTo(baseImporter.alphaIsTransparency), outfitSprite.name);
            compared++;
        }

        Assert.That(compared, Is.EqualTo(ExpectedMappingsPerPart), part);
    }

    // Raid (NetworkPlayer) and Town (SocialPlayer) share the armor presenter, so both show the outfit.
    [TestCase(NetworkPlayerPrefabPath)]
    [TestCase(SocialPlayerPrefabPath)]
    public void PlayerPrefab_ArmorPresenterReferencesTheDefaultOutfit(string prefabPath)
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        Assert.That(prefab, Is.Not.Null, prefabPath);

        PlayerArmorPresenter presenter = prefab.GetComponentInChildren<PlayerArmorPresenter>(true);
        Assert.That(presenter, Is.Not.Null);

        var serialized = new SerializedObject(presenter);
        SerializedProperty outfit = serialized.FindProperty("_defaultOutfit");
        Assert.That(outfit, Is.Not.Null, "PlayerArmorPresenter must expose a serialized _defaultOutfit field");
        Assert.That(outfit.objectReferenceValue, Is.SameAs(LoadOutfit()));
    }

    private static DefaultCharacterOutfit LoadOutfit()
    {
        return AssetDatabase.LoadAssetAtPath<DefaultCharacterOutfit>(OutfitAssetPath);
    }

    private static EquipmentVisualDefinition GetVisual(DefaultCharacterOutfit outfit, string part)
    {
        Assert.That(outfit, Is.Not.Null, OutfitAssetPath);
        return part == Body ? outfit.BodyVisual : outfit.LegsVisual;
    }

    private static List<(Sprite Base, Sprite Outfit)> ReadMappings(DefaultCharacterOutfit outfit, string part)
    {
        Assert.That(outfit, Is.Not.Null, OutfitAssetPath);
        var serialized = new SerializedObject(outfit);
        string visualField = part == Body ? "_bodyVisual" : "_legsVisual";
        SerializedProperty entries = serialized.FindProperty($"{visualField}._spriteMappings");
        Assert.That(entries, Is.Not.Null, visualField);

        var result = new List<(Sprite, Sprite)>(entries.arraySize);
        for (int index = 0; index < entries.arraySize; index++)
        {
            SerializedProperty entry = entries.GetArrayElementAtIndex(index);
            var baseSprite = entry.FindPropertyRelative("BaseSprite").objectReferenceValue as Sprite;
            var outfitSprite = entry.FindPropertyRelative("EquipmentSprite").objectReferenceValue as Sprite;
            Assert.That(baseSprite, Is.Not.Null, $"{part} base mapping {index}");
            Assert.That(outfitSprite, Is.Not.Null, $"{part} outfit mapping {index}");
            result.Add((baseSprite, outfitSprite));
        }

        return result;
    }

    private static Sprite LoadSprite(string assetPath, string spriteName)
    {
        foreach (Object asset in AssetDatabase.LoadAllAssetRepresentationsAtPath(assetPath))
        {
            if (asset is Sprite sprite && sprite.name == spriteName)
            {
                return sprite;
            }
        }

        Assert.Fail($"Sprite '{spriteName}' was not found at '{assetPath}'.");
        return null;
    }
}
