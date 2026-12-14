#if UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Combat
{
    public sealed class ShieldBlockAndGuardBreakTests
    {
        private readonly System.Collections.Generic.List<Object> _created = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null)
                {
                    Object.DestroyImmediate(_created[i]);
                }
            }
            _created.Clear();
        }

        [TestCase(0.45f, 0.20f, 0.20f, 90f, 0.80f, 0.75f, 40f, DamageType.Physical, 22f, 16)]   // Buckler Physical: ceil(40*0.5*(1-0.2)) = 16
        [TestCase(0.45f, 0.20f, 0.20f, 90f, 0.80f, 0.75f, 40f, DamageType.Magical, 32f, 16)]    // Buckler Magical
        [TestCase(0.65f, 0.35f, 0.40f, 120f, 0.60f, 0.50f, 50f, DamageType.Physical, 17.5f, 15)] // Heater Physical: ceil(50*0.5*(1-0.4)) = 15
        [TestCase(0.65f, 0.35f, 0.40f, 120f, 0.60f, 0.50f, 50f, DamageType.Magical, 32.5f, 15)]  // Heater Magical
        [TestCase(0.85f, 0.35f, 0.60f, 150f, 0.40f, 0.25f, 50f, DamageType.Physical, 7.5f, 10)]  // Tower Physical: ceil(50*0.5*(1-0.6)) = 10
        [TestCase(0.85f, 0.35f, 0.60f, 150f, 0.40f, 0.25f, 50f, DamageType.Magical, 32.5f, 10)]  // Tower Magical
        public void ResolveHit_AppliesPhysicalAndMagicalAbsorptionAndStaminaCostForAllBaselines(
            float physicalAbsorption,
            float magicalAbsorption,
            float guardStability,
            float coneDegrees,
            float movementMultiplier,
            float regenMultiplier,
            float incomingDamage,
            DamageType damageType,
            float expectedRemainingDamage,
            int expectedCost)
        {
            ShieldDefinition shield = CreateShield(
                physicalAbsorption,
                magicalAbsorption,
                guardStability,
                coneDegrees,
                movementMultiplier,
                regenMultiplier);

            ShieldBlockResolution resolution = ShieldDefenseMath.ResolveHit(
                incomingDamage,
                damageType,
                shield,
                Vector2.right,
                Vector2.left,
                availableStamina: 100f,
                guardianReduction: 0f);

            Assert.That(resolution.Outcome, Is.EqualTo(ShieldBlockOutcome.Blocked));
            Assert.That(resolution.TriggeredGuardBreak, Is.False);
            Assert.That(resolution.RemainingDamage, Is.EqualTo(expectedRemainingDamage).Within(0.001f));
            Assert.That(resolution.StaminaCost, Is.EqualTo(expectedCost));
            Assert.That(resolution.ResultingStamina, Is.EqualTo(100f - expectedCost).Within(0.001f));
        }

        [Test]
        public void CalculateBlockStaminaCost_CeilsAndComposesGuardianMultiplicativelyBeforeCeiling()
        {
            // Doc 18 §4.4: 35 * 0.5 * (1 - 0.40) = 10.5 -> ceil = 11
            Assert.That(ShieldDefenseMath.CalculateBlockStaminaCost(35f, 0.40f, 0f), Is.EqualTo(11));

            // Global cost coefficient parameterization (e.g. 0.8 instead of 0.5): 35 * 0.8 * 0.6 = 16.8 -> 17
            Assert.That(ShieldDefenseMath.CalculateBlockStaminaCost(35f, 0.40f, 0f, costCoefficient: 0.8f), Is.EqualTo(17));

            // Doc 25 §8 + GemEffectRules: 35 * 0.5 * (1 - 0.40) * (1 - 0.20 Guardián) = 8.4 -> ceil = 9
            Assert.That(ShieldDefenseMath.CalculateBlockStaminaCost(35f, 0.40f, 0.20f), Is.EqualTo(9));
            Assert.That(
                ShieldDefenseMath.CalculateBlockStaminaCost(35f, 0.40f, 0.20f),
                Is.EqualTo(GemEffectRules.GuardianBlockCost(35, 0.40f, 0.20f)));
        }

        [Test]
        public void ResolveHit_OutsideDefensiveArc_ResolvesFullDamageWithoutCostOrGuardBreak()
        {
            ShieldDefinition shield = CreateShield(0.65f, 0.35f, 0.40f, 120f, 0.60f, 0.50f);

            // Attack from behind (facing right, attack moving right): 0 Stamina available, still NOT a Guard Break.
            ShieldBlockResolution resolution = ShieldDefenseMath.ResolveHit(
                50f,
                DamageType.Physical,
                shield,
                Vector2.right,
                Vector2.right,
                availableStamina: 0f,
                guardianReduction: 0f);

            Assert.That(resolution.Outcome, Is.EqualTo(ShieldBlockOutcome.NotBlocked));
            Assert.That(resolution.TriggeredGuardBreak, Is.False);
            Assert.That(resolution.RemainingDamage, Is.EqualTo(50f));
            Assert.That(resolution.StaminaCost, Is.Zero);
            Assert.That(resolution.ResultingStamina, Is.Zero);
        }

        [Test]
        public void ResolveHit_ExactStaminaLeavesZeroWithoutGuardBreak_InsufficientTriggersGuardBreak()
        {
            ShieldDefinition shield = CreateShield(0.65f, 0.35f, 0.40f, 120f, 0.60f, 0.50f);
            // Incoming 50 physical -> cost = 15

            ShieldBlockResolution exact = ShieldDefenseMath.ResolveHit(
                50f, DamageType.Physical, shield, Vector2.up, Vector2.down, availableStamina: 15f, guardianReduction: 0f);
            Assert.That(exact.Outcome, Is.EqualTo(ShieldBlockOutcome.Blocked));
            Assert.That(exact.TriggeredGuardBreak, Is.False);
            Assert.That(exact.ResultingStamina, Is.Zero);
            Assert.That(exact.RemainingDamage, Is.EqualTo(17.5f).Within(0.001f));

            ShieldBlockResolution insufficient = ShieldDefenseMath.ResolveHit(
                50f, DamageType.Physical, shield, Vector2.up, Vector2.down, availableStamina: 14.9f, guardianReduction: 0f);
            Assert.That(insufficient.Outcome, Is.EqualTo(ShieldBlockOutcome.GuardBroken));
            Assert.That(insufficient.TriggeredGuardBreak, Is.True);
            Assert.That(insufficient.ResultingStamina, Is.Zero);
            Assert.That(insufficient.RemainingDamage, Is.EqualTo(50f));
        }

        [Test]
        public void StaminaResourceRules_BlockSpendExactZeroDoesNotExhaust_InsufficientTriggersGuardBreak()
        {
            bool paid = StaminaResourceRules.TryResolveBlockSpend(15f, 15f, out float afterExact, out bool guardBrokenExact);
            Assert.That(paid, Is.True);
            Assert.That(afterExact, Is.Zero);
            Assert.That(guardBrokenExact, Is.False);

            // Regular TrySpend semantics for Guard Break trigger vs exact 0
            bool broken = StaminaResourceRules.TryResolveBlockSpend(14f, 15f, out float afterFail, out bool guardBrokenFail);
            Assert.That(broken, Is.False);
            Assert.That(afterFail, Is.Zero);
            Assert.That(guardBrokenFail, Is.True);
        }

        [Test]
        public void KnockbackRules_AreIndependentOfGuardStability()
        {
            float effectivePower = KnockbackRules.ComputeEffectivePower(originalPower: 8f, resistance: 2f);
            float factorWithoutGem = GemEffectRules.KnockbackDisplacementFactor(0f);
            Assert.That(effectivePower, Is.EqualTo(6f).Within(0.0001f));
            Assert.That(effectivePower * factorWithoutGem, Is.EqualTo(6f).Within(0.0001f));
        }

        private ShieldDefinition CreateShield(
            float physical,
            float magical,
            float stability,
            float cone,
            float moveMult,
            float regenMult)
        {
            var shield = ScriptableObject.CreateInstance<ShieldDefinition>();
            _created.Add(shield);
            shield.ConfigureForTest(physical, magical, stability, cone, moveMult, regenMult);
            Assert.That(shield.TryValidate(out string error), Is.True, error);
            return shield;
        }
    }
}
#endif
