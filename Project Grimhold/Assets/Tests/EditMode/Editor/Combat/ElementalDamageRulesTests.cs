#if UNITY_INCLUDE_TESTS
using System;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;

namespace Tests.EditMode.Combat
{
    /// <summary>
    /// TASK-367 S1 to S5, the pure rules of the whole-hit model (Doc 25 section 10): an imbued weapon hit has no extra component; its
    /// amount becomes <c>D_adjusted = D_hit x affinity x (1 - resistance)</c> before the target's mitigations, and the damage type is
    /// untouched. Expected values are written out literally and never computed by the rules under test. The order against the
    /// target's mitigation chain is asserted where that chain lives, in <c>ElementalDamagePipelinePlayModeTests</c>.
    /// </summary>
    public sealed class ElementalDamageRulesTests
    {
        private static DamageRequest Hit(float amount, ImbueElement element, DamageType type = DamageType.Physical) =>
            new(new EntityId(11), new EntityId(22), amount, type, UnityEngine.Vector2.right, UnityEngine.Vector2.zero, 1,
                elementalElement: element);

        // ---- the affinity ----------------------------------------------------------------------------------------------------

        [Test]
        public void TheAffinityMultipliers_AreTwo_One_Half_AndZero()
        {
            Assert.That(ElementalDamageRules.GetAffinityMultiplier(ElementalAffinity.Vulnerable), Is.EqualTo(2f));
            Assert.That(ElementalDamageRules.GetAffinityMultiplier(ElementalAffinity.Normal), Is.EqualTo(1f));
            Assert.That(ElementalDamageRules.GetAffinityMultiplier(ElementalAffinity.Resistant), Is.EqualTo(0.5f));
            Assert.That(ElementalDamageRules.GetAffinityMultiplier(ElementalAffinity.Immune), Is.Zero);
            Assert.That(ElementalDamageRules.NormalAffinityMultiplier, Is.EqualTo(1f));
        }

        [Test]
        public void AnUndefinedAffinity_ReadsAsNormal_AndNormalIsTheZeroValue()
        {
            Assert.That(ElementalDamageRules.GetAffinityMultiplier((ElementalAffinity)42), Is.EqualTo(1f));
            Assert.That((int)ElementalAffinity.Normal, Is.Zero, "A prefab that never set the profile reads Normal for every element.");
        }

        // ---- the multiplier: affinity x (1 - resistance) --------------------------------------------------------------------------

        [TestCase(2f, 0f, 2f)]    // Vulnerable
        [TestCase(1f, 0f, 1f)]    // Normal, no resistance: the identity
        [TestCase(0.5f, 0f, 0.5f)] // Resistant
        [TestCase(0f, 0f, 0f)]    // Immune
        public void GetMultiplier_OfAnAffinityAlone_IsTheAffinityMultiplier(float affinity, float resistance, float expected) =>
            Assert.That(ElementalDamageRules.GetMultiplier(affinity, resistance), Is.EqualTo(expected));

        [TestCase(0.5f, 0.5f)]
        [TestCase(0.75f, 0.25f)]
        public void GetMultiplier_OfAResistanceAlone_IsOneMinusTheResistance(float resistance, float expected) =>
            Assert.That(ElementalDamageRules.GetMultiplier(1f, resistance), Is.EqualTo(expected));

        [Test]
        public void GetMultiplier_OfTheDefensiveImbuingResistance_IsEightyFivePercent() =>
            Assert.That(ElementalDamageRules.GetMultiplier(1f, 0.15f), Is.EqualTo(0.85f).Within(0.000001f));

        [TestCase(0.95f)]
        [TestCase(1f)]
        [TestCase(5f)]
        public void GetMultiplier_CapsTheResistanceAtSeventyFivePercent_NeverImmune(float resistance) =>
            Assert.That(ElementalDamageRules.GetMultiplier(1f, resistance), Is.EqualTo(0.25f), "S3: the cap is 75%.");

        [TestCase(-0.5f)]
        [TestCase(float.NaN)]
        public void GetMultiplier_TreatsANegativeOrNonNumericResistance_AsNone(float resistance) =>
            Assert.That(ElementalDamageRules.GetMultiplier(1f, resistance), Is.EqualTo(1f));

        [Test]
        public void GetMultiplier_CombinesAffinityAndResistance_InOneProduct() =>
            // 2 x (1 - 0.5)
            Assert.That(ElementalDamageRules.GetMultiplier(2f, 0.5f), Is.EqualTo(1f));

        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void GetMultiplier_ReadsAnInvalidAffinityAsNormal_NeverAsImmune(float affinity)
        {
            // The whole hit rides on the multiplier now: a corrupt value must not erase it. Only a real Immune (0) does.
            Assert.That(ElementalDamageRules.GetMultiplier(affinity, 0f), Is.EqualTo(1f));
            Assert.That(ElementalDamageRules.GetMultiplier(affinity, 0.5f), Is.EqualTo(0.5f));
        }

        // ---- the adjusted hit -----------------------------------------------------------------------------------------------------

        [Test]
        public void ANormalAffinityWithoutResistance_LeavesTheAmountExactlyAsItWas_FractionalHitsIncluded()
        {
            // S1: no floor, no rounding. 34.5 comes out as 34.5 (and every other amount bit for bit).
            float multiplier = ElementalDamageRules.GetMultiplier(1f, 0f);
            Assert.That(multiplier, Is.EqualTo(1f));
            foreach (float amount in new[] { 34.5f, 0.1f, 33.333f, 1f, 1e-3f, 12345.678f })
            {
                float adjusted = ElementalDamageRules.Adjust(Hit(amount, ImbueElement.Fire), multiplier).Amount;

                Assert.That(BitConverter.SingleToInt32Bits(adjusted), Is.EqualTo(BitConverter.SingleToInt32Bits(amount)), amount.ToString("R"));
            }
        }

