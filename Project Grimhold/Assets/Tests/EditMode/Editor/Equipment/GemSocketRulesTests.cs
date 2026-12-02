#if UNITY_INCLUDE_TESTS
using System;
using NUnit.Framework;

namespace Tests.EditMode.Equipment
{
    /// <summary>TASK-344 T1 (S1, S3): pure Doc 25 section 6 socket rules (max per piece, NPC unlock, cost, merchant).</summary>
    public sealed class GemSocketRulesTests
    {
        [TestCase(GemSocketPieceKind.Weapon, 4)]
        [TestCase(GemSocketPieceKind.Shield, 4)]
        [TestCase(GemSocketPieceKind.Chest, 5)]
        [TestCase(GemSocketPieceKind.Gloves, 2)]
        [TestCase(GemSocketPieceKind.Helmet, 1)]
        [TestCase(GemSocketPieceKind.Boots, 2)]
        public void MaxSockets_MatchesDoc25Table(GemSocketPieceKind kind, int expected)
        {
            Assert.That(GemSocketRules.MaxSockets(kind), Is.EqualTo(expected));
        }

        [TestCase(GemSocketPieceKind.Weapon, 2)]
        [TestCase(GemSocketPieceKind.Shield, 2)]
        [TestCase(GemSocketPieceKind.Chest, 2)]
        [TestCase(GemSocketPieceKind.Gloves, 1)]
        [TestCase(GemSocketPieceKind.Helmet, 0)]
        [TestCase(GemSocketPieceKind.Boots, 1)]
        public void NpcUnlockableSocketCount_MatchesDoc25Table(GemSocketPieceKind kind, int expected)
        {
            Assert.That(GemSocketRules.NpcUnlockableSocketCount(kind), Is.EqualTo(expected));
            Assert.That(GemSocketRules.NpcUnlockableSocketCount(kind), Is.LessThanOrEqualTo(GemSocketRules.MaxSockets(kind)));
        }

        [TestCase(LootCategory.Weapon, GemSocketPieceKind.Weapon)]
        [TestCase(LootCategory.Shield, GemSocketPieceKind.Shield)]
        [TestCase(LootCategory.Armor, GemSocketPieceKind.Chest)]
        [TestCase(LootCategory.Helmet, GemSocketPieceKind.Helmet)]
        [TestCase(LootCategory.Gloves, GemSocketPieceKind.Gloves)]
        [TestCase(LootCategory.Boots, GemSocketPieceKind.Boots)]
        public void TryGetPieceKind_MapsEveryEquipmentCategory(LootCategory category, GemSocketPieceKind expected)
        {
            Assert.That(GemSocketRules.TryGetPieceKind(category, out GemSocketPieceKind kind), Is.True);
            Assert.That(kind, Is.EqualTo(expected));
        }

        [TestCase(LootCategory.Resource)]
        [TestCase(LootCategory.Consumable)]
        public void TryGetPieceKind_NonEquipmentCategory_IsRejected(LootCategory category)
        {
            Assert.That(GemSocketRules.TryGetPieceKind(category, out _), Is.False);
        }

