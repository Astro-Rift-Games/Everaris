#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;

namespace Tests.EditMode.Equipment
{
    /// <summary>TASK-345 T1 (S1, S3): the configurable value table of the nine conventional gems (Doc 25 sections 8 and 14).</summary>
    public sealed class GemEffectTableTests
    {
        private const float Tolerance = 1e-6f;

        // Doc 25 section 8, written out independently of the implementation: Fragment, Shard, Gem, Perfect.
        private static readonly object[] Doc25Values =
        {
            new object[] { GemType.Swiftness, 0.04f, 0.07f, 0.09f, 0.10f },
            new object[] { GemType.Fortitude, 10f, 18f, 25f, 30f },
            new object[] { GemType.PhysicalProtection, 0.02f, 0.035f, 0.045f, 0.05f },
            new object[] { GemType.MagicProtection, 0.02f, 0.035f, 0.045f, 0.05f },
            new object[] { GemType.Guardian, 0.03f, 0.05f, 0.065f, 0.08f },
            new object[] { GemType.Energy, 10f, 18f, 25f, 30f },
            new object[] { GemType.Mana, 20f, 36f, 48f, 60f },
            new object[] { GemType.Agility, 0.02f, 0.035f, 0.045f, 0.05f },
            new object[] { GemType.Focus, 0.03f, 0.05f, 0.065f, 0.08f }
        };

        [TestCaseSource(nameof(Doc25Values))]
        public void Default_ValuesMatchDoc25Section8_ForEverySize(GemType type, float fragment, float shard, float gem, float perfect)
        {
            GemEffectTable table = GemEffectTable.Default;

            Assert.That(table.GetValue(type, GemSize.Fragment), Is.EqualTo(fragment).Within(Tolerance));
            Assert.That(table.GetValue(type, GemSize.Shard), Is.EqualTo(shard).Within(Tolerance));
            Assert.That(table.GetValue(type, GemSize.Gem), Is.EqualTo(gem).Within(Tolerance));
            Assert.That(table.GetValue(type, GemSize.Perfect), Is.EqualTo(perfect).Within(Tolerance));
        }

        [Test]
        public void Default_CapsMatchDoc25Section8()
        {
            GemEffectCaps caps = GemEffectTable.Default.Caps;

            Assert.That(caps.Swiftness, Is.EqualTo(0.40f).Within(Tolerance));
            Assert.That(caps.Agility, Is.EqualTo(0.20f).Within(Tolerance));
            Assert.That(caps.Guardian, Is.EqualTo(0.40f).Within(Tolerance));
            Assert.That(caps.Focus, Is.EqualTo(0.40f).Within(Tolerance));
        }

        [TestCase(GemType.None, GemSize.Gem)]
        [TestCase(GemType.Fire, GemSize.Gem)]
        [TestCase(GemType.Toxic, GemSize.Perfect)]
        [TestCase(GemType.Stability, GemSize.Gem)]
        [TestCase(GemType.Recovery, GemSize.Gem)]
        [TestCase(GemType.Swiftness, GemSize.None)]
        public void GetValue_NonConventionalTypeOrUndefinedSize_IsZero(GemType type, GemSize size)
        {
            Assert.That(GemEffectTable.Default.GetValue(type, size), Is.EqualTo(0f));
        }

        [Test]
        public void Default_ExposesAllThirtySixValues_OnePerTypeAndSize()
        {
            Assert.That(GemEffectTable.Default.Values.Count, Is.EqualTo(36));
        }

        [Test]
        public void TryCreate_WithAChangedValue_ReturnsThatValue_AndLeavesTheRestOfTheBaseline()
        {
            List<GemEffectValue> values = new(GemEffectTable.Default.Values);
            int index = values.FindIndex(v => v.Type == GemType.Swiftness && v.Size == GemSize.Fragment);
            values[index] = new GemEffectValue(GemType.Swiftness, GemSize.Fragment, 0.06f);

            Assert.That(GemEffectTable.TryCreate(values, GemEffectCaps.Default, out GemEffectTable table, out string error), Is.True, error);

            Assert.That(table.GetValue(GemType.Swiftness, GemSize.Fragment), Is.EqualTo(0.06f).Within(Tolerance));
            Assert.That(table.GetValue(GemType.Swiftness, GemSize.Shard), Is.EqualTo(0.07f).Within(Tolerance));
        }

