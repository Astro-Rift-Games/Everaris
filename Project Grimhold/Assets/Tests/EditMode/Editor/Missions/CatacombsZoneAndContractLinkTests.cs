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

        [Test]
        public void RaidZoneTrigger_TryResolveZoneIdAt_ResolvesSpatialZoneForDefeatAndExplorationContracts()
        {
            var zoneGo = new GameObject("Zone_Catacombs_Main");
            zoneGo.transform.position = new Vector3(5f, -5f, 0f);
            var col = zoneGo.AddComponent<BoxCollider2D>();
            col.size = new Vector2(150f, 110f);
            var trigger = zoneGo.AddComponent<RaidZoneTrigger>();
            trigger.ZoneId = "Catacombs_Main";

            var onEnable = typeof(RaidZoneTrigger).GetMethod("OnEnable", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var onDisable = typeof(RaidZoneTrigger).GetMethod("OnDisable", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            onEnable?.Invoke(trigger, null);

            try
            {
                Assert.That(RaidZoneTrigger.TryResolveZoneIdAt(new Vector2(10f, 0f), out string insideZone), Is.True);
                Assert.That(insideZone, Is.EqualTo("Catacombs_Main"));
                Assert.That(RaidZoneTrigger.TryResolveZoneIdAt(new Vector2(-120f, 50f), out string outsideZone), Is.False);
                Assert.That(outsideZone, Is.Empty);

                var catalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(MissionCatalogPath);
                Assert.That(catalog.TryGet("CON_E_002", out var con2), Is.True);
                Assert.That(catalog.TryGet("CON_E_003", out var con3), Is.True);

                var profileId = new ProfileId("test-catacombs-progress");
                var con2State = new MissionInstanceState(con2.MissionId, MissionState.Activa);
                var con3State = new MissionInstanceState(con3.MissionId, MissionState.Activa);

                // E02-01: skeleton outside Catacombs_Main does not add progress
                Assert.That(MissionProgressEngine.TryApplyProgress(
                    con2State,
                    con2,
                    new MissionContributionEvent(ObjectiveFamily.EliminacionEspecifica, 1, profileId, "skeleton", outsideZone)), Is.False);

                // Two skeletons inside Catacombs_Main complete CON_E_002
                Assert.That(MissionProgressEngine.TryApplyProgress(
                    con2State,
                    con2,
                    new MissionContributionEvent(ObjectiveFamily.EliminacionEspecifica, 1, profileId, "skeleton", insideZone)), Is.True);
                Assert.That(MissionProgressEngine.TryApplyProgress(
                    con2State,
                    con2,
                    new MissionContributionEvent(ObjectiveFamily.EliminacionEspecifica, 1, profileId, "skeleton", insideZone)), Is.True);
                Assert.That(con2State.State, Is.EqualTo(MissionState.PendienteDeReclamar));

                // Entering Catacombs_Main completes CON_E_003
                Assert.That(MissionProgressEngine.TryApplyProgress(
                    con3State,
                    con3,
                    new MissionContributionEvent(ObjectiveFamily.Exploracion, 1, profileId, null, insideZone)), Is.True);
                Assert.That(con3State.State, Is.EqualTo(MissionState.PendienteDeReclamar));
            }
            finally
            {
                onDisable?.Invoke(trigger, null);
                UnityEngine.Object.DestroyImmediate(zoneGo);
            }
        }
    }
}
