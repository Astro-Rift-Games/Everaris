#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// Unit 2 (T2): packs <see cref="EquipmentSlot"/> inside <see cref="ContainerWeaponUnit"/> with zero extra Fusion words,
    /// preserves it on <see cref="ExpeditionEquipmentUnit"/>, and rejects invalid slot assignments.
    /// </summary>
    public sealed class CorpseEquipmentSlotAttributionTests
    {
        [Test]
        public void ContainerWeaponUnit_RoundTripsEveryEquipmentSlot_WithMaxCatalogIndexOriginAndRecord()
        {
            int maxCatalogIndex = RaidLootOriginPackedBuffer.MaximumCatalogEntries - 1;
            Assert.That(RaidParticipantId.TryCreate(RaidSessionRules.MaxParticipants, out RaidParticipantId maxParticipant), Is.True);
            Assert.That(RaidLootOrigin.TryCreatePlayer(maxParticipant, out RaidLootOrigin maxPlayerOrigin), Is.True);

            WeaponGemSocket.TryCreateOccupied(new LootId("GEM_FORTITUDE_FRAGMENT"), out WeaponGemSocket gem, out _);
            EquipmentUnitNetworkData dummyRecord = default;

            Assert.That(ContainerWeaponUnit.TryCreate(maxCatalogIndex, maxPlayerOrigin, dummyRecord, EquipmentSlot.None, out ContainerWeaponUnit noneUnit), Is.True);
            Assert.That(noneUnit.CatalogIndex, Is.EqualTo(maxCatalogIndex));
            Assert.That(noneUnit.Origin, Is.EqualTo(maxPlayerOrigin));
            Assert.That(noneUnit.EquippedSlot, Is.EqualTo(EquipmentSlot.None));

            foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
            {
                Assert.That(ContainerWeaponUnit.TryCreate(maxCatalogIndex, maxPlayerOrigin, dummyRecord, slot, out ContainerWeaponUnit unit),
                    Is.True, slot.ToString());
                Assert.That(unit.IsEmpty, Is.False);
                Assert.That(unit.CatalogIndex, Is.EqualTo(maxCatalogIndex), slot.ToString());
                Assert.That(unit.Origin, Is.EqualTo(maxPlayerOrigin), slot.ToString());
                Assert.That(unit.EquippedSlot, Is.EqualTo(slot), slot.ToString());

                Assert.That(ContainerWeaponUnit.TryCreate(0, RaidLootOrigin.Dungeon, dummyRecord, slot, out ContainerWeaponUnit zeroDungeonUnit),
                    Is.True, slot.ToString());
                Assert.That(zeroDungeonUnit.CatalogIndex, Is.Zero);
                Assert.That(zeroDungeonUnit.Origin, Is.EqualTo(RaidLootOrigin.Dungeon));
                Assert.That(zeroDungeonUnit.EquippedSlot, Is.EqualTo(slot));
            }

            Assert.That(gem.IsOccupied, Is.True);
        }

        [Test]
        public void ContainerWeaponUnit_RejectsInvalidEquipmentSlotValues_AndKeepsDefaultOverloadEqualToNone()
        {
            Assert.That(ContainerWeaponUnit.TryCreate(1, RaidLootOrigin.Dungeon, default, out ContainerWeaponUnit defaultUnit), Is.True);
            Assert.That(ContainerWeaponUnit.TryCreate(1, RaidLootOrigin.Dungeon, default, EquipmentSlot.None, out ContainerWeaponUnit explicitNone), Is.True);
            Assert.That(defaultUnit, Is.EqualTo(explicitNone));
            Assert.That(defaultUnit.EquippedSlot, Is.EqualTo(EquipmentSlot.None));

            Assert.That(ContainerWeaponUnit.TryCreate(1, RaidLootOrigin.Dungeon, default, (EquipmentSlot)10, out _), Is.False);
            Assert.That(ContainerWeaponUnit.TryCreate(1, RaidLootOrigin.Dungeon, default, (EquipmentSlot)15, out _), Is.False);
        }

        [Test]
        public void ExpeditionEquipmentUnit_StoresAndComparesEquippedSlot()
        {
            var id = new LootId("vitality_necklace");
            var backpack = new ExpeditionEquipmentUnit(id, RaidLootOrigin.Dungeon, default);
            var equipped = new ExpeditionEquipmentUnit(id, RaidLootOrigin.Dungeon, default, EquipmentSlot.Necklace);
            var helmet = new ExpeditionEquipmentUnit(id, RaidLootOrigin.Dungeon, default, EquipmentSlot.Helmet);

            Assert.That(backpack.EquippedSlot, Is.EqualTo(EquipmentSlot.None));
            Assert.That(equipped.EquippedSlot, Is.EqualTo(EquipmentSlot.Necklace));
            Assert.That(equipped, Is.Not.EqualTo(backpack));
            Assert.That(helmet, Is.Not.EqualTo(equipped));
            Assert.That(ExpeditionEquipmentUnit.SequenceEquivalent(new[] { equipped, backpack }, new[] { backpack, equipped }), Is.True);
            Assert.That(ExpeditionEquipmentUnit.SequenceEquivalent(new[] { equipped }, new[] { helmet }), Is.False);
        }
    }
}
#endif
