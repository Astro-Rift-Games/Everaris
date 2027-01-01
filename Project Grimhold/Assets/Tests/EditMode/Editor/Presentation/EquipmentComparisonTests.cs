#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    public sealed class EquipmentComparisonTests
    {
        [Test]
        public void HigherIsBetter_ExceptForIntervalAndStamina()
        {
            EquipmentStatSheet candidate = Weapon(20f, interval: 1.6f, stamina: 12f);
            EquipmentStatSheet equipped = Weapon(15f, interval: 1.2f, stamina: 14f);

            EquipmentStatDelta[] deltas = EquipmentComparison.Compare(candidate, equipped).ToArray();

            AssertDelta(deltas, EquipmentStatId.BaseDamage, 5f, EquipmentStatTrend.Better);
            AssertDelta(deltas, EquipmentStatId.AttackInterval, 0.4f, EquipmentStatTrend.Worse);
            AssertDelta(deltas, EquipmentStatId.StaminaCost, -2f, EquipmentStatTrend.Better);
        }

        [Test]
        public void SameValues_AreEqual()
        {
            EquipmentStatDelta[] deltas = EquipmentComparison.Compare(Weapon(10f, 1f, 5f), Weapon(10f, 1f, 5f)).ToArray();
            Assert.That(deltas.Select(delta => delta.Trend), Is.All.EqualTo(EquipmentStatTrend.Equal));
        }

        [Test]
        public void DifferentDamageTypes_AreNotCalledBetterOrWorse()
        {
            EquipmentStatDelta[] deltas = EquipmentComparison.Compare(
                Weapon(20f, 1f, 5f, DamageType.Magical), Weapon(10f, 1f, 5f, DamageType.Physical)).ToArray();
            AssertDelta(deltas, EquipmentStatId.BaseDamage, 10f, EquipmentStatTrend.Different);
        }

        [Test]
        public void EmptySlot_GainsAdditiveStats_AndLeavesTheOthersWithoutADelta()
        {
            var armor = new EquipmentStatSheet();
            armor.Set(EquipmentStatId.PhysicalDefense, 8f);
            AssertDelta(EquipmentComparison.Compare(armor, null).ToArray(),
                EquipmentStatId.PhysicalDefense, 8f, EquipmentStatTrend.Better);

            EquipmentStatDelta[] weapon = EquipmentComparison.Compare(Weapon(10f, 1f, 5f), null).ToArray();
            Assert.That(weapon.Select(delta => delta.Trend), Is.All.EqualTo(EquipmentStatTrend.NotComparable));
            Assert.That(weapon.Select(delta => delta.HasDelta), Is.All.False);
        }

        [Test]
        public void NecklacesWithDifferentBonuses_ShowTheGainAndTheLoss()
        {
            var health = new EquipmentStatSheet();
            health.Set(EquipmentStatId.MaximumHealth, 15f);
            var mana = new EquipmentStatSheet();
            mana.Set(EquipmentStatId.MaximumMana, 10f);

            EquipmentStatDelta[] deltas = EquipmentComparison.Compare(health, mana).ToArray();

            AssertDelta(deltas, EquipmentStatId.MaximumHealth, 15f, EquipmentStatTrend.Better);
            AssertDelta(deltas, EquipmentStatId.MaximumMana, -10f, EquipmentStatTrend.Worse);
        }

        [Test]
        public void ShieldAgainstWeapon_HasNoSharedDeltas()
        {
            var shield = new EquipmentStatSheet();
            shield.Set(EquipmentStatId.DamageReduction, 0.5f);
            EquipmentStatDelta[] deltas = EquipmentComparison.Compare(shield, Weapon(10f, 1f, 5f)).ToArray();
            Assert.That(deltas.Select(delta => delta.Id), Is.EqualTo(new[] { EquipmentStatId.DamageReduction }));
            Assert.That(deltas[0].Trend, Is.EqualTo(EquipmentStatTrend.NotComparable));
        }

        [Test]
        public void TwoHandedWeapon_ReplacesBothHands()
        {
            EquipmentComparisonTarget target = EquipmentComparison.ResolveTarget(
                LootCategory.Weapon, true, WeaponSetSlot.SetB, mainHandIsTwoHanded: false, offHandOccupied: true);
            Assert.That(target.Slot, Is.EqualTo(EquipmentSlot.WeaponSetBMainHand));
            Assert.That(target.AlsoDisplaced, Is.EqualTo(EquipmentSlot.WeaponSetBOffHand));
            Assert.That(target.BlockedBy, Is.EqualTo(EquipmentSlot.None));
        }

        [Test]
        public void OneHandedWeapon_ComparesWithTheMainHand_EvenWhenItIsTwoHanded()
        {
            EquipmentComparisonTarget target = EquipmentComparison.ResolveTarget(
                LootCategory.Weapon, false, WeaponSetSlot.SetA, mainHandIsTwoHanded: true, offHandOccupied: false);
            Assert.That(target.Slot, Is.EqualTo(EquipmentSlot.WeaponSetAMainHand));
            Assert.That(target.AlsoDisplaced, Is.EqualTo(EquipmentSlot.None));
        }

        [Test]
        public void Shield_UsesTheOffHand_AndReportsATwoHandedMainWeapon()
        {
            EquipmentComparisonTarget target = EquipmentComparison.ResolveTarget(
                LootCategory.Shield, false, WeaponSetSlot.SetA, mainHandIsTwoHanded: true, offHandOccupied: false);
            Assert.That(target.Slot, Is.EqualTo(EquipmentSlot.WeaponSetAOffHand));
            Assert.That(target.BlockedBy, Is.EqualTo(EquipmentSlot.WeaponSetAMainHand));
        }

        [TestCase(LootCategory.Helmet, EquipmentSlot.Helmet)]
        [TestCase(LootCategory.Necklace, EquipmentSlot.Necklace)]
        [TestCase(LootCategory.Resource, EquipmentSlot.None)]
        public void OtherCategories_UseTheirFixedSlot(LootCategory category, EquipmentSlot expected)
        {
            Assert.That(EquipmentComparison.ResolveTarget(category, false, WeaponSetSlot.SetA, false, false).Slot,
                Is.EqualTo(expected));
        }

        private static EquipmentStatSheet Weapon(float damage, float interval, float stamina, DamageType type = DamageType.Physical)
        {
            var sheet = new EquipmentStatSheet { DamageType = type };
            sheet.Set(EquipmentStatId.BaseDamage, damage);
            sheet.Set(EquipmentStatId.AttackInterval, interval);
            sheet.Set(EquipmentStatId.StaminaCost, stamina);
            return sheet;
        }

        private static void AssertDelta(EquipmentStatDelta[] deltas, EquipmentStatId id, float value, EquipmentStatTrend trend)
        {
            EquipmentStatDelta delta = deltas.Single(item => item.Id == id);
            Assert.That(delta.HasDelta, Is.True);
            Assert.That(delta.Delta, Is.EqualTo(value).Within(0.0001f));
            Assert.That(delta.Trend, Is.EqualTo(trend));
        }
    }
}
#endif
