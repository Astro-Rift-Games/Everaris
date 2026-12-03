#if UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-345 T1 (S2, S4, S7): the pure helpers later units call: slot activation, the Rapidez attack interval, a composed
    /// reduction applied to a cost and the Guardián block cost of Doc 18 section 4.4.
    /// </summary>
    public sealed class GemEffectRulesTests
    {
        private const float Tolerance = 1e-5f;

        // --- Activation (S4) ------------------------------------------------------------------------------------

        [TestCase(EquipmentSlot.Helmet, WeaponSetSlot.SetA, true)]
        [TestCase(EquipmentSlot.Armor, WeaponSetSlot.SetB, true)]
        [TestCase(EquipmentSlot.Gloves, WeaponSetSlot.None, true)]
        [TestCase(EquipmentSlot.Boots, WeaponSetSlot.SetB, true)]
        [TestCase(EquipmentSlot.WeaponSetAMainHand, WeaponSetSlot.SetA, true)]
        [TestCase(EquipmentSlot.WeaponSetAOffHand, WeaponSetSlot.SetA, true)]
        [TestCase(EquipmentSlot.WeaponSetAMainHand, WeaponSetSlot.SetB, false)]
        [TestCase(EquipmentSlot.WeaponSetAOffHand, WeaponSetSlot.SetB, false)]
        [TestCase(EquipmentSlot.WeaponSetBMainHand, WeaponSetSlot.SetB, true)]
        [TestCase(EquipmentSlot.WeaponSetBOffHand, WeaponSetSlot.SetB, true)]
        [TestCase(EquipmentSlot.WeaponSetBMainHand, WeaponSetSlot.SetA, false)]
        [TestCase(EquipmentSlot.WeaponSetBOffHand, WeaponSetSlot.SetA, false)]
        [TestCase(EquipmentSlot.WeaponSetAMainHand, WeaponSetSlot.None, false)]
        [TestCase(EquipmentSlot.None, WeaponSetSlot.SetA, false)]
        public void IsSlotActive_ArmorAlways_HandSlotsOnlyForTheActiveSet(EquipmentSlot slot, WeaponSetSlot active, bool expected)
        {
            Assert.That(GemEffectRules.IsSlotActive(slot, active), Is.EqualTo(expected));
        }

        // --- Rapidez: T_final = T_base / (1 + Rapidez total) ------------------------------------------------------

        [TestCase(1.0f, 0.00f, 1.00f)]
        [TestCase(1.0f, 0.25f, 0.80f)]
        [TestCase(1.4f, 0.40f, 1.00f)]
        [TestCase(0.6f, 0.10f, 0.545454f)]
        public void AttackInterval_DividesTheBaseByOnePlusRapidez(float baseInterval, float swiftness, float expected)
        {
            Assert.That(GemEffectRules.AttackInterval(baseInterval, swiftness), Is.EqualTo(expected).Within(Tolerance));
        }

        [TestCase(-0.5f)]
        [TestCase(float.NaN)]
        public void AttackInterval_InvalidBonus_IsTreatedAsNoBonus(float invalid)
        {
            Assert.That(GemEffectRules.AttackInterval(0.8f, invalid), Is.EqualTo(0.8f).Within(Tolerance));
        }

        // --- Reduction applied to a cost --------------------------------------------------------------------------

        [TestCase(100f, 0.00f, 100f)]
        [TestCase(100f, 0.25f, 75f)]
        [TestCase(40f, 0.40f, 24f)]
        [TestCase(100f, 1.00f, 0f)]
        [TestCase(100f, 1.50f, 0f)]
        [TestCase(100f, -0.20f, 100f)]
        public void ApplyReduction_ScalesTheCost_ClampingTheReductionToZeroOrOne(float cost, float reduction, float expected)
        {
            Assert.That(GemEffectRules.ApplyReduction(cost, reduction), Is.EqualTo(expected).Within(Tolerance));
        }

        // --- Guardián block cost (S7) -----------------------------------------------------------------------------

        [Test]
        public void DefaultBlockCostCoefficient_IsOneHalf()
        {
            Assert.That(GemEffectRules.DefaultBlockCostCoefficient, Is.EqualTo(0.5f));
        }

        // Without Guardián the Doc 18 formula is untouched: ceil(incoming x 0.5 x (1 - stability)).
        [TestCase(20, 0.0f, 10)]
        [TestCase(25, 0.0f, 13)]
        [TestCase(100, 0.2f, 40)]
        [TestCase(30, 0.5f, 8)]
        [TestCase(1, 0.0f, 1)]
        [TestCase(10, 1.0f, 0)]
        public void GuardianBlockCost_WithoutGuardian_IsTheDoc18Formula(int incoming, float stability, int expected)
        {
            Assert.That(GemEffectRules.GuardianBlockCost(incoming, stability, 0f), Is.EqualTo(expected));
        }

        // Guardián is applied before the single ceil, so the cost is an integer and never rounds above the unreduced cost.
        [TestCase(25, 0.0f, 0.08f, 12)]   // 12.5 x 0.92 = 11.5 -> 12
        [TestCase(21, 0.0f, 0.08f, 10)]   // 10.5 x 0.92 = 9.66 -> 10
        [TestCase(40, 0.0f, 0.40f, 12)]   // 20 x 0.6 = 12 exactly
        [TestCase(100, 0.2f, 0.10f, 36)]  // 40 x 0.9 = 36 exactly
        [TestCase(100, 0.0f, 0.065f, 47)] // 50 x 0.935 = 46.75 -> 47
        [TestCase(1, 0.0f, 0.40f, 1)]     // 0.5 x 0.6 = 0.3 -> 1 (a block still costs something)
        public void GuardianBlockCost_AppliesGuardianBeforeTheCeil(int incoming, float stability, float guardian, int expected)
        {
            Assert.That(GemEffectRules.GuardianBlockCost(incoming, stability, guardian), Is.EqualTo(expected));
        }

        [Test]
        public void GuardianBlockCost_DiffersFromCeilingFirst_AndNeverExceedsTheUnreducedCost()
        {
            // incoming 41: ceil(20.5) = 21, then x 0.9 = 18.9 is not an integer; reducing first gives ceil(18.45) = 19.
            int reduced = GemEffectRules.GuardianBlockCost(41, 0f, 0.10f);
            int unreduced = GemEffectRules.GuardianBlockCost(41, 0f, 0f);

            Assert.That(reduced, Is.EqualTo(19));
            Assert.That(unreduced, Is.EqualTo(21));
            Assert.That(reduced, Is.LessThanOrEqualTo(unreduced));
        }

        [Test]
        public void GuardianBlockCost_UsesTheConfiguredCoefficient()
        {
            Assert.That(GemEffectRules.GuardianBlockCost(30, 0f, 0f, 1.0f), Is.EqualTo(30));
            Assert.That(GemEffectRules.GuardianBlockCost(30, 0f, 0.40f, 1.0f), Is.EqualTo(18));
            Assert.That(GemEffectRules.GuardianBlockCost(30, 0f, 0f, 0.25f), Is.EqualTo(8));
        }

        [TestCase(0)]
        [TestCase(-5)]
        public void GuardianBlockCost_NoIncomingDamage_CostsNothing(int incoming)
        {
            Assert.That(GemEffectRules.GuardianBlockCost(incoming, 0.2f, 0.1f), Is.EqualTo(0));
        }

        [Test]
        public void GuardianBlockCost_StabilityBelowZeroAndGuardianAboveOne_AreClamped()
        {
            Assert.That(GemEffectRules.GuardianBlockCost(20, -0.5f, 0f), Is.EqualTo(10));
            Assert.That(GemEffectRules.GuardianBlockCost(20, 0f, 2.0f), Is.EqualTo(0));
        }

        [Test]
        public void GuardianBlockCost_NaNStabilityOrGuardian_IsTreatedAsNone()
        {
            Assert.That(GemEffectRules.GuardianBlockCost(20, float.NaN, 0f), Is.EqualTo(10));
            Assert.That(GemEffectRules.GuardianBlockCost(20, 0f, float.NaN), Is.EqualTo(10));
        }
    }
}
#endif
