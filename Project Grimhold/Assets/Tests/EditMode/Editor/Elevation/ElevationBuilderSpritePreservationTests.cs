using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Elevation
{
    /// <summary>
    /// Pins how <see cref="ElevationAssetsAndSandboxBuilder.CreateOrLoadPixelSpriteRect"/> treats an existing PNG.
    /// The installed deployable parts are final hand-drawn art: the builder must keep their bytes and still
    /// enforce the import settings, while the BreakableFloor placeholders keep the always-rewrite behaviour.
    /// Every case goes through the real helper against a temporary folder under Assets/.
    /// </summary>
    public sealed class ElevationBuilderSpritePreservationTests
    {
        private static readonly Color32 ExistingArt = new Color32(200, 30, 60, 255);
        private static readonly Color32 Generated = new Color32(10, 200, 10, 255);
        private static readonly Color32 Marker = new Color32(250, 250, 20, 255);

        private string _folder;

        [SetUp]
        public void SetUp()
        {
            string guid = AssetDatabase.CreateFolder("Assets", "ElevationSpritePreservationTemp_" + Guid.NewGuid().ToString("N"));
            _folder = AssetDatabase.GUIDToAssetPath(guid);
            Assert.That(_folder, Is.Not.Empty);
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(_folder))
            {
                AssetDatabase.DeleteAsset(_folder);
            }

            AssetDatabase.Refresh();
        }

        [Test]
        public void PreserveExisting_KeepsPngBytesAndStillEnforcesImportSettings()
        {
            string path = _folder + "/Part.png";
            byte[] original = WriteSolidPng(path, 24, 40, ExistingArt);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);

            Sprite sprite = ElevationAssetsAndSandboxBuilder.CreateOrLoadPixelSpriteRect(
                path, 24, 40, SolidPixels(24, 40, Generated), preserveExisting: true);

            CollectionAssert.AreEqual(original, File.ReadAllBytes(path), "existing art bytes must not change");
            Assert.That(sprite, Is.Not.Null);
            Assert.That(sprite.rect.size, Is.EqualTo(new Vector2(24, 40)));

            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            Assert.That(importer, Is.Not.Null);
            Assert.That(importer.textureType, Is.EqualTo(TextureImporterType.Sprite));
            Assert.That(importer.spriteImportMode, Is.EqualTo(SpriteImportMode.Single));
            Assert.That(importer.spritePixelsPerUnit, Is.EqualTo(16f));
            Assert.That(importer.filterMode, Is.EqualTo(FilterMode.Point));
            Assert.That(importer.mipmapEnabled, Is.False);
            Assert.That(importer.textureCompression, Is.EqualTo(TextureImporterCompression.Uncompressed));
            Assert.That(importer.alphaIsTransparency, Is.True);
        }

        [Test]
        public void PreserveExisting_StillGeneratesAMissingPngAtTheRequestedSize()
        {
            string path = _folder + "/Missing.png";
            Color32[] pixels = SolidPixels(20, 40, Generated);
            pixels[5 * 20 + 3] = Marker;

            Sprite sprite = ElevationAssetsAndSandboxBuilder.CreateOrLoadPixelSpriteRect(
                path, 20, 40, pixels, preserveExisting: true);

            Assert.That(File.Exists(path), Is.True, "a missing PNG must still be generated");
            Assert.That(sprite, Is.Not.Null);
            Assert.That(sprite.rect.size, Is.EqualTo(new Vector2(20, 40)));
            AssertDecodedPixel(path, 20, 40, 3, 5, Marker);
            AssertDecodedPixel(path, 20, 40, 0, 0, Generated);
        }

        [Test]
        public void DefaultMode_StillRewritesAnExistingPng()
        {
            string path = _folder + "/Placeholder.png";
            byte[] original = WriteSolidPng(path, 32, 32, ExistingArt);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);

            ElevationAssetsAndSandboxBuilder.CreateOrLoadPixelSpriteRect(path, 32, 32, SolidPixels(32, 32, Generated));

            CollectionAssert.AreNotEqual(original, File.ReadAllBytes(path), "default mode keeps the previous rewrite behaviour");
            AssertDecodedPixel(path, 32, 32, 7, 9, Generated);
        }

        private static Color32[] SolidPixels(int width, int height, Color32 color)
        {
            var pixels = new Color32[width * height];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = color;
            }

            return pixels;
        }

        private static byte[] WriteSolidPng(string assetPath, int width, int height, Color32 color)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            texture.SetPixels32(SolidPixels(width, height, color));
            texture.Apply();
            byte[] bytes = texture.EncodeToPNG();
            UnityEngine.Object.DestroyImmediate(texture);
            File.WriteAllBytes(assetPath, bytes);
            return bytes;
        }

        private static void AssertDecodedPixel(string assetPath, int width, int height, int x, int y, Color32 expected)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                Assert.That(ImageConversion.LoadImage(texture, File.ReadAllBytes(assetPath)), Is.True);
                Assert.That(texture.width, Is.EqualTo(width));
                Assert.That(texture.height, Is.EqualTo(height));
                Color32 actual = texture.GetPixel(x, y);
                Assert.That(
                    new[] { actual.r, actual.g, actual.b, actual.a },
                    Is.EqualTo(new[] { expected.r, expected.g, expected.b, expected.a }),
                    $"RGBA of pixel ({x},{y}) in {assetPath}");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }
    }
}
