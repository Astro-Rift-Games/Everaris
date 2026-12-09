using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Missions
{
    public sealed class RankEProvenanceAndPossessionTests
    {
        private const string MissionCatalogPath = "Assets/Scriptable Objects/Missions/MissionDefinitionCatalog.asset";
        private const string LootCatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private const string IronLootId = "RES_BLACK_IRON";

        private readonly List<Object> _createdObjects = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                {
                    Object.DestroyImmediate(_createdObjects[i]);
                }
            }
            _createdObjects.Clear();
        }

        [Test]
        public void CON_E_005_ExcludesTownAndEmptyOriginMaterials_AndCountsOnlyDungeonOrigin()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(MissionCatalogPath);
            Assert.That(catalog.TryGet("CON_E_005", out var m5), Is.True);

            var repository = new InMemoryLocalProfileRepository();
            var profileId = new ProfileId("test-e05-origin");
            repository.Initialize(profileId, Track(ScriptableObject.CreateInstance<LootDefinitionCatalog>()));

            var initialSnapshot = new LocalProfileSnapshot { ProfileId = profileId };
            // 2 Town iron + 1 empty-origin iron + 1 Dungeon iron in Loadout
            initialSnapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 2, 0, origin: "Town"));
            initialSnapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 1, origin: ""));
            initialSnapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 2, origin: "Dungeon"));
            repository.TrySave(initialSnapshot, out _);

            var store = new LocalProfileStore(repository, profileId, missionCatalog: catalog);
            Assert.That(store.TryAcceptMission(m5), Is.EqualTo(StashOperationResult.Success));

            var active = store.GetActiveMissions();
            Assert.That(active[0].ObjectiveProgress[0].CurrentAmount, Is.EqualTo(1),
                "CON_E_005 must count only the 1 Dungeon-origin unit and exclude Town/empty-origin units.");
            Assert.That(active[0].State, Is.EqualTo(MissionState.Activa));

            Assert.That(store.CanClaimMission(m5, out _), Is.False);
            Assert.That(store.TryClaimMission(m5), Is.EqualTo(StashOperationResult.InvalidInventory));

            // Add 1 more Dungeon iron -> 2/2 -> PendienteDeReclamar -> Claim succeeds and keeps Town iron untouched
            var updated = repository.Snapshot.Clone();
            updated.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 3, origin: "Dungeon"));
            repository.TrySave(updated, out _);
            store.SynchronizeResourceMissions();

            active = store.GetActiveMissions();
            Assert.That(active[0].ObjectiveProgress[0].CurrentAmount, Is.EqualTo(2));
            Assert.That(active[0].State, Is.EqualTo(MissionState.PendienteDeReclamar));

            Assert.That(store.CanClaimMission(m5, out string err), Is.True, err);
            Assert.That(store.TryClaimMission(m5), Is.EqualTo(StashOperationResult.Success));

            var remainingLoadout = store.GetLoadout();
            Assert.That(remainingLoadout.Sum(i => i.Amount), Is.EqualTo(3), "Only the 2 Dungeon units should be consumed; Town/empty remain.");
            Assert.That(remainingLoadout.Any(i => i.Origin == "Dungeon"), Is.False);
        }

        [Test]
        public void CON_E_006_AdjustsDynamicallyInTown_OnStashTransfersAndSharedClaim()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(MissionCatalogPath);
            Assert.That(catalog.TryGet("CON_E_005", out var m5), Is.True);
            Assert.That(catalog.TryGet("CON_E_006", out var m6), Is.True);

            var repository = new InMemoryLocalProfileRepository();
            var profileId = new ProfileId("test-e06-dynamic-town");
            repository.Initialize(profileId, Track(ScriptableObject.CreateInstance<LootDefinitionCatalog>()));
            repository.TrySave(new LocalProfileSnapshot { ProfileId = profileId }, out _);

            var store = new LocalProfileStore(repository, profileId, missionCatalog: catalog);
            Assert.That(store.TryAcceptMission(m5), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAcceptMission(m6), Is.EqualTo(StashOperationResult.Success));

            // Extract 2 Dungeon iron in raid-1 -> both CON_E_005 and CON_E_006 reach 2/2 PendienteDeReclamar
            var receipt = new ExtractionReceipt("raid-1", profileId, 1);
            var extracted = new List<StashItem> { new StashItem(new LootId(IronLootId), 2, -1, null, "raid-1", "Dungeon") };
            Assert.That(store.TryCommitExtraction(receipt, extracted, new PreparedEquipmentLoadout(), 0, 1, 0),
                Is.EqualTo(StashOperationResult.Success));

            var m6State = store.GetActiveMissions().First(m => m.MissionId == m6.MissionId);
            Assert.That(m6State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(2));
            Assert.That(m6State.State, Is.EqualTo(MissionState.PendienteDeReclamar));

            // Move 1 to Stash -> CON_E_006 drops to 1/2 and reverts to Activa
            Assert.That(store.TryTransferToStash(new LootId(IronLootId), 1), Is.EqualTo(StashOperationResult.Success));
            m6State = store.GetActiveMissions().First(m => m.MissionId == m6.MissionId);
            Assert.That(m6State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(1));
            Assert.That(m6State.State, Is.EqualTo(MissionState.Activa));

            // Move back to Loadout -> CON_E_006 returns to 2/2 PendienteDeReclamar without duplicating
            Assert.That(store.TryTransferToLoadout(new LootId(IronLootId), 1), Is.EqualTo(StashOperationResult.Success));
            m6State = store.GetActiveMissions().First(m => m.MissionId == m6.MissionId);
            Assert.That(m6State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(2));
            Assert.That(m6State.State, Is.EqualTo(MissionState.PendienteDeReclamar));

            // Claim CON_E_005 using those 2 units -> CON_E_006 immediately drops to 0/2 Activa
            Assert.That(store.TryClaimMission(m5), Is.EqualTo(StashOperationResult.Success));
            m6State = store.GetActiveMissions().First(m => m.MissionId == m6.MissionId);
            Assert.That(m6State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(0));
            Assert.That(m6State.State, Is.EqualTo(MissionState.Activa));
        }

        [Test]
        public void RaidDynamicPossession_UpdatesUpAndDownWithoutCompletingBeforeExtraction_AndSurvivesConcurrentEvents()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(MissionCatalogPath);
            Assert.That(catalog.TryGet("CON_E_001", out var m1), Is.True);
            Assert.That(catalog.TryGet("CON_E_005", out var m5), Is.True);
            Assert.That(catalog.TryGet("CON_E_006", out var m6), Is.True);

            var repository = new InMemoryLocalProfileRepository();
            var profileId = new ProfileId("test-raid-dynamic-possession");
            repository.Initialize(profileId, Track(ScriptableObject.CreateInstance<LootDefinitionCatalog>()));
            repository.TrySave(new LocalProfileSnapshot { ProfileId = profileId }, out _);

            var store = new LocalProfileStore(repository, profileId, missionCatalog: catalog);
            store.TryAcceptMission(m1);
            store.TryAcceptMission(m5);
            store.TryAcceptMission(m6);

            // Entering Raid with Town iron (0 Dungeon units) -> progress stays 0/2
            Assert.That(store.TrySyncRaidResourcePossession(IronLootId, 0), Is.EqualTo(StashOperationResult.Success));
            var m5State = store.GetActiveMissions().First(m => m.MissionId == m5.MissionId);
            var m6State = store.GetActiveMissions().First(m => m.MissionId == m6.MissionId);
            Assert.That(m5State.ObjectiveProgress.TryGetValue(0, out var p5) ? p5.CurrentAmount : 0, Is.EqualTo(0));
            Assert.That(m6State.ObjectiveProgress.TryGetValue(0, out var p6) ? p6.CurrentAmount : 0, Is.EqualTo(0));

            // Pick up 1 Dungeon unit -> 1/2 on both
            Assert.That(store.TrySyncRaidResourcePossession(IronLootId, 1), Is.EqualTo(StashOperationResult.Success));
            m5State = store.GetActiveMissions().First(m => m.MissionId == m5.MissionId);
            m6State = store.GetActiveMissions().First(m => m.MissionId == m6.MissionId);
            Assert.That(m5State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(1));
            Assert.That(m6State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(1));

            // Drop/transfer it -> 0/2 on both
            Assert.That(store.TrySyncRaidResourcePossession(IronLootId, 0), Is.EqualTo(StashOperationResult.Success));
            m5State = store.GetActiveMissions().First(m => m.MissionId == m5.MissionId);
            m6State = store.GetActiveMissions().First(m => m.MissionId == m6.MissionId);
            Assert.That(m5State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(0));
            Assert.That(m6State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(0));

            // Pick up 2 Dungeon units -> 2/2, MUST stay Activa (E06-01: not claimable without extraction)
            Assert.That(store.TrySyncRaidResourcePossession(IronLootId, 2), Is.EqualTo(StashOperationResult.Success));
            m5State = store.GetActiveMissions().First(m => m.MissionId == m5.MissionId);
            m6State = store.GetActiveMissions().First(m => m.MissionId == m6.MissionId);
            Assert.That(m5State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(2));
            Assert.That(m6State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(2));
            Assert.That(m5State.State, Is.EqualTo(MissionState.Activa));
            Assert.That(m6State.State, Is.EqualTo(MissionState.Activa));

            // Concurrent PvE kill during Raid must NOT wipe the Raid resource counter
            Assert.That(store.TryApplyMissionProgress(new MissionContributionEvent(ObjectiveFamily.EliminacionPvE, 1, profileId)),
                Is.EqualTo(StashOperationResult.Success));
            m5State = store.GetActiveMissions().First(m => m.MissionId == m5.MissionId);
            m6State = store.GetActiveMissions().First(m => m.MissionId == m6.MissionId);
            Assert.That(m5State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(2));
            Assert.That(m6State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(2));
        }

        [Test]
        public void ExtractionPayloadAndCommit_SplitsDungeonVsTownOrigin_AndPreventsTownBypass()
        {
            var lootCatalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(LootCatalogPath);
            var missionCatalog = AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(MissionCatalogPath);
            Assert.That(lootCatalog, Is.Not.Null);
            Assert.That(missionCatalog.TryGet("CON_E_005", out var m5), Is.True);
            Assert.That(missionCatalog.TryGet("CON_E_006", out var m6), Is.True);
            Assert.That(lootCatalog.TryGetIndex(new LootId(IronLootId), out int ironIndex), Is.True);

            // 1. ExtractionPayloadBuilder splits 3 total (1 Dungeon, 2 Town) into two StashItems
            Assert.That(ExtractionPayloadBuilder.TryBuildItems(
                lootCatalog,
                new[] { ironIndex },
                new[] { 3 },
                System.Array.Empty<int>(),
                System.Array.Empty<int>(),
                out List<StashItem> splitItems,
                expeditionId: "raid-split-1",
                origin: null,
                aggregateDungeonAmounts: new[] { 1 }), Is.True);

            Assert.That(splitItems.Count, Is.EqualTo(2));
            var dungeonPart = splitItems.Single(i => i.Origin == "Dungeon");
            var townPart = splitItems.Single(i => i.Origin == "Town");
            Assert.That(dungeonPart.Amount, Is.EqualTo(1));
            Assert.That(dungeonPart.ExpeditionId, Is.EqualTo("raid-split-1"));
            Assert.That(townPart.Amount, Is.EqualTo(2));
            Assert.That(townPart.ExpeditionId, Is.Empty);

            // 2. RemoteInventoryService.MapItemsToDto keeps stackable Town and Dungeon entries apart from schema 7 (FIX-104):
            // the provenance now travels to the backend, so the two stacks must not coalesce by LootId any more.
            var dto = RemoteInventoryService.MapItemsToDto(splitItems, includeProvenance: true, currentRaidId: "raid-split-1");
            Assert.That(dto.Length, Is.EqualTo(2));
            Assert.That(dto.Sum(d => d.amount), Is.EqualTo(3));
            var dungeonDto = dto.Single(d => d.origin == "dungeon");
            Assert.That(dungeonDto.lootId, Is.EqualTo(IronLootId));
            Assert.That(dungeonDto.amount, Is.EqualTo(1));
            Assert.That(dungeonDto.expeditionId, Is.Empty, "Units acquired in the raid being published carry no expedition: the server stamps it.");
            var townDto = dto.Single(d => d.origin == "town");
            Assert.That(townDto.amount, Is.EqualTo(2));
            Assert.That(townDto.expeditionId, Is.Empty);

            // 3. TryCommitExtraction with Town-only iron must NOT progress CON_E_005 or CON_E_006
            var repository = new InMemoryLocalProfileRepository();
            var profileId = new ProfileId("test-extract-town-bypass");
            repository.Initialize(profileId, lootCatalog);
            repository.TrySave(new LocalProfileSnapshot { ProfileId = profileId }, out _);
            var store = new LocalProfileStore(repository, profileId, lootCatalog: lootCatalog, missionCatalog: missionCatalog);
            store.TryAcceptMission(m5);
            store.TryAcceptMission(m6);

            var townOnlyExtract = new List<StashItem> { new StashItem(new LootId(IronLootId), 2, -1, null, string.Empty, "Town") };
            Assert.That(store.TryCommitExtraction(new ExtractionReceipt("raid-town-only", profileId, 1), townOnlyExtract, new PreparedEquipmentLoadout(), 0, 1, 0),
                Is.EqualTo(StashOperationResult.Success));

            var m5State = store.GetActiveMissions().First(m => m.MissionId == m5.MissionId);
            var m6State = store.GetActiveMissions().First(m => m.MissionId == m6.MissionId);
            Assert.That(m5State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(0));
            Assert.That(m6State.ObjectiveProgress.TryGetValue(0, out var p6) ? p6.CurrentAmount : 0, Is.EqualTo(0));
            Assert.That(m5State.State, Is.EqualTo(MissionState.Activa));
            Assert.That(m6State.State, Is.EqualTo(MissionState.Activa));
            Assert.That(store.GetLoadout().Single().Origin, Is.EqualTo("Town"));
        }

        private T Track<T>(T obj) where T : Object
        {
            _createdObjects.Add(obj);
            return obj;
        }
    }
}
