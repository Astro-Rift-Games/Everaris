#if UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Combat
{
    /// <summary>
    /// TASK-348 S3 and S4: the pure elemental damage rules. D_elem = floor(D_hit_base x level percent x affinity x (1 - resistance)),
    /// the floor of assumption A1. Expected values are written from the Doc 25 section 10 table (5, 9, 12 and 14 percent) and never
    /// computed by the rules under test.
    /// </summary>
    public sealed class ElementalDamageRulesTests
    {
        private static readonly int[] LevelPercents = { 5, 9, 12, 14 };

        // ---- the elemental base ------------------------------------------------------------------------------------------

        [TestCase(1, 5f)]
        [TestCase(2, 9f)]
        [TestCase(3, 12f)]
        [TestCase(4, 14f)]
        public void ElementalBase_IsTheHitAmountTimesTheLevelPercentage(int level, float expectedFor100)
        {
            Assert.That(ElementalDamageRules.GetElementalBase(100f, level), Is.EqualTo(expectedFor100).Within(0.0001f));
            Assert.That(ElementalDamageRules.GetElementalBase(25f, level), Is.EqualTo(expectedFor100 / 4f).Within(0.0001f),
                "The base is not rounded: the floor is the target's, after affinity and resistance.");
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(5)]
        public void ElementalBase_OfAnUndefinedLevel_IsZero(int level) =>
            Assert.That(ElementalDamageRules.GetElementalBase(100f, level), Is.Zero);

        [TestCase(0f)]
        [TestCase(-10f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void ElementalBase_OfAnInvalidHitAmount_IsZero(float amount) =>
            Assert.That(ElementalDamageRules.GetElementalBase(amount, 3), Is.Zero);

        // ---- the affinity ----------------------------------------------------------------------------------------------------

        [TestCase(ElementalAffinity.Vulnerable, 24f)]
        [TestCase(ElementalAffinity.Normal, 12f)]
        [TestCase(ElementalAffinity.Resistant, 6f)]
        [TestCase(ElementalAffinity.Immune, 0f)]
        public void Resolve_AppliesTheAffinityMultiplier_OfDoc25Section10(ElementalAffinity affinity, float expected) =>
            Assert.That(ElementalDamageRules.Resolve(100f, 3, ElementalDamageRules.GetAffinityMultiplier(affinity), 0f), Is.EqualTo(expected));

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

        [TestCase(19f, 2, 1f)]   // 1.71
        [TestCase(10f, 1, 0f)]   // 0.5
        [TestCase(37f, 4, 5f)]   // 5.18
        [TestCase(1f, 4, 0f)]    // 0.14
        public void Resolve_FloorsTheResult_NeverRoundsIt(float hit, int level, float expected) =>
            Assert.That(ElementalDamageRules.Resolve(hit, level, 1f, 0f), Is.EqualTo(expected));

        [Test]
        public void Resolve_NeverDropsAUnit_WhenTheDecimalProductIsAnExactInteger()
        {
            // Exact integers in decimal that a float or double product can leave a hair under.
            Assert.That(ElementalDamageRules.Resolve(25f, 3, 1f, 0f), Is.EqualTo(3f), "25 x 12%");
            Assert.That(ElementalDamageRules.Resolve(50f, 4, 1f, 0f), Is.EqualTo(7f), "50 x 14%");
            Assert.That(ElementalDamageRules.Resolve(100f, 2, 1f, 0f), Is.EqualTo(9f), "100 x 9%");
            Assert.That(ElementalDamageRules.Resolve(200f, 1, 1f, 0f), Is.EqualTo(10f), "200 x 5%");
            Assert.That(ElementalDamageRules.Resolve(25f, 3, 2f, 0f), Is.EqualTo(6f), "25 x 12% x 2");
            Assert.That(ElementalDamageRules.Resolve(100f, 4, 1f, 0.5f), Is.EqualTo(7f), "100 x 14% x 50%");
        }

        [Test]
        public void Resolve_MatchesExactIntegerArithmetic_ForEveryHitAmountLevelAndAffinity()
        {
            // The same product in integers: amount x percent x multiplier, over 100 (and 2 for the half multiplier).
            for (int amount = 1; amount <= 400; amount++)
            {
                for (int level = 1; level <= 4; level++)
                {
                    int percent = LevelPercents[level - 1];
                    Assert.That(ElementalDamageRules.Resolve(amount, level, 1f, 0f), Is.EqualTo(amount * percent / 100), $"{amount} L{level} Normal");
                    Assert.That(ElementalDamageRules.Resolve(amount, level, 2f, 0f), Is.EqualTo(amount * percent * 2 / 100), $"{amount} L{level} Vulnerable");
                    Assert.That(ElementalDamageRules.Resolve(amount, level, 0.5f, 0f), Is.EqualTo(amount * percent / 200), $"{amount} L{level} Resistant");
                    Assert.That(ElementalDamageRules.Resolve(amount, level, 0f, 0f), Is.Zero, $"{amount} L{level} Immune");
                }
            }
        }

        // ---- the resistance -------------------------------------------------------------------------------------------------------

        [TestCase(0f, 14f)]
        [TestCase(0.5f, 7f)]
        [TestCase(0.75f, 3f)]
        public void Resolve_ReducesTheResultByTheResistance(float resistance, float expected) =>
            Assert.That(ElementalDamageRules.Resolve(100f, 4, 1f, resistance), Is.EqualTo(expected));

        [Test]
        public void Resolve_ClampsAResistanceAboveTheCap_ToSeventyFivePercent() =>
            Assert.That(ElementalDamageRules.Resolve(100f, 4, 1f, 0.95f), Is.EqualTo(3f), "Never 0.7, never immune: the cap is 75%.");

        [TestCase(-0.5f)]
        [TestCase(float.NaN)]
        public void Resolve_TreatsANegativeOrNonNumericResistance_AsNone(float resistance) =>
            Assert.That(ElementalDamageRules.Resolve(100f, 4, 1f, resistance), Is.EqualTo(14f));

        [Test]
        public void Resolve_CombinesAffinityAndResistance_InOneProduct() =>
            // 100 x 14% x 2 x (1 - 0.5) = 14
            Assert.That(ElementalDamageRules.Resolve(100f, 4, 2f, 0.5f), Is.EqualTo(14f));

        // ---- zero and invalid inputs -------------------------------------------------------------------------------------------------

        [TestCase(0f, 3)]
        [TestCase(-5f, 3)]
        [TestCase(float.NaN, 3)]
        [TestCase(float.PositiveInfinity, 3)]
        [TestCase(100f, 0)]
        [TestCase(100f, 5)]
        [TestCase(100f, -2)]
        public void Resolve_OfAnInvalidHitAmountOrLevel_IsZero(float hit, int level) =>
            Assert.That(ElementalDamageRules.Resolve(hit, level, 1f, 0f), Is.Zero);

        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void Resolve_OfAnInvalidAffinityMultiplier_IsZero(float multiplier) =>
            Assert.That(ElementalDamageRules.Resolve(100f, 4, multiplier, 0f), Is.Zero);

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
                UnityEngine.Vector2.zero, 1, elementalElement: ImbueElement.Fire, elementalLevel: 3);

            Assert.That(ElementalDamageRules.Resolve(imbued, 1f, 0f), Is.EqualTo(12f));
            Assert.That(ElementalDamageRules.Resolve(imbued, 2f, 0f), Is.EqualTo(24f));
        }

        // ---- the validity of a component -----------------------------------------------------------------------------------------------

        [TestCase(ImbueElement.Fire, 1, true)]
        [TestCase(ImbueElement.Ice, 2, true)]
        [TestCase(ImbueElement.Lightning, 3, true)]
        [TestCase(ImbueElement.Toxic, 4, true)]
        [TestCase(ImbueElement.None, 3, false)]
        [TestCase((ImbueElement)99, 3, false)]
        [TestCase(ImbueElement.Fire, 0, false)]
        [TestCase(ImbueElement.Fire, 5, false)]
        [TestCase(ImbueElement.None, 0, false)]
        public void IsValidComponent_NeedsADefinedElementAndALevelOneToFour(ImbueElement element, int level, bool expected) =>
            Assert.That(ElementalDamageRules.IsValidComponent(element, level), Is.EqualTo(expected));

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
