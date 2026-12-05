#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using System.Reflection;
using Fusion;
using Fusion.Editor;
using NUnit.Framework;
using Spawning;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Networking
{
    /// <summary>
    /// TASK-349 T3 (S1, S6): the placeholder Altar prefab and the provisional Altar markers of the Catacombs scene. HacknPlan scope 1:
    /// "Aparición del Altar en la raid con la probabilidad de la sección 7"; decision L3: valid locations are dedicated provisional
    /// Altar markers authored in the Catacombs scene. Final art is out of scope (ART-48).
    /// </summary>
    public sealed class SocketAltarSpawnAssetTests
    {
        private const string PrefabPath = "Assets/Prefabs/SocketAltar.prefab";
        private const string PlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string CatacombsScenePath = "Assets/Scenes/CatacombsMap.unity";
        private const string GameplayScenePath = "Assets/Scenes/Gameplay.unity";
        private const string ElevationTestScenePath = "Assets/Scenes/CatacombsElevationTest.unity";
        private const int InteractionLayer = 8;
        private const int WorldCollisionLayer = 6;

        // ---- the prefab ------------------------------------------------------------------------------------------------

        [Test]
        public void Prefab_IsAFusionNetworkPrefabWithTheAltarOnItsRoot()
        {
            GameObject prefab = LoadPrefab();

            Assert.That(prefab.GetComponent<NetworkObject>(), Is.Not.Null);
            Assert.That(prefab.GetComponent<NetworkSocketAltar>(), Is.Not.Null);
            Assert.That(AssetDatabase.GetLabels(prefab), Does.Contain("FusionPrefab"));
        }

        [Test]
        public void ExactlyOneNamedPrefabCarriesTheAltarOnItsRoot_AndItIsTheAltarPrefab()
        {
            // Same search and filter as the PlayMode LoadAltarPrefab helpers: other prefabs may match the name (the UI panel does),
            // but only one has NetworkSocketAltar and NetworkObject on its root.
            string[] carriers = AssetDatabase.FindAssets("t:Prefab SocketAltar")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path =>
                {
                    var candidate = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                    return candidate != null && candidate.TryGetComponent(out NetworkSocketAltar _) &&
                           candidate.TryGetComponent(out NetworkObject _);
                })
                .ToArray();

            Assert.That(carriers, Is.EqualTo(new[] { PrefabPath }));
        }

        [Test]
        public void Prefab_InteractionColliderIsAnEnabledTriggerOnTheInteractionLayerUnderTheNetworkObject()
        {
            GameObject prefab = LoadPrefab();
            NetworkSocketAltar altar = prefab.GetComponent<NetworkSocketAltar>();
            var collider = (Collider2D)Field(altar, "_interactionCollider");

            Assert.That(collider, Is.Not.Null, "The Altar registers with the interaction pipeline through this collider.");
            Assert.That(collider.enabled, Is.True);
            Assert.That(collider.isTrigger, Is.True);
            Assert.That(collider.gameObject.layer, Is.EqualTo(InteractionLayer));
            Assert.That(collider.transform.IsChildOf(prefab.transform), Is.True);
        }

        [Test]
        public void Prefab_UsesTheSameInteractionConfigAsThePlayer()
        {
            GameObject player = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            Assert.That(player, Is.Not.Null);
            var playerConfig = (PlayerInteractionConfig)Field(player.GetComponent<PlayerInteractionNetworkController>(), "_config");
            var altarConfig = (PlayerInteractionConfig)Field(LoadPrefab().GetComponent<NetworkSocketAltar>(), "_interactionConfig");

            Assert.That(playerConfig, Is.Not.Null);
            Assert.That(altarConfig, Is.SameAs(playerConfig));
        }

        [Test]
        public void Prefab_RitualLastsFiveSeconds()
        {
            NetworkSocketAltar altar = LoadPrefab().GetComponent<NetworkSocketAltar>();

            Assert.That((float)Field(altar, "_ritualDurationSeconds"), Is.EqualTo(5f));
            Assert.That(altar.RitualDurationSeconds, Is.EqualTo(5f));
        }

        [Test]
        public void Prefab_HasAPlaceholderSpriteAndABlockingColliderLikeTheLootContainers()
        {
            GameObject prefab = LoadPrefab();
            SpriteRenderer[] sprites = prefab.GetComponentsInChildren<SpriteRenderer>(true);
            Assert.That(sprites, Is.Not.Empty);
            Assert.That(sprites.All(sprite => sprite.sprite != null), Is.True);

            Collider2D[] colliders = prefab.GetComponentsInChildren<Collider2D>(true);
            Assert.That(colliders.Count(collider => collider.isTrigger), Is.EqualTo(1));
            Assert.That(colliders, Has.Some.Matches<Collider2D>(
                collider => !collider.isTrigger && collider.gameObject.layer == WorldCollisionLayer));
        }

        [Test]
        public void Prefab_IsADistinctNetworkPrefabFromTheLootContainer()
        {
            GameObject altar = LoadPrefab();
            GameObject container = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/LootContainer.prefab");

            Assert.That(NetworkObjectEditor.GetPrefabGuid(altar.GetComponent<NetworkObject>()),
                Is.Not.EqualTo(NetworkObjectEditor.GetPrefabGuid(container.GetComponent<NetworkObject>())));
        }

        // ---- the Catacombs scene ----------------------------------------------------------------------------------------

        [Test]
        public void CatacombsScene_HasExactlyOneAltarGroupWithSixToEightProvisionalPoints()
        {
            WithScene(CatacombsScenePath, scene =>
            {
                NetworkSpawnSceneConfiguration configuration = One<NetworkSpawnSceneConfiguration>(scene);
                Assert.That(configuration.Validate(out string failure), Is.True, failure);

                SpawnGroupDefinition[] groups = configuration.SpawnGroups
                    .Where(group => group.Group == SpawnGroupType.SocketAltar).ToArray();
                Assert.That(groups, Has.Length.EqualTo(1));

                SpawnGroupDefinition group = groups[0];
                Assert.That(group.SpawnPoints.Length, Is.InRange(6, 8));
                Assert.That(group.SpawnPoints, Has.None.Null);
                Assert.That(group.SpawnPoints.Distinct().Count(), Is.EqualTo(group.SpawnPoints.Length));
                Assert.That(group.SpawnPoints.Select(point => point.position).Distinct().Count(),
                    Is.EqualTo(group.SpawnPoints.Length));
                Assert.That(group.Amount, Is.EqualTo(1));
                Assert.That(group.SpawnPoints.All(point => point.gameObject.scene == scene), Is.True);
            });
        }

        [Test]
        public void CatacombsScene_AltarPointsAreNamedAsProvisionalAndKeepAwayFromOtherSpawns()
        {
            WithScene(CatacombsScenePath, scene =>
            {
                NetworkSpawnSceneConfiguration configuration = One<NetworkSpawnSceneConfiguration>(scene);
                Transform[] points = configuration.SpawnGroups
                    .Single(group => group.Group == SpawnGroupType.SocketAltar).SpawnPoints;
                Transform parent = points[0].parent;

                Assert.That(parent, Is.Not.Null);
                Assert.That(parent.name.ToLowerInvariant(), Does.Contain("provisional"));
                Assert.That(points.All(point => point.parent == parent), Is.True);

                // Nothing overlaps an existing container, breakable or enemy marker, and nothing starts inside a Sanctuary.
                Vector3[] others = configuration.SpawnGroups
                    .Where(group => group.Group != SpawnGroupType.SocketAltar)
                    .SelectMany(group => group.SpawnPoints)
                    .Select(point => point.position)
                    .Concat(configuration.PlayerSpawnAreas.SelectMany(area => area.SpawnPoints).Select(point => point.position))
                    .ToArray();
                foreach (Transform point in points)
                {
                    float nearest = others.Min(other => Vector2.Distance(other, point.position));
                    Assert.That(nearest, Is.GreaterThanOrEqualTo(1.5f), $"{point.name} is too close to another spawn point.");
                }

                foreach (ExtractionSanctuary sanctuary in All<ExtractionSanctuary>(scene))
                {
                    foreach (Transform point in points)
                    {
                        Assert.That(Vector2.Distance(sanctuary.transform.position, point.position), Is.GreaterThan(6f),
                            $"{point.name} is inside the Sanctuary {sanctuary.name}.");
                    }
                }
            });
        }

        [Test]
        public void CatacombsScene_SpawnManagerReferencesTheAltarPrefab()
        {
            WithScene(CatacombsScenePath, scene =>
            {
                NetworkSpawnManager manager = One<NetworkSpawnManager>(scene);
                GameObject prefab = LoadPrefab();

                Assert.That(manager.SocketAltarPrefab.IsValid, Is.True);
                Assert.That(manager.SocketAltarPrefab.ToString(),
                    Is.EqualTo(NetworkObjectEditor.GetPrefabGuid(prefab.GetComponent<NetworkObject>()).ToString()));
            });
        }

        [TestCase(GameplayScenePath)]
        [TestCase(ElevationTestScenePath)]
        public void OtherScenesThatUseTheSpawnManager_HaveNoAltarGroupAndNoPrefabReference(string scenePath)
        {
            WithScene(scenePath, scene =>
            {
                NetworkSpawnSceneConfiguration configuration = One<NetworkSpawnSceneConfiguration>(scene);
                Assert.That(configuration.SpawnGroups.Any(group => group.Group == SpawnGroupType.SocketAltar), Is.False);
                Assert.That(One<NetworkSpawnManager>(scene).SocketAltarPrefab.IsValid, Is.False);
            });
        }

        // ---- helpers -------------------------------------------------------------------------------------------------------

        private static GameObject LoadPrefab()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            Assert.That(prefab, Is.Not.Null, $"{PrefabPath} is missing.");
            return prefab;
        }

        private static void WithScene(string path, System.Action<Scene> assertions)
        {
            Scene scene = EditorSceneManager.OpenPreviewScene(path);
            try
            {
                assertions(scene);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        private static T[] All<T>(Scene scene) where T : Component => scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<T>(true)).ToArray();

        private static T One<T>(Scene scene) where T : Component
        {
            T[] found = All<T>(scene);
            Assert.That(found, Has.Length.EqualTo(1), $"{typeof(T).Name} in {scene.path}");
            return found[0];
        }

        private static object Field(Object owner, string name)
        {
            FieldInfo field = owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.That(field, Is.Not.Null, $"{owner.GetType().Name}.{name}");
            return field.GetValue(owner);
        }
    }
}
#endif
