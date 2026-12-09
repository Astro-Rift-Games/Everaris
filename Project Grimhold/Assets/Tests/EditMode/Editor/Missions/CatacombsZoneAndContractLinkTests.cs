using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Tests.EditMode.Missions
{
    public sealed class CatacombsZoneAndContractLinkTests
    {
        private const string CatacombsScenePath = "Assets/Scenes/CatacombsMap.unity";
        private const string MissionCatalogPath = "Assets/Scriptable Objects/Missions/MissionDefinitionCatalog.asset";
        private const string RangedSkeletonPrefabPath = "Assets/Prefabs/Enemies/NetworkEnemyRanged.prefab";
        private const string SpecterPrefabPath = "Assets/Prefabs/Enemies/NetworkEnemySpecter.prefab";

        [Test]
        public void CatacombsMap_ContainsValidCatacombsMainZoneTrigger_LeavingSanctuaryPointsOutsideAndCoveringInteriorEnemies()
        {
            var openedScene = EditorSceneManager.OpenScene(CatacombsScenePath, OpenSceneMode.Additive);
            try
            {
                Assert.That(openedScene.IsValid() && openedScene.isLoaded, Is.True,
                    $"Could not load scene '{CatacombsScenePath}'.");

                var triggers = openedScene.GetRootGameObjects()
                    .SelectMany(go => go.GetComponentsInChildren<RaidZoneTrigger>(includeInactive: true))
                    .Where(t => string.Equals(t.ZoneId, "Catacombs_Main", StringComparison.Ordinal))
                    .ToList();

                Assert.That(triggers.Count, Is.GreaterThanOrEqualTo(1),
                    "CatacombsMap.unity must contain at least one RaidZoneTrigger configured with ZoneId == 'Catacombs_Main'.");

                var mainTrigger = triggers[0];
                var col = mainTrigger.GetComponent<Collider2D>();
                Assert.That(col, Is.Not.Null);
                Assert.That(col.isTrigger, Is.True, "Catacombs_Main Collider2D must have isTrigger enabled.");

                // All perimeter PlayerSanctuaryPoints must remain outside Catacombs_Main so exploration triggers on entry
                var sanctuaryRoot = openedScene.GetRootGameObjects()
                    .SelectMany(go => go.GetComponentsInChildren<Transform>(includeInactive: true))
                    .FirstOrDefault(t => t.name == "PlayerSanctuaryPoints");
                Assert.That(sanctuaryRoot, Is.Not.Null, "PlayerSanctuaryPoints root must exist in CatacombsMap.");
                foreach (Transform point in sanctuaryRoot)
                {
                    Assert.That(col.bounds.Contains(point.position), Is.False,
                        $"Sanctuary spawn '{point.name}' at {point.position} should remain outside Catacombs_Main.");
                }

                // Interior enemy spawn markers must have both inside and outside points (Doc 12.1 E02-01)
                var enemyMarkersRoot = openedScene.GetRootGameObjects()
                    .SelectMany(go => go.GetComponentsInChildren<Transform>(includeInactive: true))
                    .FirstOrDefault(t => t.name == "EnemySpawnMarkers");
                Assert.That(enemyMarkersRoot, Is.Not.Null, "EnemySpawnMarkers root must exist in CatacombsMap.");

                int insideCount = 0;
                int outsideCount = 0;
                foreach (Transform marker in enemyMarkersRoot)
                {
                    if (col.bounds.Contains(marker.position)) insideCount++;
                    else outsideCount++;
                }

                Assert.That(insideCount, Is.GreaterThan(0), "Catacombs_Main must cover interior enemy spawn markers.");
                Assert.That(outsideCount, Is.GreaterThan(0), "Some enemy spawn markers must remain outside Catacombs_Main to enforce E02-01.");
            }
            finally
            {
                if (openedScene.IsValid() && openedScene.isLoaded)
                {
                    EditorSceneManager.CloseScene(openedScene, removeScene: true);
                }
            }
        }

        [Test]
        public void Contracts_CON_E_002_And_CON_E_003_MatchPrefabAndZoneIds_AndUnrelatedRankEContractsUnchanged()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(MissionCatalogPath);
            Assert.That(catalog, Is.Not.Null);

            Assert.That(catalog.TryGet("CON_E_002", out var con2), Is.True);
            Assert.That(catalog.TryGet("CON_E_003", out var con3), Is.True);

            var skeletonPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RangedSkeletonPrefabPath);
            Assert.That(skeletonPrefab, Is.Not.Null);
            var defeatSource = skeletonPrefab.GetComponent<EnemyMissionProgressDefeatSource>();
            Assert.That(defeatSource, Is.Not.Null);

            Assert.That(con2.Phases[0].Objectives[0].Family, Is.EqualTo(ObjectiveFamily.EliminacionEspecifica));
            Assert.That(con2.Phases[0].Objectives[0].Condition.TargetId, Is.EqualTo(defeatSource.TargetId));
            Assert.That(con2.Phases[0].Objectives[0].Condition.ZoneId, Is.EqualTo("Catacombs_Main"));
            Assert.That(con2.Phases[0].Objectives[0].Condition.RequiredAmount, Is.EqualTo(2));

            Assert.That(con3.Phases[0].Objectives[0].Family, Is.EqualTo(ObjectiveFamily.Exploracion));
            Assert.That(con3.Phases[0].Objectives[0].Condition.ZoneId, Is.EqualTo("Catacombs_Main"));
            Assert.That(con3.Phases[0].Objectives[0].Condition.RequiredAmount, Is.EqualTo(1));

            // Other Rank E contracts unchanged
            Assert.That(catalog.TryGet("CON_E_001", out var con1), Is.True);
            Assert.That(con1.Phases[0].Objectives[0].Family, Is.EqualTo(ObjectiveFamily.EliminacionPvE));
            Assert.That(con1.Phases[0].Objectives[0].Condition.RequiredAmount, Is.EqualTo(3));

            Assert.That(catalog.TryGet("CON_E_004", out var con4), Is.True);
            Assert.That(con4.Phases[0].Objectives[0].Family, Is.EqualTo(ObjectiveFamily.Interaccion));
            Assert.That(con4.Phases[0].Objectives[0].Condition.RequiredAmount, Is.EqualTo(2));

            Assert.That(catalog.TryGet("CON_E_005", out var con5), Is.True);
            Assert.That(con5.Phases[0].Objectives[0].Family, Is.EqualTo(ObjectiveFamily.Obtencion));
            Assert.That(con5.Phases[0].Objectives[0].Condition.TargetId, Is.EqualTo("RES_BLACK_IRON"));

            Assert.That(catalog.TryGet("CON_E_006", out var con6), Is.True);
            Assert.That(con6.Phases[0].Objectives[0].Family, Is.EqualTo(ObjectiveFamily.ExtraccionDeObjetos));
            Assert.That(con6.Phases[0].Objectives[0].Condition.TargetId, Is.EqualTo("RES_BLACK_IRON"));
        }

        [TestCase(RangedSkeletonPrefabPath, "skeleton")]
        [TestCase(SpecterPrefabPath, "specter")]
        public void DefeatZoneResolution_EnemyPrefabWithoutConfiguredZone_UsesSpatialCatacombsMainZone(string prefabPath, string expectedTargetId)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null, prefabPath);

            using var zone = new ZoneFixture(new Vector3(5f, -5f, 0f), new Vector2(150f, 110f));
            var enemy = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                var source = enemy.GetComponent<EnemyMissionProgressDefeatSource>();
                Assert.That(source, Is.Not.Null);
                Assert.That(source.TargetId, Is.EqualTo(expectedTargetId));

                enemy.transform.position = new Vector3(10f, 0f, 0f);
                Assert.That(DamageResolver.ResolveDefeatZoneId(source), Is.EqualTo("Catacombs_Main"),
                    "A defeat inside the zone volume must resolve the spatial zone when the prefab does not configure one.");

                enemy.transform.position = new Vector3(-120f, 50f, 0f);
                Assert.That(DamageResolver.ResolveDefeatZoneId(source), Is.Empty,
                    "A defeat outside the zone volume must not resolve any zone.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(enemy);
            }
        }

        [Test]
        public void DefeatZoneResolution_ConfiguredZoneWinsOverSpatialLookup()
        {
            using var zone = new ZoneFixture(Vector3.zero, new Vector2(20f, 20f));
            var go = new GameObject("StubEnemy");
            try
            {
                var stub = go.AddComponent<StubDefeatSource>();
                stub.StubZoneId = "crypt_f1";
                go.transform.position = new Vector3(1f, 1f, 0f);

                Assert.That(DamageResolver.ResolveDefeatZoneId(stub), Is.EqualTo("crypt_f1"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void DefeatZoneResolution_SkeletonInsideCatacombsMain_ProducesEliminacionEspecificaContributionThatCompletesCON_E_002()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(MissionCatalogPath);
            Assert.That(catalog.TryGet("CON_E_002", out var con2), Is.True);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RangedSkeletonPrefabPath);

            using var zone = new ZoneFixture(new Vector3(5f, -5f, 0f), new Vector2(150f, 110f));
            var enemy = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                var source = enemy.GetComponent<EnemyMissionProgressDefeatSource>();
                var profileId = new ProfileId("test-catacombs-defeat");
                var state = new MissionInstanceState(con2.MissionId, MissionState.Activa);

                enemy.transform.position = new Vector3(-120f, 50f, 0f);
                string outsideZone = DamageResolver.ResolveDefeatZoneId(source);
                Assert.That(MissionProgressEngine.TryApplyProgress(state, con2, new MissionContributionEvent(
                    ObjectiveFamily.EliminacionEspecifica, source.DefeatProgressAmount, profileId, source.TargetId, outsideZone)), Is.False,
                    "E02-01: a skeleton defeated outside Catacombs_Main must not add progress.");

                enemy.transform.position = new Vector3(10f, 0f, 0f);
                string insideZone = DamageResolver.ResolveDefeatZoneId(source);
                for (int i = 0; i < 2; i++)
                {
                    Assert.That(MissionProgressEngine.TryApplyProgress(state, con2, new MissionContributionEvent(
                        ObjectiveFamily.EliminacionEspecifica, source.DefeatProgressAmount, profileId, source.TargetId, insideZone)), Is.True);
                }

                Assert.That(state.State, Is.EqualTo(MissionState.PendienteDeReclamar));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(enemy);
            }
        }

        [Test]
        public void ExplorationZoneEntry_InsideCatacombsMain_CompletesCON_E_003()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(MissionCatalogPath);
            Assert.That(catalog.TryGet("CON_E_003", out var con3), Is.True);

            var profileId = new ProfileId("test-catacombs-explore");
            var state = new MissionInstanceState(con3.MissionId, MissionState.Activa);
            Assert.That(MissionProgressEngine.TryApplyProgress(state, con3, new MissionContributionEvent(
                ObjectiveFamily.Exploracion, 1, profileId, null, "Catacombs_Main")), Is.True);
            Assert.That(state.State, Is.EqualTo(MissionState.PendienteDeReclamar));
        }

        [Test]
        public void SpecterPrefab_ZoneId_IsEmptyOrMatchesAContractZoneId()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(MissionCatalogPath);
            var contractZones = new HashSet<string>(StringComparer.Ordinal);
            foreach (var definition in catalog.Definitions)
            {
                foreach (var phase in definition.Phases)
                {
                    foreach (var objective in phase.Objectives)
                    {
                        if (!string.IsNullOrEmpty(objective.Condition.ZoneId))
                        {
                            contractZones.Add(objective.Condition.ZoneId);
                        }
                    }
                }
            }

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SpecterPrefabPath);
            var source = prefab.GetComponent<EnemyMissionProgressDefeatSource>();
            Assert.That(source, Is.Not.Null);
            Assert.That(string.IsNullOrEmpty(source.ZoneId) || contractZones.Contains(source.ZoneId), Is.True,
                $"Specter _zoneId '{source.ZoneId}' wins over the spatial lookup and matches no contract zone ({string.Join(", ", contractZones)}).");
        }

        [Test]
        public void CatacombsMapScene_DoesNotSerializeRemovedDuoProximityRadius()
        {
            string scenePath = System.IO.Path.GetFullPath(CatacombsScenePath);
            Assert.That(System.IO.File.ReadAllText(scenePath).Contains("_duoProximityRadius"), Is.False,
                "FIX-103 removed the field; the scene must not keep an orphan serialized value.");
        }

        [Test]
        public void ContainsPoint_RotatedBox_DoesNotOverIncludeBoundsCorners()
        {
            using var zone = new ZoneFixture(Vector3.zero, new Vector2(10f, 2f));
            zone.Root.transform.rotation = Quaternion.Euler(0f, 0f, 45f);

            Assert.That(zone.Trigger.ContainsPoint(new Vector2(3f, 3f)), Is.True, "Point along the long axis is inside.");
            Assert.That(zone.Trigger.ContainsPoint(new Vector2(4f, -4f)), Is.False,
                "Point inside the axis-aligned bounds but outside the rotated box must not count as inside.");
        }

        [Test]
        public void ContainsPoint_CircleCollider_DoesNotOverIncludeBoundsCorners()
        {
            var go = new GameObject("Zone_Circle");
            var circle = go.AddComponent<CircleCollider2D>();
            circle.radius = 10f;
            var trigger = go.AddComponent<RaidZoneTrigger>();
            trigger.Register();
            try
            {
                Assert.That(trigger.ContainsPoint(new Vector2(5f, 5f)), Is.True);
                Assert.That(trigger.ContainsPoint(new Vector2(8f, 8f)), Is.False,
                    "(8,8) is inside the 20x20 bounds but 11.3 away from the center of a radius-10 circle.");
            }
            finally
            {
                trigger.Unregister();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void CollectOverlappingPlayers_ReturnsOnlyPlayersOnPlayerLayerInsideTheZone()
        {
            int characterLayer = LayerMask.NameToLayer("Character");
            Assert.That(characterLayer, Is.GreaterThanOrEqualTo(0), "Layer 'Character' must exist.");

            using var zone = new ZoneFixture(Vector3.zero, new Vector2(20f, 20f));
            var created = new List<GameObject>();
            try
            {
                GameObject player = CreateCollider("Player", characterLayer, new Vector3(1f, 1f, 0f), created, withPlayer: true);
                // Second collider of the same player (e.g. hitbox child) must not duplicate the entry.
                var hitbox = new GameObject("Hitbox") { layer = characterLayer };
                hitbox.transform.SetParent(player.transform, false);
                hitbox.AddComponent<BoxCollider2D>().isTrigger = true;

                CreateCollider("Wall", 0, new Vector3(2f, 2f, 0f), created, withPlayer: false);
                CreateCollider("Enemy", characterLayer, new Vector3(-2f, 2f, 0f), created, withPlayer: false);
                CreateCollider("PlayerOnWrongLayer", 0, new Vector3(3f, -3f, 0f), created, withPlayer: true);
                CreateCollider("PlayerOutside", characterLayer, new Vector3(60f, 0f, 0f), created, withPlayer: true);
                Physics2D.SyncTransforms();

                var found = new List<PlayerCharacter>();
                int count = zone.Trigger.CollectOverlappingPlayers(found);

                Assert.That(count, Is.EqualTo(1));
                Assert.That(found.Count, Is.EqualTo(1));
                Assert.That(found[0].gameObject, Is.SameAs(player));
            }
            finally
            {
                foreach (var go in created) UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void CanAwardCredit_WithoutNetworkRunner_IsFalse_SoNoPeerPollsPhysicsWithoutAuthority()
        {
            using var zone = new ZoneFixture(Vector3.zero, new Vector2(20f, 20f));
            Assert.That(zone.Trigger.CanAwardCredit(), Is.False);
        }

        [Test]
        public void IsPollDue_ThrottlesPollingToTheConfiguredInterval()
        {
            using var zone = new ZoneFixture(Vector3.zero, new Vector2(20f, 20f));
            Assert.That(zone.Trigger.IsPollDue(10f), Is.True, "First evaluation is always due.");
            Assert.That(zone.Trigger.IsPollDue(10f + RaidZoneTrigger.PollIntervalSeconds * 0.5f), Is.False);
            Assert.That(zone.Trigger.IsPollDue(10f + RaidZoneTrigger.PollIntervalSeconds), Is.True);
        }

        private static GameObject CreateCollider(string name, int layer, Vector3 position, List<GameObject> created, bool withPlayer)
        {
            var go = new GameObject(name) { layer = layer };
            go.transform.position = position;
            go.AddComponent<BoxCollider2D>().size = Vector2.one;
            if (withPlayer) go.AddComponent<PlayerCharacter>();
            created.Add(go);
            return go;
        }

        private sealed class StubDefeatSource : MonoBehaviour, IMissionProgressDefeatSource
        {
            public string StubZoneId;
            public EntityId Id => default;
            public string TargetId => "skeleton";
            public string ZoneId => StubZoneId;
            public int DefeatProgressAmount => 1;
        }

        private sealed class ZoneFixture : IDisposable
        {
            public GameObject Root { get; }
            public RaidZoneTrigger Trigger { get; }

            public ZoneFixture(Vector3 position, Vector2 size)
            {
                Root = new GameObject("Zone_Catacombs_Main");
                Root.transform.position = position;
                Root.AddComponent<BoxCollider2D>().size = size;
                Trigger = Root.AddComponent<RaidZoneTrigger>();
                Trigger.ZoneId = "Catacombs_Main";
                Trigger.Register();
            }

            public void Dispose()
            {
                Trigger.Unregister();
                UnityEngine.Object.DestroyImmediate(Root);
            }
        }
    }
}
