using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Missions
{
    /// <summary>
    /// FIX-104 I3: a mission claim sends the units the engine selects for delivery, the backend consumes them in the same write as the
    /// claim, and the client hydrates the post-claim lists instead of removing the units only locally.
    /// </summary>
    public sealed class MissionClaimDeliveryTests
    {
        private const string IronLootId = "RES_BLACK_IRON";
        private static readonly ProfileId Profile = new("5b5b5b5b5b5b5b5b5b5b5b5b5b5b5b5b");

        private readonly List<UnityEngine.Object> _created = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
                if (_created[i] != null) UnityEngine.Object.DestroyImmediate(_created[i]);
            _created.Clear();
        }

        private static LootDefinitionCatalog LootCatalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

        private static MissionDefinitionCatalog MissionCatalog => AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(
            "Assets/Scriptable Objects/Missions/MissionDefinitionCatalog.asset");

        private (LocalProfileStore store, RemoteMissionClaimService service, MissionDefinition mission) Rig()
        {
            var repository = new InMemoryLocalProfileRepository();
            Assert.That(repository.Initialize(Profile, LootCatalog), Is.True);
            var snapshot = new LocalProfileSnapshot { ProfileId = Profile, InventorySchemaVersion = 7, Currency = 100, RemoteRevision = 4 };
            snapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 0, null, "raid-000001", "Dungeon"));
            snapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 1, null, "raid-000002", "Dungeon"));
            snapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 2, null, "", "Town"));
            Assert.That(repository.TrySave(snapshot, out _), Is.True);
            var store = new LocalProfileStore(repository, Profile, lootCatalog: LootCatalog, missionCatalog: MissionCatalog);
            Assert.That(MissionCatalog.TryGet("CON_E_005", out MissionDefinition mission), Is.True);
            Assert.That(store.TryAcceptMission(mission), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.GetActiveMissions().Single().State, Is.EqualTo(MissionState.PendienteDeReclamar));
            var go = new GameObject("TestRemoteMissionClaimService");
            _created.Add(go);
            return (store, go.AddComponent<RemoteMissionClaimService>(), mission);
        }

        private static InventoryItemData[] PostClaimLoadout() => new[]
        {
            new InventoryItemData { slot = 2, lootId = IronLootId, amount = 1, origin = "town", expeditionId = "" }
        };

        private static Task<(bool, ClaimMissionResult, BackendError)> Ok(string txId, bool alreadySecured = false) =>
            Task.FromResult((true, new ClaimMissionResult
            {
                alreadySecured = alreadySecured, transactionId = txId, currency = 130, revision = 9,
                deliveredItems = new[]
                {
                    new ClaimDeliveredItem { lootId = IronLootId, amount = 1, origin = "dungeon", expeditionId = "raid-000001" },
                    new ClaimDeliveredItem { lootId = IronLootId, amount = 1, origin = "dungeon", expeditionId = "raid-000002" }
                },
                stash = Array.Empty<InventoryItemData>(),
                loadout = PostClaimLoadout()
            }, default(BackendError)));

        private static string Describe(IEnumerable<MissionDeliveryLine> lines) => string.Join(";", lines);

        [Test]
        public void ClaimPlan_IsExactlyTheUnitsTheEngineRemoves_SortedAndDeterministic_AndDoesNotMutate()
        {
            var (store, _, mission) = Rig();
            var before = store.GetLoadout().ToArray();

            Assert.That(store.TryPlanClaimDelivery(mission, out var first), Is.True);
            Assert.That(store.TryPlanClaimDelivery(mission, out var second), Is.True);

            Assert.That(Describe(first), Is.EqualTo($"{IronLootId}:1:Dungeon:raid-000001;{IronLootId}:1:Dungeon:raid-000002"),
                "Only the Dungeon units, per exact expedition; the Town unit is never delivered.");
            Assert.That(Describe(second), Is.EqualTo(Describe(first)));
            Assert.That(store.GetLoadout().ToArray(), Is.EqualTo(before));
        }

        [Test]
        public void ClaimBody_CarriesTheDeliveredItemsWithLowercaseProvenance_AndOmitsThemWithoutDelivery()
        {
            var (store, _, mission) = Rig();
            Assert.That(store.TryPlanClaimDelivery(mission, out var delivery), Is.True);

            var withDelivery = JObject.Parse(MissionClient.BuildClaimBody("tx", mission.Id, "key", 4, delivery));
            var lines = withDelivery["deliveredItems"].Children<JObject>().ToArray();
            Assert.That(lines.Select(l => ((string)l["lootId"], (int)l["amount"], (string)l["origin"], (string)l["expeditionId"])),
                Is.EqualTo(new[] { (IronLootId, 1, "dungeon", "raid-000001"), (IronLootId, 1, "dungeon", "raid-000002") }));
            Assert.That((string)withDelivery["transactionId"], Is.EqualTo("tx"));

            var plain = JObject.Parse(MissionClient.BuildClaimBody("tx", mission.Id, "key", 4, Array.Empty<MissionDeliveryLine>()));
            Assert.That(plain.ContainsKey("deliveredItems"), Is.False, "No delivery is the old claim, unchanged.");
        }

        [Test]
        public void Claim_SendsTheSelectedUnits_AndHydratesThePostClaimLists_SoTheDeliveredIronDoesNotComeBack()
        {
            var (store, service, mission) = Rig();
            IReadOnlyList<MissionDeliveryLine> sent = null;
            service.Initialize(store, (txId, missionId, claimKey, revision, delivered) =>
            {
                sent = delivered;
                return Ok(txId);
            }, () => Task.FromResult(true));

            var (result, _) = service.ClaimMissionAsync(mission).GetAwaiter().GetResult();

            Assert.That(result, Is.EqualTo(StashOperationResult.Success));
            Assert.That(Describe(sent), Is.EqualTo($"{IronLootId}:1:Dungeon:raid-000001;{IronLootId}:1:Dungeon:raid-000002"));
            Assert.That(store.GetLoadout().Select(i => (i.Slot, i.Amount, i.Origin)), Is.EqualTo(new[] { (2, 1, "Town") }));
            Assert.That(store.GetCurrency(), Is.EqualTo(130));
            Assert.That(store.RemoteRevision, Is.EqualTo(9));
            Assert.That(store.GetActiveMissions().Single().State, Is.EqualTo(MissionState.Reclamada));

            // A reconcile with the backend's own document keeps the same lists: the delivered iron stays consumed.
            var document = new InventoryData
            {
                inventorySchemaVersion = 7, revision = 9, currency = 130,
                stash = Array.Empty<InventoryItemData>(), loadout = PostClaimLoadout()
            };
            Assert.That(store.ReconcileRemoteState(document, null, LootCatalog, null), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.GetLoadout().Sum(i => i.Amount), Is.EqualTo(1));
        }

        [Test]
        public void ClaimWithoutPostClaimLists_KeepsTheLocalDeliveryFlow()
        {
            var (store, service, mission) = Rig();
            service.Initialize(store, (txId, missionId, claimKey, revision, delivered) =>
                Task.FromResult((true, new ClaimMissionResult { transactionId = txId, currency = 130, revision = 9 }, default(BackendError))),
                () => Task.FromResult(true));

            var (result, _) = service.ClaimMissionAsync(mission).GetAwaiter().GetResult();

            Assert.That(result, Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.GetLoadout().Select(i => (i.Amount, i.Origin)), Is.EqualTo(new[] { (1, "Town") }));
        }

        [Test]
        public void DeliveryItemsUnavailable_Reconciles_IsTerminal_AndLeavesTheMissionClaimable()
        {
            var (store, service, mission) = Rig();
            int reconciles = 0;
            var transactionIds = new List<string>();
            service.Initialize(store, (txId, missionId, claimKey, revision, delivered) =>
            {
                transactionIds.Add(txId);
                return Task.FromResult((false, default(ClaimMissionResult),
                    new BackendError { error = "MISSION_DELIVERY_ITEMS_UNAVAILABLE", message = "unavailable" }));
            }, () => { reconciles++; return Task.FromResult(true); });
            var before = store.GetLoadout().ToArray();

            var (result, message) = service.ClaimMissionAsync(mission).GetAwaiter().GetResult();

            Assert.That(BackendErrorClassifier.Classify("MISSION_DELIVERY_ITEMS_UNAVAILABLE"), Is.EqualTo(BackendErrorClass.Terminal));
            Assert.That(result, Is.EqualTo(StashOperationResult.InvalidInventory));
            Assert.That(message, Does.Contain("inventario personal").And.Contain("reintentá"));
            Assert.That(reconciles, Is.EqualTo(1));
            Assert.That(store.GetLoadout().ToArray(), Is.EqualTo(before), "Nothing changed locally.");
            Assert.That(store.GetActiveMissions().Single().State, Is.EqualTo(MissionState.PendienteDeReclamar));
            Assert.That(store.CanClaimMission(mission, out string reason), Is.True, reason);

            service.ClaimMissionAsync(mission).GetAwaiter().GetResult();
            Assert.That(transactionIds[1], Is.Not.EqualTo(transactionIds[0]), "A terminal rejection never reuses its transaction id.");
        }

        // ------------------------------------------------------------------ T8: lost responses, local close-out, rewards, equipment

        private static InventoryData Document(int revision, InventoryItemData[] loadout, string preparedJson = null)
        {
            string json = "{\"inventorySchemaVersion\":7,\"revision\":" + revision + ",\"currency\":100,\"stash\":[],\"loadout\":" +
                Newtonsoft.Json.JsonConvert.SerializeObject(loadout) + (preparedJson != null ? ",\"preparedEquipment\":" + preparedJson : "") + "}";
            return Newtonsoft.Json.JsonConvert.DeserializeObject<InventoryData>(json);
        }

        [Test]
        public void ItemRewards_AreStillAppliedLocally_AfterTheAuthoritativeListsAreHydrated()
        {
            var (store, _, _) = Rig();
            MissionDefinition itemMission = ScriptableObject.CreateInstance<MissionDefinition>();
            _created.Add(itemMission);
            typeof(MissionDefinition).GetField("_id", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .SetValue(itemMission, "CON_ITEM_REWARD");
            itemMission.Title = "Contrato con recompensa";
            itemMission.RankRequired = MissionRank.E;
            itemMission.Phases = new List<PhaseDefinition>
            {
                new PhaseDefinition { Objectives = new List<ObjectiveDefinition>
                {
                    new ObjectiveDefinition { Family = ObjectiveFamily.Obtencion, Condition = new ObjectiveCondition { TargetId = IronLootId, RequiredAmount = 2 } }
                } }
            };
            itemMission.Rewards = new List<RewardDefinition>
            {
                new RewardDefinition { Type = RewardDefinition.RewardType.Gold, Amount = 10 },
                new RewardDefinition { Type = RewardDefinition.RewardType.Item, ReferenceId = "RES_WITHERED_BONE", Amount = 3 }
            };
            var catalog = ScriptableObject.CreateInstance<MissionDefinitionCatalog>();
            _created.Add(catalog);
            typeof(MissionDefinitionCatalog).GetField("_definitions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .SetValue(catalog, new List<MissionDefinition> { itemMission });
            var repository = new InMemoryLocalProfileRepository();
            Assert.That(repository.Initialize(Profile, LootCatalog), Is.True);
            var snapshot = new LocalProfileSnapshot { ProfileId = Profile, InventorySchemaVersion = 7, Currency = 100, RemoteRevision = 4 };
            snapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 2, 0, null, "raid-000001", "Dungeon"));
            repository.TrySave(snapshot, out _);
            var rewardStore = new LocalProfileStore(repository, Profile, lootCatalog: LootCatalog, missionCatalog: catalog);
            Assert.That(rewardStore.TryAcceptMission(itemMission), Is.EqualTo(StashOperationResult.Success));
            var go = new GameObject("RewardClaimService");
            _created.Add(go);
            var service = go.AddComponent<RemoteMissionClaimService>();
            service.Initialize(rewardStore, (txId, missionId, key, revision, delivered) =>
                Task.FromResult((true, new ClaimMissionResult
                {
                    transactionId = txId, currency = 110, revision = 9,
                    stash = Array.Empty<InventoryItemData>(), loadout = Array.Empty<InventoryItemData>()
                }, default(BackendError))), () => Task.FromResult(true));

            var (result, _) = service.ClaimMissionAsync(itemMission).GetAwaiter().GetResult();

            Assert.That(result, Is.EqualTo(StashOperationResult.Success));
            Assert.That(rewardStore.GetLoadout(), Is.Empty);
            var rewarded = rewardStore.GetStash().Single();
            Assert.That((rewarded.LootId.Value, rewarded.Amount), Is.EqualTo(("RES_WITHERED_BONE", 3)),
                "The backend claim grants Gold only: the item reward is local-only and must survive the hydration.");
        }

        [Test]
        public void ClaimHydration_KeepsTheEquippedWeaponWithEveryInstanceFieldExactly()
        {
            const string weaponId = "0123456789abcdef01234567", helmetId = "1123456789abcdef01234567", gemId = "2123456789abcdef01234567";
            string prepared = "{\"weaponSlot1\":{\"lootId\":\"rapier\",\"instance\":{\"instanceId\":\"" + weaponId + "\",\"modifiers\":" +
                "{\"primary\":{\"attribute\":\"strength\",\"grade\":\"C\"},\"gemSocketCount\":2,\"gems\":[{\"instanceId\":\"" + gemId + "\",\"lootId\":\"GEM_FORTITUDE_FRAGMENT\",\"origin\":\"dungeon\"},null]," +
                "\"imbue\":{\"element\":\"FIRE\",\"level\":3}}}}," +
                "\"helmet\":{\"lootId\":\"placeholder_helmet\",\"instance\":{\"instanceId\":\"" + helmetId + "\",\"modifiers\":" +
                "{\"upgradeLevel\":2,\"gemSocketCount\":1,\"gems\":[null],\"imbue\":{\"element\":\"ICE\",\"level\":2}}}}}";
            var (store, service, mission) = Rig();
            var loadout = new[]
            {
                new InventoryItemData { slot = 0, lootId = IronLootId, amount = 1, origin = "dungeon", expeditionId = "raid-000001" },
                new InventoryItemData { slot = 1, lootId = IronLootId, amount = 1, origin = "dungeon", expeditionId = "raid-000002" },
                new InventoryItemData { slot = 2, lootId = IronLootId, amount = 1, origin = "town", expeditionId = "" }
            };
            Assert.That(store.ReconcileRemoteState(Document(5, loadout, prepared), null, LootCatalog, null), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.GetPreparedEquipment().GetInstance(EquipmentSlot.WeaponSetAMainHand).Imbue.IsPresent, Is.True, "The fixture must hold a featured weapon.");
            var before = store.GetPreparedEquipment();
            service.Initialize(store, (txId, missionId, key, revision, delivered) => Ok(txId), () => Task.FromResult(true));

            var (result, _) = service.ClaimMissionAsync(mission).GetAwaiter().GetResult();

            Assert.That(result, Is.EqualTo(StashOperationResult.Success));
            var after = store.GetPreparedEquipment();
            Assert.That(after, Is.EqualTo(before), "The claim never touches prepared equipment.");
            var weapon = after.GetInstance(EquipmentSlot.WeaponSetAMainHand);
            Assert.That(weapon.InstanceId, Is.EqualTo(weaponId));
            Assert.That(weapon.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire, 3)));
            Assert.That(weapon.Modifiers.Value.GemSocketCount, Is.EqualTo(2));
            Assert.That(weapon.Modifiers.Value.HasPrimary, Is.True);
            Assert.That(after.GetInstance(EquipmentSlot.Helmet).ArmorUpgradeLevel, Is.EqualTo(2));
        }
    }
}
