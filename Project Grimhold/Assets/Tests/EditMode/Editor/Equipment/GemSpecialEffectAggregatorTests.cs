#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-346 T1 (S1, S2, S3, S5, S6): totals of the three special gems of the active pieces (Doc 25 section 9): Estabilidad
    /// composes multiplicatively up to 75%, Sanación and Recuperación add up to +50%, a special secondary effect of a Perfect gem
    /// counts at 100% and the conventional totals are untouched.
    /// </summary>
    public sealed class GemSpecialEffectAggregatorTests
    {
        private const float Tolerance = 1e-6f;
        private const string InstanceId = "0123456789abcdef01234567";

        private readonly List<Object> _created = new();
        private readonly Dictionary<string, LootDefinition> _catalog = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--) Object.DestroyImmediate(_created[i]);
            _created.Clear();
            _catalog.Clear();
        }

        // --- Estabilidad: reduction = min(75%, 1 - 0.75^n) --------------------------------------------------------

        [TestCase(0, 0f)]
        [TestCase(1, 0.25f)]
        [TestCase(2, 0.4375f)]
        [TestCase(3, 0.578125f)]
        [TestCase(4, 0.68359375f)]
        [TestCase(5, 0.75f)]
        public void Stability_ComposesMultiplicatively_AndIsCappedAtSeventyFivePercent(int gems, float expected)
        {
            GemEffectTotals totals = Aggregate(Chest(Repeat(GemType.Stability, GemSize.Gem, gems)), WeaponSetSlot.SetA);

            Assert.That(totals.StabilityReduction, Is.EqualTo(expected).Within(Tolerance));
        }

        [Test]
        public void Stability_BeyondTheCap_StaysAtSeventyFivePercent()
        {
            Dictionary<EquipmentSlot, GemSocketSet> equipped = Chest(Repeat(GemType.Stability, GemSize.Gem, 5));
            equipped[EquipmentSlot.Boots] = Sockets(GemSocketPieceKind.Boots, Repeat(GemType.Stability, GemSize.Gem, 2));

            Assert.That(Aggregate(equipped, WeaponSetSlot.SetA).StabilityReduction, Is.EqualTo(0.75f).Within(Tolerance));
        }

        [Test]
        public void Stability_ExactlyAtTheCap_IsKept()
        {
            GemEffectTable table = TableWith(new GemSpecialEffectValues(0.75f, 0.25f, 0.25f), GemEffectCaps.Default);

            GemEffectTotals totals = GemEffectAggregator.Aggregate(Chest(Gem(GemType.Stability, GemSize.Gem)), WeaponSetSlot.SetA, Resolve, table);

            Assert.That(totals.StabilityReduction, Is.EqualTo(0.75f).Within(Tolerance));
        }

        // --- Sanación and Recuperación: additive, capped at +50% ---------------------------------------------------

        [TestCase(0, 0f)]
        [TestCase(1, 0.25f)]
        [TestCase(2, 0.50f)]
        [TestCase(3, 0.50f)]
        [TestCase(5, 0.50f)]
        public void Healing_AddsUp_AndIsCappedAtFiftyPercent(int gems, float expected)
        {
            GemEffectTotals totals = Aggregate(Chest(Repeat(GemType.Healing, GemSize.Gem, gems)), WeaponSetSlot.SetA);

            Assert.That(totals.HealingBonus, Is.EqualTo(expected).Within(Tolerance));
        }

        [TestCase(0, 0f)]
        [TestCase(1, 0.25f)]
        [TestCase(2, 0.50f)]
        [TestCase(3, 0.50f)]
        [TestCase(5, 0.50f)]
        public void Recovery_AddsUp_AndIsCappedAtFiftyPercent(int gems, float expected)
        {
            GemEffectTotals totals = Aggregate(Chest(Repeat(GemType.Recovery, GemSize.Gem, gems)), WeaponSetSlot.SetA);

            Assert.That(totals.RecoveryBonus, Is.EqualTo(expected).Within(Tolerance));
        }

        [Test]
        public void EachSpecialGem_AffectsOnlyItsOwnTotal()
        {
            GemEffectTotals stability = Aggregate(Chest(Gem(GemType.Stability, GemSize.Gem)), WeaponSetSlot.SetA);
            GemEffectTotals healing = Aggregate(Chest(Gem(GemType.Healing, GemSize.Gem)), WeaponSetSlot.SetA);
            GemEffectTotals recovery = Aggregate(Chest(Gem(GemType.Recovery, GemSize.Gem)), WeaponSetSlot.SetA);

            Assert.That(stability, Is.EqualTo(new GemEffectTotals(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.25f, 0f, 0f)));
            Assert.That(healing, Is.EqualTo(new GemEffectTotals(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.25f, 0f)));
            Assert.That(recovery, Is.EqualTo(new GemEffectTotals(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.25f)));
        }

        // --- Gems -> totals -> multipliers (S1, S2, S3, S5) ---------------------------------------------------------

        [TestCase(0, 1.0f)]
        [TestCase(1, 0.75f)]
        [TestCase(2, 0.5625f)]
        [TestCase(3, 0.421875f)]
        [TestCase(7, 0.25f)]
        public void StabilityGems_ShrinkTheKnockbackDisplacement_DownToTheFloor(int gems, float expectedFactor)
        {
            Dictionary<EquipmentSlot, GemSocketSet> equipped = Chest(Repeat(GemType.Stability, GemSize.Gem, System.Math.Min(gems, 5)));
            if (gems > 5) equipped[EquipmentSlot.Boots] = Sockets(GemSocketPieceKind.Boots, Repeat(GemType.Stability, GemSize.Gem, gems - 5));

            GemEffectTotals totals = Aggregate(equipped, WeaponSetSlot.SetA);

            Assert.That(GemEffectRules.KnockbackDisplacementFactor(totals.StabilityReduction), Is.EqualTo(expectedFactor).Within(Tolerance));
        }

        [TestCase(0, 1.00f)]
        [TestCase(1, 1.25f)]
        [TestCase(2, 1.50f)]
        [TestCase(3, 1.50f)]
        public void HealingAndRecoveryGems_RaiseTheirMultiplier_UpToTheCap(int gems, float expected)
        {
            GemEffectTotals healing = Aggregate(Chest(Repeat(GemType.Healing, GemSize.Gem, gems)), WeaponSetSlot.SetA);
            GemEffectTotals recovery = Aggregate(Chest(Repeat(GemType.Recovery, GemSize.Gem, gems)), WeaponSetSlot.SetA);

            Assert.That(GemEffectRules.ReceivedHealingMultiplier(healing.HealingBonus), Is.EqualTo(expected).Within(Tolerance));
            Assert.That(GemEffectRules.ConsumableStaminaMultiplier(recovery.RecoveryBonus), Is.EqualTo(expected).Within(Tolerance));
        }

        // --- Configuration ---------------------------------------------------------------------------------------

        [Test]
        public void ConfiguredPerGemValues_AndCaps_ReplaceTheBaseline()
        {
            GemEffectTable table = TableWith(new GemSpecialEffectValues(0.10f, 0.05f, 0.20f),
                new GemEffectCaps(0.4f, 0.2f, 0.4f, 0.4f, 0.15f, 0.08f, 0.50f));
            Dictionary<EquipmentSlot, GemSocketSet> equipped = Chest(Gem(GemType.Stability, GemSize.Gem), Gem(GemType.Stability, GemSize.Gem),
                Gem(GemType.Healing, GemSize.Gem), Gem(GemType.Healing, GemSize.Gem), Gem(GemType.Recovery, GemSize.Gem));

            GemEffectTotals totals = GemEffectAggregator.Aggregate(equipped, WeaponSetSlot.SetA, Resolve, table);

            Assert.That(totals.StabilityReduction, Is.EqualTo(0.15f).Within(Tolerance), "1 - 0.9^2 = 0.19 is capped at the configured 0.15.");
            Assert.That(totals.HealingBonus, Is.EqualTo(0.08f).Within(Tolerance), "2 x 0.05 = 0.10 is capped at the configured 0.08.");
            Assert.That(totals.RecoveryBonus, Is.EqualTo(0.20f).Within(Tolerance));
        }

        // --- Pieces and activation --------------------------------------------------------------------------------

        [Test]
        public void SpecialGems_OfDifferentPieces_ComposeTogether()
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Helmet] = Sockets(GemSocketPieceKind.Helmet, Gem(GemType.Stability, GemSize.Gem)),
                [EquipmentSlot.Gloves] = Sockets(GemSocketPieceKind.Gloves, Gem(GemType.Healing, GemSize.Gem)),
                [EquipmentSlot.Boots] = Sockets(GemSocketPieceKind.Boots, Gem(GemType.Stability, GemSize.Gem), Gem(GemType.Recovery, GemSize.Gem))
            };

            GemEffectTotals totals = Aggregate(equipped, WeaponSetSlot.SetA);

            Assert.That(totals.StabilityReduction, Is.EqualTo(0.4375f).Within(Tolerance));
            Assert.That(totals.HealingBonus, Is.EqualTo(0.25f).Within(Tolerance));
            Assert.That(totals.RecoveryBonus, Is.EqualTo(0.25f).Within(Tolerance));
        }

        [TestCase(WeaponSetSlot.SetA, 0.25f)]
        [TestCase(WeaponSetSlot.SetB, 0f)]
        [TestCase(WeaponSetSlot.None, 0f)]
        public void SpecialGems_OfAWeaponSet_CountOnlyWhileThatSetIsActive(WeaponSetSlot active, float expectedHealing)
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.WeaponSetAOffHand] = Sockets(GemSocketPieceKind.Shield, Gem(GemType.Healing, GemSize.Gem))
            };

            Assert.That(Aggregate(equipped, active).HealingBonus, Is.EqualTo(expectedHealing).Within(Tolerance));
        }

        // --- S5: without the gem nothing changes; conventional totals are untouched ------------------------------

        [Test]
        public void WithoutSpecialGems_TheSpecialTotalsAreZero_ForNoEquipmentAndForConventionalGems()
        {
            GemEffectTotals conventional = Aggregate(Chest(Gem(GemType.Swiftness, GemSize.Perfect), Gem(GemType.Fortitude, GemSize.Gem)), WeaponSetSlot.SetA);

            Assert.That(conventional.StabilityReduction, Is.EqualTo(0f));
            Assert.That(conventional.HealingBonus, Is.EqualTo(0f));
            Assert.That(conventional.RecoveryBonus, Is.EqualTo(0f));
            Assert.That(Aggregate(null, WeaponSetSlot.SetA), Is.EqualTo(GemEffectTotals.None));
        }

        [Test]
        public void SpecialGems_DoNotChangeTheConventionalTotals()
        {
            Dictionary<EquipmentSlot, GemSocketSet> conventionalOnly = Chest(Gem(GemType.Swiftness, GemSize.Perfect), Gem(GemType.Fortitude, GemSize.Gem),
                Gem(GemType.PhysicalProtection, GemSize.Shard));
            Dictionary<EquipmentSlot, GemSocketSet> withSpecials = Chest(Gem(GemType.Swiftness, GemSize.Perfect), Gem(GemType.Fortitude, GemSize.Gem),
                Gem(GemType.PhysicalProtection, GemSize.Shard), Gem(GemType.Stability, GemSize.Gem), Gem(GemType.Healing, GemSize.Gem));

            GemEffectTotals baseline = Aggregate(conventionalOnly, WeaponSetSlot.SetA);
            GemEffectTotals combined = Aggregate(withSpecials, WeaponSetSlot.SetA);

            Assert.That(combined.MaxHealthBonus, Is.EqualTo(baseline.MaxHealthBonus));
            Assert.That(combined.MaxStaminaBonus, Is.EqualTo(baseline.MaxStaminaBonus));
            Assert.That(combined.MaxManaBonus, Is.EqualTo(baseline.MaxManaBonus));
            Assert.That(combined.AttackSpeedBonus, Is.EqualTo(baseline.AttackSpeedBonus));
            Assert.That(combined.SprintSpeedBonus, Is.EqualTo(baseline.SprintSpeedBonus));
            Assert.That(combined.PhysicalProtection, Is.EqualTo(baseline.PhysicalProtection));
            Assert.That(combined.MagicProtection, Is.EqualTo(baseline.MagicProtection));
            Assert.That(combined.GuardianReduction, Is.EqualTo(baseline.GuardianReduction));
            Assert.That(combined.FocusReduction, Is.EqualTo(baseline.FocusReduction));
            Assert.That(combined.StabilityReduction, Is.EqualTo(0.25f).Within(Tolerance));
            Assert.That(combined.HealingBonus, Is.EqualTo(0.25f).Within(Tolerance));
        }

        // --- S6 / Doc 25 section 5: a special secondary effect of a Perfect gem counts at 100% ---------------------

        [TestCase(GemType.Stability, 0.25f, 0f, 0f)]
        [TestCase(GemType.Healing, 0f, 0.25f, 0f)]
        [TestCase(GemType.Recovery, 0f, 0f, 0.25f)]
        public void APerfectGem_WithASpecialSecondary_CountsItAtOneHundredPercent_AsOneGem(GemType secondary, float stability, float healing, float recovery)
        {
            Dictionary<EquipmentSlot, GemSocketSet> equipped = Chest(GemWithSecondary(GemType.Swiftness, GemSize.Perfect, secondary));

            GemEffectTotals totals = Aggregate(equipped, WeaponSetSlot.SetA);

            Assert.That(totals.StabilityReduction, Is.EqualTo(stability).Within(Tolerance));
            Assert.That(totals.HealingBonus, Is.EqualTo(healing).Within(Tolerance));
            Assert.That(totals.RecoveryBonus, Is.EqualTo(recovery).Within(Tolerance));
            Assert.That(totals.AttackSpeedBonus, Is.EqualTo(0.10f).Within(Tolerance), "The primary conventional effect stays at 100%.");
        }

        [Test]
        public void ASpecialSecondary_AndASocketedSpecialGem_CountAsTwoGems()
        {
            Dictionary<EquipmentSlot, GemSocketSet> equipped =
                Chest(GemWithSecondary(GemType.Fortitude, GemSize.Perfect, GemType.Stability), Gem(GemType.Stability, GemSize.Gem));

            Assert.That(Aggregate(equipped, WeaponSetSlot.SetA).StabilityReduction, Is.EqualTo(0.4375f).Within(Tolerance));
        }

        [Test]
        public void ASpecialSecondary_OfAnInactiveWeaponSet_IsIgnored()
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.WeaponSetBMainHand] =
                    Sockets(GemSocketPieceKind.Weapon, GemWithSecondary(GemType.Swiftness, GemSize.Perfect, GemType.Healing))
            };

            Assert.That(Aggregate(equipped, WeaponSetSlot.SetA).HealingBonus, Is.EqualTo(0f));
            Assert.That(Aggregate(equipped, WeaponSetSlot.SetB).HealingBonus, Is.EqualTo(0.25f).Within(Tolerance));
        }

        [Test]
        public void ASecondaryEffect_OnANonPerfectGem_IsIgnored()
        {
            Dictionary<EquipmentSlot, GemSocketSet> equipped = Chest(GemWithSecondary(GemType.Swiftness, GemSize.Gem, GemType.Healing));

            Assert.That(Aggregate(equipped, WeaponSetSlot.SetA).HealingBonus, Is.EqualTo(0f));
        }

        [Test]
        public void AConventionalSecondary_AddsNoSpecialEffect()
        {
            Dictionary<EquipmentSlot, GemSocketSet> equipped = Chest(GemWithSecondary(GemType.Swiftness, GemSize.Perfect, GemType.Fortitude));

            GemEffectTotals totals = Aggregate(equipped, WeaponSetSlot.SetA);

            Assert.That(totals.StabilityReduction, Is.EqualTo(0f));
            Assert.That(totals.HealingBonus, Is.EqualTo(0f));
            Assert.That(totals.RecoveryBonus, Is.EqualTo(0f));
        }

        [Test]
        public void ASpecialGem_OfAnInvalidSize_IsNotACatalogGem_AndCountsForNothing()
        {
            GemDefinition invalid = GemTestFactory.CreateDefinition(GemType.Stability, GemSize.Perfect);
            LootDefinition loot = GemTestFactory.CreateLoot("GEM_STABILITY_PERFECT", "Invalid special gem", invalid);
            _created.Add(invalid);
            _created.Add(loot);
            _catalog[loot.LootId.Value] = loot;
            Dictionary<EquipmentSlot, GemSocketSet> equipped = Chest(Occupied(loot, default));

            Assert.That(Aggregate(equipped, WeaponSetSlot.SetA).StabilityReduction, Is.EqualTo(0f));
        }

        // --- Helpers --------------------------------------------------------------------------------------------

        private GemEffectTotals Aggregate(IReadOnlyDictionary<EquipmentSlot, GemSocketSet> equipped, WeaponSetSlot active) =>
            GemEffectAggregator.Aggregate(equipped, active, Resolve, GemEffectTable.Default);

        private LootDefinition Resolve(LootId id) => _catalog.TryGetValue(id.Value, out LootDefinition loot) ? loot : null;

        private WeaponGemSocket Gem(GemType type, GemSize size) => Occupied(LootOf(type, size), default);

        private WeaponGemSocket GemWithSecondary(GemType type, GemSize size, GemType secondary)
        {
            Assert.That(GemInstance.TryCreate(InstanceId, GemOrigin.Town, secondary, out GemInstance instance, out string error), Is.True, error);
            return Occupied(LootOf(type, size), instance);
        }

        private LootDefinition LootOf(GemType type, GemSize size)
        {
            GemCatalogRules.TryGetEntry(type, size, out GemCatalogEntry entry);
            if (_catalog.TryGetValue(entry.Id, out LootDefinition loot)) return loot;
            loot = GemTestFactory.CreateLoot(type, size, out GemDefinition gem);
            _created.Add(loot);
            _created.Add(gem);
            _catalog[entry.Id] = loot;
            return loot;
        }

        private static WeaponGemSocket Occupied(LootDefinition loot, GemInstance instance)
        {
            Assert.That(WeaponGemSocket.TryCreateOccupied(loot.LootId, instance, out WeaponGemSocket socket, out string error), Is.True, error);
            return socket;
        }

        private WeaponGemSocket[] Repeat(GemType type, GemSize size, int count)
        {
            var sockets = new WeaponGemSocket[count];
            for (int i = 0; i < count; i++) sockets[i] = Gem(type, size);
            return sockets;
        }

        private static Dictionary<EquipmentSlot, GemSocketSet> Chest(params WeaponGemSocket[] sockets) =>
            new() { [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest, sockets) };

        private static GemSocketSet Sockets(GemSocketPieceKind kind, params WeaponGemSocket[] sockets)
        {
            Assert.That(GemSocketSet.TryCreate(kind, sockets, out GemSocketSet set, out string error), Is.True, error);
            return set;
        }

        private static GemEffectTable TableWith(GemSpecialEffectValues special, GemEffectCaps caps)
        {
            Assert.That(GemEffectTable.TryCreate(GemEffectTable.Default.Values, caps, special, out GemEffectTable table, out string error), Is.True, error);
            return table;
        }
    }
}
#endif
