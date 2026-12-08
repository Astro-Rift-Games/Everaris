#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// The debris pieces art: the crate debris and the jar's landed shards, each as an extra texture with the
    /// same pixels as the static image but sliced into one sprite per 8-connected piece, so characters can
    /// push them around. The static assets stay as they are; the pieces replace them only after a break
    /// plays to its end.
    /// </summary>
    public sealed class BreakableDebrisPiecesAssetTests
    {
        private const string PropsFolder = "Assets/Art/Props/";
        private const int CanvasSize = 64;
        private const float PixelsPerUnit = 16f;

        public sealed class PiecesCase
        {
            public string Name;
            public string PiecesPath;
            public string SourcePath;
            public int SourceCell;
            public string NormalMapPath;
            public string NamePrefix;
            // Expected pieces as image rows counted from the top: left, top, right, bottom (inclusive).
            public int[][] Pieces;

            public override string ToString() => Name;
        }

        public static readonly PiecesCase Crate = new PiecesCase
        {
            Name = "crate",
            PiecesPath = PropsFolder + "Crate-Broken-Debris-Pieces.png",
            SourcePath = PropsFolder + "Crate-Broken-Debris.png",
            SourceCell = 0,
            NormalMapPath = PropsFolder + "Crate-Broken-Debris_NormalMap.png",
            NamePrefix = "Crate-Broken-Debris-Pieces_",
            Pieces = new[]
            {
                new[] { 24, 18, 27, 21 }, new[] { 36, 18, 47, 22 }, new[] { 13, 23, 16, 27 }, new[] { 20, 23, 35, 27 },
                new[] { 37, 26, 48, 30 }, new[] { 43, 32, 47, 43 }, new[] { 38, 33, 40, 35 }, new[] { 14, 34, 18, 42 },
                new[] { 12, 45, 15, 48 }, new[] { 21, 45, 32, 49 }, new[] { 37, 45, 49, 49 }, new[] { 17, 47, 19, 49 },
            },
        };

        public static readonly PiecesCase Jar = new PiecesCase
        {
            Name = "jar",
            PiecesPath = PropsFolder + "Pot-Break-Shards-Pieces.png",
            SourcePath = PropsFolder + "Pot-Break-Shards-Sheet.png",
            SourceCell = 5,
            NormalMapPath = null,
            NamePrefix = "Pot-Break-Shards-Pieces_",
            Pieces = new[]
            {
                new[] { 30, 11, 35, 15 }, new[] { 44, 18, 49, 22 }, new[] { 15, 20, 19, 24 },
                new[] { 10, 35, 15, 39 }, new[] { 48, 35, 51, 39 }, new[] { 25, 41, 31, 47 },
            },
        };

        private static readonly PiecesCase[] Cases = { Crate, Jar };

        [TestCaseSource(nameof(Cases))]
        public void PiecesTexture_ImportsLikeItsStaticSourceButAsMultipleSprites(PiecesCase testCase)
        {
            var pieces = (TextureImporter)AssetImporter.GetAtPath(testCase.PiecesPath);
            var source = (TextureImporter)AssetImporter.GetAtPath(testCase.SourcePath);
            Assert.That(pieces, Is.Not.Null, testCase.PiecesPath);
            Assert.That(pieces.textureType, Is.EqualTo(TextureImporterType.Sprite));
            Assert.That(pieces.spriteImportMode, Is.EqualTo(SpriteImportMode.Multiple));
            Assert.That(pieces.spritePixelsPerUnit, Is.EqualTo(PixelsPerUnit));
            Assert.That(pieces.filterMode, Is.EqualTo(FilterMode.Point));
            Assert.That(pieces.mipmapEnabled, Is.False);
            Assert.That(pieces.textureCompression, Is.EqualTo(TextureImporterCompression.Uncompressed));
            Assert.That(pieces.alphaIsTransparency, Is.True);
            Assert.That(pieces.wrapMode, Is.EqualTo(source.wrapMode));
            Assert.That(pieces.sRGBTexture, Is.EqualTo(source.sRGBTexture));
            Assert.That(pieces.alphaSource, Is.EqualTo(source.alphaSource));
            Assert.That(pieces.isReadable, Is.EqualTo(source.isReadable));

            var piecesSettings = new TextureImporterSettings();
            var sourceSettings = new TextureImporterSettings();
            pieces.ReadTextureSettings(piecesSettings);
            source.ReadTextureSettings(sourceSettings);
            Assert.That(piecesSettings.spriteMeshType, Is.EqualTo(sourceSettings.spriteMeshType));
            Assert.That(piecesSettings.spriteExtrude, Is.EqualTo(sourceSettings.spriteExtrude));
            Assert.That(piecesSettings.spriteGenerateFallbackPhysicsShape, Is.EqualTo(sourceSettings.spriteGenerateFallbackPhysicsShape));
        }

        [TestCaseSource(nameof(Cases))]
        public void PiecesTexture_HasTheSamePixelsAsTheStaticImage(PiecesCase testCase)
        {
            Color32[] expected = ReadCell(testCase.SourcePath, testCase.SourceCell);
            Color32[] actual = ReadCell(testCase.PiecesPath, 0);

            Assert.That(ReadSize(testCase.PiecesPath), Is.EqualTo(new Vector2Int(CanvasSize, CanvasSize)));
            Assert.That(actual.Count(pixel => pixel.a != 0), Is.GreaterThan(0));
            for (int index = 0; index < expected.Length; index++)
            {
                Assert.That(actual[index], Is.EqualTo(expected[index]), $"pixel {index}");
            }
        }

        [TestCaseSource(nameof(Cases))]
        public void PiecesTexture_IsSlicedIntoOneTightSpritePerConnectedPiece(PiecesCase testCase)
        {
            Sprite[] sprites = LoadPieces(testCase.PiecesPath);
            Assert.That(sprites, Has.Length.EqualTo(testCase.Pieces.Length), "one sprite per piece");

            for (int index = 0; index < sprites.Length; index++)
            {
                int[] expected = testCase.Pieces[index];
                Assert.That(sprites[index].name, Is.EqualTo(testCase.NamePrefix + index), "names follow the order");
                var rect = new Rect(expected[0], CanvasSize - 1 - expected[3], expected[2] - expected[0] + 1, expected[3] - expected[1] + 1);
                Assert.That(sprites[index].rect, Is.EqualTo(rect), sprites[index].name);
                Assert.That(sprites[index].pivot, Is.EqualTo(rect.size * 0.5f), $"{sprites[index].name} pivots at its rect centre");
                Assert.That(sprites[index].pixelsPerUnit, Is.EqualTo(PixelsPerUnit));
            }
        }

        [TestCaseSource(nameof(Cases))]
        public void SpriteRects_AreExactlyTheEightConnectedComponentsOfTheImage(PiecesCase testCase)
        {
            Color32[] pixels = ReadCell(testCase.PiecesPath, 0);
            List<List<int>> components = FindComponents(pixels);
            Sprite[] sprites = LoadPieces(testCase.PiecesPath);
            Assert.That(sprites, Has.Length.EqualTo(components.Count));

            // Ordered by the top row of the piece, then by its left column.
            var ordered = components.OrderBy(TopRow).ThenBy(LeftColumn).ToList();
            var owner = new int[pixels.Length];
            for (int pieceIndex = 0; pieceIndex < ordered.Count; pieceIndex++)
            {
                foreach (int pixel in ordered[pieceIndex])
                {
                    owner[pixel] = pieceIndex + 1;
                }
            }

            for (int pieceIndex = 0; pieceIndex < sprites.Length; pieceIndex++)
            {
                Rect rect = sprites[pieceIndex].rect;
                int minX = ordered[pieceIndex].Min(pixel => pixel % CanvasSize);
                int maxX = ordered[pieceIndex].Max(pixel => pixel % CanvasSize);
                int minY = ordered[pieceIndex].Min(pixel => pixel / CanvasSize);
                int maxY = ordered[pieceIndex].Max(pixel => pixel / CanvasSize);
                Assert.That(rect, Is.EqualTo(new Rect(minX, minY, maxX - minX + 1, maxY - minY + 1)), $"piece {pieceIndex} is tight");

                // Everything opaque inside a rect belongs to that piece, so a pushed piece never drags a neighbour.
                for (int y = (int)rect.yMin; y < (int)rect.yMax; y++)
                {
                    for (int x = (int)rect.xMin; x < (int)rect.xMax; x++)
                    {
                        int pixel = y * CanvasSize + x;
                        if (pixels[pixel].a != 0)
                        {
                            Assert.That(owner[pixel], Is.EqualTo(pieceIndex + 1), $"pixel ({x},{y}) in rect {pieceIndex}");
                        }
                    }
                }
            }

            // Every opaque pixel is covered by exactly one rect, so the pieces composite back to the whole image.
            for (int pixel = 0; pixel < pixels.Length; pixel++)
            {
                if (pixels[pixel].a == 0)
                {
                    continue;
                }

                int covering = sprites.Count(sprite => sprite.rect.Contains(new Vector2(pixel % CanvasSize + 0.5f, pixel / CanvasSize + 0.5f)));
                Assert.That(covering, Is.EqualTo(1), $"pixel {pixel} is in exactly one piece");
            }
        }

        [TestCaseSource(nameof(Cases))]
        public void NormalMap_IsLinkedOnlyWhereTheStaticSourceHasOneAndIsThatSameTexture(PiecesCase testCase)
        {
            var pieces = (TextureImporter)AssetImporter.GetAtPath(testCase.PiecesPath);
            var source = (TextureImporter)AssetImporter.GetAtPath(testCase.SourcePath);
            Assert.That(pieces.secondarySpriteTextures, Has.Length.EqualTo(source.secondarySpriteTextures.Length),
                "the pieces are lit like the static source");

            if (testCase.NormalMapPath == null)
            {
                Assert.That(pieces.secondarySpriteTextures, Is.Empty);
                return;
            }

            // The same texture asset, so the lighting cannot change when the static image is swapped for pieces.
            Assert.That(pieces.secondarySpriteTextures, Has.Length.EqualTo(1));
            Assert.That(pieces.secondarySpriteTextures[0].name, Is.EqualTo("_NormalMap"));
            Assert.That(AssetDatabase.GetAssetPath(pieces.secondarySpriteTextures[0].texture), Is.EqualTo(testCase.NormalMapPath));
        }

        [Test]
        public void StaticSources_KeepTheirSingleSpriteSetup()
        {
            var debris = (TextureImporter)AssetImporter.GetAtPath(Crate.SourcePath);
            Assert.That(debris.spriteImportMode, Is.EqualTo(SpriteImportMode.Single));
            var sheet = (TextureImporter)AssetImporter.GetAtPath(Jar.SourcePath);
            Assert.That(sheet.spriteImportMode, Is.EqualTo(SpriteImportMode.Multiple));
            Assert.That(AssetDatabase.LoadAllAssetRepresentationsAtPath(Jar.SourcePath).OfType<Sprite>().Count(), Is.EqualTo(6));
        }

        public static Sprite[] LoadPieces(string path) =>
            AssetDatabase.LoadAllAssetRepresentationsAtPath(path).OfType<Sprite>()
                .OrderBy(sprite => int.Parse(sprite.name.Substring(sprite.name.LastIndexOf('_') + 1))).ToArray();

        private static int TopRow(List<int> component) => CanvasSize - 1 - component.Max(pixel => pixel / CanvasSize);

        private static int LeftColumn(List<int> component) => component.Min(pixel => pixel % CanvasSize);

        private static Vector2Int ReadSize(string path)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                ImageConversion.LoadImage(texture, File.ReadAllBytes(path));
                return new Vector2Int(texture.width, texture.height);
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }

        // Pixels of the 64x64 cell with index `cell` of a horizontal strip, rows counted from the bottom.
        private static Color32[] ReadCell(string path, int cell)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                ImageConversion.LoadImage(texture, File.ReadAllBytes(path));
                Assert.That(texture.height, Is.EqualTo(CanvasSize), path);
                return texture.GetPixels(cell * CanvasSize, 0, CanvasSize, CanvasSize).Select(color => (Color32)color).ToArray();
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }

        private static List<List<int>> FindComponents(Color32[] pixels)
        {
            var seen = new bool[pixels.Length];
            var components = new List<List<int>>();
            for (int start = 0; start < pixels.Length; start++)
            {
                if (pixels[start].a == 0 || seen[start])
                {
                    continue;
                }

                var component = new List<int>();
                var stack = new Stack<int>();
                stack.Push(start);
                seen[start] = true;
                while (stack.Count > 0)
                {
                    int pixel = stack.Pop();
                    component.Add(pixel);
                    int x = pixel % CanvasSize;
                    int y = pixel / CanvasSize;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx;
                            int ny = y + dy;
                            if (nx < 0 || ny < 0 || nx >= CanvasSize || ny >= CanvasSize)
                            {
                                continue;
                            }

                            int neighbour = ny * CanvasSize + nx;
                            if (pixels[neighbour].a != 0 && !seen[neighbour])
                            {
                                seen[neighbour] = true;
                                stack.Push(neighbour);
                            }
                        }
                    }
                }

                components.Add(component);
            }

            return components;
        }
    }
}
#endif
