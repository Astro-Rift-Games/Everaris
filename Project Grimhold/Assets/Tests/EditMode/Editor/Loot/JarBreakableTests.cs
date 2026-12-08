#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using Spawning;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using NetworkObject = Fusion.NetworkObject;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// The jar is a visual variant of the crate breakable: both share the Raid's breakable points, the jar
    /// chosen from each point's seed, with the same drop rules.
    /// </summary>
    public sealed class JarBreakableTests
    {
        private const string GameplayScenePath = "Assets/Scenes/Gameplay.unity";
        private const string CatacombsScenePath = "Assets/Scenes/CatacombsMap.unity";
        private const string CratePath = "Assets/Prefabs/BreakableObject.prefab";
        private const string JarPath = "Assets/Prefabs/JarBreakable.prefab";
        private const string PotCloseSpritePath = "Assets/Art/Props/Pot-Close.png";
        private const string BreakSheetPath = "Assets/Art/Props/Pot-Break-Sheet.png";
        private const string BaseSheetPath = "Assets/Art/Props/Pot-Break-Base-Sheet.png";
        private const string ShardsSheetPath = "Assets/Art/Props/Pot-Break-Shards-Sheet.png";
        private const int ExplosionFrameCount = 6;
        private const string PotBrokenPath = "Assets/Art/Props/Pot-Broken.png";
        private const int BreakFrameCount = 8;
        private const int BreakCellSize = 64;
        // Highest Floor-layer sorting order among dungeon content (BreakableFloor tiles use up to 28).
        private const int MaxFloorLayerOrderInTheDungeonContent = 28;
        private const int JarRemainsFloorSortingOrder = 30;

        [Test]
        public void Rule_IsOffAtZeroAndCertainAtAHundred()
        {
            for (ulong seed = 0; seed < 64; seed++)
            {
                Assert.That(JarBreakableSpawnRules.ShouldSpawnJar(seed, 0), Is.False);
                Assert.That(JarBreakableSpawnRules.ShouldSpawnJar(seed, -5), Is.False);
                Assert.That(JarBreakableSpawnRules.ShouldSpawnJar(seed, 100), Is.True);
                Assert.That(JarBreakableSpawnRules.ShouldSpawnJar(seed, 250), Is.True);
            }
        }

        [Test]
        public void Rule_AtFiftyPercent_TurnsAboutHalfOfTheBreakablesIntoJars()
        {
            const int samples = 20_000;
            int jars = 0;
            for (int index = 0; index < samples; index++)
            {
                ulong seed = LootContainerSeedRules.Derive(987_654_321UL, 1, (int)SpawnGroupType.Breakables, index);
                if (JarBreakableSpawnRules.ShouldSpawnJar(seed, 50))
                {
                    jars++;
                }
            }

            Assert.That(jars, Is.InRange(samples * 47 / 100, samples * 53 / 100));
        }

        [Test]
        public void Rule_DoesNotFollowTheCoffinRoll()
        {
            int differences = 0;
            for (int index = 0; index < 2_000; index++)
            {
                ulong seed = LootContainerSeedRules.Derive(42UL, 1, (int)SpawnGroupType.Breakables, index);
                if (JarBreakableSpawnRules.ShouldSpawnJar(seed, 50) !=
                    CoffinContainerSpawnRules.ShouldSpawnCoffin(seed, 50))
                {
                    differences++;
                }
            }

            // Independent rolls disagree about half of the time; a shared roll would never disagree.
            Assert.That(differences, Is.InRange(800, 1_200));
        }

        [Test]
        public void JarPrefab_IsItsOwnNetworkPrefab()
        {
            GameObject jar = Load(JarPath);

            Assert.That(jar.GetComponent<NetworkObject>(), Is.Not.Null);
            Assert.That(jar.GetComponent<BreakableObject>(), Is.Not.Null);
            Assert.That(AssetDatabase.GetLabels(jar), Does.Contain("FusionPrefab"));
            Assert.That(AssetDatabase.AssetPathToGUID(JarPath), Is.Not.EqualTo(AssetDatabase.AssetPathToGUID(CratePath)));
        }

        [TestCase(GameplayScenePath)]
        [TestCase(CatacombsScenePath)]
        public void RaidScene_SpawnsHalfOfItsBreakablesAsJars(string scenePath)
        {
            Scene scene = EditorSceneManager.OpenPreviewScene(scenePath);
            try
            {
                NetworkSpawnManager manager = FindManager(scene);
                Assert.That(manager, Is.Not.Null, $"{scenePath} spawn manager");

                Assert.That(manager.BreakablePrefab.IsValid, Is.True);
                Assert.That(manager.JarBreakablePrefab.IsValid, Is.True);
                Assert.That(manager.JarBreakablePrefab, Is.Not.EqualTo(manager.BreakablePrefab));
                Assert.That(manager.JarBreakableChancePercent, Is.EqualTo(50));
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        [Test]
        public void CopyReferencesFrom_CopiesTheJarVariantAndItsChance()
        {
            Scene scene = EditorSceneManager.OpenPreviewScene(GameplayScenePath);
            var targetObject = new GameObject("Persistent jar loot manager");
            NetworkSpawnManager target = targetObject.AddComponent<NetworkSpawnManager>();
            try
            {
                NetworkSpawnManager source = FindManager(scene);
                SetPrivateField(source, "_jarBreakablePrefab", source.LootContainerPrefab);
                SetPrivateField(source, "_jarBreakableChancePercent", 35);

                Assert.That(target.CopyReferencesFrom(source), Is.True);
                Assert.That(target.JarBreakablePrefab, Is.EqualTo(source.LootContainerPrefab));
                Assert.That(target.JarBreakableChancePercent, Is.EqualTo(35));
            }
            finally
            {
                Object.DestroyImmediate(targetObject);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        [TestCase(0, true)]
        [TestCase(50, false)]
        public void MissingJarVariant_IsAllowedOnlyWhenDisabled(int chancePercent, bool expected)
        {
            Scene scene = EditorSceneManager.OpenPreviewScene(GameplayScenePath);
            var targetObject = new GameObject("Persistent jar loot manager");
            NetworkSpawnManager target = targetObject.AddComponent<NetworkSpawnManager>();
            try
            {
                NetworkSpawnManager source = FindManager(scene);
                SetPrivateField(source, "_jarBreakablePrefab", default(Fusion.NetworkPrefabRef));
                SetPrivateField(source, "_jarBreakableChancePercent", chancePercent);
                if (!expected)
                {
                    LogAssert.Expect(LogType.Error,
                        $"[NetworkSpawnManager] Scene manager '{source.name}' enables jar breakables but has no valid jar prefab. Breakable groups will be skipped.");
                }

                Assert.That(target.CopyReferencesFrom(source), Is.EqualTo(expected));
            }
            finally
            {
                Object.DestroyImmediate(targetObject);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        [Test]
        public void JarVariant_CannotBypassInitialContentViaExplicitSpawn()
        {
            Scene scene = EditorSceneManager.OpenPreviewScene(GameplayScenePath);
            var targetObject = new GameObject("Persistent jar loot manager");
            NetworkSpawnManager target = targetObject.AddComponent<NetworkSpawnManager>();
            try
            {
                NetworkSpawnManager source = FindManager(scene);
                SetPrivateField(target, "_jarBreakablePrefab", source.JarBreakablePrefab);
                LogAssert.Expect(LogType.Error,
                    "[NetworkSpawnManager] Randomized scene entities cannot bypass their dedicated initial-content pipeline.");

                Assert.That(target.Spawn(source.JarBreakablePrefab, Vector3.zero, Quaternion.identity), Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(targetObject);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        [Test]
        public void BreakSheet_IsEightGridCellsAnchoredLikeTheIntactJar()
        {
            Sprite intact = LoadSprites(PotCloseSpritePath).Single();
            Sprite[] frames = LoadSprites(BreakSheetPath)
                .OrderBy(sprite => sprite.rect.x)
                .ToArray();

            Assert.That(frames, Has.Length.EqualTo(BreakFrameCount));
            // The intact sprite is trimmed, so each 64x64 cell must pivot on the same texel the intact jar does:
            // that makes frame 0 land on the intact jar pixel for pixel in world space.
            Vector2 intactAnchor = intact.rect.position + intact.pivot;
            for (int index = 0; index < frames.Length; index++)
            {
                Assert.That(frames[index].name, Is.EqualTo($"Pot-Break-Sheet_{index}"));
                Assert.That(frames[index].rect,
                    Is.EqualTo(new Rect(index * BreakCellSize, 0f, BreakCellSize, BreakCellSize)));
                Assert.That(frames[index].rect.position + frames[index].pivot - new Vector2(index * BreakCellSize, 0f),
                    Is.EqualTo(intactAnchor), $"frame {index} anchor");
                Assert.That(frames[index].pixelsPerUnit, Is.EqualTo(intact.pixelsPerUnit));
            }

            AssertPixelArtImport(BreakSheetPath, SpriteImportMode.Multiple);
        }

        [TestCase(BaseSheetPath, "Pot-Break-Base-Sheet")]
        [TestCase(ShardsSheetPath, "Pot-Break-Shards-Sheet")]
        public void ExplosionLayerSheet_IsSixGridCellsAnchoredLikeTheIntactJar(string path, string spriteName)
        {
            Sprite intact = LoadSprites(PotCloseSpritePath).Single();
            Sprite[] cells = LoadSprites(path).OrderBy(sprite => sprite.rect.x).ToArray();

            Assert.That(cells, Has.Length.EqualTo(ExplosionFrameCount));
            Vector2 intactAnchor = intact.rect.position + intact.pivot;
            for (int index = 0; index < cells.Length; index++)
            {
                Assert.That(cells[index].name, Is.EqualTo($"{spriteName}_{index}"));
                Assert.That(cells[index].rect,
                    Is.EqualTo(new Rect(index * BreakCellSize, 0f, BreakCellSize, BreakCellSize)));
                Assert.That(cells[index].rect.position + cells[index].pivot - new Vector2(index * BreakCellSize, 0f),
                    Is.EqualTo(intactAnchor), $"cell {index} anchor");
                Assert.That(cells[index].pixelsPerUnit, Is.EqualTo(intact.pixelsPerUnit));
            }

            AssertPixelArtImport(path, SpriteImportMode.Multiple);
        }

        [Test]
        public void ExplosionLayerSheets_CompositeToTheCombinedSheetFramesAndNeverOverlap()
        {
            Color32[] combined = ReadPixels(BreakSheetPath, BreakCellSize * 8);
            Color32[] baseCells = ReadPixels(BaseSheetPath, BreakCellSize * ExplosionFrameCount);
            Color32[] shardCells = ReadPixels(ShardsSheetPath, BreakCellSize * ExplosionFrameCount);

            for (int cell = 0; cell < ExplosionFrameCount; cell++)
            {
                for (int y = 0; y < BreakCellSize; y++)
                {
                    for (int x = 0; x < BreakCellSize; x++)
                    {
                        Color32 baseColor = baseCells[y * BreakCellSize * ExplosionFrameCount + cell * BreakCellSize + x];
                        Color32 shardColor = shardCells[y * BreakCellSize * ExplosionFrameCount + cell * BreakCellSize + x];
                        Color32 original = combined[y * BreakCellSize * 8 + (cell + 2) * BreakCellSize + x];
                        Assert.That(baseColor.a != 0 && shardColor.a != 0, Is.False,
                            $"cell {cell} ({x},{y}): base and shards overlap");
                        Color32 merged = baseColor.a != 0 ? baseColor : shardColor;
                        Assert.That(merged.a, Is.EqualTo(original.a), $"cell {cell} ({x},{y}) alpha");
                        if (original.a != 0)
                        {
                            Assert.That(new Color32(merged.r, merged.g, merged.b, merged.a),
                                Is.EqualTo(new Color32(original.r, original.g, original.b, original.a)),
                                $"cell {cell} ({x},{y}) colour");
                        }
                    }
                }
            }

            // The split frame is entirely base; later frames put the stump in the base and the rest in the shards.
            Assert.That(CountOpaque(shardCells, 0), Is.Zero, "the split frame lives entirely in the base");
            for (int cell = 1; cell < ExplosionFrameCount; cell++)
            {
                Assert.That(CountOpaque(baseCells, cell), Is.GreaterThan(0), $"cell {cell} stump");
                Assert.That(CountOpaque(shardCells, cell), Is.GreaterThan(0), $"cell {cell} shards");
            }
        }

        private static Color32[] ReadPixels(string assetPath, int expectedWidth)
        {
            string fullPath = System.IO.Path.GetFullPath(assetPath);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                Assert.That(ImageConversion.LoadImage(texture, System.IO.File.ReadAllBytes(fullPath), false), Is.True, assetPath);
                Assert.That(texture.width, Is.EqualTo(expectedWidth), assetPath);
                Assert.That(texture.height, Is.EqualTo(BreakCellSize), assetPath);
                return texture.GetPixels32();
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }

        private static int CountOpaque(Color32[] pixels, int cell)
        {
            int count = 0;
            for (int y = 0; y < BreakCellSize; y++)
            {
                for (int x = 0; x < BreakCellSize; x++)
                {
                    if (pixels[y * BreakCellSize * ExplosionFrameCount + cell * BreakCellSize + x].a != 0)
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        [Test]
        public void BrokenRemains_IsOneSpriteAnchoredLikeTheIntactJar()
        {
            Sprite intact = LoadSprites(PotCloseSpritePath).Single();
            Sprite broken = LoadSprites(PotBrokenPath).Single();

            Assert.That(broken.rect, Is.EqualTo(new Rect(0f, 0f, BreakCellSize, BreakCellSize)));
            Assert.That(broken.rect.position + broken.pivot, Is.EqualTo(intact.rect.position + intact.pivot));
            AssertPixelArtImport(PotBrokenPath, SpriteImportMode.Single);
        }

        [Test]
        public void JarPrefab_CracksOnDamageAndExplodesOnTwoRemainsRenderers()
        {
            GameObject jar = Load(JarPath);
            BreakableDestructionPresenter[] presenters = jar.GetComponents<BreakableDestructionPresenter>();
            Assert.That(presenters, Has.Length.EqualTo(1));
            BreakableDestructionPresenter presenter = presenters[0];
            Assert.That(jar.GetComponent<NetworkObject>().NetworkedBehaviours, Does.Contain(presenter));

            var serialized = new SerializedObject(presenter);
            Assert.That(serialized.FindProperty("_breakable").objectReferenceValue,
                Is.SameAs(jar.GetComponent<BreakableObject>()));
            SpriteRenderer intact = jar.GetComponent<SpriteRenderer>();
            Assert.That(serialized.FindProperty("_intactRenderer").objectReferenceValue, Is.SameAs(intact));
            var remains = (SpriteRenderer)serialized.FindProperty("_remainsRenderer").objectReferenceValue;
            var shards = (SpriteRenderer)serialized.FindProperty("_shardsRenderer").objectReferenceValue;
            Assert.That(remains, Is.Not.Null);
            Assert.That(shards, Is.Not.Null);
            Assert.That(remains.gameObject.name, Is.EqualTo("Remains"));
            Assert.That(shards.gameObject.name, Is.EqualTo("RemainsShards"));
            Assert.That(shards, Is.Not.SameAs(remains));
            Assert.That(remains.enabled, Is.False, "BreakableObject enables the remains on destruction.");
            Assert.That(shards.enabled, Is.False, "BreakableObject enables the shards on destruction.");

            Sprite[] sheet = LoadSprites(BreakSheetPath).OrderBy(sprite => sprite.rect.x).ToArray();
            Sprite[] baseCells = LoadSprites(BaseSheetPath).OrderBy(sprite => sprite.rect.x).ToArray();
            Sprite[] shardCells = LoadSprites(ShardsSheetPath).OrderBy(sprite => sprite.rect.x).ToArray();
            Sprite potClose = LoadSprites(PotCloseSpritePath).Single();
            Assert.That(serialized.FindProperty("_intactSprite").objectReferenceValue, Is.SameAs(potClose));
            Assert.That(intact.sprite, Is.SameAs(potClose), "A fresh jar keeps its intact look.");
            Assert.That(serialized.FindProperty("_crackedSprite").objectReferenceValue, Is.SameAs(sheet[1]),
                "The crack lines are sheet frame 1.");

            // Explosion frames 2..7 on two renderers: the stump in front, the shards on the floor.
            SerializedProperty baseFrames = serialized.FindProperty("_baseFrames");
            SerializedProperty shardFrames = serialized.FindProperty("_shardFrames");
            Assert.That(baseFrames.arraySize, Is.EqualTo(ExplosionFrameCount));
            Assert.That(shardFrames.arraySize, Is.EqualTo(ExplosionFrameCount));
            for (int index = 0; index < ExplosionFrameCount; index++)
            {
                Assert.That(baseFrames.GetArrayElementAtIndex(index).objectReferenceValue, Is.SameAs(baseCells[index]));
                Assert.That(shardFrames.GetArrayElementAtIndex(index).objectReferenceValue, Is.SameAs(shardCells[index]));
            }

            float[] expectedDurations = { 0.06f, 0.06f, 0.06f, 0.07f, 0.07f, 0.15f };
            SerializedProperty durations = serialized.FindProperty("_explosionDurations");
            Assert.That(durations.arraySize, Is.EqualTo(expectedDurations.Length));
            for (int index = 0; index < expectedDurations.Length; index++)
            {
                Assert.That(durations.GetArrayElementAtIndex(index).floatValue,
                    Is.EqualTo(expectedDurations[index]).Within(1e-6f));
            }

            Assert.That(remains.sprite, Is.SameAs(baseCells[ExplosionFrameCount - 1]),
                "The remains show the last base cell even before the presenter runs.");
            Assert.That(shards.sprite, Is.SameAs(shardCells[ExplosionFrameCount - 1]),
                "The shards show the last shard cell even before the presenter runs.");

            // Same transform chain as the intact renderer, so the cells overlay the intact sprite.
            foreach (SpriteRenderer renderer in new[] { remains, shards })
            {
                Assert.That(renderer.transform.parent, Is.SameAs(intact.transform), renderer.name);
                Assert.That(renderer.transform.localPosition, Is.EqualTo(Vector3.zero), renderer.name);
                Assert.That(renderer.transform.localRotation, Is.EqualTo(Quaternion.identity), renderer.name);
                Assert.That(renderer.transform.localScale, Is.EqualTo(Vector3.one), renderer.name);
                Assert.That(renderer.drawMode, Is.EqualTo(intact.drawMode), renderer.name);
                Assert.That(renderer.sharedMaterial, Is.SameAs(intact.sharedMaterial), renderer.name);
            }

            // The jar is only a variant of the crate: destroyed, its remains lie on the floor so characters walk
            // over them. The shards sit above any floor tile and the stump just above the shards.
            Assert.That(intact.sortingLayerName, Is.EqualTo("Characters"));
            Assert.That(remains.sortingLayerName, Is.EqualTo("Floor"),
                "colliders go away on destruction, so characters walk over the jar stump like over the crate's");
            Assert.That(shards.sortingLayerName, Is.EqualTo("Floor"));
            Assert.That(shards.sortingOrder, Is.EqualTo(JarRemainsFloorSortingOrder));
            Assert.That(shards.sortingOrder, Is.GreaterThan(MaxFloorLayerOrderInTheDungeonContent));
            Assert.That(remains.sortingOrder, Is.EqualTo(JarRemainsFloorSortingOrder + 1));
            Assert.That(remains.sortingOrder, Is.GreaterThan(shards.sortingOrder));

            // Visibility and destruction wiring stay owned by the existing components.
            var breakable = new SerializedObject(jar.GetComponent<BreakableObject>());
            SerializedProperty destroyed = breakable.FindProperty("_destroyedRenderers");
            Assert.That(destroyed.arraySize, Is.EqualTo(2));
            Assert.That(ReadObjects(destroyed), Is.EquivalentTo(new Object[] { remains, shards }));
            EntityVisibilityPresenter visibility = jar.GetComponentInChildren<EntityVisibilityPresenter>(true);
            SerializedProperty visible = new SerializedObject(visibility).FindProperty("_renderers");
            Assert.That(ReadObjects(visible), Does.Contain(remains), "The stump stays under fog-of-war visibility.");
            Assert.That(ReadObjects(visible), Does.Contain(shards), "The shards stay under fog-of-war visibility.");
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

        [Test]
        public void JarRemains_AreLitLikeTheFloor()
        {
            int floorLayerId = SortingLayer.NameToID("Floor");
            Assert.That(floorLayerId, Is.Not.Zero);
            // Both the stump and the shards must sit on the lit Floor layer.
            GameObject jar = Load(JarPath);
            foreach (string remainsName in new[] { "Remains", "RemainsShards" })
            {
                Assert.That(jar.transform.Find(remainsName).GetComponent<SpriteRenderer>().sortingLayerID,
                    Is.EqualTo(floorLayerId), $"{remainsName} lies on the Floor layer the global light targets.");
            }

            // CatacombsMap is the dungeon that spawns breakables; the Gameplay graybox has no Breakables group.
            foreach (string path in new[] { CatacombsScenePath })
            {
                Scene scene = EditorSceneManager.OpenPreviewScene(path);
                try
                {
                    var global = scene.GetRootGameObjects()
                        .SelectMany(root => root.GetComponentsInChildren<UnityEngine.Rendering.Universal.Light2D>(true))
                        .Where(light => light.lightType == UnityEngine.Rendering.Universal.Light2D.LightType.Global)
                        .ToArray();
                    Assert.That(global, Is.Not.Empty, path);
                    Assert.That(global.Any(light => light.targetSortingLayers.Contains(floorLayerId)), Is.True,
                        $"{path}: a global light must target the Floor layer the remains sit on.");
                }
                finally
                {
                    EditorSceneManager.ClosePreviewScene(scene);
                }
            }
        }

        private static Sprite[] LoadSprites(string path)
        {
            Sprite[] sprites = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().ToArray();
            Assert.That(sprites, Is.Not.Empty, path);
            return sprites;
        }

        private static void AssertPixelArtImport(string path, SpriteImportMode mode)
        {
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            Assert.That(importer.textureType, Is.EqualTo(TextureImporterType.Sprite), path);
            Assert.That(importer.spriteImportMode, Is.EqualTo(mode), path);
            Assert.That(importer.spritePixelsPerUnit, Is.EqualTo(16f), path);
            Assert.That(importer.filterMode, Is.EqualTo(FilterMode.Point), path);
            Assert.That(importer.mipmapEnabled, Is.False, path);
            Assert.That(importer.textureCompression, Is.EqualTo(TextureImporterCompression.Uncompressed), path);
        }

        private static NetworkSpawnManager FindManager(Scene scene)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (NetworkSpawnManager manager in root.GetComponentsInChildren<NetworkSpawnManager>(true))
                {
                    if (manager.LootContainerPrefab.IsValid)
                    {
                        return manager;
                    }
                }
            }

            return null;
        }

        private static void SetPrivateField(NetworkSpawnManager manager, string name, object value)
        {
            FieldInfo field = typeof(NetworkSpawnManager).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(manager, value);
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
