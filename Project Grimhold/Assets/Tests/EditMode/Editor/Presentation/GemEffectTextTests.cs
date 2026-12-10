#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using Tests.EditMode.Equipment;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    public sealed class GemEffectTextTests
    {
        private readonly List<Object> _created = new();

        [TearDown]
        public void TearDown()
        {
            foreach (Object created in _created) Object.DestroyImmediate(created);
            _created.Clear();
        }

        // Doc 25 section 8 baseline: every conventional gem names its stat and its value for its size.
        [TestCase(GemType.Fortitude, GemSize.Fragment, "+10 HP")]
        [TestCase(GemType.Fortitude, GemSize.Shard, "+18 HP")]
        [TestCase(GemType.Fortitude, GemSize.Gem, "+25 HP")]
        [TestCase(GemType.Fortitude, GemSize.Perfect, "+30 HP")]
        [TestCase(GemType.Energy, GemSize.Perfect, "+30 Stamina")]
        [TestCase(GemType.Mana, GemSize.Shard, "+36 Maná")]
        [TestCase(GemType.Swiftness, GemSize.Fragment, "+4% velocidad de ataque")]
        [TestCase(GemType.Swiftness, GemSize.Perfect, "+10% velocidad de ataque")]
        [TestCase(GemType.Agility, GemSize.Gem, "+4,5% velocidad de sprint")]
        [TestCase(GemType.PhysicalProtection, GemSize.Shard, "+3,5% protección física")]
        [TestCase(GemType.MagicProtection, GemSize.Perfect, "+5% protección mágica")]
        [TestCase(GemType.Guardian, GemSize.Gem, "\u22126,5% costo de Stamina al bloquear")]
        [TestCase(GemType.Focus, GemSize.Perfect, "\u22128% costo de Maná")]
        public void TryDescribe_ConventionalGem_NamesTheStatAndTheValueOfItsSize(GemType type, GemSize size, string expected)
        {
            bool described = GemEffectText.TryDescribe(Gem(type, size), GemEffectTable.Default, out string description);

            Assert.That(described, Is.True);
            Assert.That(description, Is.EqualTo(expected));
        }

        [Test]
        public void TryDescribe_ReadsTheValueFromTheConfiguredTable()
        {
            GemEffectValue[] values = GemEffectTable.CreateDefaultValues();
            for (int index = 0; index < values.Length; index++)
            {
                if (values[index].Type == GemType.Fortitude && values[index].Size == GemSize.Gem)
                    values[index] = new GemEffectValue(GemType.Fortitude, GemSize.Gem, 40f);
                if (values[index].Type == GemType.Focus && values[index].Size == GemSize.Gem)
                    values[index] = new GemEffectValue(GemType.Focus, GemSize.Gem, 0.12f);
            }

            Assert.That(GemEffectTable.TryCreate(values, GemEffectCaps.Default, out GemEffectTable tuned, out string error), Is.True, error);

            Assert.That(GemEffectText.TryDescribe(Gem(GemType.Fortitude, GemSize.Gem), tuned, out string health), Is.True);
            Assert.That(health, Is.EqualTo("+40 HP"));
            Assert.That(GemEffectText.TryDescribe(Gem(GemType.Focus, GemSize.Gem), tuned, out string focus), Is.True);
            Assert.That(focus, Is.EqualTo("\u221212% costo de Maná"));
        }

        [TestCase(GemType.Swiftness, GemSize.Fragment, "+4% velocidad de ataque (máx. 40% en total)")]
        [TestCase(GemType.Agility, GemSize.Gem, "+4,5% velocidad de sprint (máx. 20% en total)")]
        [TestCase(GemType.Guardian, GemSize.Gem, "−6,5% costo de Stamina al bloquear (máx. 40% en total)")]
        [TestCase(GemType.Focus, GemSize.Perfect, "−8% costo de Maná (máx. 40% en total)")]
        [TestCase(GemType.Fortitude, GemSize.Gem, "+25 HP")]
        [TestCase(GemType.PhysicalProtection, GemSize.Shard, "+3,5% protección física")]
        public void TryDescribeWithCap_AppendsTheCapOfTheTableToACappedEffect_AndOnlyToThose(GemType type, GemSize size, string expected)
        {
            bool described = GemEffectText.TryDescribeWithCap(Gem(type, size), GemEffectTable.Default, out string description);

            Assert.That(described, Is.True);
            Assert.That(description, Is.EqualTo(expected));
        }

        [TestCase(GemType.Stability, "−25% desplazamiento por empuje (máx. 75% en total)")]
        [TestCase(GemType.Healing, "+25% curación recibida (máx. 50% en total)")]
        [TestCase(GemType.Recovery, "+25% Stamina de consumibles (máx. 50% en total)")]
        public void TryDescribeWithCap_SpecialGems_ShowTheirCapToo(GemType type, string expected)
        {
            Assert.That(GemEffectText.TryDescribeWithCap(Gem(type, GemSize.Gem), GemEffectTable.Default, out string description), Is.True);
            Assert.That(description, Is.EqualTo(expected));
        }

        [Test]
        public void TryDescribeWithCap_ReadsTheCapFromTheConfiguredTable()
        {
            var caps = new GemEffectCaps(0.30f, 0.20f, 0.40f, 0.40f);
            Assert.That(GemEffectTable.TryCreate(GemEffectTable.CreateDefaultValues(), caps, out GemEffectTable tuned, out string error), Is.True, error);

            Assert.That(GemEffectText.TryDescribeWithCap(Gem(GemType.Swiftness, GemSize.Fragment), tuned, out string description), Is.True);
            Assert.That(description, Is.EqualTo("+4% velocidad de ataque (máx. 30% en total)"));
        }

        [TestCase(GemType.Fire, GemSize.Gem)]
        [TestCase(GemType.Toxic, GemSize.Gem)]
        public void TryDescribe_ElementalGems_HaveNoEffectLine(GemType type, GemSize size)
        {
            bool described = GemEffectText.TryDescribe(Gem(type, size), GemEffectTable.Default, out string description);

            Assert.That(described, Is.False);
            Assert.That(description, Is.Null);
        }

        // TASK-346 S1-S4 (Doc 25 section 9): each special gem names its effect with the configured per-gem magnitude.
        [TestCase(GemType.Stability, "−25% desplazamiento por empuje")]
        [TestCase(GemType.Healing, "+25% curación recibida")]
        [TestCase(GemType.Recovery, "+25% Stamina de consumibles")]
        public void TryDescribe_SpecialGem_NamesItsEffectWithTheDocValue(GemType type, string expected)
        {
            bool described = GemEffectText.TryDescribe(Gem(type, GemSize.Gem), GemEffectTable.Default, out string description);

            Assert.That(described, Is.True);
            Assert.That(description, Is.EqualTo(expected));
        }

        [Test]
        public void TryDescribe_SpecialGem_ReadsTheMagnitudeFromTheConfiguredTable()
        {
            var special = new GemSpecialEffectValues(stability: 0.3f, healing: 0.125f, recovery: 0.4f);
            Assert.That(GemEffectTable.TryCreate(GemEffectTable.CreateDefaultValues(), GemEffectCaps.Default, special, out GemEffectTable tuned, out string error), Is.True, error);

            Assert.That(GemEffectText.TryDescribe(Gem(GemType.Stability, GemSize.Gem), tuned, out string stability), Is.True);
            Assert.That(stability, Is.EqualTo("−30% desplazamiento por empuje"));
            Assert.That(GemEffectText.TryDescribe(Gem(GemType.Healing, GemSize.Gem), tuned, out string healing), Is.True);
            Assert.That(healing, Is.EqualTo("+12,5% curación recibida"));
            Assert.That(GemEffectText.TryDescribe(Gem(GemType.Recovery, GemSize.Gem), tuned, out string recovery), Is.True);
            Assert.That(recovery, Is.EqualTo("+40% Stamina de consumibles"));
        }

        [Test]
        public void TryDescribe_SpecialGemWithoutTable_DescribesNothing()
        {
            Assert.That(GemEffectText.TryDescribe(Gem(GemType.Healing, GemSize.Gem), null, out string description), Is.False);
            Assert.That(description, Is.Null);
        }

        [Test]
        public void TryDescribe_MissingGemOrTable_DescribesNothing()
        {
            Assert.That(GemEffectText.TryDescribe(null, GemEffectTable.Default, out string withoutGem), Is.False);
            Assert.That(withoutGem, Is.Null);
            Assert.That(GemEffectText.TryDescribe(Gem(GemType.Fortitude, GemSize.Gem), null, out string withoutTable), Is.False);
            Assert.That(withoutTable, Is.Null);
        }

        [Test]
        public void TryDescribe_FormatsPercentagesWithTheSpanishCultureWhateverTheCurrentOne()
        {
            System.Globalization.CultureInfo previous = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("en-US");
            try
            {
                Assert.That(GemEffectText.TryDescribe(Gem(GemType.Agility, GemSize.Shard), GemEffectTable.Default, out string description), Is.True);
                Assert.That(description, Is.EqualTo("+3,5% velocidad de sprint"));
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = previous;
            }
        }

        private GemDefinition Gem(GemType type, GemSize size)
        {
            GemDefinition gem = GemTestFactory.CreateDefinition(type, size);
            _created.Add(gem);
            return gem;
        }
    }
}
#endif