        [Test]
        public void MaxSockets_UndefinedKind_Throws()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => GemSocketRules.MaxSockets((GemSocketPieceKind)99));
            Assert.Throws<ArgumentOutOfRangeException>(() => GemSocketRules.NpcUnlockableSocketCount((GemSocketPieceKind)99));
        }

        [Test]
        public void TryGetNpcUnlockGoldCost_FirstSocket_Costs100()
        {
            Assert.That(GemSocketRules.TryGetNpcUnlockGoldCost(1, out int gold), Is.True);
            Assert.That(gold, Is.EqualTo(100));
        }

        [Test]
        public void TryGetNpcUnlockGoldCost_SecondSocket_Costs250()
        {
            Assert.That(GemSocketRules.TryGetNpcUnlockGoldCost(2, out int gold), Is.True);
            Assert.That(gold, Is.EqualTo(250));
        }

        [TestCase(0)]
        [TestCase(3)]
        [TestCase(-1)]
        public void TryGetNpcUnlockGoldCost_OrdinalOutsideTheNpcRange_IsRejected(int ordinal)
        {
            Assert.That(GemSocketRules.TryGetNpcUnlockGoldCost(ordinal, out int gold), Is.False);
            Assert.That(gold, Is.EqualTo(0));
        }

        [TestCase(GemSocketPieceKind.Weapon, 0, 1, 100)]
        [TestCase(GemSocketPieceKind.Weapon, 1, 2, 250)]
        [TestCase(GemSocketPieceKind.Shield, 0, 1, 100)]
        [TestCase(GemSocketPieceKind.Chest, 1, 2, 250)]
        [TestCase(GemSocketPieceKind.Gloves, 0, 1, 100)]
        [TestCase(GemSocketPieceKind.Boots, 0, 1, 100)]
        public void TryGetNextNpcUnlock_BelowTheNpcLimit_ReturnsNextOrdinalAndCost(
            GemSocketPieceKind kind, int currentSocketCount, int expectedOrdinal, int expectedGold)
        {
            Assert.That(GemSocketRules.TryGetNextNpcUnlock(kind, currentSocketCount, out int ordinal, out int gold), Is.True);
            Assert.That(ordinal, Is.EqualTo(expectedOrdinal));
            Assert.That(gold, Is.EqualTo(expectedGold));
        }

        [TestCase(GemSocketPieceKind.Weapon, 2)]
        [TestCase(GemSocketPieceKind.Weapon, 3)]
        [TestCase(GemSocketPieceKind.Chest, 2)]
        [TestCase(GemSocketPieceKind.Gloves, 1)]
        [TestCase(GemSocketPieceKind.Boots, 1)]
        public void TryGetNextNpcUnlock_AtOrAboveTheNpcLimit_IsRejected(GemSocketPieceKind kind, int currentSocketCount)
        {
            Assert.That(GemSocketRules.TryGetNextNpcUnlock(kind, currentSocketCount, out int ordinal, out int gold), Is.False);
            Assert.That(ordinal, Is.EqualTo(0));
            Assert.That(gold, Is.EqualTo(0));
        }

        [Test]
        public void TryGetNextNpcUnlock_Helmet_IsNeverNpcUnlockable()
        {
            Assert.That(GemSocketRules.TryGetNextNpcUnlock(GemSocketPieceKind.Helmet, 0, out _, out _), Is.False);
        }

        [Test]
        public void TryGetNextNpcUnlock_NegativeSocketCount_IsRejected()
        {
            Assert.That(GemSocketRules.TryGetNextNpcUnlock(GemSocketPieceKind.Weapon, -1, out _, out _), Is.False);
        }

        [Test]
        public void TryResolveUnlockMerchant_MagicWeapon_IsArcanist()
        {
            Assert.That(GemSocketRules.TryResolveUnlockMerchant(GemSocketPieceKind.Weapon, true, out TownMerchantType merchant), Is.True);
            Assert.That(merchant, Is.EqualTo(TownMerchantType.Arcanist));
        }

        [Test]
        public void TryResolveUnlockMerchant_PhysicalWeapon_IsBlacksmith()
        {
            Assert.That(GemSocketRules.TryResolveUnlockMerchant(GemSocketPieceKind.Weapon, false, out TownMerchantType merchant), Is.True);
            Assert.That(merchant, Is.EqualTo(TownMerchantType.Blacksmith));
        }

        [TestCase(GemSocketPieceKind.Shield)]
        [TestCase(GemSocketPieceKind.Chest)]
        [TestCase(GemSocketPieceKind.Gloves)]
        [TestCase(GemSocketPieceKind.Boots)]
        public void TryResolveUnlockMerchant_NonWeaponPiece_IsBlacksmithEvenWithTheMagicFlag(GemSocketPieceKind kind)
        {
            Assert.That(GemSocketRules.TryResolveUnlockMerchant(kind, false, out TownMerchantType physical), Is.True);
            Assert.That(physical, Is.EqualTo(TownMerchantType.Blacksmith));
            Assert.That(GemSocketRules.TryResolveUnlockMerchant(kind, true, out TownMerchantType flagged), Is.True);
            Assert.That(flagged, Is.EqualTo(TownMerchantType.Blacksmith));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TryResolveUnlockMerchant_Helmet_HasNoNpcUnlock(bool isMagicWeapon)
        {
            Assert.That(GemSocketRules.TryResolveUnlockMerchant(GemSocketPieceKind.Helmet, isMagicWeapon, out TownMerchantType merchant), Is.False);
            Assert.That(merchant, Is.EqualTo(TownMerchantType.General));
        }
    }
}
#endif