        [TestCase(ElementalAffinity.Vulnerable, 60f)]
        [TestCase(ElementalAffinity.Normal, 30f)]
        [TestCase(ElementalAffinity.Resistant, 15f)]
        [TestCase(ElementalAffinity.Immune, 0f)]
        public void TheAffinity_ScalesTheWholeHit_OfDoc25Section10(ElementalAffinity affinity, float expected)
        {
            float multiplier = ElementalDamageRules.GetMultiplier(ElementalDamageRules.GetAffinityMultiplier(affinity), 0f);

            Assert.That(ElementalDamageRules.Adjust(Hit(30f, ImbueElement.Ice), multiplier).Amount, Is.EqualTo(expected));
        }

        [Test]
        public void TheAdjustment_DoesNotFloor_SoAHalvedOddHitKeepsItsFraction()
        {
            float resistant = ElementalDamageRules.GetMultiplier(0.5f, 0f);

            Assert.That(ElementalDamageRules.Adjust(Hit(31f, ImbueElement.Fire), resistant).Amount, Is.EqualTo(15.5f));
            Assert.That(ElementalDamageRules.Adjust(Hit(1f, ImbueElement.Fire), resistant).Amount, Is.EqualTo(0.5f), "A 1-point hit is not floored to nothing.");
        }

        [Test]
        public void TheResistance_ReducesTheHitByOneMinusResistance_WithTheCap()
        {
            Assert.That(ElementalDamageRules.Adjust(Hit(100f, ImbueElement.Fire), ElementalDamageRules.GetMultiplier(1f, 0.5f)).Amount, Is.EqualTo(50f));
            Assert.That(ElementalDamageRules.Adjust(Hit(100f, ImbueElement.Fire), ElementalDamageRules.GetMultiplier(1f, 0.75f)).Amount, Is.EqualTo(25f));
            Assert.That(ElementalDamageRules.Adjust(Hit(100f, ImbueElement.Fire), ElementalDamageRules.GetMultiplier(1f, 0.95f)).Amount, Is.EqualTo(25f),
                "Never 5, never immune: the cap is 75%.");
        }

        [Test]
        public void TheDamageType_OfAnImbuedHit_NeverChanges()
        {
            foreach (DamageType type in new[] { DamageType.Physical, DamageType.Magical, DamageType.TrueDamage })
            {
                DamageRequest adjusted = ElementalDamageRules.Adjust(Hit(40f, ImbueElement.Toxic, type), 0.5f);

                Assert.That(adjusted.DamageType, Is.EqualTo(type));
                Assert.That(adjusted.Amount, Is.EqualTo(20f));
                Assert.That(adjusted.ElementalElement, Is.EqualTo(ImbueElement.Toxic));
            }
        }

        [Test]
        public void AHitWithoutAnElementalComponent_IsNeverAdjusted_WhateverTheMultiplier()
        {
            DamageRequest plain = Hit(100f, ImbueElement.None);

            Assert.That(ElementalDamageRules.Adjust(plain, 0f).Amount, Is.EqualTo(100f), "S5: Immune does not touch a plain hit.");
            Assert.That(ElementalDamageRules.Adjust(plain, 2f).Amount, Is.EqualTo(100f));
            Assert.That(ElementalDamageRules.Adjust(plain, 0.5f).Amount, Is.EqualTo(100f));
        }

        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void AnInvalidMultiplier_LeavesTheHitAsItWas(float multiplier) =>
            Assert.That(ElementalDamageRules.Adjust(Hit(40f, ImbueElement.Fire), multiplier).Amount, Is.EqualTo(40f));

        // ---- the Specter state immunity holds on the adjusted hit --------------------------------------------------------------------

        [TestCase(SpecterStateType.Persecucion, 0f)]     // incorporeal: the physical hit passes through, element or not
        [TestCase(SpecterStateType.Desvanecimiento, 0f)] // fading: immune to everything
        [TestCase(SpecterStateType.Canalizacion, 40f)]   // manifested: Vulnerable x2 of 20
        public void ASpecter_KeepsItsStateImmunity_BecauseTheHitKeepsItsPhysicalType(SpecterStateType state, float expected)
        {
            DamageRequest adjusted = ElementalDamageRules.Adjust(Hit(20f, ImbueElement.Fire), 2f);

            Assert.That(SpecterRules.CalculateMitigatedDamage(state, adjusted.Amount, adjusted.DamageType), Is.EqualTo(expected));
        }

        // ---- the validity of a component -----------------------------------------------------------------------------------------------

        [TestCase(ImbueElement.Fire, true)]
        [TestCase(ImbueElement.Ice, true)]
        [TestCase(ImbueElement.Lightning, true)]
        [TestCase(ImbueElement.Toxic, true)]
        [TestCase(ImbueElement.None, false)]
        [TestCase((ImbueElement)99, false)]
        public void IsValidComponent_NeedsADefinedElement(ImbueElement element, bool expected) =>
            Assert.That(ElementalDamageRules.IsValidComponent(element), Is.EqualTo(expected));

        [Test]
        public void AnImbuedRequest_HasAnElementalComponent_ByItsElementAlone_IncludingFire()
        {
            // Fire is the first element: the presence check is the element, never a value that could be zero.
            foreach (ImbueElement element in new[] { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic })
            {
                DamageRequest imbued = Hit(100f, element);

                Assert.That(imbued.HasElementalComponent, Is.True, element.ToString());
                Assert.That(imbued.ElementalElement, Is.EqualTo(element));
            }

            Assert.That(Hit(100f, ImbueElement.None).HasElementalComponent, Is.False);
        }
    }
}
#endif
