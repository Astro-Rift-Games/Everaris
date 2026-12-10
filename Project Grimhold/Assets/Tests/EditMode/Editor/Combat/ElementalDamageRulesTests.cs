#if UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Combat
{
    /// <summary>
    /// TASK-348 S3 and S4, TASK-363 D3: the pure elemental damage rules. D_elem = floor(D_hit_base x percent x affinity x (1 - resistance)),
    /// the floor of assumption A1. Imbuings have no levels: the percent is the single interim weapon constant (12%, until TASK-367
    /// redefines the weapon damage). Expected values are written out literally and never computed by the rules under test.
    /// </summary>
    public sealed class ElementalDamageRulesTests
    {
        // ---- the elemental base ------------------------------------------------------------------------------------------

        [Test]
        public void ElementalBase_IsTheHitAmountTimesTheInterimWeaponPercentage()
        {
            Assert.That(ElementalDamageRules.GetElementalBase(100f), Is.EqualTo(12f).Within(0.0001f));
            Assert.That(ElementalDamageRules.GetElementalBase(25f), Is.EqualTo(3f).Within(0.0001f),
                "The base is not rounded: the floor is the target's, after affinity and resistance.");
            Assert.That(GemImbuingRules.WeaponImbueDamagePercent, Is.EqualTo(0.12f));
        }

        [TestCase(0f)]
        [TestCase(-10f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void ElementalBase_OfAnInvalidHitAmount_IsZero(float amount) =>
            Assert.That(ElementalDamageRules.GetElementalBase(amount), Is.Zero);

        // ---- the affinity ----------------------------------------------------------------------------------------------------

        [TestCase(ElementalAffinity.Vulnerable, 24f)]
        [TestCase(ElementalAffinity.Normal, 12f)]
        [TestCase(ElementalAffinity.Resistant, 6f)]
        [TestCase(ElementalAffinity.Immune, 0f)]
        public void Resolve_AppliesTheAffinityMultiplier_OfDoc25Section10(ElementalAffinity affinity, float expected) =>
            Assert.That(ElementalDamageRules.Resolve(100f, ElementalDamageRules.GetAffinityMultiplier(affinity), 0f), Is.EqualTo(expected));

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

        // ---- the floor ---------------------------------------------------------------------------------------------------------

        [TestCase(9f, 1f)]    // 1.08
        [TestCase(8f, 0f)]    // 0.96
        [TestCase(37f, 4f)]   // 4.44
        [TestCase(1f, 0f)]    // 0.12
        public void Resolve_FloorsTheResult_NeverRoundsIt(float hit, float expected) =>
            Assert.That(ElementalDamageRules.Resolve(hit, 1f, 0f), Is.EqualTo(expected));

        [Test]
        public void Resolve_NeverDropsAUnit_WhenTheDecimalProductIsAnExactInteger()
        {
            // Exact integers in decimal that a float or double product can leave a hair under.
            Assert.That(ElementalDamageRules.Resolve(25f, 1f, 0f), Is.EqualTo(3f), "25 x 12%");
            Assert.That(ElementalDamageRules.Resolve(50f, 1f, 0f), Is.EqualTo(6f), "50 x 12%");
            Assert.That(ElementalDamageRules.Resolve(25f, 2f, 0f), Is.EqualTo(6f), "25 x 12% x 2");
            Assert.That(ElementalDamageRules.Resolve(100f, 1f, 0.5f), Is.EqualTo(6f), "100 x 12% x 50%");
        }

        [Test]
        public void Resolve_MatchesExactIntegerArithmetic_ForEveryHitAmountAndAffinity()
        {
            // The same product in integers: amount x 12 x multiplier, over 100 (and 2 for the half multiplier).
            for (int amount = 1; amount <= 400; amount++)
            {
                Assert.That(ElementalDamageRules.Resolve(amount, 1f, 0f), Is.EqualTo(amount * 12 / 100), $"{amount} Normal");
                Assert.That(ElementalDamageRules.Resolve(amount, 2f, 0f), Is.EqualTo(amount * 12 * 2 / 100), $"{amount} Vulnerable");
                Assert.That(ElementalDamageRules.Resolve(amount, 0.5f, 0f), Is.EqualTo(amount * 12 / 200), $"{amount} Resistant");
                Assert.That(ElementalDamageRules.Resolve(amount, 0f, 0f), Is.Zero, $"{amount} Immune");
            }
        }

        // ---- the resistance -------------------------------------------------------------------------------------------------------

        [TestCase(0f, 12f)]
        [TestCase(0.5f, 6f)]
        [TestCase(0.75f, 3f)]
        public void Resolve_ReducesTheResultByTheResistance(float resistance, float expected) =>
            Assert.That(ElementalDamageRules.Resolve(100f, 1f, resistance), Is.EqualTo(expected));

        [Test]
        public void Resolve_ClampsAResistanceAboveTheCap_ToSeventyFivePercent() =>
            Assert.That(ElementalDamageRules.Resolve(100f, 1f, 0.95f), Is.EqualTo(3f), "Never 0.6, never immune: the cap is 75%.");

        [TestCase(-0.5f)]
        [TestCase(float.NaN)]
        public void Resolve_TreatsANegativeOrNonNumericResistance_AsNone(float resistance) =>
            Assert.That(ElementalDamageRules.Resolve(100f, 1f, resistance), Is.EqualTo(12f));

        [Test]
        public void Resolve_CombinesAffinityAndResistance_InOneProduct() =>
            // 100 x 12% x 2 x (1 - 0.5) = 12
            Assert.That(ElementalDamageRules.Resolve(100f, 2f, 0.5f), Is.EqualTo(12f));

        // ---- zero and invalid inputs -------------------------------------------------------------------------------------------------

        [TestCase(0f)]
        [TestCase(-5f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void Resolve_OfAnInvalidHitAmount_IsZero(float hit) =>
            Assert.That(ElementalDamageRules.Resolve(hit, 1f, 0f), Is.Zero);

        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void Resolve_OfAnInvalidAffinityMultiplier_IsZero(float multiplier) =>
            Assert.That(ElementalDamageRules.Resolve(100f, multiplier, 0f), Is.Zero);

        [Test]
        public void ARequestWithoutAnElementalComponent_ResolvesToZero()
        {
            var plain = new DamageRequest(new EntityId(1), new EntityId(2), 100f, DamageType.Physical, UnityEngine.Vector2.right,
                UnityEngine.Vector2.zero, 1);

            Assert.That(ElementalDamageRules.Resolve(plain, 1f, 0f), Is.Zero);
        }

        [Test]
        public void ARequestWithAnElementalComponent_ResolvesFromItsOwnAmount()
        {
            var imbued = new DamageRequest(new EntityId(1), new EntityId(2), 100f, DamageType.Physical, UnityEngine.Vector2.right,
                UnityEngine.Vector2.zero, 1, elementalElement: ImbueElement.Fire);

            Assert.That(ElementalDamageRules.Resolve(imbued, 1f, 0f), Is.EqualTo(12f));
            Assert.That(ElementalDamageRules.Resolve(imbued, 2f, 0f), Is.EqualTo(24f));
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
                var imbued = new DamageRequest(new EntityId(1), new EntityId(2), 100f, DamageType.Physical, UnityEngine.Vector2.right,
                    UnityEngine.Vector2.zero, 1, elementalElement: element);

                Assert.That(imbued.HasElementalComponent, Is.True, element.ToString());
                Assert.That(imbued.ElementalElement, Is.EqualTo(element));
                Assert.That(imbued.ElementalBase, Is.EqualTo(12f).Within(0.0001f), "The interim 12% of the hit's own amount.");
            }

            var plain = new DamageRequest(new EntityId(1), new EntityId(2), 100f, DamageType.Physical, UnityEngine.Vector2.right, UnityEngine.Vector2.zero, 1);
            Assert.That(plain.HasElementalComponent, Is.False);
            Assert.That(plain.ElementalBase, Is.Zero);
        }

        // ---- the split of what was applied ----------------------------------------------------------------------------------------------

        [TestCase(13f, 8f, 5f, 5f)]   // everything landed: the elemental part is the whole 5
        [TestCase(10f, 8f, 5f, 2f)]   // Health ran out: the base part lands first, the elemental part takes the rest
        [TestCase(8f, 8f, 5f, 0f)]    // only the base part landed
        [TestCase(5f, 8f, 5f, 0f)]    // less than the base part landed
        [TestCase(0f, 0f, 5f, 0f)]    // nothing landed
        [TestCase(5f, 0f, 5f, 5f)]    // the base part was fully mitigated: it is all elemental
        [TestCase(3f, 0f, 5f, 3f)]
        [TestCase(13f, 8f, 0f, 0f)]   // no elemental damage
        public void AppliedElementalPart_TakesWhatLandsBeyondTheBasePart(float applied, float baseDamage, float elemental, float expected) =>
            Assert.That(ElementalDamageRules.AppliedElementalPart(applied, baseDamage, elemental), Is.EqualTo(expected).Within(0.0001f));

        [Test]
        public void AppliedElementalPart_NeverExceedsTheElementalDamage_OrTheAppliedTotal()
        {
            Assert.That(ElementalDamageRules.AppliedElementalPart(100f, 8f, 5f), Is.EqualTo(5f));
            Assert.That(ElementalDamageRules.AppliedElementalPart(float.NaN, 8f, 5f), Is.Zero);
            Assert.That(ElementalDamageRules.AppliedElementalPart(-4f, 8f, 5f), Is.Zero);
        }
    }
}
#endif
