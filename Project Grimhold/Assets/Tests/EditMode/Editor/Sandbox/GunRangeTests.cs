using System.Collections.Generic;
using System.IO;
using System.Linq;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Sandbox
{
    public sealed class GunRangeTests
    {
        private const string LootCatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";

        [Test]
        public void ButtonRules_CanTrigger_RespectsCooldown()
        {
            Assert.That(GunRangeButtonRules.CanTrigger(10f, -1f, 0.5f), Is.True);
            Assert.That(GunRangeButtonRules.CanTrigger(10.2f, 10.0f, 0.5f), Is.False);
            Assert.That(GunRangeButtonRules.CanTrigger(10.5f, 10.0f, 0.5f), Is.True);
            Assert.That(GunRangeButtonRules.CanTrigger(float.NaN, 0f, 0.5f), Is.False);
        }

        [Test]
        public void ButtonRules_EveryActionHasPromptAndLabel()
        {
            foreach (GunRangeInteractableAction action in System.Enum.GetValues(typeof(GunRangeInteractableAction)))
            {
                Assert.That(string.IsNullOrWhiteSpace(GunRangeButtonRules.GetDefaultPrompt(action)), Is.False);
                Assert.That(string.IsNullOrWhiteSpace(GunRangeButtonRules.GetDefaultWorldLabel(action)), Is.False);
            }
        }

        [Test]
        public void InventoryLayout_IncludesEveryWeaponShieldArmorConsumableUtilityAndGemWithNoOverlaps()
        {
            LootDefinitionCatalog catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(LootCatalogPath);
            Assert.That(catalog, Is.Not.Null, "LootDefinitionCatalog must exist at " + LootCatalogPath);

            IReadOnlyList<GunRangePickupSpec> specs = GunRangeInventoryLayout.BuildLayout(catalog);
            Assert.That(specs.Count, Is.GreaterThanOrEqualTo(60));

            int expectedWeapons = 0;
            int expectedArmors = 0;
            int expectedShields = 0;
            int expectedConsumables = 0;
            int expectedUtilities = 0;
            int total = catalog.DefinitionCount;
            for (int i = 0; i < total; i++)
            {
                Assert.That(catalog.TryGetByIndex(i, out LootDefinition def), Is.True);
                switch (def.Category)
                {
                    case LootCategory.Weapon: expectedWeapons++; break;
                    case LootCategory.Shield: expectedShields++; break;
                    case LootCategory.Helmet:
                    case LootCategory.Armor:
                    case LootCategory.Gloves:
                    case LootCategory.Boots: expectedArmors++; break;
                    case LootCategory.Consumable: expectedConsumables++; break;
                    case LootCategory.Utility: expectedUtilities++; break;
                }
            }

            Assert.That(specs.Count(s => s.Section == GunRangeInventoryLayout.SectionWeapons), Is.EqualTo(expectedWeapons));
            Assert.That(specs.Count(s => s.Section == GunRangeInventoryLayout.SectionShieldAndArmor), Is.EqualTo(expectedShields + expectedArmors));
            Assert.That(specs.Count(s => s.Section == GunRangeInventoryLayout.SectionConsumables), Is.EqualTo(expectedConsumables));
            Assert.That(specs.Count(s => s.Section == GunRangeInventoryLayout.SectionUtilities), Is.EqualTo(expectedUtilities));
            Assert.That(specs.Any(s => s.LootId.Value == "GEM_FIRE_GEM"), Is.True);
            Assert.That(specs.Any(s => s.LootId.Value == "GEM_ICE_GEM"), Is.True);
            Assert.That(specs.Any(s => s.LootId.Value == "GEM_LIGHTNING_GEM"), Is.True);
            Assert.That(specs.Any(s => s.LootId.Value == "GEM_TOXIC_GEM"), Is.True);
            Assert.That(specs.Any(s => s.LootId.Value == "coins" && s.Amount == 100), Is.True);

            for (int i = 0; i < specs.Count; i++)
            {
                Assert.That(catalog.TryGetIndex(specs[i].LootId, out _), Is.True, $"Missing index for {specs[i].LootId}");
                if (specs[i].LootId.Value != "coins")
                {
                    Assert.That(specs[i].Amount, Is.EqualTo(1), $"Expected 1 copy of {specs[i].LootId}");
                }

                for (int j = i + 1; j < specs.Count; j++)
                {
                    float dist = Vector2.Distance(specs[i].Position, specs[j].Position);
                    Assert.That(dist, Is.GreaterThanOrEqualTo(1.75f),
                        $"Overlap between {specs[i].LootId} at {specs[i].Position} and {specs[j].LootId} at {specs[j].Position}");
                }
            }
        }

        [Test]
        public void EnemyChoreography_SpecterCyclesAllNineStatesAndRotatesAllSixDirections()
        {
            var schedule = new EnemyChoreographySchedule(EnemyChoreographyKind.Specter);
            var visitedStates = new HashSet<SpecterStateType> { schedule.CurrentStep.SpecterState };
            var visitedDirections = new HashSet<string> { schedule.CurrentDirectionName };

            for (int tick = 0; tick < 600; tick++)
            {
                if (schedule.Advance(0.25f))
                {
                    visitedStates.Add(schedule.CurrentStep.SpecterState);
                    visitedDirections.Add(schedule.CurrentDirectionName);
                }
            }

            foreach (SpecterStateType state in System.Enum.GetValues(typeof(SpecterStateType)))
            {
                Assert.That(visitedStates.Contains(state), Is.True, $"Specter schedule missed state {state}");
            }

            Assert.That(visitedDirections.Count, Is.EqualTo(6), "Specter schedule should cycle all 6 directions across loops.");
        }

        [Test]
        public void EnemyChoreography_SlimesAndSkeletonLoopThroughAllSteps()
        {
            foreach (EnemyChoreographyKind kind in new[]
            {
                EnemyChoreographyKind.BlueSlime,
                EnemyChoreographyKind.GreenSlime,
                EnemyChoreographyKind.RedSlime,
                EnemyChoreographyKind.SkeletonRanged,
                EnemyChoreographyKind.BaseMelee
            })
            {
                var schedule = new EnemyChoreographySchedule(kind);
                var visited = new HashSet<string> { schedule.CurrentStep.Label };
                for (int tick = 0; tick < 200; tick++)
                {
                    if (schedule.Advance(0.2f))
                    {
                        visited.Add(schedule.CurrentStep.Label);
                    }
                }

                Assert.That(visited.Count, Is.EqualTo(schedule.StepCount), $"Kind {kind} missed steps");
            }
        }

        [Test]
        public void CatacombsElevationTestScene_ContainsAllGunRangeSystemsAndZeroMissingScripts()
        {
            Scene scene = EditorSceneManager.OpenPreviewScene(GunRangeSceneBuilder.ScenePath);
            try
            {
                GameObject[] roots = scene.GetRootGameObjects();
                Assert.That(roots.Length, Is.GreaterThan(0));

                var allTransforms = new List<Transform>();
                foreach (GameObject root in roots)
                {
                    allTransforms.AddRange(root.GetComponentsInChildren<Transform>(true));
                }

                foreach (Transform tf in allTransforms)
                {
                    Assert.That(GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(tf.gameObject), Is.EqualTo(0),
                        $"Missing script on {tf.gameObject.name}");
                }

                GunRangeButtonInteractable[] buttons = roots.SelectMany(r => r.GetComponentsInChildren<GunRangeButtonInteractable>(true)).ToArray();
                Assert.That(buttons.Length, Is.EqualTo(System.Enum.GetValues(typeof(GunRangeInteractableAction)).Length));

                int interactableLayer = LayerMask.NameToLayer("Interactable");
                var seenActions = new HashSet<GunRangeInteractableAction>();
                foreach (GunRangeButtonInteractable btn in buttons)
                {
                    Assert.That(seenActions.Add(btn.Action), Is.True, $"Duplicate button action {btn.Action}");
                    Assert.That(btn.gameObject.layer, Is.EqualTo(interactableLayer));
                    Assert.That(btn.GetComponent<Collider2D>(), Is.Not.Null);
                    Assert.That(btn.GetComponent<Collider2D>().isTrigger, Is.True);
                    Assert.That(btn.GetComponent<InteractionPromptMetadata>(), Is.Not.Null);
                    Assert.That(btn.GetComponent<WorldObjectElevation>(), Is.Not.Null);
                    Assert.That(btn.Controller, Is.Not.Null);
                }

                GunRangeSceneController[] controllers = roots.SelectMany(r => r.GetComponentsInChildren<GunRangeSceneController>(true)).ToArray();
                Assert.That(controllers.Length, Is.EqualTo(1));
                AssertAllSerializedRefsWired(controllers[0]);

                SandboxEnemySpawner[] spawners = roots.SelectMany(r => r.GetComponentsInChildren<SandboxEnemySpawner>(true)).ToArray();
                Assert.That(spawners.Length, Is.EqualTo(1));
                AssertAllSerializedRefsWired(spawners[0]);

                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<SandboxPlayerController>(true)).Count(), Is.EqualTo(1));
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<SandboxPanel>(true)).Count(), Is.EqualTo(1));
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<StructuralStairZone>(true)).Count(), Is.EqualTo(2));
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<NetworkBreakableFloor>(true)).Count(), Is.EqualTo(5));
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<NetworkDeployableConnection>(true)).Count(), Is.EqualTo(5));
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<DynamicOcclusionSector>(true)).Count(), Is.EqualTo(2));
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<NetworkSocketAltar>(true)).Count(), Is.EqualTo(1));
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<ExtractionSanctuary>(true)).Count(), Is.EqualTo(1));
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<NetworkDoor>(true)).Count(), Is.GreaterThanOrEqualTo(2));
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<SpikesTrap>(true)).Count(), Is.GreaterThanOrEqualTo(2));
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<DartTrap>(true)).Count(), Is.GreaterThanOrEqualTo(2));
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<CollapseFloorRiftVisual>(true)).Count(), Is.GreaterThanOrEqualTo(2));
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<CollapseWallRiftVisual>(true)).Count(), Is.GreaterThanOrEqualTo(2));
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<GunRangeRiftShowcase>(true)).Count(), Is.EqualTo(1));

                var sortKeys = new HashSet<uint>();
                foreach (NetworkObject no in roots.SelectMany(r => r.GetComponentsInChildren<NetworkObject>(true)))
                {
                    uint sortKey = no.SortKey;
                    Assert.That(sortKey, Is.GreaterThan(0u), $"Zero SortKey on {no.name}");
                    Assert.That(sortKeys.Add(sortKey), Is.True, $"Duplicate SortKey {sortKey} on {no.name}");
                }
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        [Test]
        public void BreakablePrefabs_MeetRandomGenerationContractForGunRangeSpawning()
        {
            foreach (string path in new[] { "Assets/Prefabs/BreakableObject.prefab", "Assets/Prefabs/JarBreakable.prefab" })
            {
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.That(prefab, Is.Not.Null, $"Missing prefab at {path}");

                BreakableObject breakable = prefab.GetComponent<BreakableObject>();
                Assert.That(breakable, Is.Not.Null, $"Missing BreakableObject on {path}");
                Assert.That(breakable.LootTable, Is.Not.Null, $"Missing LootTable on {path}");
                Assert.That(breakable.LootCatalog, Is.Not.Null, $"Missing LootCatalog on {path}");
                Assert.That(breakable.DropCapacity, Is.GreaterThan(0), $"DropCapacity must be > 0 on {path}");
                Assert.That(breakable.PickupPrefab.IsValid, Is.True, $"PickupPrefab must be valid on {path}");
            }
        }

        private static void AssertAllSerializedRefsWired(Component target)
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            foreach (System.Reflection.FieldInfo field in target.GetType().GetFields(flags))
            {
                if (!field.IsDefined(typeof(SerializeField), inherit: true))
                {
                    continue;
                }

                if (field.FieldType == typeof(NetworkPrefabRef))
                {
                    var prefabRef = (NetworkPrefabRef)field.GetValue(target);
                    Assert.That(prefabRef.IsValid, Is.True, $"{target.GetType().Name}.{field.Name} NetworkPrefabRef is invalid/empty.");
                }
                else if (typeof(UnityEngine.Object).IsAssignableFrom(field.FieldType))
                {
                    var obj = (UnityEngine.Object)field.GetValue(target);
                    Assert.That(obj, Is.Not.Null, $"{target.GetType().Name}.{field.Name} is null.");
                }
            }
        }
    }
}
