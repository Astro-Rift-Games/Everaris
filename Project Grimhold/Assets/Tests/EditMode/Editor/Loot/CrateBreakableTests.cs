#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using NetworkObject = Fusion.NetworkObject;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// The crate is the base breakable. It shows its intact and damaged sprites and, once broken, a low stump
    /// (<c>Crate-Broken-Base</c>) plus the pieces lying on the floor (<c>Crate-Broken-Debris</c>) through the same
    /// <see cref="BreakableDestructionPresenter"/> the jar uses, with a one-frame "explosion" because the crate has
    /// no break animation art.
    /// </summary>
    public sealed class CrateBreakableTests
    {
        private const string CratePath = "Assets/Prefabs/BreakableObject.prefab";
        private const string JarPath = "Assets/Prefabs/JarBreakable.prefab";
        private const string PlayerPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string PropsFolder = "Assets/Art/Props/";
        private const string IntactPath = PropsFolder + "Crate-Intact.png";
        private const string DamagedPath = PropsFolder + "Crate-Damaged.png";
        private const string BrokenPath = PropsFolder + "Crate-Broken.png";
        private const string BrokenBasePath = PropsFolder + "Crate-Broken-Base.png";
        private const string BrokenDebrisPath = PropsFolder + "Crate-Broken-Debris.png";
        private const int CanvasSize = 64;
        private const float PixelsPerUnit = 16f;
        private const float CrateWorldSize = 1.5f;
        private const int CrateRemainsFloorSortingOrder = 30;

        private static readonly string[] CrateSpritePaths =
        {
            IntactPath, DamagedPath, BrokenPath, BrokenBasePath, BrokenDebrisPath,
        };

        [TestCaseSource(nameof(CrateSpritePaths))]
        public void CrateSprite_ImportsAsOnePixelArtSpriteWithTheSharedCentrePivot(string path)
        {
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            Assert.That(importer, Is.Not.Null, path);
            Assert.That(importer.textureType, Is.EqualTo(TextureImporterType.Sprite), path);
            Assert.That(importer.spriteImportMode, Is.EqualTo(SpriteImportMode.Single), path);
            Assert.That(importer.spritePixelsPerUnit, Is.EqualTo(PixelsPerUnit), path);
            Assert.That(importer.filterMode, Is.EqualTo(FilterMode.Point), path);
            Assert.That(importer.mipmapEnabled, Is.False, path);
            Assert.That(importer.textureCompression, Is.EqualTo(TextureImporterCompression.Uncompressed), path);

            Sprite sprite = LoadSprite(path);
            Assert.That(sprite.rect, Is.EqualTo(new Rect(0f, 0f, CanvasSize, CanvasSize)), path);
            Assert.That(sprite.pivot, Is.EqualTo(new Vector2(CanvasSize * 0.5f, CanvasSize * 0.5f)), path);
        }

        [Test]
        public void DamagedCrate_SwapsInPlaceOfTheIntactCrate()
        {
            Sprite intact = LoadSprite(IntactPath);
            Sprite damaged = LoadSprite(DamagedPath);

            Assert.That(damaged.rect, Is.EqualTo(intact.rect));
            Assert.That(damaged.pivot, Is.EqualTo(intact.pivot));
            Color32[] intactPixels = ReadPixels(IntactPath);
            Color32[] damagedPixels = ReadPixels(DamagedPath);
            for (int index = 0; index < intactPixels.Length; index++)
            {
                Assert.That(damagedPixels[index].a, Is.EqualTo(intactPixels[index].a),
                    $"pixel {index}: the damaged crate keeps the intact silhouette");
            }
        }

        [Test]
        public void BrokenLayers_NeverShareAnOpaquePixelAndCompositeToTheBrokenCrate()
        {
            Color32[] combined = ReadPixels(BrokenPath);
            Color32[] stump = ReadPixels(BrokenBasePath);
            Color32[] debris = ReadPixels(BrokenDebrisPath);

            Assert.That(stump.Count(pixel => pixel.a != 0), Is.GreaterThan(0), "the stump has art");
            Assert.That(debris.Count(pixel => pixel.a != 0), Is.GreaterThan(0), "the debris has art");
            for (int index = 0; index < combined.Length; index++)
            {
                Assert.That(stump[index].a != 0 && debris[index].a != 0, Is.False, $"pixel {index}: layers overlap");
                Color32 merged = stump[index].a != 0 ? stump[index] : debris[index];
                Assert.That(merged.a, Is.EqualTo(combined[index].a), $"pixel {index} alpha");
                if (combined[index].a != 0)
                {
                    Assert.That(merged, Is.EqualTo(combined[index]), $"pixel {index} colour");
                }
            }
        }

        [TestCaseSource(nameof(CrateSpritePaths))]
        public void CrateSprite_HasOneNormalMapLinkedAsItsSecondaryTexture(string path)
        {
            var source = (TextureImporter)AssetImporter.GetAtPath(path);
            var links = source.secondarySpriteTextures;
            Assert.That(links, Has.Length.EqualTo(1), path);
            Assert.That(links[0].name, Is.EqualTo("_NormalMap"), path);

            string normalPath = path.Substring(0, path.Length - ".png".Length) + "_NormalMap.png";
            Assert.That(AssetDatabase.GetAssetPath(links[0].texture), Is.EqualTo(normalPath), path);
            Assert.That(links[0].texture.width, Is.EqualTo(CanvasSize), path);
            Assert.That(links[0].texture.height, Is.EqualTo(CanvasSize), path);

            var normal = (TextureImporter)AssetImporter.GetAtPath(normalPath);
            Assert.That(normal.textureType, Is.EqualTo(TextureImporterType.NormalMap), normalPath);
            Assert.That(normal.filterMode, Is.EqualTo(FilterMode.Point), normalPath);
            Assert.That(normal.textureCompression, Is.EqualTo(TextureImporterCompression.Uncompressed), normalPath);
            Assert.That(normal.mipmapEnabled, Is.False, normalPath);
            Assert.That(normal.spritePixelsPerUnit, Is.EqualTo(PixelsPerUnit), normalPath);
            Assert.That(normal.wrapMode, Is.EqualTo(TextureWrapMode.Clamp), normalPath);
        }

        [TestCaseSource(nameof(CrateSpritePaths))]
        public void CrateNormalMap_IsWhatTheSpriteNormalGeneratorProducesWithItsDefaults(string path)
        {
            // Window defaults of Tools/Grimhold/Sprite Normal Map Generator: relief 2, detail 1, smoothing 1, Flat edge.
            Color32[] expected = SpriteNormalFrame.Generate(ReadPixels(path), CanvasSize, CanvasSize, 2f, 1f, 1,
                SpriteNormalEdge.Flat);
            string normalPath = path.Substring(0, path.Length - ".png".Length) + "_NormalMap.png";

            Color32[] actual = ReadPixels(normalPath);

            int differing = Enumerable.Range(0, expected.Length).Count(index => !expected[index].Equals(actual[index]));
            Assert.That(differing, Is.Zero, $"{normalPath}: pixels that differ from the generator output");
        }

        [Test]
        public void CratePrefab_ShowsTheIntactThenDamagedSpriteAndLeavesTwoRemainsRenderers()
        {
            GameObject crate = Load(CratePath);
            BreakableDestructionPresenter[] presenters = crate.GetComponents<BreakableDestructionPresenter>();
            Assert.That(presenters, Has.Length.EqualTo(1));
            Assert.That(crate.GetComponentsInChildren<BreakableDestructionPresenter>(true), Has.Length.EqualTo(1));
            Assert.That(crate.GetComponent<NetworkObject>().NetworkedBehaviours, Does.Contain(presenters[0]));

            var serialized = new SerializedObject(presenters[0]);
            SpriteRenderer intact = crate.GetComponent<SpriteRenderer>();
            Assert.That(serialized.FindProperty("_breakable").objectReferenceValue,
                Is.SameAs(crate.GetComponent<BreakableObject>()));
            Assert.That(serialized.FindProperty("_intactRenderer").objectReferenceValue, Is.SameAs(intact));
            var remains = (SpriteRenderer)serialized.FindProperty("_remainsRenderer").objectReferenceValue;
            var shards = (SpriteRenderer)serialized.FindProperty("_shardsRenderer").objectReferenceValue;
            Assert.That(remains, Is.Not.Null);
            Assert.That(shards, Is.Not.Null);
            Assert.That(remains.gameObject.name, Is.EqualTo("Remains"));
            Assert.That(shards.gameObject.name, Is.EqualTo("RemainsShards"));

            Sprite intactSprite = LoadSprite(IntactPath);
            Sprite damagedSprite = LoadSprite(DamagedPath);
            Sprite stump = LoadSprite(BrokenBasePath);
            Sprite debris = LoadSprite(BrokenDebrisPath);
            Assert.That(intact.sprite, Is.SameAs(intactSprite), "A fresh crate shows Crate-Intact.");
            Assert.That(serialized.FindProperty("_intactSprite").objectReferenceValue, Is.SameAs(intactSprite));
            Assert.That(serialized.FindProperty("_crackedSprite").objectReferenceValue, Is.SameAs(damagedSprite),
                "A damaged, living crate shows Crate-Damaged.");

            // No break animation art: one frame per layer, held for the last-frame duration the jar uses.
            SerializedProperty baseFrames = serialized.FindProperty("_baseFrames");
            SerializedProperty shardFrames = serialized.FindProperty("_shardFrames");
            SerializedProperty durations = serialized.FindProperty("_explosionDurations");
            Assert.That(baseFrames.arraySize, Is.EqualTo(1));
            Assert.That(shardFrames.arraySize, Is.EqualTo(1));
            Assert.That(durations.arraySize, Is.EqualTo(1));
            Assert.That(baseFrames.GetArrayElementAtIndex(0).objectReferenceValue, Is.SameAs(stump));
            Assert.That(shardFrames.GetArrayElementAtIndex(0).objectReferenceValue, Is.SameAs(debris));
            Assert.That(durations.GetArrayElementAtIndex(0).floatValue, Is.EqualTo(0.15f).Within(1e-6f));
            Assert.That(remains.sprite, Is.SameAs(stump));
            Assert.That(shards.sprite, Is.SameAs(debris));
            Assert.That(remains.enabled, Is.False, "BreakableObject enables the remains on destruction.");
            Assert.That(shards.enabled, Is.False, "BreakableObject enables the shards on destruction.");

            // Colliders go away on destruction, so characters walk over the stump: it lies on the floor with the
            // debris (just above it) instead of drawing over them like the intact crate.
            Assert.That(remains.sortingLayerName, Is.EqualTo("Floor"));
            Assert.That(remains.sortingOrder, Is.GreaterThan(shards.sortingOrder));
            Assert.That(remains.sortingOrder, Is.EqualTo(CrateRemainsFloorSortingOrder + 1));
            Assert.That(shards.sortingLayerName, Is.EqualTo("Floor"));
            Assert.That(shards.sortingOrder, Is.EqualTo(CrateRemainsFloorSortingOrder));
            foreach (SpriteRenderer renderer in new[] { remains, shards })
            {
                Assert.That(renderer.transform.parent, Is.SameAs(intact.transform), renderer.name);
                Assert.That(renderer.transform.localPosition, Is.EqualTo(Vector3.zero), renderer.name);
                Assert.That(renderer.transform.localScale, Is.EqualTo(Vector3.one), renderer.name);
                Assert.That(renderer.sharedMaterial, Is.SameAs(intact.sharedMaterial), renderer.name);
            }

            var breakable = new SerializedObject(crate.GetComponent<BreakableObject>());
            Assert.That(ReadObjects(breakable.FindProperty("_destroyedRenderers")),
                Is.EqualTo(new Object[] { remains, shards }));
            Assert.That(ReadObjects(breakable.FindProperty("_intactRenderers")), Is.EqualTo(new Object[] { intact }));
        }

        [TestCase(CratePath)]
        [TestCase(JarPath)]
        public void BreakableRemains_SortBelowEveryRendererOfThePlayer(string breakablePath)
        {
            GameObject crate = Load(breakablePath);
            GameObject player = Load(PlayerPath);
            SpriteRenderer remains = crate.transform.Find("Remains").GetComponent<SpriteRenderer>();
            SpriteRenderer shards = crate.transform.Find("RemainsShards").GetComponent<SpriteRenderer>();
            SpriteRenderer[] playerRenderers = player.GetComponentsInChildren<SpriteRenderer>(true);
            SortingGroup[] playerGroups = player.GetComponentsInChildren<SortingGroup>(true);
            Assert.That(playerRenderers, Is.Not.Empty, "the player draws with sprite renderers");

            foreach (SpriteRenderer destroyed in new[] { remains, shards })
            {
                int destroyedLayer = SortingLayer.GetLayerValueFromID(destroyed.sortingLayerID);
                foreach (SpriteRenderer character in playerRenderers)
                {
                    Assert.That(destroyedLayer, Is.LessThan(SortingLayer.GetLayerValueFromID(character.sortingLayerID)),
                        $"{destroyed.name} lies on the floor: a character walks over a destroyed breakable, so the " +
                        $"player's '{character.name}' ({character.sortingLayerName}) must draw above it.");
                }

                foreach (SortingGroup group in playerGroups)
                {
                    Assert.That(destroyedLayer, Is.LessThan(SortingLayer.GetLayerValueFromID(group.sortingLayerID)),
                        $"{destroyed.name} lies on the floor: the player's sorting group '{group.name}' " +
                        $"({group.sortingLayerName}) must draw above it.");
                }
            }
        }

        [Test]
        public void JarRemains_SortExactlyLikeTheCratesBecauseTheJarIsOnlyAVariant()
        {
            GameObject crate = Load(CratePath);
            GameObject jar = Load(JarPath);

            foreach (string name in new[] { "Remains", "RemainsShards" })
            {
                SpriteRenderer expected = crate.transform.Find(name).GetComponent<SpriteRenderer>();
                SpriteRenderer actual = jar.transform.Find(name).GetComponent<SpriteRenderer>();
                Assert.That(actual.sortingLayerID, Is.EqualTo(expected.sortingLayerID), $"{name} sorting layer");
                Assert.That(actual.sortingLayerName, Is.EqualTo(expected.sortingLayerName), $"{name} sorting layer name");
                Assert.That(actual.sortingOrder, Is.EqualTo(expected.sortingOrder), $"{name} sorting order");
            }
        }

        [Test]
        public void CrateRemains_AreHiddenByFogLikeTheIntactCrate()
        {
            GameObject crate = Load(CratePath);
            SerializedProperty destroyed = new SerializedObject(crate.GetComponent<BreakableObject>())
                .FindProperty("_destroyedRenderers");
            Object[] fogRenderers = ReadObjects(new SerializedObject(crate.GetComponent<EntityVisibilityPresenter>())
                .FindProperty("_renderers"));

            Assert.That(destroyed.arraySize, Is.EqualTo(2));
            foreach (Object remains in ReadObjects(destroyed))
            {
                Assert.That(fogRenderers, Does.Contain(remains), remains.name);
            }
        }

        [Test]
        public void CratePrefab_IsDrawnAtNativePixelDensityAsOneAndAHalfWorldUnits()
        {
            GameObject crate = Load(CratePath);

            foreach (string path in new[] { IntactPath, DamagedPath })
            {
                Rect art = OpaqueBounds(ReadPixels(path));
                Assert.That(art.width / PixelsPerUnit * crate.transform.lossyScale.x,
                    Is.EqualTo(CrateWorldSize).Within(1e-4f), $"{path} width in world units");
                Assert.That(art.height / PixelsPerUnit * crate.transform.lossyScale.y,
                    Is.EqualTo(CrateWorldSize).Within(1e-4f), $"{path} height in world units");
            }

            Assert.That(crate.transform.localScale, Is.EqualTo(Vector3.one),
                "The crate is drawn at the tiles' pixel density, not at the old scale of 2.");
        }

        [Test]
        public void CratePrefab_HitColliderMatchesTheArtworkAndTheBlockerSitsOnItsLowerPart()
        {
            GameObject crate = Load(CratePath);
            Rect art = OpaqueBounds(ReadPixels(IntactPath));
            Vector2 pivot = LoadSprite(IntactPath).pivot;
            Vector2 artCentre = (art.center - pivot) / PixelsPerUnit;

            BoxCollider2D hit = crate.GetComponent<BoxCollider2D>();
            Assert.That(hit.isTrigger, Is.False, "The hit collider keeps its previous configuration.");
            Assert.That(hit.size.x, Is.EqualTo(CrateWorldSize).Within(1e-4f));
            Assert.That(hit.size.y, Is.EqualTo(CrateWorldSize).Within(1e-4f));
            Assert.That(hit.offset.x, Is.EqualTo(artCentre.x).Within(1e-4f));
            Assert.That(hit.offset.y, Is.EqualTo(artCentre.y).Within(1e-4f));

            Transform blockerTransform = crate.transform.Find("WorldBlocker");
            BoxCollider2D blocker = blockerTransform.GetComponent<BoxCollider2D>();
            Vector2 blockerCentre = (Vector2)blockerTransform.localPosition + blocker.offset;
            Assert.That(blockerCentre.y, Is.LessThan(artCentre.y), "The footprint is on the lower part of the crate.");
            Assert.That(blockerCentre.x, Is.EqualTo(artCentre.x).Within(1e-4f));
            Assert.That(blocker.size.y, Is.LessThan(hit.size.y), "The footprint is shallower than the artwork.");
        }

        [Test]
        public void CratePrefab_BlockerFootprintIsSolidArtworkWithinTheOpaqueBounds()
        {
            GameObject crate = Load(CratePath);
            Color32[] pixels = ReadPixels(IntactPath);
            Rect art = OpaqueBounds(pixels);
            Vector2 pivot = LoadSprite(IntactPath).pivot;

            Transform blockerTransform = crate.transform.Find("WorldBlocker");
            BoxCollider2D blocker = blockerTransform.GetComponent<BoxCollider2D>();
            Vector2 centre = (Vector2)blockerTransform.localPosition + blocker.offset;
            // Footprint in texels of the 64x64 canvas (bottom-left origin), like the opaque bounds.
            Vector2 min = (centre - (blocker.size * 0.5f)) * PixelsPerUnit + pivot;
            Vector2 max = (centre + (blocker.size * 0.5f)) * PixelsPerUnit + pivot;
            const float epsilon = 1e-3f;

            Assert.That(min.x, Is.GreaterThanOrEqualTo(art.xMin - epsilon), "left of the artwork");
            Assert.That(max.x, Is.LessThanOrEqualTo(art.xMax + epsilon), "right of the artwork");
            Assert.That(min.y, Is.GreaterThanOrEqualTo(art.yMin - epsilon), "below the artwork");
            Assert.That(max.y, Is.LessThanOrEqualTo(art.yMax + epsilon), "above the artwork");
            Assert.That(max.x - min.x, Is.GreaterThanOrEqualTo(art.width * 0.6f), "covers most of the crate width");

            // Every texel the footprint covers is crate: the player cannot be stopped by empty air.
            int firstX = Mathf.CeilToInt(min.x - epsilon), lastX = Mathf.FloorToInt(max.x + epsilon) - 1;
            int firstY = Mathf.CeilToInt(min.y - epsilon), lastY = Mathf.FloorToInt(max.y + epsilon) - 1;
            Assert.That(lastX, Is.GreaterThanOrEqualTo(firstX));
            Assert.That(lastY, Is.GreaterThanOrEqualTo(firstY));
            for (int y = firstY; y <= lastY; y++)
            {
                for (int x = firstX; x <= lastX; x++)
                {
                    Assert.That(pixels[y * CanvasSize + x].a, Is.Not.Zero, $"texel ({x},{y}) of the footprint is transparent");
                }
            }
        }

        [Test]
        public void CrateAndJar_DropPickupsAtTheSameWorldPositionsAsBefore()
        {
            // Pickup drops go through transform.TransformPoint, so the world distance depends on the root scale.
            Vector2[] expectedWorld = { new(-0.7f, -0.4f), new(0.7f, -0.4f), new(0f, 0.7f), new(0f, -1.1f) };

            foreach (string path in new[] { CratePath, JarPath })
            {
                GameObject prefab = Load(path);
                SerializedProperty offsets = new SerializedObject(prefab.GetComponent<BreakableObject>())
                    .FindProperty("_dropOffsets");
                Assert.That(offsets.arraySize, Is.EqualTo(expectedWorld.Length), path);
                for (int index = 0; index < expectedWorld.Length; index++)
                {
                    Vector3 world = prefab.transform.TransformPoint(offsets.GetArrayElementAtIndex(index).vector2Value);
                    Assert.That(world.x, Is.EqualTo(expectedWorld[index].x).Within(1e-4f), $"{path} drop {index} x");
                    Assert.That(world.y, Is.EqualTo(expectedWorld[index].y).Within(1e-4f), $"{path} drop {index} y");
                }
            }
        }

        [Test]
        public void Jar_KeepsItsWorldScaleAndOwnsExactlyOnePresenterAndOneSetOfRemains()
        {
            GameObject jar = Load(JarPath);

            Assert.That(jar.transform.localScale, Is.EqualTo(new Vector3(2f, 2f, 1f)),
                "The jar keeps its 2x look although the crate it varies is drawn at scale 1.");
            Assert.That(jar.GetComponentsInChildren<BreakableDestructionPresenter>(true), Has.Length.EqualTo(1));
            Transform[] transforms = jar.GetComponentsInChildren<Transform>(true);
            Assert.That(transforms.Count(child => child.name == "Remains"), Is.EqualTo(1));
            Assert.That(transforms.Count(child => child.name == "RemainsShards"), Is.EqualTo(1));
            Assert.That(jar.GetComponentsInChildren<SpriteRenderer>(true), Has.Length.EqualTo(3),
                "The intact jar plus its stump and shards: no leftover crate renderer.");

            var hit = jar.GetComponent<BoxCollider2D>();
            Assert.That(hit.size, Is.EqualTo(new Vector2(1f, 1.0625f)));
            var blockerTransform = jar.transform.Find("WorldBlocker");
            var blocker = blockerTransform.GetComponent<BoxCollider2D>();
            Assert.That(blocker.size, Is.EqualTo(new Vector2(0.875f, 0.625f)));
            Assert.That(blocker.offset, Is.EqualTo(new Vector2(0f, -0.25f)));
        }

        private static Object[] ReadObjects(SerializedProperty array)
        {
            var objects = new Object[array.arraySize];
            for (int index = 0; index < objects.Length; index++)
            {
                objects[index] = array.GetArrayElementAtIndex(index).objectReferenceValue;
            }

            return objects;
        }

        // Bounds in texels (bottom-left origin) of the opaque pixels of a 64x64 canvas.
        private static Rect OpaqueBounds(Color32[] pixels)
        {
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            for (int y = 0; y < CanvasSize; y++)
            {
                for (int x = 0; x < CanvasSize; x++)
                {
                    if (pixels[y * CanvasSize + x].a == 0)
                    {
                        continue;
                    }

                    minX = Mathf.Min(minX, x);
                    minY = Mathf.Min(minY, y);
                    maxX = Mathf.Max(maxX, x);
                    maxY = Mathf.Max(maxY, y);
                }
            }

            Assert.That(minX, Is.LessThanOrEqualTo(maxX), "the sprite has opaque pixels");
            return Rect.MinMaxRect(minX, minY, maxX + 1, maxY + 1);
        }

        private static Color32[] ReadPixels(string assetPath)
        {
            // Linear decode, exactly as SpriteNormalImporter reads its source.
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                Assert.That(ImageConversion.LoadImage(texture, System.IO.File.ReadAllBytes(System.IO.Path.GetFullPath(assetPath)), false),
                    Is.True, assetPath);
                Assert.That(texture.width, Is.EqualTo(CanvasSize), assetPath);
                Assert.That(texture.height, Is.EqualTo(CanvasSize), assetPath);
                return texture.GetPixels32();
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }

        private static Sprite LoadSprite(string path)
        {
            Sprite[] sprites = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().ToArray();
            Assert.That(sprites, Has.Length.EqualTo(1), path);
            return sprites[0];
        }

        private static GameObject Load(string path)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(prefab, Is.Not.Null, path);
            return prefab;
        }
    }
}
#endif
