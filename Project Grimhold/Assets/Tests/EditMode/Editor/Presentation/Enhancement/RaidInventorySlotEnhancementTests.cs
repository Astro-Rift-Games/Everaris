#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Tests.PlayMode.Presentation.Enhancement;
using static Tests.PlayMode.Presentation.Enhancement.EnhancementItemFixture;

namespace Tests.EditMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): the slot data carries the enhancement state of its item from every source a slot
    /// cell is built from (Raid backpack record, container unit record, equipped record, Town instance).
    /// </summary>
    public sealed class RaidInventorySlotEnhancementTests
    {
        private EnhancementItemFixture _fixture;

        [SetUp]
        public void SetUp() => _fixture = new EnhancementItemFixture();

        [TearDown]
        public void TearDown() => _fixture.Dispose();

        private RaidInventorySlotData Backpack(LootDefinition definition, EquipmentUnitNetworkData record, LootDefinitionCatalog catalog = null) =>
            RaidInventorySlotData.CreateInventorySlot(new LootEntry(definition.LootId, 1), definition, _fixture.Icon,
                3, 7, RaidLootOrigin.Dungeon, record, null, catalog ?? _fixture.Catalog);

        [Test]
        public void BackpackArmorSlot_KeepsItsSourceUnitRecord_AndYieldsLevelSocketsAndImbue()
        {
            EquipmentUnitNetworkData record = _fixture.PieceRecord(GemSocketPieceKind.Chest, 2, ImbueElement.Toxic,
                Gem(GemType.Guardian), default);

            RaidInventorySlotData data = Backpack(_fixture.Chest, record);

            Assert.That(data.SourceUnitRecord, Is.EqualTo(record), "the backpack cell keeps the record it was built from");
            Assert.That(data.Enhancement.ArmorUpgradeLevel, Is.EqualTo(2));
            Assert.That(data.Enhancement.Imbue, Is.EqualTo(ImbueElement.Toxic));
            Assert.That(data.Enhancement.SocketCount, Is.EqualTo(2));
            Assert.That(data.Enhancement.GetGem(0), Is.EqualTo(GemType.Guardian));
            Assert.That(data.Enhancement.GetGem(1), Is.EqualTo(GemType.None));
        }

        [Test]
        public void BackpackSlot_KeepingItsRecord_StillHasNoSourceUnitAddress_AndKeepsItsInventoryAddress()
        {
            EquipmentUnitNetworkData record = _fixture.PieceRecord(GemSocketPieceKind.Helmet, 1, ImbueElement.None, Gem(GemType.Focus));

            RaidInventorySlotData data = Backpack(_fixture.Helmet, record);

            Assert.That(data.HasSourceUnitAddress, Is.False, "a backpack cell is addressed by slot and revision, never by container unit");
            Assert.That(data.SourceUnitIndex, Is.EqualTo(-1));
            Assert.That(data.HasInventorySlotAddress, Is.True);
            Assert.That(data.SourceInventorySlotIndex, Is.EqualTo(3));
            Assert.That(data.ExpectedInventoryRevision, Is.EqualTo(7));
            Assert.That(data.Origin, Is.EqualTo(RaidLootOrigin.Dungeon));
        }

        [Test]
        public void BackpackWeaponSlot_YieldsGradeGemsAndImbue_AndKeepsItsInstanceTooltip()
        {
            EquipmentUnitNetworkData record = _fixture.WeaponRecord(WeaponScalingGrade.A, ImbueElement.Fire, Gem(GemType.Mana), Gem(GemType.Fortitude));

            RaidInventorySlotData data = Backpack(_fixture.Sword, record);

            Assert.That(data.Enhancement.WeaponGrade, Is.EqualTo(WeaponScalingGrade.A));
            Assert.That(data.Enhancement.Imbue, Is.EqualTo(ImbueElement.Fire));
            Assert.That(data.Enhancement.SocketCount, Is.EqualTo(2));
            Assert.That(data.Enhancement.GetGem(1), Is.EqualTo(GemType.Fortitude));
            Assert.That(data.Instance, Is.Not.Null, "the modified weapon still decodes its instance for the tooltip");
            Assert.That(data.Instance.Modifiers.Value.Primary.Grade, Is.EqualTo(WeaponScalingGrade.A));
            Assert.That(data.HasWeaponDefinition, Is.True);
        }

        [Test]
        public void ContainerUnit_YieldsItsRecordState_ForArmorAndWeapon()
        {
            EquipmentUnitNetworkData armor = _fixture.PieceRecord(GemSocketPieceKind.Helmet, 3, ImbueElement.Ice, Gem(GemType.Swiftness));
            EquipmentUnitNetworkData weapon = _fixture.WeaponRecord(WeaponScalingGrade.S, ImbueElement.Lightning, Gem(GemType.Focus));

            RaidInventorySlotData armorCell = RaidInventorySlotData.CreateContainerUnit(_fixture.Helmet, _fixture.Icon, 0, armor, null, _fixture.Catalog);
            RaidInventorySlotData weaponCell = RaidInventorySlotData.CreateContainerUnit(_fixture.Sword, _fixture.Icon, 1, weapon, null, _fixture.Catalog);

            Assert.That(armorCell.SourceUnitRecord, Is.EqualTo(armor));
            Assert.That(armorCell.HasSourceUnitAddress, Is.True);
            Assert.That(armorCell.Enhancement.ArmorUpgradeLevel, Is.EqualTo(3));
            Assert.That(armorCell.Enhancement.Imbue, Is.EqualTo(ImbueElement.Ice));
            Assert.That(armorCell.Enhancement.GetGem(0), Is.EqualTo(GemType.Swiftness));
            Assert.That(weaponCell.Enhancement.WeaponGrade, Is.EqualTo(WeaponScalingGrade.S));
            Assert.That(weaponCell.Enhancement.Imbue, Is.EqualTo(ImbueElement.Lightning));
            Assert.That(weaponCell.Enhancement.GetGem(0), Is.EqualTo(GemType.Focus));
        }

        [Test]
        public void TownWeaponInstance_YieldsTheSameStateAsTheEquivalentRecord()
        {
            WeaponInstanceModifiers modifiers = _fixture.Modifiers(WeaponScalingGrade.B, ImbueElement.Toxic, Gem(GemType.Agility), Gem(GemType.Energy));
            var instance = new EquipmentInstance("town-sword", modifiers);
            EquipmentUnitNetworkData record = _fixture.WeaponRecord(WeaponScalingGrade.B, ImbueElement.Toxic, Gem(GemType.Agility), Gem(GemType.Energy));

            RaidInventorySlotData town = RaidInventorySlotData.Create(new LootEntry(_fixture.Sword.LootId, 1), _fixture.Sword, _fixture.Icon,
                instance, null, _fixture.Catalog);
            RaidInventorySlotData raid = Backpack(_fixture.Sword, record);

            AssertSameState(raid.Enhancement, town.Enhancement);
            Assert.That(town.Enhancement.WeaponGrade, Is.EqualTo(WeaponScalingGrade.B));
        }

        [Test]
        public void TownArmorInstance_YieldsTheSameStateAsTheEquivalentRecord()
        {
            EquipmentInstance instance = _fixture.TownPiece("town-chest", GemSocketPieceKind.Chest, 3, ImbueElement.Ice, Gem(GemType.Guardian), default, Gem(GemType.Mana));
            EquipmentUnitNetworkData record = _fixture.PieceRecord(GemSocketPieceKind.Chest, 3, ImbueElement.Ice, Gem(GemType.Guardian), default, Gem(GemType.Mana));

            RaidInventorySlotData town = RaidInventorySlotData.Create(new LootEntry(_fixture.Chest.LootId, 1), _fixture.Chest, _fixture.Icon,
                instance, null, _fixture.Catalog);
            RaidInventorySlotData raid = Backpack(_fixture.Chest, record);

            AssertSameState(raid.Enhancement, town.Enhancement);
            Assert.That(town.Enhancement.ArmorUpgradeLevel, Is.EqualTo(3));
        }

        [Test]
        public void EquippedRecord_OnAPaperdollCell_YieldsTheStateOfTheEquippedPiece()
        {
            EquipmentUnitNetworkData record = _fixture.PieceRecord(GemSocketPieceKind.Helmet, 1, ImbueElement.Lightning, Gem(GemType.Focus));
            RaidInventorySlotData cell = RaidInventorySlotData.Create(new LootEntry(_fixture.Helmet.LootId, 1), _fixture.Helmet, _fixture.Icon);

            RaidInventorySlotData withState = RaidInventorySlotData.CreateEquipped(
                new LootEntry(_fixture.Helmet.LootId, 1), _fixture.Helmet, record, null, _fixture.Catalog, null);

            Assert.That(withState.Enhancement.ArmorUpgradeLevel, Is.EqualTo(1));
            Assert.That(withState.Enhancement.Imbue, Is.EqualTo(ImbueElement.Lightning));
            Assert.That(withState.LootId, Is.EqualTo(cell.LootId));
            Assert.That(withState.Tooltip.Title, Is.EqualTo(cell.Tooltip.Title));
            Assert.That(withState.Amount, Is.EqualTo(cell.Amount));
        }

        [Test]
        public void PlainEquipment_HasNoEnhancement_InEverySource()
        {
            Assert.That(Backpack(_fixture.Chest, default).Enhancement.HasEnhancement, Is.False);
            Assert.That(Backpack(_fixture.Sword, default).Enhancement.HasEnhancement, Is.False);
            Assert.That(RaidInventorySlotData.CreateContainerUnit(_fixture.Helmet, _fixture.Icon, 0, default, null, _fixture.Catalog)
                .Enhancement.HasEnhancement, Is.False);
            Assert.That(RaidInventorySlotData.Create(new LootEntry(_fixture.Chest.LootId, 1), _fixture.Chest, _fixture.Icon,
                new EquipmentInstance("plain"), null, _fixture.Catalog).Enhancement.HasEnhancement, Is.False);
        }

        [Test]
        public void NonEquipmentAndEmptySlots_HaveNoEnhancement()
        {
            var coin = RaidInventorySlotData.Create(new LootEntry(_fixture.Coin.LootId, 5), _fixture.Coin, _fixture.Icon, null, null, _fixture.Catalog);
            RaidInventorySlotData emptyCell = RaidInventorySlotData.EmptyInventorySlot(2, 4);

            Assert.That(coin.Enhancement.HasEnhancement, Is.False);
            Assert.That(coin.Enhancement.SocketCount, Is.Zero);
            Assert.That(RaidInventorySlotData.Empty.Enhancement.HasEnhancement, Is.False);
            Assert.That(emptyCell.Enhancement.SocketCount, Is.Zero);
            Assert.That(emptyCell.Enhancement.HasEnhancement, Is.False);
        }

        [Test]
        public void UndecodableRecord_ShowsNothing_WithoutLoggingEachRefresh()
        {
            EquipmentUnitNetworkData reserved = EquipmentUnitNetworkData.FromWords(1 << 15, 0);

            RaidInventorySlotData backpack = Backpack(_fixture.Helmet, reserved);
            RaidInventorySlotData unit = RaidInventorySlotData.CreateContainerUnit(_fixture.Helmet, _fixture.Icon, 0, reserved, null, _fixture.Catalog);

            Assert.That(backpack.IsOccupied, Is.True, "the cell itself still renders");
            Assert.That(backpack.Enhancement.SocketCount, Is.Zero);
            Assert.That(backpack.Enhancement.HasEnhancement, Is.False);
            Assert.That(unit.Enhancement.HasEnhancement, Is.False);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void WithoutACatalog_NothingCanBeDecoded_AndNothingIsShown()
        {
            EquipmentUnitNetworkData record = _fixture.PieceRecord(GemSocketPieceKind.Chest, 2, ImbueElement.Fire, Gem(GemType.Guardian));
            EquipmentInstance instance = _fixture.TownPiece("t", GemSocketPieceKind.Chest, 2, ImbueElement.Fire, Gem(GemType.Guardian));

            RaidInventorySlotData raid = RaidInventorySlotData.CreateInventorySlot(new LootEntry(_fixture.Chest.LootId, 1), _fixture.Chest, _fixture.Icon,
                0, 1, RaidLootOrigin.Dungeon, record, null, null);
            RaidInventorySlotData town = RaidInventorySlotData.Create(new LootEntry(_fixture.Chest.LootId, 1), _fixture.Chest, _fixture.Icon, instance);

            Assert.That(raid.Enhancement.HasEnhancement, Is.False);
            Assert.That(raid.Enhancement.SocketCount, Is.Zero);
            Assert.That(town.Enhancement.SocketCount, Is.Zero, "gem types need the catalog; without it the dots would lie");
        }

        [Test]
        public void WithDisplayName_KeepsTheEnhancement()
        {
            EquipmentUnitNetworkData record = _fixture.PieceRecord(GemSocketPieceKind.Chest, 1, ImbueElement.Fire, Gem(GemType.Guardian));

            RaidInventorySlotData renamed = Backpack(_fixture.Chest, record).WithDisplayName("Renamed");

            Assert.That(renamed.DisplayName, Is.EqualTo("Renamed"));
            Assert.That(renamed.Enhancement.ArmorUpgradeLevel, Is.EqualTo(1));
            Assert.That(renamed.Enhancement.GetGem(0), Is.EqualTo(GemType.Guardian));
            Assert.That(renamed.SourceUnitRecord, Is.EqualTo(record));
        }

        private static void AssertSameState(EquipmentEnhancementState expected, EquipmentEnhancementState actual)
        {
            Assert.That(actual.Imbue, Is.EqualTo(expected.Imbue));
            Assert.That(actual.WeaponGrade, Is.EqualTo(expected.WeaponGrade));
            Assert.That(actual.ArmorUpgradeLevel, Is.EqualTo(expected.ArmorUpgradeLevel));
            Assert.That(actual.SocketCount, Is.EqualTo(expected.SocketCount));
            for (int index = 0; index < EquipmentEnhancementState.MaxSockets; index++)
                Assert.That(actual.GetGem(index), Is.EqualTo(expected.GetGem(index)), $"socket {index}");
        }
    }
}
#endif
