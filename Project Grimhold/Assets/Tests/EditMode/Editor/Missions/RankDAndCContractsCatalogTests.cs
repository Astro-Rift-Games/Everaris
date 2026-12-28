using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Fusion;
using Grimhold.Backend;
using NUnit.Framework;
using Spawning;
using UnityEditor;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Missions
{
    public sealed class RankDAndCContractsCatalogTests
    {
        private const string CatalogAssetPath = "Assets/Scriptable Objects/Missions/MissionDefinitionCatalog.asset";
        private const string MissionsRootPath = "Assets/Scriptable Objects/Missions";
        private const string RangedSkeletonPrefabPath = "Assets/Prefabs/Enemies/NetworkEnemyRanged.prefab";
        private const string PlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string InteractableBrazierPrefabPath = "Assets/Prefabs/Lighting Props/InteractableBrazier.prefab";
        private const string GravestonePrefabPath = "Assets/Prefabs/Interactables/Gravestone.prefab";

        private readonly List<UnityEngine.Object> _createdObjects = new();

        private sealed class FakeMissionClock : IMissionClock
        {
            public DateTimeOffset UtcNow { get; set; }
            public FakeMissionClock(DateTimeOffset utcNow) => UtcNow = utcNow;
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(_createdObjects[i]);
                }
            }
            _createdObjects.Clear();
        }

        [Test]
        public void ProductiveCatalog_HasNoTestOrPlaceholderContracts_AndContainsCanonical6DAnd6C()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(CatalogAssetPath);
            Assert.That(catalog, Is.Not.Null);
            Assert.That(catalog.TryValidate(out string error), Is.True, error);

            Assert.That(AssetDatabase.IsValidFolder($"{MissionsRootPath}/Test"), Is.False,
                "Test mission folder must be retired when replacing [TEST] contracts.");

            foreach (var def in catalog.Definitions)
            {
                Assert.That(def.Id, Does.Not.Contain("_TEST_").IgnoreCase,
                    $"Productive catalog must not contain test mission ID '{def.Id}'.");
                Assert.That(def.Title ?? string.Empty, Does.Not.Contain("[TEST]").IgnoreCase,
                    $"Productive catalog must not contain [TEST] title on '{def.Id}'.");
            }

            string[] assetGuids = AssetDatabase.FindAssets("t:MissionDefinition", new[] { MissionsRootPath });
            foreach (string guid in assetGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var asset = AssetDatabase.LoadAssetAtPath<MissionDefinition>(path);
                Assert.That(asset, Is.Not.Null, path);
                Assert.That(asset.Id, Does.Not.Contain("_TEST_").IgnoreCase, path);
                Assert.That(asset.Title ?? string.Empty, Does.Not.Contain("[TEST]").IgnoreCase, path);
            }

            var rankD = catalog.Definitions.Where(d => d.Type == MissionType.Normal && d.RankRequired == MissionRank.D).ToList();
            var rankC = catalog.Definitions.Where(d => d.Type == MissionType.Normal && d.RankRequired == MissionRank.C).ToList();
            var rankE = catalog.Definitions.Where(d => d.Type == MissionType.Normal && d.RankRequired == MissionRank.E).ToList();

            Assert.That(rankE.Count, Is.EqualTo(6), "All 6 Rank E contracts must be preserved.");
            Assert.That(rankD.Count, Is.EqualTo(6), "Catalog must contain exactly 6 Rank D contracts.");
            Assert.That(rankC.Count, Is.EqualTo(6), "Catalog must contain exactly 6 Rank C contracts.");

            CollectionAssert.AreEquivalent(
                new[] { "CON_D_001", "CON_D_002", "CON_D_003", "CON_D_004", "CON_D_005", "CON_D_006" },
                rankD.Select(d => d.Id).ToArray());
            CollectionAssert.AreEquivalent(
                new[] { "CON_C_001", "CON_C_002", "CON_C_003", "CON_C_004", "CON_C_005", "CON_C_006" },
                rankC.Select(d => d.Id).ToArray());
        }

        [Test]
        public void CanonicalContracts_MatchGD31ParametersRewardsAndSpawnWeights()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(CatalogAssetPath);

            // CON_D_001: 3 skeleton-ranged + 2 skeleton-warrior, 110/45/12
            Assert.That(catalog.TryGet("CON_D_001", out var d1), Is.True);
            Assert.That(d1.Title, Is.EqualTo("Limpieza del osario"));
            Assert.That(d1.Phases.Count, Is.EqualTo(1));
            Assert.That(d1.Phases[0].Objectives.Count, Is.EqualTo(2));
            Assert.That(d1.Phases[0].Objectives[0].Family, Is.EqualTo(ObjectiveFamily.EliminacionEspecifica));
            Assert.That(d1.Phases[0].Objectives[0].Condition.TargetId, Is.EqualTo("skeleton-ranged"));
            Assert.That(d1.Phases[0].Objectives[0].Condition.RequiredAmount, Is.EqualTo(3));
            Assert.That(d1.Phases[0].Objectives[1].Condition.TargetId, Is.EqualTo("skeleton-warrior"));
            Assert.That(d1.Phases[0].Objectives[1].Condition.RequiredAmount, Is.EqualTo(2));
            Assert.That(d1.AppearanceWeight, Is.EqualTo(1f).Within(0.001f));
            AssertRewards(d1, 110, 45, 12);

            // CON_D_002: visit cota -1 + 2 braziers in cota -1, 100/40/12
            Assert.That(catalog.TryGet("CON_D_002", out var d2), Is.True);
            Assert.That(d2.Phases[0].Objectives[0].Family, Is.EqualTo(ObjectiveFamily.Exploracion));
            Assert.That(d2.Phases[0].Objectives[0].Condition.ElevationFilter, Is.EqualTo(ObjectiveElevationFilter.Lower));
            Assert.That(d2.Phases[0].Objectives[1].Family, Is.EqualTo(ObjectiveFamily.Interaccion));
            Assert.That(d2.Phases[0].Objectives[1].Condition.TargetId, Is.EqualTo("brazier"));
            Assert.That(d2.Phases[0].Objectives[1].Condition.ElevationFilter, Is.EqualTo(ObjectiveElevationFilter.Lower));
            Assert.That(d2.Phases[0].Objectives[1].Condition.RequireUniqueKey, Is.True);
            AssertRewards(d2, 100, 40, 12);

            // CON_D_005: low PvP spawn weight 0.35
            Assert.That(catalog.TryGet("CON_D_005", out var d5), Is.True);
            Assert.That(d5.AppearanceWeight, Is.EqualTo(0.35f).Within(0.001f));
            Assert.That(d5.Phases[0].Objectives[0].Family, Is.EqualTo(ObjectiveFamily.PvP));
            Assert.That(d5.Phases[0].Objectives[0].Condition.RequireUniqueKey, Is.True);
            Assert.That(d5.Phases[0].Objectives[1].Family, Is.EqualTo(ObjectiveFamily.Extraccion));
            AssertRewards(d5, 150, 65, 18);

            // CON_D_006: coupled 2 spectral + 3 slime gel + 2 RES_RUNE_FRAGMENT reward
            Assert.That(catalog.TryGet("CON_D_006", out var d6), Is.True);
            Assert.That(d6.Phases[0].Objectives.Count, Is.EqualTo(2));
            Assert.That(d6.Phases[0].Objectives[0].Family, Is.EqualTo(ObjectiveFamily.ExtraccionDeObjetos));
            Assert.That(d6.Phases[0].Objectives[1].Family, Is.EqualTo(ObjectiveFamily.ExtraccionDeObjetos));
            AssertRewards(d6, 150, 60, 16, ("RES_RUNE_FRAGMENT", 2));

            // CON_C_002: 3 phases + 1 RES_ATTUNEMENT_GEM reward
            Assert.That(catalog.TryGet("CON_C_002", out var c2), Is.True);
            Assert.That(c2.Phases.Count, Is.EqualTo(3));
            Assert.That(c2.Phases[0].Objectives[0].Condition.TargetId, Is.EqualTo("skeleton"));
            Assert.That(c2.Phases[0].Objectives[0].Condition.ElevationFilter, Is.EqualTo(ObjectiveElevationFilter.Lower));
            Assert.That(c2.Phases[1].Objectives[0].Condition.TargetId, Is.EqualTo("bone-golem"));
            Assert.That(c2.Phases[2].Objectives[0].Condition.TargetId, Is.EqualTo("RES_GOLEM_CORE"));
            AssertRewards(c2, 380, 160, 40, ("RES_ATTUNEMENT_GEM", 1));

            // CON_C_004: PressurePhaseFilter CriticalOrCollapse -> CollapseOnly
            Assert.That(catalog.TryGet("CON_C_004", out var c4), Is.True);
            Assert.That(c4.Phases.Count, Is.EqualTo(2));
            Assert.That(c4.Phases[0].Objectives[0].Condition.PressurePhaseFilter, Is.EqualTo(ObjectivePressurePhaseFilter.CriticalOrCollapse));
            Assert.That(c4.Phases[1].Objectives[0].Condition.PressurePhaseFilter, Is.EqualTo(ObjectivePressurePhaseFilter.CollapseOnly));
            AssertRewards(c4, 300, 130, 35);

            // CON_C_005: low PvP spawn weight 0.35
            Assert.That(catalog.TryGet("CON_C_005", out var c5), Is.True);
            Assert.That(c5.AppearanceWeight, Is.EqualTo(0.35f).Within(0.001f));
            Assert.That(c5.Phases.Count, Is.EqualTo(2));
            AssertRewards(c5, 360, 150, 40);

            // CON_C_006: POI unique key F1 -> brazier(cota -1) + extraction F2
            Assert.That(catalog.TryGet("CON_C_006", out var c6), Is.True);
            Assert.That(c6.Phases.Count, Is.EqualTo(2));
            Assert.That(c6.Phases[0].Objectives[0].Condition.RequireUniqueKey, Is.True);
            Assert.That(c6.Phases[0].Objectives[0].Condition.RequiredAmount, Is.EqualTo(3));
            AssertRewards(c6, 300, 120, 35);
        }

        [Test]
        public void DailyRotation_FiltersByRank_AndLowerWeightPvPAppearsLessFrequently()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(CatalogAssetPath);
            var guildConfig = AssetDatabase.LoadAssetAtPath<MissionGuildConfiguration>("Assets/Scriptable Objects/Missions/MissionGuildConfiguration.asset");
            var rotConfig = guildConfig.BuildDailyRotationConfig();

            // Rank E: only E contracts (all 6)
            var storeE = CreateStore("rot-e", catalog, new FakeMissionClock(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero)), 0, guildConfig);
            var offersE = storeE.GetDailyOfferedMissions();
            Assert.That(offersE.Count, Is.EqualTo(6));
            Assert.That(offersE.All(m => m.RankRequired == MissionRank.E), Is.True);

            // Rank D: E + D contracts across multiple windows (never C)
            var observedRanksD = new HashSet<MissionRank>();
            for (int day = 1; day <= 30; day++)
            {
                var window = DailyContractRotationEngine.ComputeWindow(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero).AddDays(day), rotConfig);
                var ids = DailyContractRotationEngine.SelectDailyOffers(catalog.Definitions, MissionRank.D, window, rotConfig, null, "rot-d");
                Assert.That(ids.Count, Is.EqualTo(6));
                foreach (var id in ids)
                {
                    Assert.That(catalog.TryGet(id.Value, out var def), Is.True);
                    Assert.That(def.RankRequired, Is.LessThanOrEqualTo(MissionRank.D));
                    observedRanksD.Add(def.RankRequired);
                }
            }
            Assert.That(observedRanksD.Contains(MissionRank.E), Is.True);
            Assert.That(observedRanksD.Contains(MissionRank.D), Is.True);

            // Rank C: E + D + C contracts, with 0.35-weight PvP contracts appearing less often than 1.0-weight peers
            var appearances = new Dictionary<string, int>(StringComparer.Ordinal);
            var observedRanksC = new HashSet<MissionRank>();
            for (int day = 0; day < 200; day++)
            {
                var window = DailyContractRotationEngine.ComputeWindow(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero).AddDays(day), rotConfig);
                var ids = DailyContractRotationEngine.SelectDailyOffers(catalog.Definitions, MissionRank.C, window, rotConfig, null, "rot-c-stats");
                Assert.That(ids.Count, Is.EqualTo(6));
                foreach (var id in ids)
                {
                    Assert.That(catalog.TryGet(id.Value, out var def), Is.True);
                    observedRanksC.Add(def.RankRequired);
                    appearances.TryGetValue(id.Value, out int count);
                    appearances[id.Value] = count + 1;
                }
            }

            Assert.That(observedRanksC.Contains(MissionRank.E), Is.True);
            Assert.That(observedRanksC.Contains(MissionRank.D), Is.True);
            Assert.That(observedRanksC.Contains(MissionRank.C), Is.True);

            appearances.TryGetValue("CON_D_005", out int d5Count);
            appearances.TryGetValue("CON_C_005", out int c5Count);
            double pvpAvg = (d5Count + c5Count) / 2.0;
            double nonPvpAvg = catalog.Definitions
                .Where(d => d.Type == MissionType.Normal && d.Id != "CON_D_005" && d.Id != "CON_C_005")
                .Average(d => appearances.TryGetValue(d.Id, out int c) ? c : 0);
            Assert.That(pvpAvg, Is.LessThan(nonPvpAvg),
                $"Expected low-weight PvP contracts avg ({pvpAvg:F1}) to be lower than standard-weight contracts ({nonPvpAvg:F1}).");
        }

        [Test]
        public void RankC_MultiPhaseProgression_IsStrictlySequential_AndPersistsUniqueKeysAcrossSaveLoad()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(CatalogAssetPath);
            var profileId = new ProfileId("multi-phase-test");
            var lootCatalog = Track(ScriptableObject.CreateInstance<LootDefinitionCatalog>());

            // CON_C_006: F1 requires 3 distinct POI types across expeditions, F2 requires 2 braziers in cota -1 + 1 extraction
            Assert.That(catalog.TryGet("CON_C_006", out var c6), Is.True);
            var instance = new MissionInstanceState(c6.MissionId, MissionState.Activa);

            // Repeated POI_CUSTODIOS does not count twice; prior brazier in F1 does NOT progress F2 (no retroactive progress)
            Assert.That(MissionProgressEngine.TryApplyProgress(instance, c6, new MissionContributionEvent(
                ObjectiveFamily.Interaccion, 1, profileId, "brazier", "Catacombs_Main", elevationBand: ElevationBand.Lower, uniqueKey: "brazier:1")), Is.False);
            Assert.That(MissionProgressEngine.TryApplyProgress(instance, c6, new MissionContributionEvent(
                ObjectiveFamily.Exploracion, 1, profileId, "poi", "ZoneA", uniqueKey: "POI_CUSTODIOS")), Is.True);
            Assert.That(MissionProgressEngine.TryApplyProgress(instance, c6, new MissionContributionEvent(
                ObjectiveFamily.Exploracion, 1, profileId, "poi", "ZoneA2", uniqueKey: "POI_CUSTODIOS")), Is.False);
            Assert.That(MissionProgressEngine.TryApplyProgress(instance, c6, new MissionContributionEvent(
                ObjectiveFamily.Exploracion, 1, profileId, "poi", "ZoneB", uniqueKey: "POI_OSARIO")), Is.True);
            Assert.That(instance.CurrentPhaseIndex, Is.EqualTo(0));

            // Save & Reload before completing F1 -> RecordedUniqueKeys survive
            var snapshot = new LocalProfileSnapshot { ProfileId = profileId, GuildReputation = 300 };
            snapshot.ActiveMissions.Add(instance);
            string json = LocalProfileSaveCodec.Encode(snapshot);
            Assert.That(LocalProfileSaveCodec.TryDecode(json, profileId, lootCatalog, out var reloaded, out _, out string decodeErr), Is.True, decodeErr);
            var reloadedC6 = reloaded.ActiveMissions.Single(m => m.MissionId == c6.MissionId);

            // Replaying POI_OSARIO after reload still rejected!
            Assert.That(MissionProgressEngine.TryApplyProgress(reloadedC6, c6, new MissionContributionEvent(
                ObjectiveFamily.Exploracion, 1, profileId, "poi", "ZoneB", uniqueKey: "POI_OSARIO")), Is.False);
            // 3rd distinct POI advances to Phase 2
            Assert.That(MissionProgressEngine.TryApplyProgress(reloadedC6, c6, new MissionContributionEvent(
                ObjectiveFamily.Exploracion, 1, profileId, "poi", "ZoneC", uniqueKey: "POI_CATACUMBAS")), Is.True);
            Assert.That(reloadedC6.CurrentPhaseIndex, Is.EqualTo(1));

            // F2: brazier on Base (0) rejected; braziers on Lower (-1) accepted; extraction completes
            Assert.That(MissionProgressEngine.TryApplyProgress(reloadedC6, c6, new MissionContributionEvent(
                ObjectiveFamily.Interaccion, 1, profileId, "brazier", "Catacombs_Main", elevationBand: ElevationBand.Base, uniqueKey: "brazier:10")), Is.False);
            Assert.That(MissionProgressEngine.TryApplyProgress(reloadedC6, c6, new MissionContributionEvent(
                ObjectiveFamily.Interaccion, 1, profileId, "brazier", "Catacombs_Main", elevationBand: ElevationBand.Lower, uniqueKey: "brazier:11")), Is.True);
            Assert.That(MissionProgressEngine.TryApplyProgress(reloadedC6, c6, new MissionContributionEvent(
                ObjectiveFamily.Interaccion, 1, profileId, "brazier", "Catacombs_Main", elevationBand: ElevationBand.Lower, uniqueKey: "brazier:12")), Is.True);
            Assert.That(MissionProgressEngine.TryApplyProgress(reloadedC6, c6, new MissionContributionEvent(
                ObjectiveFamily.Extraccion, 1, profileId, null, "raid-1")), Is.True);
            Assert.That(reloadedC6.State, Is.EqualTo(MissionState.PendienteDeReclamar));

            // CON_C_004: PressurePhaseFilter validation
            Assert.That(catalog.TryGet("CON_C_004", out var c4), Is.True);
            var c4State = new MissionInstanceState(c4.MissionId, MissionState.Activa);
            Assert.That(MissionProgressEngine.TryApplyProgress(c4State, c4, new MissionContributionEvent(
                ObjectiveFamily.EliminacionPvE, 5, profileId, pressurePhase: DungeonPressurePhase.Reinforcements)), Is.False);
            Assert.That(MissionProgressEngine.TryApplyProgress(c4State, c4, new MissionContributionEvent(
                ObjectiveFamily.Extraccion, 1, profileId, pressurePhase: DungeonPressurePhase.Collapse)), Is.False); // Not phase 2 yet
            Assert.That(MissionProgressEngine.TryApplyProgress(c4State, c4, new MissionContributionEvent(
                ObjectiveFamily.EliminacionPvE, 10, profileId, pressurePhase: DungeonPressurePhase.CriticalPressure)), Is.True);
            Assert.That(c4State.CurrentPhaseIndex, Is.EqualTo(1));
            Assert.That(MissionProgressEngine.TryApplyProgress(c4State, c4, new MissionContributionEvent(
                ObjectiveFamily.Extraccion, 1, profileId, pressurePhase: DungeonPressurePhase.CriticalPressure)), Is.False); // Requires CollapseOnly
            Assert.That(MissionProgressEngine.TryApplyProgress(c4State, c4, new MissionContributionEvent(
                ObjectiveFamily.Extraccion, 1, profileId, pressurePhase: DungeonPressurePhase.Collapse)), Is.True);
            Assert.That(c4State.State, Is.EqualTo(MissionState.PendienteDeReclamar));
        }

        [Test]
        public void CON_D_006_CoupledSameExpedition_RejectsSplitExpeditions_AndClaimsItemRewardToLoadoutThenStash()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(CatalogAssetPath);
            Assert.That(catalog.TryGet("CON_D_006", out var d6), Is.True);
            Assert.That(catalog.TryGet("CON_C_002", out var c2), Is.True);

            var profileId = new ProfileId("coupled-item-reward");
            var repo = new InMemoryLocalProfileRepository();
            var lootCatalog = Track(ScriptableObject.CreateInstance<LootDefinitionCatalog>());
            repo.Initialize(profileId, lootCatalog);

            // Split across exp-1 and exp-2 -> NOT claimable
            var splitSnap = new LocalProfileSnapshot { ProfileId = profileId, GuildReputation = 120, InventorySchemaVersion = 8 };
            splitSnap.Loadout.Add(new StashItem(new LootId("RES_SPECTRAL_ESSENCE"), 2, 0, null, "exp-1", ItemProvenance.DungeonToken));
            splitSnap.Loadout.Add(new StashItem(new LootId("RES_SLIME_GEL"), 3, 1, null, "exp-2", ItemProvenance.DungeonToken));
            repo.TrySave(splitSnap, out _);

            var clock = new FakeMissionClock(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
            var store = new LocalProfileStore(repo, profileId, lootCatalog: lootCatalog, missionCatalog: catalog, missionClock: clock);
            ForceOffer(store, d6.MissionId);
            Assert.That(store.TryAcceptMission(d6), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.GetActiveMissions().Single(m => m.MissionId == d6.MissionId).State, Is.EqualTo(MissionState.Activa));
            Assert.That(store.CanClaimMission(d6, out _), Is.False);

            // Both in exp-1 -> PendienteDeReclamar + TryPlanClaimDelivery includes both + TryClaimMission grants 2x RES_RUNE_FRAGMENT to Loadout
            var sameSnap = repo.Snapshot.Clone();
            sameSnap.Loadout[1] = new StashItem(new LootId("RES_SLIME_GEL"), 3, 1, null, "exp-1", ItemProvenance.DungeonToken);
            repo.TrySave(sameSnap, out _);
            store.SynchronizeResourceMissions();

            Assert.That(store.GetActiveMissions().Single(m => m.MissionId == d6.MissionId).State, Is.EqualTo(MissionState.PendienteDeReclamar));
            Assert.That(store.TryPlanClaimDelivery(d6, out var deliveryLines), Is.True);
            Assert.That(deliveryLines.Count, Is.EqualTo(2));
            Assert.That(deliveryLines.All(l => l.ExpeditionId == "exp-1"), Is.True);
            Assert.That(store.TryClaimMission(d6), Is.EqualTo(StashOperationResult.Success));

            var runeReward = store.GetLoadout().SingleOrDefault(i => i.LootId.Value == "RES_RUNE_FRAGMENT");
            Assert.That(runeReward.IsValid, Is.True);
            Assert.That(runeReward.Amount, Is.EqualTo(2));
            Assert.That(ItemProvenance.IsDungeon(runeReward.Origin), Is.False, "Mission reward must have Town origin.");
            Assert.That(store.GetStash(), Is.Empty);

            // Stash fallback test on CON_C_002 when Loadout stays full (30 slots, RES_GOLEM_CORE x2 so slot 0 remains occupied after delivering 1)
            var fullLoadoutSnap = new LocalProfileSnapshot { ProfileId = profileId, GuildReputation = 350, InventorySchemaVersion = 8 };
            fullLoadoutSnap.Loadout.Add(new StashItem(new LootId("RES_GOLEM_CORE"), 2, 0, null, "exp-c", ItemProvenance.DungeonToken));
            for (int s = 1; s < LocalProfileSnapshot.MaxLoadoutSlots; s++)
            {
                fullLoadoutSnap.Loadout.Add(new StashItem(new LootId($"FILL_{s}"), 1, s, null, string.Empty, ItemProvenance.TownToken));
            }
            var c2Instance = new MissionInstanceState(c2.MissionId, MissionState.Activa) { CurrentPhaseIndex = 2 };
            fullLoadoutSnap.ActiveMissions.Add(c2Instance);
            repo.TrySave(fullLoadoutSnap, out _);
            store.SynchronizeResourceMissions();

            Assert.That(store.GetActiveMissions().Single(m => m.MissionId == c2.MissionId).State, Is.EqualTo(MissionState.PendienteDeReclamar));
            Assert.That(store.TryClaimMission(c2), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.GetLoadout().Any(i => i.LootId.Value == "RES_ATTUNEMENT_GEM"), Is.False);
            var gemInStash = store.GetStash().SingleOrDefault(i => i.LootId.Value == "RES_ATTUNEMENT_GEM");
            Assert.That(gemInStash.IsValid, Is.True);
            Assert.That(gemInStash.Amount, Is.EqualTo(1));
        }

        [Test]
        public void PrefabsAndReinforcementRule_AreWiredProperlyForGD31()
        {
            Assert.That(DamageResolver.ShouldSuppressMissionDefeatForOrigin(EnemyPopulationOrigin.Reinforcement), Is.True);
            Assert.That(DamageResolver.ShouldSuppressMissionDefeatForOrigin(EnemyPopulationOrigin.Bootstrap), Is.False);

            var rangedPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RangedSkeletonPrefabPath);
            Assert.That(rangedPrefab, Is.Not.Null);
            var defeatSource = rangedPrefab.GetComponent<EnemyMissionProgressDefeatSource>();
            Assert.That(defeatSource, Is.Not.Null);
            Assert.That(defeatSource.TargetId, Is.EqualTo("skeleton"));
            Assert.That(defeatSource.AdditionalTargetIds, Does.Contain("skeleton-ranged"));

            var playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            Assert.That(playerPrefab, Is.Not.Null);
            var tracker = playerPrefab.GetComponent<PlayerElevationMissionTracker>();
            Assert.That(tracker, Is.Not.Null);
            Assert.That(playerPrefab.GetComponent<NetworkObject>().NetworkedBehaviours.Contains(tracker), Is.True);

            var brazierPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(InteractableBrazierPrefabPath);
            Assert.That(brazierPrefab, Is.Not.Null);
            Assert.That(brazierPrefab.GetComponent<NetworkBrazierInteractable>(), Is.Not.Null);
            Assert.That(brazierPrefab.GetComponent<WorldObjectElevation>(), Is.Not.Null);
            Assert.That(brazierPrefab.GetComponent<InteractionPromptMetadata>(), Is.Not.Null);
            Assert.That(brazierPrefab.GetComponent<Collider2D>(), Is.Not.Null);

            var gravestonePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(GravestonePrefabPath);
            Assert.That(gravestonePrefab, Is.Not.Null);
            Assert.That(gravestonePrefab.GetComponent<NetworkGravestoneInteractable>(), Is.Not.Null);
            Assert.That(gravestonePrefab.GetComponent<WorldObjectElevation>(), Is.Not.Null);
            Assert.That(gravestonePrefab.GetComponent<InteractionPromptMetadata>(), Is.Not.Null);
            Assert.That(gravestonePrefab.GetComponent<Collider2D>(), Is.Not.Null);
        }

        private LocalProfileStore CreateStore(
            string profileKey,
            MissionDefinitionCatalog catalog,
            IMissionClock clock,
            int initialReputation,
            MissionGuildConfiguration guildConfig)
        {
            var profileId = new ProfileId(profileKey);
            var repository = new InMemoryLocalProfileRepository();
            var lootCatalog = Track(ScriptableObject.CreateInstance<LootDefinitionCatalog>());
            repository.Initialize(profileId, lootCatalog);
            repository.TrySave(new LocalProfileSnapshot
            {
                ProfileId = profileId,
                GuildReputation = initialReputation
            }, out _);

            return new LocalProfileStore(
                repository,
                profileId,
                lootCatalog: lootCatalog,
                missionCatalog: catalog,
                missionGuildConfiguration: guildConfig,
                missionClock: clock);
        }

        private static void ForceOffer(LocalProfileStore store, MissionId missionId)
        {
            var repoField = typeof(LocalProfileStore).GetField("_repository",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var repo = (ILocalProfileRepository)repoField.GetValue(store);
            var snap = repo.Snapshot.Clone();
            snap.DailyRotation.RotationWindowId = store.GetCurrentDailyRotationWindow().WindowId;
            if (!snap.DailyRotation.OfferedMissionIds.Contains(missionId))
            {
                snap.DailyRotation.OfferedMissionIds.Add(missionId);
            }
            repo.TrySave(snap, out _);
        }

        private static void AssertRewards(MissionDefinition def, int xp, int gold, int rep, params (string id, int amount)[] items)
        {
            Assert.That(def.Rewards.First(r => r.Type == RewardDefinition.RewardType.Experience).Amount, Is.EqualTo(xp), $"{def.Id} XP");
            Assert.That(def.Rewards.First(r => r.Type == RewardDefinition.RewardType.Gold).Amount, Is.EqualTo(gold), $"{def.Id} Gold");
            Assert.That(def.Rewards.First(r => r.Type == RewardDefinition.RewardType.GuildReputation).Amount, Is.EqualTo(rep), $"{def.Id} Rep");

            var itemRewards = def.Rewards.Where(r => r.Type == RewardDefinition.RewardType.Item).ToList();
            Assert.That(itemRewards.Count, Is.EqualTo(items.Length), $"{def.Id} item rewards count");
            for (int i = 0; i < items.Length; i++)
            {
                Assert.That(itemRewards[i].ReferenceId, Is.EqualTo(items[i].id));
                Assert.That(itemRewards[i].Amount, Is.EqualTo(items[i].amount));
            }
        }

        private T Track<T>(T obj) where T : UnityEngine.Object
        {
            _createdObjects.Add(obj);
            return obj;
        }
    }
}
