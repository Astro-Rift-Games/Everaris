using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// Pins the Portable Ladder and Rope utility sprites the way ConsumableUtilitySpriteAssetsTests pins the other
    /// utilities. These two live in flat folders (Assets/Art/Consumables &amp; Utilities/&lt;Family&gt;/) instead of the
    /// nested &lt;Family&gt;/&lt;Family&gt;/ layout, so they need their own paths.
    /// </summary>
    public sealed class ElevationUtilitySpriteAssetsTests
    {
        private const string ArtRoot = "Assets/Art/Consumables & Utilities";
        private static readonly Color32 OutlineColor = new Color32(232, 244, 255, 255);

        [TestCase("UTIL_PORTABLE_LADDER", "PortableLadder")]
        [TestCase("UTIL_ROPE", "Rope")]
        public void Definition_UsesExactSpritesAndRetainsCatalogValidation(string id, string family)
        {
            string assetPath = $"Assets/Scriptable Objects/Loot/Definitions/{id}.asset";
            var definition = AssetDatabase.LoadAssetAtPath<LootDefinition>(assetPath);
            Assert.That(definition, Is.Not.Null, id);

            string directory = $"{ArtRoot}/{family}";
            Sprite world = AssertSprite($"{directory}/{id}-Base.png");
            Sprite icon = AssertSprite($"{directory}/{id}-Icon.png");
            AssertSprite($"{directory}/{id}-Interactable.png");
            Assert.That(definition.WorldSprite, Is.EqualTo(world), id);
            Assert.That(definition.Icon, Is.EqualTo(icon), id);
            Assert.That(definition.TryValidate(out string error), Is.True, error);

            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
                "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Assert.That(catalog, Is.Not.Null);
            Assert.That(catalog.TryGet(id, out LootDefinition registered), Is.True, id);
            Assert.That(registered, Is.SameAs(definition), id);
            Assert.That(catalog.TryValidate(out string catalogError), Is.True, catalogError);
        }

        /// <summary>
        /// Interactable is the Base pixels unchanged plus a 1 px outline of exactly #e8f4ff on the transparent pixels
        /// that touch the Base (4-neighbour) and are reachable from outside the sprite (an enclosed hole gets no outline),
        /// which is how the existing utilities' Interactable sprites relate to their Base sprites.
        /// </summary>
        [TestCase("UTIL_PORTABLE_LADDER", "PortableLadder")]
        [TestCase("UTIL_ROPE", "Rope")]
        public void Interactable_IsTheBasePlusAnE8f4ffOutline(string id, string family)
        {
            string directory = $"{ArtRoot}/{family}";
            Color32[] baseSprite = ReadPixels($"{directory}/{id}-Base.png");
            Color32[] interactable = ReadPixels($"{directory}/{id}-Interactable.png");

            HashSet<int> outline = ExpectedOutline(baseSprite);
            for (int i = 0; i < 256; i++)
            {
                Color32 expected = outline.Contains(i) ? OutlineColor : baseSprite[i];
                Color32 actual = interactable[i];
                Assert.That(
                    new[] { actual.r, actual.g, actual.b, actual.a },
                    Is.EqualTo(new[] { expected.r, expected.g, expected.b, expected.a }),
                    $"{id}-Interactable pixel ({i % 16},{i / 16})");
            }
        }

        private static Color32[] ReadPixels(string assetPath)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                Assert.That(ImageConversion.LoadImage(texture, File.ReadAllBytes(assetPath)), Is.True, assetPath);
                Assert.That(texture.width, Is.EqualTo(16), assetPath);
                Assert.That(texture.height, Is.EqualTo(16), assetPath);
                return texture.GetPixels32();
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }

        private static HashSet<int> ExpectedOutline(Color32[] baseSprite)
        {
            // Transparent pixels connected to the outside through 4-connected transparent pixels.
            var outside = new HashSet<int>();
            var queue = new Queue<Vector2Int>();
            for (int i = 0; i < 16; i++)
            {
                Enqueue(i, 0);
                Enqueue(i, 15);
                Enqueue(0, i);
                Enqueue(15, i);
            }

            void Enqueue(int x, int y)
            {
                if (baseSprite[y * 16 + x].a == 0 && outside.Add(y * 16 + x))
                {
                    queue.Enqueue(new Vector2Int(x, y));
                }
            }

            Vector2Int[] steps = { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down };
            while (queue.Count > 0)
            {
                Vector2Int p = queue.Dequeue();
                foreach (Vector2Int s in steps)
                {
                    int x = p.x + s.x;
                    int y = p.y + s.y;
                    if (x >= 0 && x < 16 && y >= 0 && y < 16)
                    {
                        Enqueue(x, y);
                    }
                }
            }

            var outline = new HashSet<int>();
            foreach (int index in outside)
            {
                int x = index % 16;
                int y = index / 16;
                foreach (Vector2Int s in steps)
                {
                    int nx = x + s.x;
                    int ny = y + s.y;
                    if (nx >= 0 && nx < 16 && ny >= 0 && ny < 16 && baseSprite[ny * 16 + nx].a > 0)
                    {
                        outline.Add(index);
                        break;
                    }
                }
            }

            return outline;
        }

        private static Sprite AssertSprite(string path)
        {
            var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
            Assert.That(sprite, Is.Not.Null, path);
            Assert.That(sprite.rect, Is.EqualTo(new Rect(0, 0, 16, 16)), path);
            Assert.That(UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(sprite, false).width, Is.EqualTo(16), path);
            Assert.That(UnityEditor.Sprites.SpriteUtility.GetSpriteTexture(sprite, false).height, Is.EqualTo(16), path);
            Assert.That(sprite.pixelsPerUnit, Is.EqualTo(16), path);
            Assert.That(sprite.pivot, Is.EqualTo(new Vector2(8, 8)), path);

            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            Assert.That(importer, Is.Not.Null, path);
            Assert.That(importer.textureType, Is.EqualTo(TextureImporterType.Sprite), path);
            Assert.That(importer.spriteImportMode, Is.EqualTo(SpriteImportMode.Single), path);
            Assert.That(importer.spritePixelsPerUnit, Is.EqualTo(16), path);
            Assert.That(importer.spritePivot, Is.EqualTo(new Vector2(0.5f, 0.5f)), path);
            Assert.That(importer.filterMode, Is.EqualTo(FilterMode.Point), path);
            Assert.That(importer.mipmapEnabled, Is.False, path);
            Assert.That(importer.textureCompression, Is.EqualTo(TextureImporterCompression.Uncompressed), path);
            Assert.That(importer.alphaIsTransparency, Is.True, path);
            return sprite;
        }
    }
}
