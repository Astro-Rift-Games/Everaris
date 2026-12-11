#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// US-95 / TASK-368 T3 (S5, K7): the necklace in the Raid ownership paths that need no spawned player: the corpse container
    /// capacity, the extraction slot contract and its owner-schema gate. The live paths (capture, corpse conversion, extraction
    /// save) are in the PlayMode fixtures.
    /// </summary>
    public sealed class NecklaceExpeditionTests
    {
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private LootDefinitionCatalog _catalog;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
            Assert.That(_catalog, Is.Not.Null);
        }

        [Test]
        public void CorpseContainer_HoldsThirtyBackpackUnitsPlusOneUnitPerEquipmentSlot()
        {
            Assert.That(NetworkLootContainer.MaxWeaponUnits,
                Is.EqualTo(LootInventoryRules.PhysicalSlotCount + EquipmentSlotRules.SlotCount), "Derived from the slot rules, not a literal.");
            Assert.That(NetworkLootContainer.MaxWeaponUnits, Is.EqualTo(39), "Nine equipment units, the necklace included.");
        }

        [Test]
        public void ExtractionSlotOrder_ListsEveryEquipmentSlotOnce_WithTheNecklaceLast()
        {
            Assert.That(ExtractionPayloadBuilder.SlotCount, Is.EqualTo(EquipmentSlotRules.SlotCount));
            Assert.That(ExtractionPayloadBuilder.SlotWordCount, Is.EqualTo(EquipmentSlotRules.SlotCount * 2));
            Assert.That(ExtractionPayloadBuilder.SlotOrder, Has.Length.EqualTo(ExtractionPayloadBuilder.SlotCount));
            Assert.That(ExtractionPayloadBuilder.SlotOrder.Distinct().Count(), Is.EqualTo(ExtractionPayloadBuilder.SlotCount));
            Assert.That(ExtractionPayloadBuilder.SlotOrder[^1], Is.EqualTo(EquipmentSlot.Necklace));
            foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
                Assert.That(ExtractionPayloadBuilder.SlotOrder, Does.Contain(slot), slot.ToString());
        }

        [Test]
        public void ExtractionPrepared_APlainNecklaceReachesTheNecklaceSlot_AndNothingElse()
        {
            Assert.That(_catalog.TryGetIndex(new LootId("mystic_necklace"), out int index), Is.True);
            int slot = System.Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, EquipmentSlot.Necklace);
            Assert.That(slot, Is.GreaterThanOrEqualTo(0));
            int[] indices = Enumerable.Repeat(-1, ExtractionPayloadBuilder.SlotCount).ToArray();
            indices[slot] = index;

            bool built = ExtractionPayloadBuilder.TryBuildPrepared(
                _catalog, indices, new int[ExtractionPayloadBuilder.SlotWordCount], out PreparedEquipmentLoadout prepared);

            Assert.That(built, Is.True);
            Assert.That(prepared.Necklace.Value, Is.EqualTo("mystic_necklace"));
            Assert.That(prepared.Get(EquipmentSlot.Helmet).IsValid, Is.False);
            Assert.That(prepared.Get(EquipmentSlot.WeaponSetBOffHand).IsValid, Is.False);
        }

        [Test]
        public void ExtractionPrepared_AStaleEightSlotCommit_IsRejectedNeverReadAsAnEmptyNecklace()
        {
            var stale = Enumerable.Repeat(-1, 8).ToArray();

            Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, stale, new int[16], out _), Is.False);
        }

        [Test]
        public void ExtractionPrepared_ANecklaceRecordOnAnEmptyNecklaceSlot_IsRejected()
        {
            int[] indices = Enumerable.Repeat(-1, ExtractionPayloadBuilder.SlotCount).ToArray();
            int[] words = new int[ExtractionPayloadBuilder.SlotWordCount];
            int slot = System.Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, EquipmentSlot.Necklace);
            Assert.That(slot, Is.GreaterThanOrEqualTo(0));
            words[slot * 2] = 1;

            Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, indices, words, out _), Is.False);
        }

        [Test]
        public void OwnerSchema_ASocketedNecklaceNeedsSocketSchemaFive_AsEveryOtherSocketedPiece()
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Necklace, 1, out GemSocketSet socket, out string error), Is.True, error);
            PreparedEquipmentLoadout socketed = default(PreparedEquipmentLoadout)
                .With(EquipmentSlot.Necklace, new LootId("vitality_necklace"), new EquipmentInstance(null, null, 0, socket));
            PreparedEquipmentLoadout plain = default(PreparedEquipmentLoadout)
                .With(EquipmentSlot.Necklace, new LootId("vitality_necklace"), new EquipmentInstance(null));

            Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(null, socketed, 4, out error), Is.False,
                "The necklace slot is part of the slot walk, so its socket is not dropped for an owner that cannot hold it.");
            Assert.That(error, Does.Contain("vitality_necklace"));
            Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(null, socketed, 5, out _), Is.True);
            Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(null, plain, 4, out _), Is.True);
        }
    }
}
#endif
