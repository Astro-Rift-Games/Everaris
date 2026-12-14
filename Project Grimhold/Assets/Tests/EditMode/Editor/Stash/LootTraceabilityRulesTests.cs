#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Stash
{
    /// <summary>
    /// Town domain, mixed-stack FIFO/priority rules, v21 save compatibility, equipment/gem/buyback conservation,
    /// and CON_E_005/CON_E_006 bridge tests for US-102 / TASK-383 Stage 5.
    /// </summary>
    public sealed class LootTraceabilityRulesTests
    {
        private const string IronId = "RES_BLACK_IRON";
        private const string GemId = "GEM_FORTITUDE_FRAGMENT";
        private const string SwordId = "rapier";
        private const string PlayerA = "aaaaaaaaaaaaaaaaaaaaaaaa";
        private const string PlayerB = "bbbbbbbbbbbbbbbbbbbbbbbb";
        private const string WeaponInstanceId = "111111111111111111111111";
        private const string GemInstanceId = "222222222222222222222222";
        private const string SocketGemInstanceId = "333333333333333333333333";
        private static readonly ProfileId Profile = new(PlayerA);

        private static LootDefinitionCatalog LootCatalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

        private static MissionDefinitionCatalog MissionCatalog => AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(
            "Assets/Scriptable Objects/Missions/MissionDefinitionCatalog.asset");

        [Test]
        public void MixedStack_MergeAndSplit_PreservesEveryUnitsTraceabilityAndPriorityOrder()
        {
            var iron = new LootId(IronId);
            var unextractedDungeon = new LootTraceabilityLot(2, LootTraceability.CreateDungeon("raid-101", PlayerB));
            var unextractedTown = new LootTraceabilityLot(2, LootTraceability.CreateTown(PlayerA));
            var extractedDungeon = new LootTraceabilityLot(2, LootTraceability.CreateDungeon("raid-099", PlayerB)
                .MarkFirstExtraction("raid-099", PlayerA));

            var slot0 = new StashItem(iron, 2, 0, traceabilityLots: new[] { unextractedDungeon });
            var slot1 = new StashItem(iron, 4, 1, traceabilityLots: new[] { unextractedTown, extractedDungeon });

            Assert.That(ProfileInventoryRules.CanMerge(slot0, slot1), Is.True,
                "US-102 D2 reverses FIX-104 S16 non-merge: compatible stackables merge via FIFO lots.");

            var destination = new List<StashItem> { slot0 };
            Assert.That(ProfileInventoryRules.TryMerge(destination, new[] { slot1.AtSlot(-1) }, 30), Is.True);
            Assert.That(destination.Count, Is.EqualTo(1));
            Assert.That(destination[0].Amount, Is.EqualTo(6));
            Assert.That(destination[0].TraceabilityLots.Count, Is.EqualTo(3));

            var repository = new InMemoryLocalProfileRepository();
            Assert.That(repository.Initialize(Profile, LootCatalog), Is.True);
            var snapshot = new LocalProfileSnapshot { ProfileId = Profile, InventorySchemaVersion = 8 };
            snapshot.Stash.Add(destination[0]);
            Assert.That(repository.TrySave(snapshot, out _), Is.True);
            var store = new LocalProfileStore(repository, Profile, lootCatalog: LootCatalog);

            // Doc 07 §6 priority on split: extracted (2) -> unextracted town (2) -> unextracted dungeon stays behind (2)
            Assert.That(store.TrySplit(InventoryList.Stash, 0, 4, 1, iron), Is.EqualTo(StashOperationResult.Success));

            var afterSplit = store.GetStash();
            Assert.That(afterSplit.Sum(i => i.Amount), Is.EqualTo(6));
            var remain = afterSplit.Single(i => i.Slot == 0);
            var moved = afterSplit.Single(i => i.Slot == 1);

            Assert.That(remain.TraceabilityLots, Is.EqualTo(new[] { unextractedDungeon }));
            Assert.That(moved.TraceabilityLots, Is.EqualTo(new[] { extractedDungeon, unextractedTown }));
        }

        [Test]
        public void HydrateAndSaveV21_PreservesV8EquipmentGemSocketAndBuybackTraceability_AndLoadsLegacyV20Safely()
        {
            LootTraceability weaponTrace = LootTraceability.CreateDungeon("raid-501", PlayerB).MarkFirstExtraction("raid-501", PlayerA);
            LootTraceability socketGemTrace = LootTraceability.CreateDungeon("raid-502", PlayerB).MarkFirstExtraction("raid-502", PlayerB);
            LootTraceability looseGemTrace = LootTraceability.CreateTown(PlayerA).MarkFirstExtraction("raid-503", PlayerA);
            LootTraceabilityLot stashLot = new(3, LootTraceability.CreateDungeon("raid-504", PlayerA).MarkFirstExtraction("raid-504", PlayerB));

            var wireData = new InventoryData
            {
                inventorySchemaVersion = 8,
                revision = 5,
                currency = 100,
                stash = new[]
                {
                    new InventoryItemData { slot = 0, lootId = IronId, amount = 3, lots = new[] { LootTraceabilityLotData.FromLot(stashLot) } },
                    new InventoryItemData
                    {
                        slot = 1,
                        lootId = SwordId,
                        amount = 1,
                        instance = new EquipmentInstanceData
                        {
                            instanceId = WeaponInstanceId,
                            traceability = LootTraceabilityData.FromTraceability(weaponTrace),
                            modifiers = new WeaponInstanceModifiersData
                            {
                                gemSocketCount = 1,
                                gems = new[]
                                {
                                    new WeaponGemData
                                    {
                                        instanceId = SocketGemInstanceId,
                                        lootId = GemId,
                                        origin = "dungeon",
                                        traceability = LootTraceabilityData.FromTraceability(socketGemTrace)
                                    }
                                }
                            }
                        }
                    },
                    new InventoryItemData
                    {
                        slot = 2,
                        lootId = GemId,
                        amount = 1,
                        instance = new EquipmentInstanceData
                        {
                            instanceId = GemInstanceId,
                            origin = "town",
                            traceability = LootTraceabilityData.FromTraceability(looseGemTrace)
                        }
                    }
                },
                loadout = Array.Empty<InventoryItemData>(),
                buyback = new BuybackData
                {
                    entries = new[]
                    {
                        new BuybackEntryData
                        {
                            entryId = "bb-1",
                            lootId = IronId,
                            amount = 3,
                            unitPrice = 9,
                            lots = new[] { LootTraceabilityLotData.FromLot(stashLot) }
                        }
                    }
                }
            };

            var snapshot = new LocalProfileSnapshot { ProfileId = Profile };
            Assert.That(ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, wireData, null, LootCatalog, null), Is.True);
            Assert.That(snapshot.InventorySchemaVersion, Is.EqualTo(8));
            Assert.That(snapshot.Stash[0].TraceabilityLots, Is.EqualTo(new[] { stashLot }));
            Assert.That(snapshot.Stash[1].Instance.Traceability, Is.EqualTo(weaponTrace));
            Assert.That(snapshot.Stash[1].Instance.TryGetGemSocket(0, out var socket) && socket.Instance.Traceability.Equals(socketGemTrace), Is.True);
            Assert.That(snapshot.Stash[2].GemInstance.Traceability, Is.EqualTo(looseGemTrace));

            var ledger = new BuybackLedger();
            ledger.Replace(wireData.buyback);
            Assert.That(ledger.Entries.Count, Is.EqualTo(1));
            Assert.That(ledger.Entries[0].TraceabilityLots, Is.EqualTo(new[] { stashLot }));

            string encoded = LocalProfileSaveCodec.Encode(snapshot);
            Assert.That(LocalProfileSaveCodec.TryDecode(encoded, Profile, LootCatalog, null, out var decoded, out var status, out string error),
                Is.True, error);
            Assert.That(status, Is.EqualTo(LocalProfilePersistenceStatus.Ready));
            Assert.That(LocalProfileSnapshot.CurrentSchemaVersion, Is.GreaterThanOrEqualTo(21));
            Assert.That(decoded.Stash[0].TraceabilityLots, Is.EqualTo(new[] { stashLot }));
            Assert.That(decoded.Stash[1].Instance.Traceability, Is.EqualTo(weaponTrace));
            Assert.That(decoded.Stash[1].Instance.TryGetGemSocket(0, out var decodedSocket) && decodedSocket.Instance.Traceability.Equals(socketGemTrace), Is.True);
            Assert.That(decoded.Stash[2].GemInstance.Traceability, Is.EqualTo(looseGemTrace));

            // Backward-compatible load of pre-v21 JSON (schemaVersion = 20, inventorySchemaVersion = 7, no traceability/lots keys)
            var legacySnapshot = new LocalProfileSnapshot { ProfileId = Profile, InventorySchemaVersion = 7 };
            legacySnapshot.Stash.Add(new StashItem(new LootId(IronId), 3, 0, origin: ItemProvenance.DungeonToken, expeditionId: "raid-504"));
            legacySnapshot.Stash.Add(new StashItem(new LootId(SwordId), 1, 1,
                new EquipmentInstance(WeaponInstanceId, new WeaponInstanceModifiers())));
            legacySnapshot.Stash.Add(new StashItem(new LootId(GemId), 1, 2,
                gemInstance: GemInstance.TryCreate(GemInstanceId, GemOrigin.Town, GemType.None, out var preV8Gem, out _) ? preV8Gem : default));
            string legacyJson = LocalProfileSaveCodec.Encode(legacySnapshot)
                .Replace($"\"schemaVersion\": {LocalProfileSnapshot.CurrentSchemaVersion}", "\"schemaVersion\": 20");
            Assert.That(LocalProfileSaveCodec.TryDecode(legacyJson, Profile, LootCatalog, null, out var legacyDecoded, out var legacyStatus, out string legacyError),
                Is.True, legacyError);
            Assert.That(legacyStatus, Is.EqualTo(LocalProfilePersistenceStatus.Ready));
            Assert.That(legacyDecoded.SchemaVersion, Is.EqualTo(LocalProfileSnapshot.CurrentSchemaVersion));
            Assert.That(legacyDecoded.Stash[0].Origin, Is.EqualTo(ItemProvenance.DungeonToken));
            Assert.That(legacyDecoded.Stash[1].Instance.HasIdentity, Is.True);
        }

        [Test]
        public void MixedStack_MissionProgressAndDeliveryBridge_CountOnlyDungeonLotsAndPreserveNonDungeonUnits()
        {
            var iron = new LootId(IronId);
            LootTraceabilityLot townLot = new(2, LootTraceability.CreateTown(PlayerA).MarkFirstExtraction("raid-001", PlayerA));
            LootTraceabilityLot raid1Lot = new(1, LootTraceability.CreateDungeon("raid-001", PlayerB).MarkFirstExtraction("raid-001", PlayerA));
            LootTraceabilityLot raid2Lot = new(1, LootTraceability.CreateDungeon("raid-002", PlayerA).MarkFirstExtraction("raid-002", PlayerA));
            LootTraceabilityLot raid2Extra = new(1, LootTraceability.CreateDungeon("raid-002", PlayerA).MarkFirstExtraction("raid-002", PlayerA));

            // Phase 1: 1 from raid-001 + 1 from raid-002 + 2 town -> CON_E_005 sees 2 across raids, CON_E_006 sees 1 best single raid
            var repository = new InMemoryLocalProfileRepository();
            Assert.That(repository.Initialize(Profile, LootCatalog), Is.True);
            var snapshot = new LocalProfileSnapshot { ProfileId = Profile, InventorySchemaVersion = 8 };
            snapshot.Loadout.Add(new StashItem(iron, 4, 0, traceabilityLots: new[] { townLot, raid1Lot, raid2Lot }));
            Assert.That(repository.TrySave(snapshot, out _), Is.True);

            var store = new LocalProfileStore(repository, Profile, lootCatalog: LootCatalog, missionCatalog: MissionCatalog);
            Assert.That(MissionCatalog.TryGet("CON_E_005", out var m5), Is.True);
            Assert.That(MissionCatalog.TryGet("CON_E_006", out var m6), Is.True);
            Assert.That(store.TryAcceptMission(m5), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAcceptMission(m6), Is.EqualTo(StashOperationResult.Success));

            var con5State = store.GetActiveMissions().First(m => m.MissionId == m5.MissionId);
            var con6State = store.GetActiveMissions().First(m => m.MissionId == m6.MissionId);
            Assert.That(con5State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(2), "CON_E_005 sums dungeon lots across raid-001 and raid-002 (required = 2).");
            Assert.That(con6State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(1), "CON_E_006 counts the best single expedition (1).");

            // Phase 2: add 1 more raid-002 unit -> CON_E_006 reaches 2 and claims only raid-002 lots
            Assert.That(store.TryImportItems(new[] { new StashItem(iron, 1, -1, traceabilityLots: new[] { raid2Extra }) }), Is.EqualTo(StashOperationResult.Success));
            con6State = store.GetActiveMissions().First(m => m.MissionId == m6.MissionId);
            Assert.That(con6State.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(2));

            Assert.That(store.TryPlanClaimDelivery(m6, out var delivery), Is.True);
            Assert.That(delivery.Count, Is.EqualTo(1));
            Assert.That(delivery[0].ExpeditionId, Is.EqualTo("raid-002"));
            Assert.That(delivery[0].Amount, Is.EqualTo(2));

            Assert.That(store.TryClaimMission(m6), Is.EqualTo(StashOperationResult.Success));
            var remaining = store.GetLoadout().Single();
            Assert.That(remaining.Amount, Is.EqualTo(3));
            Assert.That(remaining.TraceabilityLots, Is.EqualTo(new[] { townLot, raid1Lot }));
        }
    }
}
#endif
