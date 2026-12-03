#if UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-346 T1 (S1, S2, S3): the configurable per-gem magnitude and caps of the three special gems (Doc 25 sections 9 and 14),
    /// and the special members of <see cref="GemEffectTotals"/>.
    /// </summary>
    public sealed class GemSpecialEffectTableTests
    {
        private const float Tolerance = 1e-6f;

        [Test]
        public void Default_SpecialValuesAreTwentyFivePercentPerGem()
        {
            GemSpecialEffectValues values = GemEffectTable.Default.SpecialValues;

            Assert.That(values.Stability, Is.EqualTo(0.25f).Within(Tolerance));
            Assert.That(values.Healing, Is.EqualTo(0.25f).Within(Tolerance));
            Assert.That(values.Recovery, Is.EqualTo(0.25f).Within(Tolerance));
            Assert.That(GemSpecialEffectValues.Default, Is.EqualTo(values));
        }

        [Test]
        public void Default_SpecialCapsMatchDoc25Section9()
        {
            GemEffectCaps caps = GemEffectTable.Default.Caps;

            Assert.That(caps.Stability, Is.EqualTo(0.75f).Within(Tolerance));
            Assert.That(caps.Healing, Is.EqualTo(0.50f).Within(Tolerance));
            Assert.That(caps.Recovery, Is.EqualTo(0.50f).Within(Tolerance));
            Assert.That(GemEffectCaps.Default, Is.EqualTo(caps));
        }

        [TestCase(GemType.Stability, 0.25f)]
        [TestCase(GemType.Healing, 0.25f)]
        [TestCase(GemType.Recovery, 0.25f)]
        [TestCase(GemType.Swiftness, 0f)]
        [TestCase(GemType.Fire, 0f)]
        [TestCase(GemType.None, 0f)]
        public void SpecialValues_GetValue_IsTheMagnitudeOfASpecialGem_AndZeroForAnyOtherType(GemType type, float expected)
        {
            Assert.That(GemEffectTable.Default.SpecialValues.GetValue(type), Is.EqualTo(expected).Within(Tolerance));
        }

        [Test]
        public void TryCreate_WithSpecialValues_ExposesThem_AndKeepsTheConventionalBaseline()
        {
            var special = new GemSpecialEffectValues(0.10f, 0.15f, 0.20f);
            var caps = new GemEffectCaps(0.4f, 0.2f, 0.4f, 0.4f, 0.6f, 0.3f, 0.35f);

            Assert.That(GemEffectTable.TryCreate(GemEffectTable.Default.Values, caps, special, out GemEffectTable table, out string error), Is.True, error);

            Assert.That(table.SpecialValues, Is.EqualTo(special));
            Assert.That(table.Caps.Stability, Is.EqualTo(0.6f));
            Assert.That(table.Caps.Healing, Is.EqualTo(0.3f));
            Assert.That(table.Caps.Recovery, Is.EqualTo(0.35f));
            Assert.That(table.GetValue(GemType.Swiftness, GemSize.Fragment), Is.EqualTo(0.04f).Within(Tolerance));
            Assert.That(table.Values.Count, Is.EqualTo(36));
        }

        [Test]
        public void TryCreate_WithoutSpecialValues_UsesTheBaseline()
        {
            var caps = new GemEffectCaps(0.5f, 0.25f, 0.3f, 0.35f);

            Assert.That(GemEffectTable.TryCreate(GemEffectTable.Default.Values, caps, out GemEffectTable table, out string error), Is.True, error);

            Assert.That(table.SpecialValues, Is.EqualTo(GemSpecialEffectValues.Default));
            Assert.That(table.Caps.Stability, Is.EqualTo(0.75f));
            Assert.That(table.Caps.Healing, Is.EqualTo(0.50f));
            Assert.That(table.Caps.Recovery, Is.EqualTo(0.50f));
        }

        [TestCase(-0.01f, 0.25f, 0.25f)]
        [TestCase(0.25f, float.NaN, 0.25f)]
        [TestCase(0.25f, 0.25f, 1.01f)]
        [TestCase(float.PositiveInfinity, 0.25f, 0.25f)]
        public void TryCreate_InvalidSpecialValues_AreRejectedWithAReason_LeavingNoTable(float stability, float healing, float recovery)
        {
            var special = new GemSpecialEffectValues(stability, healing, recovery);

            Assert.That(GemEffectTable.TryCreate(GemEffectTable.Default.Values, GemEffectCaps.Default, special, out GemEffectTable table, out string error), Is.False);

            Assert.That(error, Is.Not.Empty);
            Assert.That(table, Is.Null);
        }

        [TestCase(-0.1f, 0.5f, 0.5f)]
        [TestCase(0.75f, 1.5f, 0.5f)]
        [TestCase(0.75f, 0.5f, float.NaN)]
        public void TryCreate_InvalidSpecialCaps_AreRejectedWithAReason_LeavingNoTable(float stability, float healing, float recovery)
        {
            var caps = new GemEffectCaps(0.4f, 0.2f, 0.4f, 0.4f, stability, healing, recovery);

            Assert.That(GemEffectTable.TryCreate(GemEffectTable.Default.Values, caps, out GemEffectTable table, out string error), Is.False);

            Assert.That(error, Is.Not.Empty);
            Assert.That(table, Is.Null);
        }

        [Test]
        public void ConventionalOnlyCaps_GetTheSpecialBaseline()
        {
            var caps = new GemEffectCaps(0.4f, 0.2f, 0.4f, 0.4f);

            Assert.That(caps.Stability, Is.EqualTo(0.75f));
            Assert.That(caps.Healing, Is.EqualTo(0.50f));
            Assert.That(caps.Recovery, Is.EqualTo(0.50f));
            Assert.That(caps, Is.EqualTo(GemEffectCaps.Default));
        }

        [Test]
        public void Caps_DifferingOnlyInASpecialCap_AreNotEqual()
        {
            var baseline = new GemEffectCaps(0.4f, 0.2f, 0.4f, 0.4f, 0.75f, 0.5f, 0.5f);

            Assert.That(baseline.Equals(new GemEffectCaps(0.4f, 0.2f, 0.4f, 0.4f, 0.70f, 0.5f, 0.5f)), Is.False);
            Assert.That(baseline.Equals(new GemEffectCaps(0.4f, 0.2f, 0.4f, 0.4f, 0.75f, 0.4f, 0.5f)), Is.False);
            Assert.That(baseline.Equals(new GemEffectCaps(0.4f, 0.2f, 0.4f, 0.4f, 0.75f, 0.5f, 0.4f)), Is.False);
        }

        // --- Totals ----------------------------------------------------------------------------------------------

        [Test]
        public void NoTotals_HaveNoSpecialEffect()
        {
            GemEffectTotals none = GemEffectTotals.None;

            Assert.That(none.StabilityReduction, Is.EqualTo(0f));
            Assert.That(none.HealingBonus, Is.EqualTo(0f));
            Assert.That(none.RecoveryBonus, Is.EqualTo(0f));
        }

        [Test]
        public void ConventionalTotalsConstructor_LeavesTheSpecialMembersAtZero()
        {
            var totals = new GemEffectTotals(25f, 18f, 60f, 0.1f, 0.045f, 0.05f, 0.035f, 0.08f, 0.065f);

            Assert.That(totals.StabilityReduction, Is.EqualTo(0f));
            Assert.That(totals.HealingBonus, Is.EqualTo(0f));
            Assert.That(totals.RecoveryBonus, Is.EqualTo(0f));
            Assert.That(totals, Is.EqualTo(new GemEffectTotals(25f, 18f, 60f, 0.1f, 0.045f, 0.05f, 0.035f, 0.08f, 0.065f, 0f, 0f, 0f)));
        }

        [Test]
        public void Totals_ExposeTheSpecialMembers_AndTakeThemIntoAccountForEquality()
        {
            var totals = new GemEffectTotals(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.4375f, 0.5f, 0.25f);

            Assert.That(totals.StabilityReduction, Is.EqualTo(0.4375f));
            Assert.That(totals.HealingBonus, Is.EqualTo(0.5f));
            Assert.That(totals.RecoveryBonus, Is.EqualTo(0.25f));
            Assert.That(totals, Is.Not.EqualTo(GemEffectTotals.None));
            Assert.That(totals, Is.Not.EqualTo(new GemEffectTotals(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.25f, 0.5f, 0.25f)));
            Assert.That(totals, Is.Not.EqualTo(new GemEffectTotals(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.4375f, 0.25f, 0.25f)));
            Assert.That(totals, Is.Not.EqualTo(new GemEffectTotals(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.4375f, 0.5f, 0f)));
            Assert.That(totals.GetHashCode(), Is.EqualTo(new GemEffectTotals(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.4375f, 0.5f, 0.25f).GetHashCode()));
        }
    }
}
#endif
