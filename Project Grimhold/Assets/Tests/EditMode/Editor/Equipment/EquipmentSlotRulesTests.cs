using NUnit.Framework;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// Equipment owns slot compatibility. Loot only classifies the unit, so the full category x slot
    /// matrix is asserted here rather than through any Loot type.
    /// </summary>
    public sealed class EquipmentSlotRulesTests
    {
        private static readonly EquipmentSlot[] EverySlot =
        {
            EquipmentSlot.WeaponSetAMainHand, EquipmentSlot.WeaponSetBMainHand, EquipmentSlot.Helmet,
            EquipmentSlot.Armor, EquipmentSlot.Gloves, EquipmentSlot.Boots,
            EquipmentSlot.WeaponSetAOffHand, EquipmentSlot.WeaponSetBOffHand, EquipmentSlot.Necklace
        };

        [TestCase(EquipmentSlot.WeaponSetAMainHand, true)]
        [TestCase(EquipmentSlot.WeaponSetBMainHand, true)]
        [TestCase(EquipmentSlot.WeaponSetAOffHand, true)]
        [TestCase(EquipmentSlot.WeaponSetBOffHand, true)]
        [TestCase(EquipmentSlot.Helmet, false)]
        [TestCase(EquipmentSlot.Armor, false)]
        [TestCase(EquipmentSlot.Gloves, false)]
        [TestCase(EquipmentSlot.Boots, false)]
        [TestCase(EquipmentSlot.Necklace, false)]
        [TestCase(EquipmentSlot.None, false)]
        public void WeaponCategory_IsCompatibleOnlyWithHandSlots(EquipmentSlot slot, bool expected)
        {
            Assert.That(EquipmentSlotRules.IsCompatible(LootCategory.Weapon, slot), Is.EqualTo(expected));
        }

        [TestCase(EquipmentSlot.WeaponSetAMainHand, true)]
        [TestCase(EquipmentSlot.WeaponSetBMainHand, true)]
        [TestCase(EquipmentSlot.WeaponSetAOffHand, true)]
        [TestCase(EquipmentSlot.WeaponSetBOffHand, true)]
        [TestCase(EquipmentSlot.Helmet, false)]
        [TestCase(EquipmentSlot.Necklace, false)]
        [TestCase(EquipmentSlot.None, false)]
        public void ShieldCategory_IsCompatibleWithEitherHand(EquipmentSlot slot, bool expected)
        {
            Assert.That(EquipmentSlotRules.IsCompatible(LootCategory.Shield, slot), Is.EqualTo(expected));
        }

        [TestCase(LootCategory.Helmet, EquipmentSlot.Helmet)]
        [TestCase(LootCategory.Armor, EquipmentSlot.Armor)]
        [TestCase(LootCategory.Gloves, EquipmentSlot.Gloves)]
        [TestCase(LootCategory.Boots, EquipmentSlot.Boots)]
        public void ArmorCategory_IsCompatibleOnlyWithItsOwnSlot(
            LootCategory category,
            EquipmentSlot expectedSlot)
        {
            for (int index = 0; index < EverySlot.Length; index++)
            {
                EquipmentSlot slot = EverySlot[index];
                Assert.That(
                    EquipmentSlotRules.IsCompatible(category, slot),
                    Is.EqualTo(slot == expectedSlot),
                    $"{category} against {slot}");
            }

            Assert.That(EquipmentSlotRules.IsCompatible(category, EquipmentSlot.None), Is.False);
        }

        [TestCase(LootCategory.None)]
        [TestCase(LootCategory.Valuable)]
        [TestCase(LootCategory.Material)]
        [TestCase(LootCategory.Quest)]
        [TestCase(LootCategory.Miscellaneous)]
        public void NonEquippableCategory_IsRejectedByEverySlot(LootCategory category)
        {
            Assert.That(EquipmentSlotRules.IsEquippableCategory(category), Is.False);
            for (int index = 0; index < EverySlot.Length; index++)
            {
                Assert.That(
                    EquipmentSlotRules.IsCompatible(category, EverySlot[index]),
                    Is.False,
                    $"{category} against {EverySlot[index]}");
            }
        }

        [TestCase(LootCategory.Weapon)]
        [TestCase(LootCategory.Helmet)]
        [TestCase(LootCategory.Armor)]
        [TestCase(LootCategory.Gloves)]
        [TestCase(LootCategory.Boots)]
        [TestCase(LootCategory.Shield)]
        [TestCase(LootCategory.Necklace)]
        public void EquippableCategories_AreExactlyTheSevenSupportedOnes(LootCategory category)
        {
            Assert.That(EquipmentSlotRules.IsEquippableCategory(category), Is.True);
        }

        [TestCase(LootCategory.Helmet, EquipmentSlot.Helmet)]
        [TestCase(LootCategory.Armor, EquipmentSlot.Armor)]
        [TestCase(LootCategory.Gloves, EquipmentSlot.Gloves)]
        [TestCase(LootCategory.Boots, EquipmentSlot.Boots)]
        [TestCase(LootCategory.Necklace, EquipmentSlot.Necklace)]
        [TestCase(LootCategory.Weapon, EquipmentSlot.None)]
        [TestCase(LootCategory.Valuable, EquipmentSlot.None)]
        public void ResolveFixedSlot_OnlyResolvesFixedDestinations(
            LootCategory category,
            EquipmentSlot expected)
        {
            Assert.That(EquipmentSlotRules.ResolveFixedSlot(category), Is.EqualTo(expected));
        }

        [Test]
        public void SlotClassification_SeparatesWeaponFromArmor()
        {
            Assert.That(EquipmentSlotRules.IsHandSlot(EquipmentSlot.WeaponSetAMainHand), Is.True);
            Assert.That(EquipmentSlotRules.IsHandSlot(EquipmentSlot.WeaponSetBMainHand), Is.True);
            Assert.That(EquipmentSlotRules.IsHandSlot(EquipmentSlot.WeaponSetAOffHand), Is.True);
            Assert.That(EquipmentSlotRules.IsHandSlot(EquipmentSlot.Helmet), Is.False);
            Assert.That(EquipmentSlotRules.IsArmorSlot(EquipmentSlot.WeaponSetAMainHand), Is.False);
            Assert.That(EquipmentSlotRules.IsArmorSlot(EquipmentSlot.Boots), Is.True);
            Assert.That(EquipmentSlotRules.IsEquipmentSlot(EquipmentSlot.None), Is.False);
        }

        [TestCase(WeaponSetSlot.SetA, EquipmentSlot.WeaponSetAMainHand)]
        [TestCase(WeaponSetSlot.SetB, EquipmentSlot.WeaponSetBMainHand)]
        [TestCase(WeaponSetSlot.None, EquipmentSlot.None)]
        public void WeaponSetBridge_RoundTripsWithoutLosingIdentity(
            WeaponSetSlot weaponSlot,
            EquipmentSlot equipmentSlot)
        {
            Assert.That(EquipmentSlotRules.GetMainHandSlot(weaponSlot), Is.EqualTo(equipmentSlot));
            Assert.That(EquipmentSlotRules.GetWeaponSet(equipmentSlot), Is.EqualTo(weaponSlot));
        }

        [TestCase(EquipmentSlot.Helmet)]
        [TestCase(EquipmentSlot.Armor)]
        [TestCase(EquipmentSlot.Gloves)]
        [TestCase(EquipmentSlot.Boots)]
        public void ArmorSlots_NeverMapOntoTheWeaponSetSelectionContract(EquipmentSlot slot)
        {
            Assert.That(EquipmentSlotRules.GetWeaponSet(slot), Is.EqualTo(WeaponSetSlot.None));
        }

        [TestCase(-1, false)]
        [TestCase(0, true)]
        [TestCase(6, true)]
        [TestCase(7, true)]
        [TestCase(8, true)]
        [TestCase(9, true)]
        [TestCase(10, false)]
        public void SlotValueRange_CoversExactlyTheNineSlotsPlusNone(int value, bool expected)
        {
            Assert.That(EquipmentSlotRules.IsValidSlotValue(value), Is.EqualTo(expected));
        }

        [Test]
        public void Necklace_IsTheAppendedNinthSlot_AndEveryHistoricalValueKeepsItsNumber()
        {
            Assert.That((int)EquipmentSlot.WeaponSetAMainHand, Is.EqualTo(1));
            Assert.That((int)EquipmentSlot.WeaponSetBMainHand, Is.EqualTo(2));
            Assert.That((int)EquipmentSlot.Helmet, Is.EqualTo(3));
            Assert.That((int)EquipmentSlot.Armor, Is.EqualTo(4));
            Assert.That((int)EquipmentSlot.Gloves, Is.EqualTo(5));
            Assert.That((int)EquipmentSlot.Boots, Is.EqualTo(6));
            Assert.That((int)EquipmentSlot.WeaponSetAOffHand, Is.EqualTo(7));
            Assert.That((int)EquipmentSlot.WeaponSetBOffHand, Is.EqualTo(8));
            Assert.That((int)EquipmentSlot.Necklace, Is.EqualTo(9));
            Assert.That(EquipmentSlotRules.SlotCount, Is.EqualTo(9));
            Assert.That(EquipmentSlotRules.AllSlots, Is.EqualTo(new[]
            {
                EquipmentSlot.WeaponSetAMainHand, EquipmentSlot.WeaponSetBMainHand, EquipmentSlot.Helmet,
                EquipmentSlot.Armor, EquipmentSlot.Gloves, EquipmentSlot.Boots,
                EquipmentSlot.WeaponSetAOffHand, EquipmentSlot.WeaponSetBOffHand, EquipmentSlot.Necklace
            }), "Existing slots keep their order; the necklace is appended last.");
        }

        [Test]
        public void Necklace_IsAnEquipmentSlot_ButNeitherArmorNorAHandSlot()
        {
            Assert.That(EquipmentSlotRules.IsNecklaceSlot(EquipmentSlot.Necklace), Is.True);
            Assert.That(EquipmentSlotRules.IsEquipmentSlot(EquipmentSlot.Necklace), Is.True);
            Assert.That(EquipmentSlotRules.IsArmorSlot(EquipmentSlot.Necklace), Is.False, "No armor path (+1/+2/+3, armor visuals) may open for it.");
            Assert.That(EquipmentSlotRules.IsHandSlot(EquipmentSlot.Necklace), Is.False);
            Assert.That(EquipmentSlotRules.GetWeaponSet(EquipmentSlot.Necklace), Is.EqualTo(WeaponSetSlot.None));
            for (int index = 0; index < EverySlot.Length - 1; index++)
                Assert.That(EquipmentSlotRules.IsNecklaceSlot(EverySlot[index]), Is.False, EverySlot[index].ToString());
        }

        [Test]
        public void NecklaceCategory_IsCompatibleOnlyWithTheNecklaceSlot_AndNothingElseFitsThere()
        {
            Assert.That(EquipmentSlotRules.ResolveFixedSlot(LootCategory.Necklace), Is.EqualTo(EquipmentSlot.Necklace));
            for (int index = 0; index < EverySlot.Length; index++)
            {
                EquipmentSlot slot = EverySlot[index];
                Assert.That(EquipmentSlotRules.IsCompatible(LootCategory.Necklace, slot), Is.EqualTo(slot == EquipmentSlot.Necklace),
                    $"Necklace against {slot}");
            }

            foreach (LootCategory other in new[]
                     { LootCategory.Weapon, LootCategory.Shield, LootCategory.Helmet, LootCategory.Armor, LootCategory.Gloves, LootCategory.Boots })
                Assert.That(EquipmentSlotRules.IsCompatible(other, EquipmentSlot.Necklace), Is.False, $"{other} against Necklace");
        }

        [Test]
        public void ResultContract_PreservesTheNumericValuesTransportedByTheRpc()
        {
            // The reserved value 5 belonged to the removed WeaponAlreadyEquipped result and must
            // not be reused while an older peer could still send it.
            Assert.That((int)EquipmentOperationResult.None, Is.EqualTo(0));
            Assert.That((int)EquipmentOperationResult.Succeeded, Is.EqualTo(1));
            Assert.That((int)EquipmentOperationResult.InvalidRequest, Is.EqualTo(2));
            Assert.That((int)EquipmentOperationResult.PlayerUnavailable, Is.EqualTo(3));
            Assert.That((int)EquipmentOperationResult.InvalidEquipment, Is.EqualTo(4));
            Assert.That((int)EquipmentOperationResult.ItemNotOwned, Is.EqualTo(6));
            Assert.That((int)EquipmentOperationResult.DependenciesUnavailable, Is.EqualTo(7));
            Assert.That((int)EquipmentOperationResult.ReservedLegacyNoFreeWeaponSlot, Is.EqualTo(8));
            Assert.That((int)EquipmentOperationResult.EmptySlot, Is.EqualTo(9));
            Assert.That((int)EquipmentOperationResult.InventoryFull, Is.EqualTo(10));
            Assert.That((int)EquipmentOperationResult.SlotOccupied, Is.EqualTo(11));
            Assert.That((int)EquipmentOperationResult.AttributeRequirementsNotMet, Is.EqualTo(12));
            Assert.That((int)EquipmentOperationResult.IncompatibleHandConfiguration, Is.EqualTo(13));
        }
    }
}
