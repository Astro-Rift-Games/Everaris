#if UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-348 S4 (Doc 25 section 10): "Resistencias se combinan multiplicativamente, acotadas entre 0% y 75%". The combination takes
    /// raw fractions: with the table values (5, 9, 12 and 14 percent) even five level IV pieces only reach about 53%, so the cap is
    /// pinned here with fractions that do reach it. Expected values are literal.
    /// </summary>
    public sealed class ElementalResistanceRulesTests
    {
        [Test]
        public void NoFractions_GiveNoResistance() =>
            Assert.That(ElementalResistanceRules.Combine(default), Is.Zero);

        [TestCase(1, 0.14f)]
        [TestCase(2, 0.2604f)]
        [TestCase(3, 0.363944f)]
        [TestCase(4, 0.45299184f)]
        [TestCase(5, 0.5295729824f)]
        public void OneToFivePieces_OfTheSameFraction_CombineMultiplicatively(int pieces, float expected)
        {
            var fractions = new float[pieces];
            for (int index = 0; index < pieces; index++) fractions[index] = 0.14f;

            // 1 - 0.86^n: each piece takes its share of what the previous ones left, never a plain sum (0.14 x n).
            Assert.That(ElementalResistanceRules.Combine(fractions), Is.EqualTo(expected).Within(0.0001f));
        }

        [Test]
        public void TheCombination_DoesNotDependOnTheOrder()
        {
            float forward = ElementalResistanceRules.Combine(new[] { 0.05f, 0.09f, 0.12f, 0.14f });
            float backward = ElementalResistanceRules.Combine(new[] { 0.14f, 0.12f, 0.09f, 0.05f });

            // 1 - 0.95 x 0.91 x 0.88 x 0.86 = 1 - 0.6542536
            Assert.That(forward, Is.EqualTo(0.3457464f).Within(0.0001f));
            Assert.That(backward, Is.EqualTo(forward).Within(0.00001f));
        }

        [Test]
        public void TheCombination_IsCappedAtSeventyFivePercent()
        {
            Assert.That(ElementalResistanceRules.Combine(new[] { 0.5f, 0.5f }), Is.EqualTo(0.75f), "1 - 0.5 x 0.5 reaches the cap exactly.");
            Assert.That(ElementalResistanceRules.Combine(new[] { 0.5f, 0.5f, 0.5f }), Is.EqualTo(0.75f), "0.875 is bounded to the cap.");
            Assert.That(ElementalResistanceRules.Combine(new[] { 0.9f }), Is.EqualTo(0.75f));
            Assert.That(ElementalResistanceRules.Combine(new[] { 1f }), Is.EqualTo(0.75f), "Never immune: a full resistance is the cap.");
            Assert.That(ElementalResistanceRules.Combine(new[] { 0.7f }), Is.EqualTo(0.7f).Within(0.00001f), "Below the cap it is untouched.");
        }

        [Test]
        public void TheCap_IsTheValueOfTheRules() =>
            Assert.That(GemImbuingRules.ElementalResistanceCap, Is.EqualTo(0.75f));

        [TestCase(-0.2f, 0f)]
        [TestCase(float.NaN, 0f)]
        [TestCase(0f, 0f)]
        [TestCase(0.3f, 0.3f)]
        [TestCase(0.75f, 0.75f)]
        [TestCase(0.9f, 0.75f)]
        [TestCase(float.PositiveInfinity, 0.75f)]
        public void Cap_BoundsAResistanceBetweenZeroAndTheCap(float resistance, float expected) =>
            Assert.That(ElementalResistanceRules.Cap(resistance), Is.EqualTo(expected).Within(0.00001f));

        [Test]
        public void AnInvalidFraction_CountsAsNone_AndAFractionAboveOne_AsOne()
        {
            Assert.That(ElementalResistanceRules.Combine(new[] { float.NaN, -0.4f }), Is.Zero);
            Assert.That(ElementalResistanceRules.Combine(new[] { float.NaN, 0.14f }), Is.EqualTo(0.14f).Within(0.00001f));
            Assert.That(ElementalResistanceRules.Combine(new[] { 3f }), Is.EqualTo(0.75f));
        }

        // ---- the set: one combined resistance per element ------------------------------------------------------------------------

        [Test]
        public void ADefaultSet_HasNoResistance()
        {
            ElementalResistanceSet set = default;

            foreach (ImbueElement element in new[] { ImbueElement.None, ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic })
                Assert.That(set.Get(element), Is.Zero, element.ToString());
        }

        [Test]
        public void ASet_KeepsOneCombinedResistancePerElement_AndOnlyTheMatchingElementCounts()
        {
            ElementalResistanceSet set = default;
            set.Add(new EquipmentImbue(ImbueElement.Fire));
            set.Add(new EquipmentImbue(ImbueElement.Fire));
            set.Add(new EquipmentImbue(ImbueElement.Ice));

            Assert.That(set.Get(ImbueElement.Fire), Is.EqualTo(0.2775f).Within(0.0001f), "1 - 0.85 x 0.85");
            Assert.That(set.Get(ImbueElement.Ice), Is.EqualTo(0.15f).Within(0.0001f));
            Assert.That(set.Get(ImbueElement.Lightning), Is.Zero);
            Assert.That(set.Get(ImbueElement.Toxic), Is.Zero);
            Assert.That(set.Get(ImbueElement.None), Is.Zero);
        }

        [Test]
        public void TheSet_AgreesWithCombine_AndCapsWhenItIsRead()
        {
            ElementalResistanceSet set = default;
            set.Add(ImbueElement.Toxic, 0.5f);
            set.Add(ImbueElement.Toxic, 0.5f);
            set.Add(ImbueElement.Toxic, 0.5f);

            Assert.That(set.Get(ImbueElement.Toxic), Is.EqualTo(ElementalResistanceRules.Combine(new[] { 0.5f, 0.5f, 0.5f })));
            Assert.That(set.Get(ImbueElement.Toxic), Is.EqualTo(0.75f));
        }

        [Test]
        public void TheSet_IgnoresAnAbsentOrInvalidImbuing()
        {
            ElementalResistanceSet set = default;
            set.Add(EquipmentImbue.None);
            set.Add(new EquipmentImbue(ImbueElement.None));
            set.Add(new EquipmentImbue((ImbueElement)99));
            set.Add(ImbueElement.None, 0.5f);

            Assert.That(set.Get(ImbueElement.Fire), Is.Zero);
            Assert.That(set.Get(ImbueElement.Ice), Is.Zero);
            Assert.That(set.Get(ImbueElement.Lightning), Is.Zero);
            Assert.That(set.Get(ImbueElement.Toxic), Is.Zero);
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        [TestCase(5)]
        [TestCase(6)]
        public void NActiveDefensivePiecesOfTheSameElement_GiveOneMinus085PowN_S4(int pieces)
        {
            ElementalResistanceSet set = default;
            for (int index = 0; index < pieces; index++) set.Add(new EquipmentImbue(ImbueElement.Lightning));

            Assert.That(set.Get(ImbueElement.Lightning), Is.EqualTo(1f - (float)System.Math.Pow(0.85d, pieces)).Within(0.00001f));
            Assert.That(set.Get(ImbueElement.Fire), Is.Zero, "Another element is untouched.");
        }

        [TestCase(1, 0.15f)]
        [TestCase(2, 0.2775f)]
        [TestCase(3, 0.385875f)]
        [TestCase(5, 0.55629f)]
        public void TheFormula_HasLiteralValues_NotComputedByTheCodeUnderTest(int pieces, float expected)
        {
            ElementalResistanceSet set = default;
            for (int index = 0; index < pieces; index++) set.Add(new EquipmentImbue(ImbueElement.Ice));

            Assert.That(set.Get(ImbueElement.Ice), Is.EqualTo(expected).Within(0.0001f));
        }

        [Test]
        public void NineSameElementPieces_AreBoundedByTheSeventyFivePercentCap_S4()
        {
            ElementalResistanceSet set = default;
            for (int index = 0; index < 9; index++) set.Add(new EquipmentImbue(ImbueElement.Toxic));

            // 1 - 0.85^9 = 0.7684: the stacked value exceeds the cap and the read is bounded.
            Assert.That(1f - (float)System.Math.Pow(0.85d, 9), Is.GreaterThan(GemImbuingRules.ElementalResistanceCap));
            Assert.That(set.Get(ImbueElement.Toxic), Is.EqualTo(GemImbuingRules.ElementalResistanceCap));
        }
    }
}
#endif
