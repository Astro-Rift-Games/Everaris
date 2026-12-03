#if UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-346 T1 (S1, S2, S3, S5): the pure multipliers the runtime units apply for the special gems (Doc 25 section 9):
    /// knockback displacement factor (Estabilidad), received healing multiplier (Sanación) and consumable Stamina multiplier
    /// (Recuperación). Zero gems must return the value unchanged, bit for bit.
    /// </summary>
    public sealed class GemSpecialEffectRulesTests
    {
        private const float Tolerance = 1e-6f;

        // --- Estabilidad: factor = 1 - min(75%, 1 - 0.75^n) = max(0.25, 0.75^n) -----------------------------------

        [TestCase(0.0f, 1.0f)]
        [TestCase(0.25f, 0.75f)]
        [TestCase(0.4375f, 0.5625f)]
        [TestCase(0.578125f, 0.421875f)]
        [TestCase(0.75f, 0.25f)]
        public void KnockbackDisplacementFactor_IsWhatRemainsAfterTheReduction(float reduction, float expected)
        {
            Assert.That(GemEffectRules.KnockbackDisplacementFactor(reduction), Is.EqualTo(expected).Within(Tolerance));
        }

        [Test]
        public void KnockbackDisplacementFactor_WithoutTheGem_IsExactlyOne_AndLeavesTheDisplacementUntouched()
        {
            float factor = GemEffectRules.KnockbackDisplacementFactor(0f);

            Assert.That(factor, Is.EqualTo(1f));
            Assert.That(7.3f * factor, Is.EqualTo(7.3f));
        }

        [TestCase(-0.5f, 1f)]
        [TestCase(float.NaN, 1f)]
        [TestCase(1.5f, 0f)]
        public void KnockbackDisplacementFactor_InvalidReduction_IsHeldBetweenZeroAndOne(float invalid, float expected)
        {
            Assert.That(GemEffectRules.KnockbackDisplacementFactor(invalid), Is.EqualTo(expected));
        }

        // --- Sanación: multiplier = 1 + min(50%, 25% x n) -------------------------------------------------------

        [TestCase(0.00f, 1.00f)]
        [TestCase(0.25f, 1.25f)]
        [TestCase(0.50f, 1.50f)]
        public void ReceivedHealingMultiplier_AddsTheBonusToOne(float bonus, float expected)
        {
            Assert.That(GemEffectRules.ReceivedHealingMultiplier(bonus), Is.EqualTo(expected).Within(Tolerance));
        }

        [Test]
        public void ReceivedHealingMultiplier_WithoutTheGem_IsExactlyOne_AndLeavesTheHealingUntouched()
        {
            float multiplier = GemEffectRules.ReceivedHealingMultiplier(0f);

            Assert.That(multiplier, Is.EqualTo(1f));
            Assert.That(35f * multiplier, Is.EqualTo(35f));
        }

        [TestCase(-0.5f)]
        [TestCase(float.NaN)]
        public void ReceivedHealingMultiplier_InvalidBonus_IsTreatedAsNoBonus(float invalid)
        {
            Assert.That(GemEffectRules.ReceivedHealingMultiplier(invalid), Is.EqualTo(1f));
        }

        // --- Recuperación: multiplier = 1 + min(50%, 25% x n) ---------------------------------------------------

        [TestCase(0.00f, 1.00f)]
        [TestCase(0.25f, 1.25f)]
        [TestCase(0.50f, 1.50f)]
        public void ConsumableStaminaMultiplier_AddsTheBonusToOne(float bonus, float expected)
        {
            Assert.That(GemEffectRules.ConsumableStaminaMultiplier(bonus), Is.EqualTo(expected).Within(Tolerance));
        }

        [Test]
        public void ConsumableStaminaMultiplier_WithoutTheGem_IsExactlyOne_AndLeavesTheRestoredStaminaUntouched()
        {
            float multiplier = GemEffectRules.ConsumableStaminaMultiplier(0f);

            Assert.That(multiplier, Is.EqualTo(1f));
            Assert.That(40f * multiplier, Is.EqualTo(40f));
        }

        [TestCase(-0.5f)]
        [TestCase(float.NaN)]
        public void ConsumableStaminaMultiplier_InvalidBonus_IsTreatedAsNoBonus(float invalid)
        {
            Assert.That(GemEffectRules.ConsumableStaminaMultiplier(invalid), Is.EqualTo(1f));
        }

        // --- Preserve: the existing helpers keep their behavior ---------------------------------------------------

        [Test]
        public void ExistingHelpers_KeepTheirBehavior()
        {
            Assert.That(GemEffectRules.AttackInterval(1.4f, 0.40f), Is.EqualTo(1.0f).Within(Tolerance));
            Assert.That(GemEffectRules.ApplyReduction(100f, 0.25f), Is.EqualTo(75f).Within(Tolerance));
            Assert.That(GemEffectRules.GuardianBlockCost(20, 0f, 0f), Is.EqualTo(10));
        }
    }
}
#endif
