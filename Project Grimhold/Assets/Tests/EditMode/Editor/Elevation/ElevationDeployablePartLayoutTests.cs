using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Elevation
{
    /// <summary>
    /// Pins the layout of the installed Portable Ladder and Hanging Rope parts: every part is a 32x64 px sprite
    /// (2x4 tiles at 16 PPU, centre pivot) sitting at the BreakableFloor prefab origin, so it covers the 2x2-tile pit
    /// plus one tile above and one below with its edges on tile boundaries. The art is embedded in that canvas
    /// without changing a pixel: UpperPart at image rows 8-47, LowerPart at rows 8-55.
    /// All assertions load the real prefab, the real PNGs and the real placeholder generators.
    /// </summary>
    public sealed class ElevationDeployablePartLayoutTests
    {
        private const string PrefabPath = "Assets/Prefabs/Elevation/BreakableFloor.prefab";
        private const string ArtDirectory = "Assets/Art/Elevation";
        private const int Width = 32;
        private const int Height = 64;

        [TestCase("_portableLadderUpperPart")]
        [TestCase("_portableLadderLowerPart")]
        [TestCase("_ropeUpperPart")]
        [TestCase("_ropeLowerPart")]
        public void Prefab_PartIsA32x64SpriteAtTheOriginCoveringTwoByFourTiles(string field)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            Assert.That(prefab, Is.Not.Null, PrefabPath);
            var presenter = prefab.GetComponentInChildren<DeployableConnectionVisualPresenter>(true);
            Assert.That(presenter, Is.Not.Null, "BreakableFloor must keep its DeployableConnectionVisualPresenter");

            var serialized = new SerializedObject(presenter);
            var renderer = serialized.FindProperty(field).objectReferenceValue as SpriteRenderer;
            Assert.That(renderer, Is.Not.Null, field);

            Sprite sprite = renderer.sprite;
            Assert.That(sprite, Is.Not.Null, field + " sprite");
            Assert.That(sprite.rect.size, Is.EqualTo(new Vector2(Width, Height)), field + " sprite size");
            Assert.That(sprite.pixelsPerUnit, Is.EqualTo(16f), field + " pixels per unit");
            Assert.That(sprite.pivot, Is.EqualTo(new Vector2(Width / 2f, Height / 2f)), field + " pivot");
            Assert.That(renderer.transform.localPosition, Is.EqualTo(Vector3.zero), field + " local position");

            // The local rectangle the sprite occupies (its rect around the pivot, in world units). Sprite.bounds is not
            // used because a Tight mesh trims it to the opaque pixels.
            float ppu = sprite.pixelsPerUnit;
            Vector2 min = -sprite.pivot / ppu;
            Vector2 max = (sprite.rect.size - sprite.pivot) / ppu;
            Assert.That(min.x, Is.EqualTo(-1f).Within(1e-4f), field + " local min x");
            Assert.That(max.x, Is.EqualTo(1f).Within(1e-4f), field + " local max x");
            Assert.That(min.y, Is.EqualTo(-2f).Within(1e-4f), field + " local min y");
            Assert.That(max.y, Is.EqualTo(2f).Within(1e-4f), field + " local max y");
        }

        [TestCase("PortableLadder_UpperPart", 48)]
        [TestCase("PortableLadder_LowerPart", 56)]
        [TestCase("HangingRope_UpperPart", 48)]
        [TestCase("HangingRope_LowerPart", 56)]
        public void Art_IsEmbeddedWithTransparentTileMargins(string name, int firstBottomMarginRow)
        {
            Color32[] pixels = ReadPng($"{ArtDirectory}/{name}.png");
            for (int row = 0; row < 8; row++)
            {
                AssertRowTransparent(pixels, row, name);
            }

            for (int row = firstBottomMarginRow; row < Height; row++)
            {
                AssertRowTransparent(pixels, row, name);
            }

            bool anyOpaque = false;
            for (int row = 8; row < firstBottomMarginRow && !anyOpaque; row++)
            {
                for (int x = 0; x < Width; x++)
                {
                    anyOpaque |= PixelAt(pixels, x, row).a > 0;
                }
            }

            Assert.That(anyOpaque, Is.True, name + " must have art between its margins");
        }

        [TestCase("PortableLadder")]
        [TestCase("HangingRope")]
        public void Art_UpperAndLowerPartsAreIdenticalOverThePitRows(string family)
        {
            Color32[] upper = ReadPng($"{ArtDirectory}/{family}_UpperPart.png");
            Color32[] lower = ReadPng($"{ArtDirectory}/{family}_LowerPart.png");
            for (int row = 17; row <= 37; row++)
            {
                for (int x = 0; x < Width; x++)
                {
                    Color32 a = PixelAt(upper, x, row);
                    Color32 b = PixelAt(lower, x, row);
                    Assert.That(
                        new[] { a.r, a.g, a.b, a.a },
                        Is.EqualTo(new[] { b.r, b.g, b.b, b.a }),
                        $"{family} pit row {row} column {x}");
                }
            }
        }

        [TestCase(true, 4, 27)]
        [TestCase(false, 4, 27)]
        public void LadderPlaceholder_Is32x64WithTheLegacyArtInsideItsOldRows(bool upper, int minColumn, int maxColumn)
        {
            AssertPlaceholderBounds(ElevationAssetsAndSandboxBuilder.BuildDeployableLadderPixels(upper), upper, minColumn, maxColumn);
        }

        [TestCase(true, 6, 25)]
        [TestCase(false, 6, 25)]
        public void RopePlaceholder_Is32x64WithTheLegacyArtInsideItsOldRows(bool upper, int minColumn, int maxColumn)
        {
            AssertPlaceholderBounds(ElevationAssetsAndSandboxBuilder.BuildDeployableHangingRopePixels(upper), upper, minColumn, maxColumn);
        }

        [Test]
        public void EmbedPixels_PlacesTheSourceAtTheColumnAndTopRowOffsetsKeepingBottomUpRows()
        {
            // Source 2x2, rows bottom-up: row 0 = A,B (bottom of the image), row 1 = C,D (top of the image).
            var a = new Color32(1, 0, 0, 255);
            var b = new Color32(2, 0, 0, 255);
            var c = new Color32(3, 0, 0, 255);
            var d = new Color32(4, 0, 0, 255);
            var source = new[] { a, b, c, d };

            Color32[] canvas = ElevationAssetsAndSandboxBuilder.EmbedPixels(source, 2, 2, 4, 6, offsetX: 1, offsetTopRows: 2);

            Assert.That(canvas.Length, Is.EqualTo(24));
            // Image rows from the top: rows 2 and 3 hold the source (C,D then A,B), columns 1 and 2.
            AssertPixel(canvas, 4, 6, column: 1, imageRow: 2, c);
            AssertPixel(canvas, 4, 6, column: 2, imageRow: 2, d);
            AssertPixel(canvas, 4, 6, column: 1, imageRow: 3, a);
            AssertPixel(canvas, 4, 6, column: 2, imageRow: 3, b);
            int opaque = 0;
            foreach (Color32 p in canvas)
            {
                if (p.a > 0) opaque++;
            }

            Assert.That(opaque, Is.EqualTo(4), "nothing else may be opaque");
        }

        private static void AssertPlaceholderBounds(Color32[] pixels, bool upper, int minColumn, int maxColumn)
        {
            Assert.That(pixels.Length, Is.EqualTo(Width * Height), "placeholder must be 32x64");
            int minRow = int.MaxValue, maxRow = -1, minX = int.MaxValue, maxX = -1;
            for (int row = 0; row < Height; row++)
            {
                for (int x = 0; x < Width; x++)
                {
                    if (PixelAt(pixels, x, row).a == 0) continue;
                    minRow = Mathf.Min(minRow, row);
                    maxRow = Mathf.Max(maxRow, row);
                    minX = Mathf.Min(minX, x);
                    maxX = Mathf.Max(maxX, x);
                }
            }

            Assert.That(maxRow, Is.GreaterThanOrEqualTo(0), "placeholder must not be empty");
            int lastRow = upper ? 47 : 55;
            Assert.That(minRow, Is.GreaterThanOrEqualTo(8), "no art in the 8 top margin rows");
            Assert.That(maxRow, Is.LessThanOrEqualTo(lastRow), "no art in the bottom margin rows");
            Assert.That(minX, Is.GreaterThanOrEqualTo(minColumn), "left bound");
            Assert.That(maxX, Is.LessThanOrEqualTo(maxColumn), "right bound");
        }

        private static void AssertPixel(Color32[] pixels, int width, int height, int column, int imageRow, Color32 expected)
        {
            Color32 actual = pixels[(height - 1 - imageRow) * width + column];
            Assert.That(
                new[] { actual.r, actual.g, actual.b, actual.a },
                Is.EqualTo(new[] { expected.r, expected.g, expected.b, expected.a }),
                $"pixel column {column}, image row {imageRow}");
        }

        private static Color32 PixelAt(Color32[] pixels, int x, int imageRow) => pixels[(Height - 1 - imageRow) * Width + x];

        private static void AssertRowTransparent(Color32[] pixels, int row, string label)
        {
            for (int x = 0; x < Width; x++)
            {
                Assert.That(PixelAt(pixels, x, row).a, Is.EqualTo(0), $"{label} row {row} column {x} must be transparent");
            }
        }

        private static Color32[] ReadPng(string assetPath)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                Assert.That(ImageConversion.LoadImage(texture, File.ReadAllBytes(assetPath)), Is.True, assetPath);
                Assert.That(texture.width, Is.EqualTo(Width), assetPath + " width");
                Assert.That(texture.height, Is.EqualTo(Height), assetPath + " height");
                return texture.GetPixels32();
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }
    }
}
