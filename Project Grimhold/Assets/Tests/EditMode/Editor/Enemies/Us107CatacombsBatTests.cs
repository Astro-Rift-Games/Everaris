using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.CatacombsBat;
using Spawning;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Enemies
{
    public sealed class Us107CatacombsBatTests
    {
        private const string BatPrefabPath = "Assets/Prefabs/Enemies/CatacombsBat.prefab";
        private const string BatConfigPath = "Assets/Scriptable Objects/CatacombsBatConfig.asset";
        private const string BatLootTablePath = "Assets/Scriptable Objects/Loot/Tables/CatacombsBatLootTable.asset";
        private const string PostMvpConfigPath = "Assets/Scriptable Objects/PostMvpEnemyConfig.asset";
        private const string SystemsPrefabPath = "Assets/Prefabs/Systems.prefab";
        private const string SandboxScenePath = "Assets/Scenes/AbilitySandbox.unity";

        [Test]
        public void ProfileRules_MatchApprovedGd28Constants_AndElementalAffinities()
        {
            Assert.That(CatacombsBatProfileRules.MaxHealth, Is.EqualTo(15f));
            Assert.That(CatacombsBatProfileRules.BiteDamage, Is.EqualTo(3f));
            Assert.That(CatacombsBatProfileRules.PatrolSpeed, Is.EqualTo(1.25f));
            Assert.That(CatacombsBatProfileRules.PursuitSpeed, Is.EqualTo(2.25f));
            Assert.That(CatacombsBatProfileRules.PatrolSpeed * CatacombsBatProfileRules.PursuitSpeedMultiplier,
                Is.EqualTo(2.25f).Within(0.001f));
            Assert.That(CatacombsBatProfileRules.DetectionRange, Is.EqualTo(5f));
            Assert.That(CatacombsBatProfileRules.LeashRadius, Is.EqualTo(12f));
            Assert.That(CatacombsBatProfileRules.BiteTriggerRange, Is.EqualTo(0.75f));
            Assert.That(CatacombsBatProfileRules.BiteResolveReach, Is.EqualTo(1.0f));
            Assert.That(CatacombsBatProfileRules.AnticipationSeconds, Is.Zero);
            Assert.That(CatacombsBatProfileRules.BiteCooldownSeconds, Is.EqualTo(1.25f));
            Assert.That(CatacombsBatProfileRules.InitialStaggerMinSeconds, Is.Zero);
            Assert.That(CatacombsBatProfileRules.InitialStaggerMaxSeconds, Is.EqualTo(0.5f));
            Assert.That(CatacombsBatProfileRules.DefaultInvestigationDurationSeconds, Is.EqualTo(3f));
            Assert.That(CatacombsBatProfileRules.ThreatCost, Is.EqualTo(1));
            Assert.That(CatacombsBatProfileRules.BaseSpawnWeight, Is.EqualTo(40));
            Assert.That(CatacombsBatProfileRules.KillExperience, Is.EqualTo(2.5f));
            Assert.That(CatacombsBatProfileRules.ExtractionProgress, Is.EqualTo(2.5f));

            ElementalAffinityProfile affinities = CatacombsBatProfileRules.CreateDefaultAffinities();
            Assert.That(affinities.GetMultiplier(ImbueElement.Fire), Is.EqualTo(1f));
            Assert.That(affinities.GetMultiplier(ImbueElement.Ice), Is.EqualTo(1f));
            Assert.That(affinities.GetMultiplier(ImbueElement.Lightning), Is.EqualTo(2f));
            Assert.That(affinities.GetMultiplier(ImbueElement.Toxic), Is.EqualTo(1f));
        }

        [Test]
        public void FlightRules_ProduceBoundedPatrol_ErraticWeave_AndDeterministicStaggerInRange()
        {
            // Initial stagger stays strictly in [0, 0.5] and varies by entity/tick
            var staggerValues = new HashSet<float>();
            for (uint seed = 1; seed <= 40; seed++)
            {
                float s = CatacombsBatFlightRules.ComputeInitialBiteStaggerSeconds(seed, 100);
                Assert.That(s, Is.InRange(0f, 0.5f));
                staggerValues.Add(s);
            }
            Assert.That(staggerValues.Count, Is.GreaterThan(10));

            // Far outside Home Area radius -> pulls smoothly back inward toward home
            Vector2 inward = CatacombsBatFlightRules.ComputeHomePatrolDirection(
                selfPos: new Vector2(4.0f, 0f),
                homePos: Vector2.zero,
                homeRadius: 3.0f,
                tick: 25,
                seed: 7,
                weaveFrequency: 2.6f,
                weaveAmplitude: 0.55f);
            Assert.That(inward.x, Is.LessThan(-0.3f), "Patrol beyond home radius must pull back toward home.");

            // Pursuit with weave stays directed generally toward target
            Vector2 pursuit = CatacombsBatFlightRules.ComputePursuitOrHarassmentDirection(
                selfPos: Vector2.zero,
                targetPos: new Vector2(3f, 0f),
                navDirection: Vector2.right,
                isCooldownActive: false,
                minStandOffRadius: 0.7f,
                maxHarassRadius: 1.45f,
                weaveFrequency: 2.6f,
                weaveAmplitude: 0.55f,
                tick: 15,
                seed: 3);
            Assert.That(pursuit.x, Is.GreaterThan(0.5f));

            // Soft anti-overlap pushes away from player center during cooldown harassment
            Vector2 avoid = CatacombsBatFlightRules.ComputeSoftAntiOverlapVector(
                selfPos: new Vector2(0.15f, 0f),
                targetPos: Vector2.zero,
                hasTarget: true,
                isReadyToBite: false,
                playerAvoidRadius: 0.55f,
                playerAvoidStrength: 0.9f,
                peerSeparation: Vector2.zero);
            Assert.That(avoid.x, Is.GreaterThan(0.3f));
        }

        [Test]
        public void LayeredNavigationGraph_AerialTraversesOpenings_TerrestrialBlocked_WallsBlockBoth_CotaOnlyViaStairs()
        {
            var graph = new LayeredNavigationGraph(0, 10, 5, 1f, Vector2.zero);
            graph.FillBandWalkable(ElevationBand.Upper, true);
            graph.FillBandWalkable(ElevationBand.Base, true);

            // Rupture vertical stripe x=4 on Upper (walkable=false, opening=true)
            graph.NotifyFloorRuptured(0, ElevationBand.Upper, new Bounds(new Vector3(4f, 2f, 0f), new Vector3(0.5f, 6f, 1f)));
            // Solid wall at (4, 4) on Upper is non-walkable and non-opening (clear opening flag isn't used on wall-only cells)
            graph.SetWalkable(ElevationBand.Upper, 2, 2, false);

            var solver = new LayeredAStarSolver();
            var path = new List<LayeredNodeCoord>();
            var startUpper = new LayeredNodeCoord(0, ElevationBand.Upper, 1, 2);
            var goalUpper = new LayeredNodeCoord(0, ElevationBand.Upper, 7, 2);

            EnemyVerticalCapabilities aerial = EnemyVerticalCapabilities.AerialStandard;
            EnemyVerticalCapabilities ground = EnemyVerticalCapabilities.TerrestrialStandard;

            Assert.That(solver.TryFindPath(graph, in startUpper, in goalUpper, in ground, path), Is.False,
                "Terrestrial enemy cannot cross ruptured floor stripe.");
            Assert.That(solver.TryFindPath(graph, in startUpper, in goalUpper, in aerial, path), Is.True,
                "Aerial bat must fly over ruptured floor opening on same cota.");
            Assert.That(path.Any(n => n.X == 2 && n.Y == 2), Is.False, "Solid wall cell must still block aerial bat.");
            Assert.That(path.All(n => n.Band == ElevationBand.Upper), Is.True, "No free cota change without stairs.");

            // Cross-cota fails without structural stair, succeeds once stair is added
            var goalBase = new LayeredNodeCoord(0, ElevationBand.Base, 7, 2);
            Assert.That(solver.TryFindPath(graph, in startUpper, in goalBase, in aerial, path), Is.False);

            graph.AddOrUpdateLink(new ElevationNavigationLink(
                99, 0,
                new LayeredNodeCoord(0, ElevationBand.Base, 1, 0),
                new LayeredNodeCoord(0, ElevationBand.Upper, 1, 0),
                ElevationConnectionType.StructuralStair,
                isBidirectional: true));
            Assert.That(solver.TryFindPath(graph, in startUpper, in goalBase, in aerial, path), Is.True,
                "Aerial bat changes cota exclusively via structural stairs.");
        }

        [Test]
        public void PostMvpFlag_DefaultExcludesBat_EnabledAllowsSwarmPacksMax8AndBudgetCompliance()
        {
            // Default MVP strictly excludes Bat
            Assert.That(MvpEnemyCatalog.IsEnabledInMvp("bat"), Is.False);
            Assert.That(MvpEnemyCatalog.IsExcludedLegacyEnemy("catacombs-bat"), Is.True);
            Assert.That(MvpEnemyCatalog.AllProfiles.Count, Is.EqualTo(7));

            var spec = new EncounterCompositionSpec(1f, 1, 8, 16, new[] { "catacombs-bat", "green-slime" }, null);
            Assert.That(spec.IsAllowed("catacombs-bat", PostMvpEnemyFlags.None), Is.False);
            Assert.That(spec.IsAllowed("catacombs-bat", PostMvpEnemyFlags.CatacombsBat), Is.True);

            // PostMvpEnemyConfig asset defaults to disabled
            PostMvpEnemyConfig postMvp = AssetDatabase.LoadAssetAtPath<PostMvpEnemyConfig>(PostMvpConfigPath);
            Assert.That(postMvp, Is.Not.Null);
            Assert.That(postMvp.EnableCatacombsBat, Is.False);
            Assert.That(postMvp.ActiveFlags, Is.EqualTo(PostMvpEnemyFlags.None));

            // Enabled: Threat Cost 1, Weight 40 (100% Green Slime), packs of 4-6, max 8 per encounter
            Assert.That(MvpEnemyCatalog.TryGetProfile("murcielago", PostMvpEnemyFlags.CatacombsBat, out MvpEnemyProfile profile), Is.True);
            Assert.That(profile.ThreatCost, Is.EqualTo(1));
            Assert.That(profile.BaseSpawnWeight, Is.EqualTo(40));
            Assert.That(profile.RequiredEnvironment, Is.EqualTo(DungeonEnvironmentResolver.Catacombs));

            var candidates = new[]
            {
                new EnemySpawnCandidate<string>("bat", MvpEnemyCatalog.CatacombsBatId, 40, 1,
                    DungeonEnvironmentResolver.Catacombs, true, minPackSize: 4, maxPackSize: 6, maxInstancesPerEncounter: 8),
                new EnemySpawnCandidate<string>("slime", MvpEnemyCatalog.GreenSlimeId, 40, 4),
            };

            var rng = new System.Random(107);
            for (int i = 0; i < 40; i++)
            {
                var comp = WeightedEnemySelector.GenerateEncounter(
                    candidates, DungeonEnvironmentResolver.Catacombs, maxThreatBudget: 20, maxEntityCount: 12,
                    random: rng, postMvpFlags: PostMvpEnemyFlags.CatacombsBat);
                int bats = comp.Count(c => c.EnemyId == MvpEnemyCatalog.CatacombsBatId);
                int cost = comp.Sum(c => c.ThreatCost);
                Assert.That(bats, Is.LessThanOrEqualTo(8), "Catacombs Bat must never exceed 8 per encounter.");
                Assert.That(cost, Is.LessThanOrEqualTo(20));
            }
        }

        [Test]
        public void DecimalRewardRules_PreserveFractionsUntilConsolidation()
        {
            Assert.That(EnemyReinforcementRewardRules.ResolveExactKillExperience(2.5f, EnemyPopulationOrigin.Bootstrap),
                Is.EqualTo(2.5d).Within(0.0001d));
            Assert.That(EnemyReinforcementRewardRules.ResolveExactKillExperience(2.5f, EnemyPopulationOrigin.Reinforcement),
                Is.EqualTo(0.625d).Within(0.0001d));

            // 2.5 + 2.5 = 5.0 exact extraction progress
            long twoPointFive = 25000L;
            Assert.That(ExtractionProgressRules.TryCalculateNextScaled(0, 0, 100, twoPointFive,
                out int w1, out int f1, out bool c1), Is.True);
            Assert.That(w1, Is.EqualTo(2));
            Assert.That(f1, Is.EqualTo(5000));
            Assert.That(c1, Is.False);

            Assert.That(ExtractionProgressRules.TryCalculateNextScaled(w1, f1, 100, twoPointFive,
                out int w2, out int f2, out bool c2), Is.True);
            Assert.That(w2, Is.EqualTo(5));
            Assert.That(f2, Is.EqualTo(0));
            Assert.That(c2, Is.False);
        }

        [Test]
        public void CatacombsBatAssets_SystemsPrefab_AndAbilitySandbox_AreWiredProperly()
        {
            CatacombsBatConfig cfg = AssetDatabase.LoadAssetAtPath<CatacombsBatConfig>(BatConfigPath);
            Assert.That(cfg, Is.Not.Null);
            Assert.That(cfg.InvestigationDurationSeconds, Is.EqualTo(3f));
            Assert.That(cfg.BiteDamage, Is.EqualTo(3f));
            Assert.That(cfg.BiteCooldownSeconds, Is.EqualTo(1.25f));

            LootContainerContentTable table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(BatLootTablePath);
            Assert.That(table, Is.Not.Null);

            GameObject bat = AssetDatabase.LoadAssetAtPath<GameObject>(BatPrefabPath);
            Assert.That(bat, Is.Not.Null);
            Assert.That(bat.GetComponent<EnemyCharacter>().MaxHealth, Is.EqualTo(15f));
            var batEnemySo = new SerializedObject(bat.GetComponent<EnemyCharacter>());
            var batAff = batEnemySo.FindProperty("_elementalAffinity");
            Assert.That((ElementalAffinity)batAff.FindPropertyRelative("_lightning").intValue, Is.EqualTo(ElementalAffinity.Vulnerable));
            Assert.That((ElementalAffinity)batAff.FindPropertyRelative("_fire").intValue, Is.EqualTo(ElementalAffinity.Normal));
            Assert.That((ElementalAffinity)batAff.FindPropertyRelative("_ice").intValue, Is.EqualTo(ElementalAffinity.Normal));
            Assert.That((ElementalAffinity)batAff.FindPropertyRelative("_toxic").intValue, Is.EqualTo(ElementalAffinity.Normal));
            Assert.That(bat.GetComponent<EnemyMovementAIController>().VerticalCapabilities.CanFlyOverOpenings, Is.True);
            Assert.That(bat.GetComponent<EnemyMovementAIController>().VerticalCapabilities.CanWearAndBreakFloor, Is.False);
            Assert.That(bat.GetComponent<EnemyMovementAIController>().KeepMovingWhileAttacking, Is.True);
            Assert.That(bat.GetComponent<Kinematic2DMovementMotor>().IgnoreEntityCollisions, Is.True);
            Assert.That(bat.GetComponent<EntityElevationNetworkController>().TakesFallDamage, Is.False);
            Assert.That(bat.GetComponent<CatacombsBatBiteAttack>(), Is.Not.Null);
            Assert.That(bat.GetComponent<CatacombsBatSwarmController>(), Is.Not.Null);
            Assert.That(bat.GetComponent<CatacombsBatVisualPresenter>(), Is.Not.Null);
            Assert.That(bat.GetComponent<KillExperienceSource>().BaseKillExperience, Is.EqualTo(2.5f));
            Assert.That(bat.GetComponent<ExtractionProgressDefeatSource>().ExactDefeatProgressReward, Is.EqualTo(2.5f));
            Assert.That(bat.GetComponent<EnemySpawnMetadata>().ThreatCost, Is.EqualTo(1));
            Assert.That(bat.GetComponent<EnemySpawnMetadata>().SpawnWeight, Is.EqualTo(40));

            // Systems.prefab keeps strictly 7 MVP prefabs and links PostMvpEnemyConfig
            GameObject systems = AssetDatabase.LoadAssetAtPath<GameObject>(SystemsPrefabPath);
            var launcher = systems.GetComponentInChildren<FusionSessionLauncher>(true);
            var enemyPrefabsField = typeof(FusionSessionLauncher).GetField("_enemyPrefabs", BindingFlags.Instance | BindingFlags.NonPublic);
            var postMvpField = typeof(FusionSessionLauncher).GetField("_postMvpEnemyConfig", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(((NetworkPrefabRef[])enemyPrefabsField.GetValue(launcher)).Length, Is.EqualTo(7));
            Assert.That(postMvpField.GetValue(launcher), Is.Not.Null);

            // AbilitySandbox has SandboxEnemySpawner wired with all 7 new prefabs including CatacombsBat
            Scene existing = SceneManager.GetSceneByPath(SandboxScenePath);
            bool openedTemp = false;
            Scene sandbox = existing;
            if (!sandbox.isLoaded)
            {
                sandbox = EditorSceneManager.OpenScene(SandboxScenePath, OpenSceneMode.Additive);
                openedTemp = true;
            }
            try
            {
                SandboxEnemySpawner spawner = null;
                foreach (GameObject root in sandbox.GetRootGameObjects())
                {
                    spawner = root.GetComponentInChildren<SandboxEnemySpawner>(true);
                    if (spawner != null) break;
                }
                Assert.That(spawner, Is.Not.Null);
                string[] requiredFields =
                {
                    "_meleePrefab", "_rangedPrefab", "_dummyPrefab",
                    "_greenSlimePrefab", "_redSlimePrefab",
                    "_skeletonWarriorDefensivePrefab", "_skeletonWarriorOffensivePrefab",
                    "_specterPrefab", "_boneGolemPrefab", "_catacombsBatPrefab"
                };
                foreach (string name in requiredFields)
                {
                    FieldInfo fi = typeof(SandboxEnemySpawner).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert.That(fi, Is.Not.Null, name);
                    var val = (NetworkPrefabRef)fi.GetValue(spawner);
                    Assert.That(val.IsValid, Is.True, $"SandboxEnemySpawner.{name} must be wired in AbilitySandbox.");
                }
            }
            finally
            {
                if (openedTemp)
                {
                    EditorSceneManager.CloseScene(sandbox, true);
                }
            }
        }
    }
}
