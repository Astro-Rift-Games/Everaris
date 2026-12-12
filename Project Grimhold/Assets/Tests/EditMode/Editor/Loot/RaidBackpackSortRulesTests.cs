#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// US-95 T11: pure Raid backpack sort rules (shared Town <see cref="StashDisplayOrder"/> order, holes compacted to 0..n-1,
    /// no merging of duplicate stacks, unit records &amp; Raid origins preserved in lockstep) and revision fields on
    /// <see cref="RaidGemSocketRequest"/> and <see cref="SocketAltarRitualRequest"/>.
    /// </summary>
    public sealed class RaidBackpackSortRulesTests
    {
        private readonly List<Object> _owned = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _owned.Count - 1; i >= 0; i--)
                if (_owned[i] != null) Object.DestroyImmediate(_owned[i]);
            _owned.Clear();
        }

        [Test]
        public void TrySort_MatchesStashDisplayOrder_CompactsHoles_PreservesDuplicatesOriginsAndUnitRecords()
        {
            LootDefinitionCatalog catalog = BuildCatalog(out int boneIdx, out int swordIdx, out int helmetIdx,
                out int shieldIdx, out int necklaceIdx, out int unknownIdx);

            var slots = new LootInventorySlot[LootInventoryRules.PhysicalSlotCount];
            var records = new EquipmentUnitNetworkData[LootInventoryRules.PhysicalSlotCount];

            // Deliberately unsorted with interior holes, duplicate stacks of different origins, and enhanced gear.
            Assert.That(RaidParticipantId.TryCreate(3, out RaidParticipantId p3), Is.True);
            Assert.That(RaidLootOrigin.TryCreatePlayer(p3, out RaidLootOrigin p3Origin), Is.True);

            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Necklace, EmptySockets(GemSocketPieceKind.Necklace), 0,
                new EquipmentImbue(ImbueElement.Fire), catalog, out EquipmentUnitNetworkData necklaceRecord, out string err), Is.True, err);
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Helmet, EmptySockets(GemSocketPieceKind.Helmet), 2,
                default, catalog, out EquipmentUnitNetworkData helmetRecord, out err), Is.True, err);

            Assert.That(LootInventorySlot.TryCreate(unknownIdx, 2, RaidLootOrigin.Dungeon, out slots[0]), Is.True);
            Assert.That(LootInventorySlot.TryCreate(necklaceIdx, 1, p3Origin, out slots[2]), Is.True);
            records[2] = necklaceRecord;
            Assert.That(LootInventorySlot.TryCreate(boneIdx, 4, p3Origin, out slots[5]), Is.True);
            Assert.That(LootInventorySlot.TryCreate(shieldIdx, 1, RaidLootOrigin.Dungeon, out slots[7]), Is.True);
            Assert.That(LootInventorySlot.TryCreate(boneIdx, 7, RaidLootOrigin.Dungeon, out slots[10]), Is.True);
            Assert.That(LootInventorySlot.TryCreate(helmetIdx, 1, RaidLootOrigin.Dungeon, out slots[14]), Is.True);
            records[14] = helmetRecord;
            Assert.That(LootInventorySlot.TryCreate(swordIdx, 1, RaidLootOrigin.Dungeon, out slots[20]), Is.True);

            LootTransferFailureReason failure = LootInventoryRules.TrySort(slots, records, catalog, out bool changed);

            Assert.That(failure, Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(changed, Is.True);

            // Expected StashDisplayOrder sequence:
            // Resource (bone@5 qty=4 p3Origin, then bone@10 qty=7 Dungeon — tie-broken by original slot, NEVER merged),
            // Weapon (sword), Helmet (with helmetRecord), Shield, Necklace (after Shield, with necklaceRecord), Unknown last.
            Assert.That(slots[0].CatalogIndex, Is.EqualTo(boneIdx));
            Assert.That(slots[0].Quantity, Is.EqualTo(4));
            Assert.That(slots[0].Origin, Is.EqualTo(p3Origin));
            Assert.That(records[0].IsEmpty, Is.True);

            Assert.That(slots[1].CatalogIndex, Is.EqualTo(boneIdx));
            Assert.That(slots[1].Quantity, Is.EqualTo(7));
            Assert.That(slots[1].Origin, Is.EqualTo(RaidLootOrigin.Dungeon));

            Assert.That(slots[2].CatalogIndex, Is.EqualTo(swordIdx));
            Assert.That(slots[3].CatalogIndex, Is.EqualTo(helmetIdx));
            Assert.That(records[3], Is.EqualTo(helmetRecord), "unit record must follow its piece");

            Assert.That(slots[4].CatalogIndex, Is.EqualTo(shieldIdx));
            Assert.That(slots[5].CatalogIndex, Is.EqualTo(necklaceIdx));
            Assert.That(slots[5].Origin, Is.EqualTo(p3Origin));
            Assert.That(records[5], Is.EqualTo(necklaceRecord), "necklace imbue record must follow the necklace");

            Assert.That(slots[6].CatalogIndex, Is.EqualTo(unknownIdx));
            for (int i = 7; i < LootInventoryRules.PhysicalSlotCount; i++)
            {
                Assert.That(slots[i].IsEmpty, Is.True, $"trailing slot {i} must be cleared");
                Assert.That(records[i].IsEmpty, Is.True, $"trailing record {i} must be cleared");
            }
        }

        [Test]
        public void TrySort_MatchesStashDisplayOrder_CaseInsensitiveNameAndLootIdTieBreakers()
        {
            var definitions = new List<LootDefinition>
            {
                Define("w_beta", "espada zeta", LootCategory.Weapon),
                Define("w_alpha", "Espada Alfa", LootCategory.Weapon),
                Define("w_same_b", "Daga", LootCategory.Weapon),
                Define("w_same_a", "Daga", LootCategory.Weapon)
            };
            LootDefinitionCatalog catalog = Catalog(definitions);

            var ids = new[] { "w_beta", "w_alpha", "w_same_b", "w_same_a" };
            var slots = new LootInventorySlot[LootInventoryRules.PhysicalSlotCount];
            var records = new EquipmentUnitNetworkData[LootInventoryRules.PhysicalSlotCount];
            for (int i = 0; i < ids.Length; i++)
            {
                Assert.That(catalog.TryGetIndex(new LootId(ids[i]), out int idx), Is.True);
                Assert.That(LootInventorySlot.TryCreate(idx, 1, RaidLootOrigin.Dungeon, out slots[i]), Is.True);
            }

            Assert.That(LootInventoryRules.TrySort(slots, records, catalog, out bool changed),
                Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(changed, Is.True);

            var stashItems = new List<StashItem>
            {
                new(new LootId("w_beta"), 1, 0),
                new(new LootId("w_alpha"), 1, 1),
                new(new LootId("w_same_b"), 1, 2),
                new(new LootId("w_same_a"), 1, 3)
            };
            List<StashItem> expected = StashDisplayOrder.SortedCopy(stashItems, catalog);

            for (int i = 0; i < 4; i++)
            {
                Assert.That(catalog.TryGetByIndex(slots[i].CatalogIndex, out LootDefinition def), Is.True);
                Assert.That(def.LootId, Is.EqualTo(expected[i].LootId));
            }
        }

        [Test]
        public void TrySort_WhenAlreadySortedAndCompact_ReturnsNoneWithChangedFalse()
        {
            LootDefinitionCatalog catalog = BuildCatalog(out int boneIdx, out int swordIdx, out _, out _, out _, out _);
            var slots = new LootInventorySlot[LootInventoryRules.PhysicalSlotCount];
            var records = new EquipmentUnitNetworkData[LootInventoryRules.PhysicalSlotCount];
            Assert.That(LootInventorySlot.TryCreate(boneIdx, 3, RaidLootOrigin.Dungeon, out slots[0]), Is.True);
            Assert.That(LootInventorySlot.TryCreate(swordIdx, 1, RaidLootOrigin.Dungeon, out slots[1]), Is.True);

            Assert.That(LootInventoryRules.TrySort(slots, records, catalog, out bool changed),
                Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(changed, Is.False);
        }

        [Test]
        public void TrySort_WhenEmpty_ReturnsNoneWithChangedFalse()
        {
            LootDefinitionCatalog catalog = BuildCatalog(out _, out _, out _, out _, out _, out _);
            var slots = new LootInventorySlot[LootInventoryRules.PhysicalSlotCount];
            var records = new EquipmentUnitNetworkData[LootInventoryRules.PhysicalSlotCount];

            Assert.That(LootInventoryRules.TrySort(slots, records, catalog, out bool changed),
                Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(changed, Is.False);
        }

        [Test]
        public void TrySort_WhenASlotIsCorrupt_RejectsWithoutMutatingSpans()
        {
            LootDefinitionCatalog catalog = BuildCatalog(out int boneIdx, out _, out _, out _, out _, out _);
            var slots = new LootInventorySlot[LootInventoryRules.PhysicalSlotCount];
            var records = new EquipmentUnitNetworkData[LootInventoryRules.PhysicalSlotCount];
            Assert.That(LootInventorySlot.TryCreate(boneIdx, 2, RaidLootOrigin.Dungeon, out slots[4]), Is.True);
            // Non-zero catalogIndex with quantity 0 is an invalid/corrupt slot.
            object boxed = default(LootInventorySlot);
            typeof(LootInventorySlot).GetField("_catalogIndexAndOriginSlot", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(boxed, (boneIdx + 1) << 5);
            slots[2] = (LootInventorySlot)boxed;
            Assert.That(slots[2].IsEmpty, Is.False);
            Assert.That(slots[2].IsValid, Is.False);
            var snapshot = (LootInventorySlot[])slots.Clone();

            LootTransferFailureReason failure = LootInventoryRules.TrySort(slots, records, catalog, out bool changed);

            Assert.That(failure, Is.EqualTo(LootTransferFailureReason.ContainerUnavailable));
            Assert.That(changed, Is.False);
            Assert.That(slots, Is.EqualTo(snapshot));
        }

        [Test]
        public void Requests_CarryExpectedInventoryRevision()
        {
            var gemReq = new RaidGemSocketRequest(1, 2, 0, 1, default, expectedInventoryRevision: 7);
            Assert.That(gemReq.ExpectedInventoryRevision, Is.EqualTo(7));

            Assert.That(SocketAltarRitualRequest.TryCreate(false, 3, (int)SocketAltarPaymentKind.Materials, -1,
                out SocketAltarRitualRequest altarReq, expectedInventoryRevision: 11), Is.True);
            Assert.That(altarReq.ExpectedInventoryRevision, Is.EqualTo(11));
        }

        private LootDefinitionCatalog BuildCatalog(out int boneIdx, out int swordIdx, out int helmetIdx,
            out int shieldIdx, out int necklaceIdx, out int unknownIdx)
        {
            var list = new List<LootDefinition>
            {
                Define("bone", "Hueso", LootCategory.Resource),
                Define("sword", "Espada", LootCategory.Weapon),
                Define("helmet", "Casco", LootCategory.Helmet),
                Define("shield", "Escudo", LootCategory.Shield),
                Define("necklace", "Collar", LootCategory.Necklace),
                Define("mystery", "Misterio", (LootCategory)999)
            };
            LootDefinitionCatalog catalog = Catalog(list);
            Assert.That(catalog.TryGetIndex(new LootId("bone"), out boneIdx), Is.True);
            Assert.That(catalog.TryGetIndex(new LootId("sword"), out swordIdx), Is.True);
            Assert.That(catalog.TryGetIndex(new LootId("helmet"), out helmetIdx), Is.True);
            Assert.That(catalog.TryGetIndex(new LootId("shield"), out shieldIdx), Is.True);
            Assert.That(catalog.TryGetIndex(new LootId("necklace"), out necklaceIdx), Is.True);
            Assert.That(catalog.TryGetIndex(new LootId("mystery"), out unknownIdx), Is.True);
            return catalog;
        }

        private LootDefinition Define(string id, string displayName, LootCategory category)
        {
            var def = ScriptableObject.CreateInstance<LootDefinition>();
            _owned.Add(def);
            SetField(def, "_id", id);
            SetField(def, "_displayName", displayName);
            SetField(def, "_category", category);
            return def;
        }

        private LootDefinitionCatalog Catalog(List<LootDefinition> definitions)
        {
            var catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _owned.Add(catalog);
            SetField(catalog, "_definitions", definitions);
            return catalog;
        }

        private static GemSocketSet EmptySockets(GemSocketPieceKind kind)
        {
            Assert.That(GemSocketSet.TryCreate(kind, 1, out GemSocketSet set, out string err), Is.True, err);
            return set;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }
    }
}
#endif
