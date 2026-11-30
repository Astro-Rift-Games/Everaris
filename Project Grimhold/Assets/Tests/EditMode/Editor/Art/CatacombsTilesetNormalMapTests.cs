using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Tilemaps;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Art
{
    // Guards the Catacombs tileset normal maps (TASK-306): the textures that CatacombsMap's tilemaps draw
    // keep a frame-aligned _NormalMap secondary texture whose tile borders do not bevel.
    public sealed class CatacombsTilesetNormalMapTests
    {
        private const string ScenePath = "Assets/Scenes/CatacombsMap.unity";
        private const string TilesetFolder = "Assets/Art/Tilesets/Catacombs/";
        private const string NormalMapName = "_NormalMap";

        private static readonly string[] ExpectedTextures =
        {
            TilesetFolder + "Catacombs-Atlas.png",
            TilesetFolder + "Catacombs-FloorVariantsTileset.png",
            TilesetFolder + "Catacombs-Tileset-StairsVariants.png",
        };

        private static string[] _sceneTextures;

        [OneTimeSetUp]
        public void ReadTilesetTexturesUsedByTheMap()
        {
            var scene = EditorSceneManager.OpenPreviewScene(ScenePath);
            try
            {
                var textures = new SortedSet<string>();
                foreach (GameObject root in scene.GetRootGameObjects())
                foreach (Tilemap tilemap in root.GetComponentsInChildren<Tilemap>(true))
                {
                    var sprites = new Sprite[tilemap.GetUsedSpritesCount()];
                    tilemap.GetUsedSpritesNonAlloc(sprites);
                    foreach (Sprite sprite in sprites.Where(s => s != null))
                        textures.Add(AssetDatabase.GetAssetPath(sprite.texture));
                }
                _sceneTextures = textures.ToArray();
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [Test]
        public void CatacombsMapTilemaps_OnlyDrawTheCoveredTilesetTextures()
        {
            Assert.That(_sceneTextures, Is.Not.Empty, "CatacombsMap should draw tilemap sprites.");
            Assert.That(_sceneTextures, Is.SubsetOf(ExpectedTextures),
                "A tilemap uses a texture that is not covered by this test; add it to ExpectedTextures and give it a normal map.");
        }

        [Test]
        public void TilesetTextures_LinkAFrameAlignedPointNormalMap([ValueSource(nameof(ExpectedTextures))] string path)
        {
            var source = (TextureImporter)AssetImporter.GetAtPath(path);
            Assert.That(source, Is.Not.Null, path);
            var links = source.secondarySpriteTextures.Where(link => link.name == NormalMapName).ToArray();
            Assert.That(links.Length, Is.EqualTo(1), path + " must have exactly one _NormalMap secondary texture.");
            Assert.That(links[0].texture, Is.Not.Null, path + " _NormalMap link is empty.");

            string normalPath = AssetDatabase.GetAssetPath(links[0].texture);
            var normal = (TextureImporter)AssetImporter.GetAtPath(normalPath);
            source.GetSourceTextureWidthAndHeight(out int width, out int height);
            normal.GetSourceTextureWidthAndHeight(out int normalWidth, out int normalHeight);
            Assert.That((normalWidth, normalHeight), Is.EqualTo((width, height)), "Normal map must match the source pixel for pixel.");
            Assert.That(normal.textureType, Is.EqualTo(TextureImporterType.NormalMap));
            Assert.That(normal.filterMode, Is.EqualTo(FilterMode.Point));
            Assert.That(normal.textureCompression, Is.EqualTo(TextureImporterCompression.Uncompressed));
            Assert.That(normal.mipmapEnabled, Is.False);
            Assert.That(normal.spritePixelsPerUnit, Is.EqualTo(source.spritePixelsPerUnit));

            Assert.That(source.spritePixelsPerUnit, Is.EqualTo(16));
            Assert.That(source.filterMode, Is.EqualTo(FilterMode.Point));
            Assert.That(source.spriteImportMode, Is.EqualTo(SpriteImportMode.Multiple));
        }

        // Tiles sit next to arbitrary neighbours, so a tile must not bevel at its own border. Pixels whose 5x5
        // neighbourhood is opaque cannot be a real silhouette, so the border ring must tilt like the next ring in.
        [Test]
        [TestCase(TilesetFolder + "Catacombs-FloorVariantsTileset.png")]
        [TestCase(TilesetFolder + "Catacombs-Atlas.png")]
        [TestCase(TilesetFolder + "Catacombs-Tileset-StairsVariants.png")]
        public void TilesetNormalMaps_HaveNoBevelAtTileBorders(string path)
        {
            var source = (TextureImporter)AssetImporter.GetAtPath(path);
            var link = source.secondarySpriteTextures.SingleOrDefault(l => l.name == NormalMapName);
            Assert.That(link.texture, Is.Not.Null, path + " has no _NormalMap link.");

            var sourcePixels = Decode(path, out int width, out int height);
            var normalPixels = Decode(AssetDatabase.GetAssetPath(link.texture), out int normalWidth, out int normalHeight);
            Assert.That((normalWidth, normalHeight), Is.EqualTo((width, height)));

            double borderTilt = 0, nextTilt = 0;
            int borderCount = 0, nextCount = 0;
            foreach (Rect rect in SpriteNormalImporter.SourceSliceRects(source, width, height))
            {
                int x0 = (int)rect.x, y0 = (int)rect.y, w = (int)rect.width, h = (int)rect.height;
                for (int y = y0; y < y0 + h; y++)
                for (int x = x0; x < x0 + w; x++)
                {
                    int ring = Mathf.Min(Mathf.Min(x - x0, x0 + w - 1 - x), Mathf.Min(y - y0, y0 + h - 1 - y));
                    if (ring > 1 || !OpaqueAround(sourcePixels, width, x0, y0, w, h, x, y)) continue;

                    Color32 n = normalPixels[y * width + x];
                    double tilt = System.Math.Sqrt((n.r - 127.5) * (n.r - 127.5) + (n.g - 127.5) * (n.g - 127.5));
                    if (ring == 0) { borderTilt += tilt; borderCount++; }
                    else { nextTilt += tilt; nextCount++; }
                }
            }

            Assert.That(borderCount, Is.GreaterThan(0), path + " has no opaque tile borders to check.");
            double borderMean = borderTilt / borderCount, nextMean = nextTilt / nextCount;
            Assert.That(borderMean, Is.LessThanOrEqualTo(nextMean * 1.25 + 1.0),
                $"Tile border pixels tilt more than the next ring in (border {borderMean:F1} vs next {nextMean:F1}): a bevel at tile borders draws seams across tiled walls and floors.");
        }

        private static bool OpaqueAround(Color32[] pixels, int stride, int x0, int y0, int w, int h, int x, int y)
        {
            for (int yy = Mathf.Max(y0, y - 2); yy <= Mathf.Min(y0 + h - 1, y + 2); yy++)
            for (int xx = Mathf.Max(x0, x - 2); xx <= Mathf.Min(x0 + w - 1, x + 2); xx++)
                if (pixels[yy * stride + xx].a != 255) return false;
            return true;
        }

        private static Color32[] Decode(string assetPath, out int width, out int height)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                Assert.That(texture.LoadImage(File.ReadAllBytes(assetPath)), Is.True, "Could not decode " + assetPath);
                width = texture.width;
                height = texture.height;
                return texture.GetPixels32();
            }
            finally { Object.DestroyImmediate(texture); }
        }
    }
}