        [Test]
        public void TryCreate_WithCustomCaps_ExposesThem()
        {
            var caps = new GemEffectCaps(0.5f, 0.25f, 0.3f, 0.35f);

            Assert.That(GemEffectTable.TryCreate(GemEffectTable.Default.Values, caps, out GemEffectTable table, out string error), Is.True, error);

            Assert.That(table.Caps.Swiftness, Is.EqualTo(0.5f));
            Assert.That(table.Caps.Agility, Is.EqualTo(0.25f));
            Assert.That(table.Caps.Guardian, Is.EqualTo(0.3f));
            Assert.That(table.Caps.Focus, Is.EqualTo(0.35f));
        }

        [Test]
        public void TryCreate_MissingACombination_IsRejectedWithAReason()
        {
            List<GemEffectValue> values = new(GemEffectTable.Default.Values);
            values.RemoveAt(0);

            Assert.That(GemEffectTable.TryCreate(values, GemEffectCaps.Default, out GemEffectTable table, out string error), Is.False);

            Assert.That(error, Is.Not.Empty);
            Assert.That(table, Is.Null);
        }

        [Test]
        public void TryCreate_DuplicatedCombination_IsRejected()
        {
            List<GemEffectValue> values = new(GemEffectTable.Default.Values);
            values[1] = values[0];

            Assert.That(GemEffectTable.TryCreate(values, GemEffectCaps.Default, out _, out string error), Is.False);

            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void TryCreate_NonConventionalType_IsRejected()
        {
            List<GemEffectValue> values = new(GemEffectTable.Default.Values);
            values[0] = new GemEffectValue(GemType.Fire, GemSize.Fragment, 0.1f);

            Assert.That(GemEffectTable.TryCreate(values, GemEffectCaps.Default, out _, out string error), Is.False);

            Assert.That(error, Is.Not.Empty);
        }

        [TestCase(-0.01f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void TryCreate_InvalidValue_IsRejected(float invalid)
        {
            List<GemEffectValue> values = new(GemEffectTable.Default.Values);
            int index = values.FindIndex(v => v.Type == GemType.Fortitude && v.Size == GemSize.Gem);
            values[index] = new GemEffectValue(GemType.Fortitude, GemSize.Gem, invalid);

            Assert.That(GemEffectTable.TryCreate(values, GemEffectCaps.Default, out _, out string error), Is.False);

            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void TryCreate_PercentageAboveOneHundredPercent_IsRejected_ButFlatValuesMayExceedOne()
        {
            List<GemEffectValue> percent = new(GemEffectTable.Default.Values);
            int index = percent.FindIndex(v => v.Type == GemType.PhysicalProtection && v.Size == GemSize.Perfect);
            percent[index] = new GemEffectValue(GemType.PhysicalProtection, GemSize.Perfect, 1.01f);

            Assert.That(GemEffectTable.TryCreate(percent, GemEffectCaps.Default, out _, out _), Is.False);
            Assert.That(GemEffectTable.TryCreate(GemEffectTable.Default.Values, GemEffectCaps.Default, out _, out string error), Is.True, error);
        }

        [TestCase(-0.1f, 0.2f, 0.4f, 0.4f)]
        [TestCase(0.4f, float.NaN, 0.4f, 0.4f)]
        [TestCase(0.4f, 0.2f, 1.5f, 0.4f)]
        [TestCase(0.4f, 0.2f, 0.4f, -1f)]
        public void TryCreate_InvalidCaps_AreRejected(float swiftness, float agility, float guardian, float focus)
        {
            var caps = new GemEffectCaps(swiftness, agility, guardian, focus);

            Assert.That(GemEffectTable.TryCreate(GemEffectTable.Default.Values, caps, out _, out string error), Is.False);

            Assert.That(error, Is.Not.Empty);
        }
    }
}
#endif
