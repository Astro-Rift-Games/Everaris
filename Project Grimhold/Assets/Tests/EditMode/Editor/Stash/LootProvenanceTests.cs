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
    /// Loot provenance (Sprint 21 FIX-104, inventory schema 7): the origin and expedition of a stackable survive hydration,
    /// the outgoing mapping keeps stacks of different provenance apart, an unknown origin is never eligible, and the local
    /// extraction commit keeps the 30-slot invariant by folding provenance splits toward the less eligible side.
    /// </summary>
    public sealed class LootProvenanceTests
    {
        private const string IronLootId = "RES_BLACK_IRON";
        private const string MissionCatalogPath = "Assets/Scriptable Objects/Missions/MissionDefinitionCatalog.asset";
        private static readonly ProfileId Profile = new("5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a");

        private static LootDefinitionCatalog LootCatalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

        private static MissionDefinitionCatalog MissionCatalog =>
            AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(MissionCatalogPath);

        // ---------------------------------------------------------------- the pure helper

        [Test]
        public void FromWire_OnlyACompleteDungeonProvenanceIsDungeon()
        {
            ItemProvenance.FromWire("dungeon", "raid-123456", out string origin, out string expedition);
            Assert.That((origin, expedition), Is.EqualTo((ItemProvenance.DungeonToken, "raid-123456")));

            ItemProvenance.FromWire(" DUNGEON ", "raid-1", out origin, out expedition);
            Assert.That(origin, Is.EqualTo(ItemProvenance.DungeonToken), "The wire token is normalized once, at the boundary.");

            foreach ((string o, string e) in new[]
                     { ("dungeon", ""), ("dungeon", null), ("town", "raid-1"), ("", "raid-1"), (null, null), ("lava", "raid-1"),
                       ("dungeon", new string('x', ItemProvenance.MaxExpeditionIdLength + 1)) })
            {
                ItemProvenance.FromWire(o, e, out origin, out expedition);
                Assert.That((origin, expedition), Is.EqualTo((ItemProvenance.TownToken, string.Empty)),
                    $"({o ?? "null"}, {e ?? "null"}) must fail closed to Town.");
            }
        }

        [Test]
        public void IsDungeon_IsExact_AndTheMissionEngineUsesTheSameHelper()
        {
            Assert.That(ItemProvenance.IsDungeon("Dungeon"), Is.True);
            Assert.That(ItemProvenance.IsDungeon("dungeon"), Is.False);
            Assert.That(ItemProvenance.IsDungeon("DUNGEON"), Is.False);
            Assert.That(ItemProvenance.IsDungeon("Town"), Is.False);
            Assert.That(ItemProvenance.IsDungeon(""), Is.False);
            Assert.That(ItemProvenance.IsDungeon(null), Is.False);
            Assert.That(MissionProgressEngine.IsDungeonOrigin("dungeon"), Is.False,
                "The engine and ProfileInventoryRules must agree: exact comparison everywhere.");
            Assert.That(MissionProgressEngine.IsDungeonOrigin(MissionProgressEngine.DungeonOriginToken), Is.True);
        }

        [Test]
        public void CanMerge_TownAndEmptyOriginMerge_DungeonMergesOnlyPerExpedition()
        {
            var iron = new LootId(IronLootId);
            Assert.That(ProfileInventoryRules.CanMerge(new StashItem(iron, 1, 0, origin: "Town"), new StashItem(iron, 1, 1, origin: "")), Is.True,
                "A hydrated Town stack and a legacy empty-origin stack are the same provenance: they must not eat two slots.");
            Assert.That(ProfileInventoryRules.CanMerge(new StashItem(iron, 1, 0, null, "raid-1", "Dungeon"), new StashItem(iron, 1, 1, null, "raid-1", "Dungeon")), Is.True);
            Assert.That(ProfileInventoryRules.CanMerge(new StashItem(iron, 1, 0, null, "raid-1", "Dungeon"), new StashItem(iron, 1, 1, null, "raid-2", "Dungeon")), Is.False);
            Assert.That(ProfileInventoryRules.CanMerge(new StashItem(iron, 1, 0, null, "raid-1", "Dungeon"), new StashItem(iron, 1, 1, origin: "Town")), Is.False);
        }

        // ---------------------------------------------------------------- hydration

        [Test]
        public void TryNormalizeItems_Schema7_MapsProvenanceOnStackablesAndFailsClosed()
        {
            var items = new[]
            {
                new InventoryItemData { slot = 0, lootId = IronLootId, amount = 2, origin = "dungeon", expeditionId = "raid-000111" },
                new InventoryItemData { slot = 1, lootId = IronLootId, amount = 3, origin = "town", expeditionId = "" },
                new InventoryItemData { slot = 2, lootId = IronLootId, amount = 4 },
                new InventoryItemData { slot = 3, lootId = IronLootId, amount = 5, origin = "dungeon" },
                new InventoryItemData { slot = 4, lootId = IronLootId, amount = 6, origin = "Dungeon", expeditionId = "raid-000222" }
            };

            Assert.That(ApplicationStashServiceBootstrapper.TryNormalizeItems(items, LootCatalog, "loadout", out var normalized, 7), Is.True);

            Assert.That(normalized.Select(i => (i.Slot, i.Origin, i.ExpeditionId)), Is.EqualTo(new[]
            {
                (0, "Dungeon", "raid-000111"), (1, "Town", ""), (2, "Town", ""), (3, "Town", ""), (4, "Dungeon", "raid-000222")
            }));
        }

        [Test]
        public void TryNormalizeItems_BelowSchema7_IgnoresProvenanceFields()
        {
            var items = new[] { new InventoryItemData { slot = 0, lootId = IronLootId, amount = 2, origin = "dungeon", expeditionId = "raid-1" } };

            Assert.That(ApplicationStashServiceBootstrapper.TryNormalizeItems(items, LootCatalog, "loadout", out var normalized, 6), Is.True);

            Assert.That(ItemProvenance.IsDungeon(normalized.Single().Origin), Is.False, "Schemas below 7 never store provenance.");
        }

        [Test]
        public void TryNormalizeItems_Schema7_EquipmentAndGemsCarryNoProvenance()
        {
            var items = new[] { new InventoryItemData { slot = 0, lootId = "rapier", amount = 1, origin = "dungeon", expeditionId = "raid-1",
                instance = new EquipmentInstanceData { instanceId = "333333333333333333333333" } } };

            Assert.That(ApplicationStashServiceBootstrapper.TryNormalizeItems(items, LootCatalog, "loadout", out var normalized, 7), Is.True);

            Assert.That(ItemProvenance.IsDungeon(normalized.Single().Origin), Is.False);
            Assert.That(normalized.Single().ExpeditionId, Is.Empty);
        }

        /// <summary>The review blocker: an online extraction used to lose the origin of every stack at hydration.</summary>
        [Test]
        public void OnlineExtraction_HydratedFromCommitResponse_KeepsCon005ClaimableAndSortsBySlot()
        {
            var (store, m5, m6) = NewStore("blocker");
            Assert.That(store.TryAcceptMission(m5), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAcceptMission(m6), Is.EqualTo(StashOperationResult.Success));

            var receipt = new ExtractionReceipt("raid-000101", Profile, 1);
            Assert.That(store.TryCommitExtraction(receipt,
                new[] { new StashItem(new LootId(IronLootId), 2, -1, null, "raid-000101", "Dungeon") },
                new PreparedEquipmentLoadout(), 0, 1, 0), Is.EqualTo(StashOperationResult.Success));
            Assert.That(Progress(store, m5), Is.EqualTo(2));

            // The commit response is not slot sorted and splits the iron by provenance.
            var authoritative = Inventory(8, new[]
            {
                new InventoryItemData { slot = 3, lootId = IronLootId, amount = 2, origin = "dungeon", expeditionId = "raid-000101" },
                new InventoryItemData { slot = 1, lootId = IronLootId, amount = 1, origin = "town", expeditionId = "" }
            });
            authoritative.lastAppliedExtractionReceipt = new ExtractionReceiptData { raidId = receipt.RaidId, resultSequence = 1 };

            Assert.That(store.TryCompleteExtractionCommit(receipt, 8, authoritative, Progression(8)), Is.EqualTo(StashOperationResult.Success));

            Assert.That(store.GetLoadout().Select(i => i.Slot), Is.EqualTo(new[] { 1, 3 }), "Hydration orders by slot.");
            Assert.That(Progress(store, m5), Is.EqualTo(2), "CON_E_005 still counts the two Dungeon units after hydration.");
            Assert.That(State(store, m5), Is.EqualTo(MissionState.PendienteDeReclamar));
            Assert.That(Progress(store, m6), Is.EqualTo(2), "CON_E_006 keeps the single expedition.");
            Assert.That(store.CanClaimMission(m5, out string reason), Is.True, reason);
            Assert.That(store.TryClaimMission(m5), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.GetLoadout().Sum(i => i.Amount), Is.EqualTo(1), "Only the two Dungeon units are consumed; the Town unit stays.");
        }

        /// <summary>E05-02: one unit extracted in raid 1, carried into raid 2, one more extracted: 2/2 for CON_E_005, not for CON_E_006.</summary>
        [Test]
        public void E05_02_UnitCarriedIntoASecondRaid_CountsForCon005ButNotForCon006()
        {
            var (store, m5, m6) = NewStore("carry");
            Assert.That(store.TryAcceptMission(m5), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAcceptMission(m6), Is.EqualTo(StashOperationResult.Success));

            var first = new ExtractionReceipt("raid-000201", Profile, 1);
            Assert.That(store.TryCommitExtraction(first,
                new[] { new StashItem(new LootId(IronLootId), 1, -1, null, "raid-000201", "Dungeon") },
                new PreparedEquipmentLoadout(), 0, 1, 0), Is.EqualTo(StashOperationResult.Success));
            var afterFirst = Inventory(8, new[] { new InventoryItemData { slot = 0, lootId = IronLootId, amount = 1, origin = "dungeon", expeditionId = "raid-000201" } });
            afterFirst.lastAppliedExtractionReceipt = new ExtractionReceiptData { raidId = first.RaidId, resultSequence = 1 };
            Assert.That(store.TryCompleteExtractionCommit(first, 8, afterFirst, Progression(8)), Is.EqualTo(StashOperationResult.Success));
            Assert.That(Progress(store, m5), Is.EqualTo(1));

            // Raid 2: the unit is carried in (Loadout is empty while admitted), one more is picked up and everything is extracted.
            Assert.That(store.ReconcileRemoteState(Inventory(9, Array.Empty<InventoryItemData>()), null, LootCatalog, null),
                Is.EqualTo(StashOperationResult.Success));
            var second = new ExtractionReceipt("raid-000202", Profile, 2);
            Assert.That(store.TryCommitExtraction(second, new[]
            {
                new StashItem(new LootId(IronLootId), 1, -1, null, "raid-000201", "Dungeon"),
                new StashItem(new LootId(IronLootId), 1, -1, null, "raid-000202", "Dungeon")
            }, new PreparedEquipmentLoadout(), 0, 1, 0), Is.EqualTo(StashOperationResult.Success));
            var afterSecond = Inventory(10, new[]
            {
                new InventoryItemData { slot = 2, lootId = IronLootId, amount = 1, origin = "dungeon", expeditionId = "raid-000202" },
                new InventoryItemData { slot = 0, lootId = IronLootId, amount = 1, origin = "dungeon", expeditionId = "raid-000201" }
            });
            afterSecond.lastAppliedExtractionReceipt = new ExtractionReceiptData { raidId = second.RaidId, resultSequence = 2 };
            Assert.That(store.TryCompleteExtractionCommit(second, 10, afterSecond, Progression(10)), Is.EqualTo(StashOperationResult.Success));

            Assert.That(Progress(store, m5), Is.EqualTo(2), "CON_E_005 counts Dungeon units of any expedition.");
            Assert.That(State(store, m5), Is.EqualTo(MissionState.PendienteDeReclamar));
            Assert.That(Progress(store, m6), Is.EqualTo(1), "CON_E_006 needs both units from the same expedition.");
            Assert.That(State(store, m6), Is.EqualTo(MissionState.Activa));
        }

        // ---------------------------------------------------------------- fail closed

        [Test]
        public void EmptyOrUnknownOrigin_IsNeverDungeonEligible_InStoredLoadout()
        {
            var (store, m5, _) = NewStore("failclosed", loadout: new[]
            {
                new StashItem(new LootId(IronLootId), 1, 0, origin: ""),
                new StashItem(new LootId(IronLootId), 1, 1, origin: "dungeon"),
                new StashItem(new LootId(IronLootId), 1, 2, origin: "Pueblo"),
                new StashItem(new LootId(IronLootId), 1, 3, null, "raid-1", "")
            });

            Assert.That(store.TryAcceptMission(m5), Is.EqualTo(StashOperationResult.Success));

            Assert.That(Progress(store, m5), Is.EqualTo(0));
            Assert.That(store.CanClaimMission(m5, out _), Is.False);
        }

        [Test]
        public void TryCommitExtraction_EmptyOrigin_IsStoredAsTown_NeverAsDungeon()
        {
            var (store, m5, m6) = NewStore("commit-failclosed");
            store.TryAcceptMission(m5);
            store.TryAcceptMission(m6);

            Assert.That(store.TryCommitExtraction(new ExtractionReceipt("raid-000301", Profile, 1),
                new[] { new StashItem(new LootId(IronLootId), 2, -1, null, "raid-000301", "") },
                new PreparedEquipmentLoadout(), 0, 1, 0), Is.EqualTo(StashOperationResult.Success));

            var stored = store.GetLoadout().Single();
            Assert.That(stored.Origin, Is.EqualTo(ItemProvenance.TownToken));
            Assert.That(stored.ExpeditionId, Is.Empty);
            Assert.That(Progress(store, m5), Is.EqualTo(0));
            Assert.That(Progress(store, m6), Is.EqualTo(0));
        }

        // ---------------------------------------------------------------- outgoing mapping

        [Test]
        public void MapItemsToDto_Schema7_KeepsStacksOfDifferentProvenanceApart_AndEmitsProvenanceOnStackablesOnly()
        {
            var iron = new LootId(IronLootId);
            var items = new List<StashItem>
            {
                new(iron, 2, -1, null, "", "Town"),
                new(iron, 1, -1, null, "raid-000401", "Dungeon"),
                new(iron, 3, -1, null, "", "Town"),
                new(iron, 4, -1, null, "raid-000401", "Dungeon"),
                new(iron, 1, -1, null, "raid-000402", "Dungeon"),
                new(new LootId("rapier"), 1, -1, new EquipmentInstance(null, default(WeaponInstanceModifiers)), "raid-000402", "Dungeon")
            };

            InventoryItemData[] dto = RemoteInventoryService.MapItemsToDto(items, includeProvenance: true, currentRaidId: "raid-000402");

            Assert.That(dto.Select(d => (d.lootId, d.amount, d.origin, d.expeditionId)), Is.EqualTo(new[]
            {
                (IronLootId, 5, "town", ""),
                (IronLootId, 5, "dungeon", "raid-000401"),
                (IronLootId, 1, "dungeon", ""),
                ("rapier", 1, (string)null, (string)null)
            }), "Town merges with empty origin; the raid being published is stamped by the server, so it carries no expedition id.");
        }

        [Test]
        public void MapItemsToDto_BelowSchema7_KeepsTheLegacyAggregateShape()
        {
            var iron = new LootId(IronLootId);
            var items = new List<StashItem> { new(iron, 2, -1, null, "", "Town"), new(iron, 1, -1, null, "raid-1", "Dungeon") };

            InventoryItemData[] dto = RemoteInventoryService.MapItemsToDto(items);

            Assert.That(dto.Single().amount, Is.EqualTo(3));
            Assert.That(dto.Single().origin, Is.Null);
            Assert.That(dto.Single().expeditionId, Is.Null);
        }

        [Test]
        public void PublishedResultJson_CarriesProvenanceOnStackablesOnly()
        {
            var iron = new LootId(IronLootId);
            var items = new List<StashItem>
            {
                new(iron, 2, -1, null, "", "Town"),
                new(iron, 1, -1, null, "raid-000401", "Dungeon"),
                new(iron, 1, -1, null, "raid-000402", "Dungeon"),
                new(new LootId("rapier"), 1, -1, new EquipmentInstance(null, default(WeaponInstanceModifiers)))
            };
            var request = new PublishExtractionResultRequest
            {
                raidId = "raid-000402", resultId = "raid-000402:x:1", resultSequence = 1, targetCharacterId = "x",
                items = RemoteInventoryService.MapItemsToDto(items, includeProvenance: true, currentRaidId: "raid-000402"),
                preparedEquipment = new PreparedEquipmentData(), issuedAt = "2026-12-08T00:00:00.000Z", hostSignature = string.Empty
            };

            var json = Newtonsoft.Json.Linq.JObject.Parse(InventoryRequestJson.Encode(request));
            var published = json["items"].Children<Newtonsoft.Json.Linq.JObject>().ToArray();

            Assert.That(published.Select(p => ((string)p["lootId"], (string)p["origin"], (string)p["expeditionId"])), Is.EqualTo(new[]
            {
                (IronLootId, "town", (string)null),
                (IronLootId, "dungeon", "raid-000401"),
                (IronLootId, "dungeon", (string)null),
                ("rapier", (string)null, (string)null)
            }), "Units acquired in this raid carry no expedition; equipment carries no provenance at all.");
        }

        [Test]
        public void CommitBodies_StayLootIdAndAmountOnly_TheServerTakesProvenanceFromTheAuthoritativeResult()
        {
            var unified = new CommitExtractionUnifiedRequest
            {
                raidId = "raid-000402", resultSequence = 1,
                items = new[] { new InventoryItemData { lootId = IronLootId, amount = 2, origin = "dungeon", expeditionId = "raid-000402" } },
                preparedEquipment = new PreparedEquipmentData(), progression = new ExtractionProgressionData()
            };

            string body = InventoryRequestJson.Encode(unified);

            Assert.That(body, Does.Not.Contain("origin"));
            Assert.That(body, Does.Not.Contain("expeditionId"));
        }

        /// <summary>The re-stamp seam end to end: resolver, payload builder, local commit and published wire.</summary>
        [Test]
        public void CarriedDungeonUnit_SurvivesTheWholeExtractionChain_WithoutBeingRestampedWithTheCurrentExpedition()
        {
            var iron = new LootId(IronLootId);
            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId self), Is.True);
            Assert.That(RaidLootOrigin.TryCreatePlayer(self, out RaidLootOrigin own), Is.True);
            var origins = new[] { new RaidLootOriginEntry(iron, RaidLootOrigin.Dungeon, 1), new RaidLootOriginEntry(iron, own, 1) };
            var admitted = new[] { new AdmittedProvenanceEntry(iron, "Dungeon", "raid-000201", 1) };
            Assert.That(LootCatalog.TryGetIndex(iron, out int index), Is.True);
            var stacks = ExtractionProvenanceResolver.ResolveAggregates(LootCatalog, new[] { index }, new[] { 2 }, origins, self, admitted, "raid-000202");
            Assert.That(ExtractionPayloadBuilder.TryBuildItems(LootCatalog, new[] { index }, new[] { 2 }, new int[0], new int[0],
                out List<StashItem> items, expeditionId: "raid-000202", aggregateProvenance: stacks), Is.True);

            var (store, m5, m6) = NewStore("chain");
            store.TryAcceptMission(m5);
            store.TryAcceptMission(m6);
            Assert.That(store.TryCommitExtraction(new ExtractionReceipt("raid-000202", Profile, 2), items,
                new PreparedEquipmentLoadout(), 0, 1, 0), Is.EqualTo(StashOperationResult.Success));

            Assert.That(store.GetLoadout().Select(i => (i.Origin, i.ExpeditionId, i.Amount)),
                Is.EquivalentTo(new[] { ("Dungeon", "raid-000201", 1), ("Dungeon", "raid-000202", 1) }),
                "The carried unit keeps its admitted expedition; the unit acquired in this raid takes the current one.");
            Assert.That(Progress(store, m5), Is.EqualTo(2), "CON_E_005 counts both.");
            Assert.That(Progress(store, m6), Is.EqualTo(1), "CON_E_006 does not: they are different expeditions.");

            InventoryItemData[] wire = RemoteInventoryService.MapItemsToDto(items, includeProvenance: true, currentRaidId: "raid-000202");
            Assert.That(wire.Select(w => (w.origin, w.expeditionId)), Is.EquivalentTo(new[] { ("dungeon", "raid-000201"), ("dungeon", "") }));
        }

        // ---------------------------------------------------------------- T7: gems, protocol gate, fold tie-break

        /// <summary>The backend rejects any gem or equipment result item that carries provenance (INVALID_INVENTORY, terminal).</summary>
        [Test]
        public void Gems_NeverCarryProvenance_CarriedOrLooted_WhileIronDoes()
        {
            var gem = new LootId("GEM_FIRE_FRAGMENT");
            var iron = new LootId(IronLootId);
            Assert.That(LootCatalog.TryGet(gem.Value, out LootDefinition gemDefinition), Is.True);
            Assert.That(gemDefinition.GemDefinition, Is.Not.Null, "The fixture needs a real gem.");
            Assert.That(LootCatalog.TryGetIndex(gem, out int gemIndex), Is.True);
            Assert.That(LootCatalog.TryGetIndex(iron, out int ironIndex), Is.True);
            var stacks = new[]
            {
                // One gem carried in from Town and one looted in the raid; iron the same.
                new[] { new ProvenanceStack("Town", "", 1), new ProvenanceStack("Dungeon", "raid-000900", 1) },
                new[] { new ProvenanceStack("Town", "", 2), new ProvenanceStack("Dungeon", "raid-000900", 1) }
            };

            Assert.That(ExtractionPayloadBuilder.TryBuildItems(LootCatalog, new[] { gemIndex, ironIndex }, new[] { 2, 3 },
                new int[0], new int[0], out List<StashItem> items, expeditionId: "raid-000900", aggregateProvenance: stacks), Is.True);

            Assert.That(items.Where(i => i.LootId == gem).Select(i => (i.Amount, i.Origin, i.ExpeditionId)),
                Is.EqualTo(new[] { (2, string.Empty, string.Empty) }), "A gem is one stack without provenance.");
            Assert.That(items.Count(i => i.LootId == iron), Is.EqualTo(2));

            InventoryItemData[] dto = RemoteInventoryService.MapItemsToDto(items, includeProvenance: true, currentRaidId: "raid-000900");
            Assert.That(dto.Where(d => d.lootId == gem.Value).Select(d => (d.amount, d.origin, d.expeditionId)),
                Is.EqualTo(new[] { (2, (string)null, (string)null) }));
            Assert.That(dto.Where(d => d.lootId == IronLootId).Select(d => (d.amount, d.origin, d.expeditionId)),
                Is.EqualTo(new[] { (2, "town", ""), (1, "dungeon", "") }));

            var request = new PublishExtractionResultRequest
            {
                raidId = "raid-000900", resultId = "raid-000900:x:1", resultSequence = 1, targetCharacterId = "x",
                items = dto, preparedEquipment = new PreparedEquipmentData(), issuedAt = "2026-12-08T00:00:00.000Z", hostSignature = string.Empty
            };
            var published = Newtonsoft.Json.Linq.JObject.Parse(InventoryRequestJson.Encode(request))["items"]
                .Children<Newtonsoft.Json.Linq.JObject>().ToArray();
            var gemJson = published.Single(p => (string)p["lootId"] == gem.Value);
            Assert.That(gemJson.ContainsKey("origin"), Is.False);
            Assert.That(gemJson.ContainsKey("expeditionId"), Is.False);
            Assert.That(published.Where(p => (string)p["lootId"] == IronLootId).All(p => p.ContainsKey("origin")), Is.True);
        }

        [Test]
        public void ResultItems_EmitProvenanceWheneverTheClientSpeaksProtocol7_NotDependingOnTheHostsOwnSchema()
        {
            Assert.That(int.Parse(InventoryProtocol.Version), Is.GreaterThanOrEqualTo(ItemProvenance.SchemaVersion));
            var items = new List<StashItem> { new(new LootId(IronLootId), 1, -1, null, "raid-000401", "Dungeon") };

            InventoryItemData[] dto = RemoteInventoryService.MapResultItems(items, "raid-000402");

            Assert.That(dto.Single().origin, Is.EqualTo("dungeon"));
            Assert.That(dto.Single().expeditionId, Is.EqualTo("raid-000401"));
        }
        // ---- the Unity fold mirrors the backend fold exactly (InventoryEntries.receiveItem foldSplit, reconcileResultProvenance emission order)
        // Vectors copied from backend/tests/inventory.provenance.test.js. Order: the first stack of every lootId (and every equipment unit)
        // in publication order, then the further stacks of each lootId in the same order; each takes the lowest free slot; a split that
        // finds no slot folds into the Town stack of its lootId, otherwise the smallest stack (lowest slot on a tie) becomes Town and receives it.

        private const string Raid = "raid-000700";
        private const string Old = "raid-000100";

        private static List<StashItem> Stack(string lootId, int amount, string origin, string expedition) =>
            new() { new StashItem(new LootId(lootId), amount, -1, null, expedition, origin) };

        [Test]
        public void Fold_VerifierScenario_FullLoadout_TownAndOldDungeonAndRaidDungeon_EndsLikeTheBackend()
        {
            var items = new List<StashItem>
            {
                new(new LootId(IronLootId), 1, -1, null, "", "Town"),
                new(new LootId(IronLootId), 2, -1, null, Old, "Dungeon"),
                new(new LootId(IronLootId), 10, -1, null, Raid, "Dungeon")
            };
            items.AddRange(FillerUnits(28));

            Assert.That(ProfileInventoryRules.TryFoldProvenanceSplits(items, 30, out List<StashItem> folded, Raid), Is.True);

            Assert.That(folded.Count, Is.EqualTo(30));
            Assert.That(folded[0].LootId.Value, Is.EqualTo(IronLootId));
            Assert.That((folded[0].Amount, folded[0].Origin, folded[0].ExpeditionId), Is.EqualTo((11, "Town", "")),
                "The raid units found no slot and folded into the Town stack.");
            Assert.That((folded[29].LootId.Value, folded[29].Amount, folded[29].Origin, folded[29].ExpeditionId), Is.EqualTo((IronLootId, 2, "Dungeon", Old)),
                "The old Dungeon split took the one free slot: further stacks are placed after every first stack.");
            Assert.That(folded.Sum(i => i.Amount), Is.EqualTo(13 + 28));
        }

        [Test]
        public void Fold_BackendVector_SixteenSplitLootIds_CarriedStackBecomesTown_AndNothingIsLost()
        {
            var items = new List<StashItem>();
            for (int i = 0; i < 30; i++)
            {
                if (i < 16) items.AddRange(Stack($"item_{i}", 1, "Dungeon", Old));
                items.AddRange(Stack($"item_{i}", 1, "Dungeon", Raid));
            }

            Assert.That(ProfileInventoryRules.TryFoldProvenanceSplits(items, 30, out List<StashItem> folded, Raid), Is.True);

            Assert.That(folded.Count, Is.EqualTo(30));
            Assert.That(folded.Sum(i => i.Amount), Is.EqualTo(46));
            for (int i = 0; i < 16; i++)
                Assert.That((folded[i].LootId.Value, folded[i].Amount, folded[i].Origin, folded[i].ExpeditionId), Is.EqualTo(($"item_{i}", 2, "Town", "")),
                    "No Town stack existed: the carried stack is relabeled Town and receives the acquired units.");
            for (int i = 16; i < 30; i++)
                Assert.That((folded[i].Amount, folded[i].Origin, folded[i].ExpeditionId), Is.EqualTo((1, "Dungeon", Raid)));
        }

        [Test]
        public void Fold_BackendVector_ThirtyTownStacksAndThirtySplits_AllFoldIntoTheTownStacks()
        {
            var items = new List<StashItem>();
            for (int i = 0; i < 30; i++)
            {
                items.AddRange(Stack($"item_{i}", 1, "Town", ""));
                items.AddRange(Stack($"item_{i}", 1, "Dungeon", Raid));
            }

            Assert.That(ProfileInventoryRules.TryFoldProvenanceSplits(items, 30, out List<StashItem> folded, Raid), Is.True);

            Assert.That(folded.Count, Is.EqualTo(30));
            Assert.That(folded.All(i => i.Origin == "Town" && i.Amount == 2), Is.True);
        }

        [Test]
        public void Fold_ThirtyOneDistinctLootIds_IsAGenuineOverflow()
        {
            var items = new List<StashItem>();
            for (int i = 0; i < 31; i++) items.AddRange(Stack($"item_{i}", 1, "Dungeon", Raid));

            Assert.That(ProfileInventoryRules.TryFoldProvenanceSplits(items, 30, out _, Raid), Is.False);
        }

        [Test]
        public void Fold_WithoutATownStack_TheSmallestSiblingBecomesTown_LowestSlotOnATie()
        {
            // 28 fillers + A take 29 slots, B takes the last free one, and the raid units find no slot.
            var tie = new List<StashItem>(FillerUnits(28));
            tie.AddRange(Stack("item_x", 1, "Dungeon", Old));
            tie.AddRange(Stack("item_x", 1, "Dungeon", "raid-000101"));
            tie.AddRange(Stack("item_x", 3, "Dungeon", Raid));

            Assert.That(ProfileInventoryRules.TryFoldProvenanceSplits(tie, 30, out List<StashItem> folded, Raid), Is.True);

            Assert.That((folded[28].Amount, folded[28].Origin, folded[28].ExpeditionId), Is.EqualTo((4, "Town", "")), "Equal size: the lowest slot (A) receives the units.");
            Assert.That((folded[29].Amount, folded[29].Origin, folded[29].ExpeditionId), Is.EqualTo((1, "Dungeon", "raid-000101")));

            var smaller = new List<StashItem>(FillerUnits(28));
            smaller.AddRange(Stack("item_x", 2, "Dungeon", Old));
            smaller.AddRange(Stack("item_x", 1, "Dungeon", "raid-000101"));
            smaller.AddRange(Stack("item_x", 3, "Dungeon", Raid));

            Assert.That(ProfileInventoryRules.TryFoldProvenanceSplits(smaller, 30, out folded, Raid), Is.True);

            Assert.That((folded[28].Amount, folded[28].Origin), Is.EqualTo((2, "Dungeon")));
            Assert.That((folded[29].Amount, folded[29].Origin, folded[29].ExpeditionId), Is.EqualTo((4, "Town", "")), "The smaller sibling (B) receives the units.");
        }

        [Test]
        public void TryCommitExtraction_VerifierScenario_LeavesTheSameLoadoutAsTheBackend()
        {
            var (store, m5, m6) = NewStore("verifier");
            store.TryAcceptMission(m5);
            store.TryAcceptMission(m6);
            var items = new List<StashItem>
            {
                new(new LootId(IronLootId), 1, -1, null, "", "Town"),
                new(new LootId(IronLootId), 2, -1, null, Old, "Dungeon"),
                new(new LootId(IronLootId), 10, -1, null, Raid, "Dungeon")
            };
            items.AddRange(FillerUnits(28));

            Assert.That(store.TryCommitExtraction(new ExtractionReceipt(Raid, Profile, 1), items, new PreparedEquipmentLoadout(), 0, 1, 0),
                Is.EqualTo(StashOperationResult.Success));

            var iron = store.GetLoadout().Where(i => i.LootId.Value == IronLootId).Select(i => (i.Slot, i.Amount, i.Origin, i.ExpeditionId)).ToArray();
            Assert.That(iron, Is.EqualTo(new[] { (0, 11, "Town", ""), (29, 2, "Dungeon", Old) }));
            Assert.That(Progress(store, m6), Is.EqualTo(2), "CON_E_006 needs two units of one expedition: only the old stack of 2 qualifies.");
            Assert.That(State(store, m6), Is.EqualTo(MissionState.PendienteDeReclamar));
        }

        // ---------------------------------------------------------------- live Raid counters

        [Test]
        public void RaidLiveCounters_Con005CountsAnyExpedition_Con006CountsTheBestSingleExpedition()
        {
            var (store, m5, m6) = NewStore("live");
            store.TryAcceptMission(m5);
            store.TryAcceptMission(m6);

            Assert.That(store.TrySyncRaidResourcePossession(IronLootId, 2, 1), Is.EqualTo(StashOperationResult.Success));
            Assert.That((Progress(store, m5), Progress(store, m6)), Is.EqualTo((2, 1)));
            Assert.That(State(store, m5), Is.EqualTo(MissionState.Activa), "A live counter never completes a contract before extraction.");

            Assert.That(store.TrySyncRaidResourcePossession(IronLootId, 0, 0), Is.EqualTo(StashOperationResult.Success));
            Assert.That((Progress(store, m5), Progress(store, m6)), Is.EqualTo((0, 0)));

            Assert.That(store.TrySyncRaidResourcePossession(IronLootId, 2), Is.EqualTo(StashOperationResult.Success));
            Assert.That((Progress(store, m5), Progress(store, m6)), Is.EqualTo((2, 2)),
                "Without a separate same-expedition value both contracts see the same Dungeon units, as before.");
        }

        // ---------------------------------------------------------------- local commit capacity

        [Test]
        public void TryCommitExtraction_ProvenanceSplitWithoutFreeSlot_FoldsIntoTheTownStack_NeverLosesUnits()
        {
            var (store, m5, _) = NewStore("fold");
            store.TryAcceptMission(m5);
            var iron = new LootId(IronLootId);
            var items = FillerUnits(29);
            items.Add(new StashItem(iron, 2, -1, null, "", "Town"));
            items.Add(new StashItem(iron, 1, -1, null, "raid-000501", "Dungeon"));
            Assert.That(items.Count, Is.EqualTo(LocalProfileSnapshot.MaxLoadoutSlots + 1));

            StashOperationResult result = store.TryCommitExtraction(new ExtractionReceipt("raid-000501", Profile, 1),
                items, new PreparedEquipmentLoadout(), 0, 1, 0);

            Assert.That(result, Is.EqualTo(StashOperationResult.Success), "A provenance split never rejects the receipt.");
            var loadout = store.GetLoadout();
            Assert.That(loadout.Count, Is.EqualTo(LocalProfileSnapshot.MaxLoadoutSlots));
            StashItem ironStack = loadout.Single(i => i.LootId == iron);
            Assert.That((ironStack.Amount, ironStack.Origin, ironStack.ExpeditionId), Is.EqualTo((3, "Town", "")),
                "The folded units take the Town provenance: a fold never upgrades eligibility.");
            Assert.That(Progress(store, m5), Is.EqualTo(0));
        }

        [Test]
        public void TryCommitExtraction_TwoDungeonStacksAndNoTownStack_FoldIntoOneNonEligibleStack()
        {
            var (store, _, _) = NewStore("fold-dungeon");
            var iron = new LootId(IronLootId);
            var items = FillerUnits(29);
            items.Add(new StashItem(iron, 1, -1, null, "raid-000601", "Dungeon"));
            items.Add(new StashItem(iron, 4, -1, null, "raid-000602", "Dungeon"));

            Assert.That(store.TryCommitExtraction(new ExtractionReceipt("raid-000602", Profile, 1),
                items, new PreparedEquipmentLoadout(), 0, 1, 0), Is.EqualTo(StashOperationResult.Success));

            StashItem ironStack = store.GetLoadout().Single(i => i.LootId == iron);
            Assert.That((ironStack.Amount, ironStack.Origin), Is.EqualTo((5, "Town")),
                "With no Town stack to fold into, the units lose eligibility instead of borrowing another expedition.");
        }

        [Test]
        public void TryCommitExtraction_GenuineOverflow_StillFails()
        {
            var (store, _, _) = NewStore("overflow");
            var items = FillerUnits(LocalProfileSnapshot.MaxLoadoutSlots + 1);

            Assert.That(store.TryCommitExtraction(new ExtractionReceipt("raid-000701", Profile, 1),
                items, new PreparedEquipmentLoadout(), 0, 1, 0), Is.EqualTo(StashOperationResult.PersistenceFailed));
            Assert.That(store.GetLoadout(), Is.Empty);
        }

        // ---------------------------------------------------------------- helpers

        private static List<StashItem> FillerUnits(int count)
        {
            var units = new List<StashItem>(count);
            for (int i = 0; i < count; i++)
                units.Add(new StashItem(new LootId("rapier"), 1, -1, new EquipmentInstance(null, default(WeaponInstanceModifiers))));
            return units;
        }

        private static (LocalProfileStore store, MissionDefinition m5, MissionDefinition m6) NewStore(string name, IEnumerable<StashItem> loadout = null)
        {
            var repository = new InMemoryLocalProfileRepository();
            Assert.That(repository.Initialize(Profile, LootCatalog), Is.True);
            var snapshot = new LocalProfileSnapshot { ProfileId = Profile, InventorySchemaVersion = 7 };
            if (loadout != null) snapshot.Loadout.AddRange(loadout);
            Assert.That(repository.TrySave(snapshot, out _), Is.True, name);
            var store = new LocalProfileStore(repository, Profile, lootCatalog: LootCatalog, missionCatalog: MissionCatalog);
            Assert.That(MissionCatalog.TryGet("CON_E_005", out var m5), Is.True);
            Assert.That(MissionCatalog.TryGet("CON_E_006", out var m6), Is.True);
            return (store, m5, m6);
        }

        private static InventoryData Inventory(int revision, InventoryItemData[] loadout) => new()
        {
            inventorySchemaVersion = 7, revision = revision, currency = 10,
            stash = Array.Empty<InventoryItemData>(), loadout = loadout
        };

        private static ProgressionData Progression(int revision) => new()
        {
            revision = revision, level = 2, experience = 17, lastAppliedProgressionResultSequence = 1,
            characterAttributes = new CharacterAttributesData { vitality = 10, resistance = 10, strength = 10, dexterity = 10, intelligence = 10, luck = 10 }
        };

        private static int Progress(LocalProfileStore store, MissionDefinition mission)
        {
            var state = store.GetActiveMissions().First(m => m.MissionId == mission.MissionId);
            return state.ObjectiveProgress.TryGetValue(0, out var progress) ? progress.CurrentAmount : 0;
        }

        private static MissionState State(LocalProfileStore store, MissionDefinition mission) =>
            store.GetActiveMissions().First(m => m.MissionId == mission.MissionId).State;
    }
}
#endif
